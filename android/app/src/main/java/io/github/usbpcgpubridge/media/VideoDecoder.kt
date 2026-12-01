package io.github.usbpcgpubridge.media

import android.media.MediaCodec
import android.media.MediaCodecInfo
import android.media.MediaCodecList
import android.media.MediaFormat
import android.os.Build
import android.util.Log
import android.view.Surface
import io.github.usbpcgpubridge.protocol.StreamConfig
import io.github.usbpcgpubridge.protocol.VideoFrame
import io.github.usbpcgpubridge.session.VideoSink
import java.util.concurrent.ConcurrentHashMap
import java.util.concurrent.LinkedBlockingDeque
import java.util.concurrent.TimeUnit

/**
 * Hardware MediaCodec decoder rendering straight to a Surface.
 *
 * Latency strategy:
 *  - low-latency decoder mode (API 30 FEATURE_LowLatency + vendor keys);
 *  - realtime priority + max operating rate;
 *  - render every output buffer immediately (no PTS scheduling — the stream
 *    is live, waiting only adds latency);
 *  - a 3-frame input queue; if the decoder falls behind we flush and ask
 *    the host for an IDR instead of letting latency build up.
 */
class VideoDecoder : VideoSink {
    private val queue = LinkedBlockingDeque<VideoFrame>(MAX_QUEUE + 1)
    private val submitTimes = ConcurrentHashMap<Long, Long>()
    @Volatile private var surface: Surface? = null
    @Volatile private var config: StreamConfig? = null
    @Volatile private var needsRebuild = true
    @Volatile private var running = true
    @Volatile private var decodeMsEwma = 0.0
    @Volatile private var faulted = false
    private var codec: MediaCodec? = null
    private var pts = 0L

    override val averageDecodeMs get() = decodeMsEwma

    private val thread = Thread({ loop() }, "video-decoder").apply {
        priority = Thread.MAX_PRIORITY
        isDaemon = true
        start()
    }

    fun attachSurface(s: Surface?) {
        surface = s
        needsRebuild = true
        queue.clear()
    }

    override fun configure(config: StreamConfig) {
        this.config = config
        needsRebuild = true
        queue.clear()
    }

    override fun submit(frame: VideoFrame): Boolean {
        if (faulted) {
            faulted = false
            queue.clear()
            return false
        }
        if (queue.size >= MAX_QUEUE) {
            queue.clear() // fell behind: drop everything and resync on the next IDR
            return false
        }
        queue.offer(frame)
        return true
    }

    private fun loop() {
        val info = MediaCodec.BufferInfo()
        while (running) {
            try {
                if (needsRebuild) rebuild()
                val c = codec
                if (c == null) {
                    Thread.sleep(5)
                    continue
                }
                val frame = queue.poll(4, TimeUnit.MILLISECONDS)
                if (frame != null) feed(c, frame, info)
                drain(c, info)
            } catch (e: InterruptedException) {
                return
            } catch (e: Exception) {
                Log.w(TAG, "decoder error, rebuilding", e)
                faulted = true
                needsRebuild = true
            }
        }
    }

    private fun feed(c: MediaCodec, frame: VideoFrame, info: MediaCodec.BufferInfo) {
        var idx = c.dequeueInputBuffer(2_000)
        while (idx < 0 && running && !needsRebuild) {
            drain(c, info) // free output buffers so input becomes available
            idx = c.dequeueInputBuffer(2_000)
        }
        if (idx < 0) return
        val buf = c.getInputBuffer(idx) ?: return
        buf.clear()
        if (frame.data.size > buf.capacity()) {
            Log.w(TAG, "frame ${frame.data.size}B exceeds input buffer ${buf.capacity()}B; dropping")
            c.queueInputBuffer(idx, 0, 0, 0, 0)
            faulted = true
            return
        }
        buf.put(frame.data)
        val p = pts++
        submitTimes[p] = System.nanoTime()
        val flags = if (frame.keyFrame) MediaCodec.BUFFER_FLAG_KEY_FRAME else 0
        c.queueInputBuffer(idx, 0, frame.data.size, p, flags)
    }

    private fun drain(c: MediaCodec, info: MediaCodec.BufferInfo) {
        while (true) {
            val out = c.dequeueOutputBuffer(info, 0)
            if (out < 0) return
            submitTimes.remove(info.presentationTimeUs)?.let { t0 ->
                val ms = (System.nanoTime() - t0) / 1e6
                decodeMsEwma = if (decodeMsEwma == 0.0) ms else decodeMsEwma * 0.9 + ms * 0.1
            }
            c.releaseOutputBuffer(out, true) // render immediately
        }
    }

    private fun rebuild() {
        needsRebuild = false
        releaseCodec()
        val s = surface ?: return
        val cfg = config ?: return
        val mime = mimeFor(cfg.codec)
        val name = pickDecoder(mime) ?: run {
            Log.e(TAG, "no decoder for $mime")
            return
        }
        val format = MediaFormat.createVideoFormat(mime, cfg.width, cfg.height).apply {
            setInteger(MediaFormat.KEY_PRIORITY, 0) // realtime
            setInteger(MediaFormat.KEY_OPERATING_RATE, Short.MAX_VALUE.toInt())
            setInteger(MediaFormat.KEY_MAX_INPUT_SIZE, cfg.width * cfg.height) // ~1 B/px is ample for IDRs
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R) setInteger(MediaFormat.KEY_LOW_LATENCY, 1)
            // Vendor low-latency switches (ignored by decoders that don't know them).
            setInteger("vendor.qti-ext-dec-low-latency.enable", 1)
            setInteger("vendor.qti-ext-dec-picture-order.enable", 1)
            setInteger("vendor.rtc-ext-dec-low-latency.enable", 1)
            setInteger("vendor.low-latency.enable", 1)
        }
        val c = MediaCodec.createByCodecName(name)
        c.configure(format, s, null, 0)
        c.start()
        codec = c
        pts = 0
        submitTimes.clear()
        Log.i(TAG, "decoder $name ${cfg.width}x${cfg.height} $mime")
    }

    private fun releaseCodec() {
        codec?.let { c ->
            try { c.stop() } catch (_: Exception) {}
            try { c.release() } catch (_: Exception) {}
        }
        codec = null
    }

    override fun release() {
        running = false
        thread.interrupt()
        try { thread.join(500) } catch (_: InterruptedException) {}
        releaseCodec()
    }

    companion object {
        private const val TAG = "VideoDecoder"
        private const val MAX_QUEUE = 3

        fun mimeFor(codec: String) = when (codec) {
            "h264" -> MediaFormat.MIMETYPE_VIDEO_AVC
            "av1" -> MediaFormat.MIMETYPE_VIDEO_AV1
            else -> MediaFormat.MIMETYPE_VIDEO_HEVC
        }

        /** Prefer a hardware decoder that advertises low-latency support. */
        fun pickDecoder(mime: String): String? {
            val candidates = MediaCodecList(MediaCodecList.REGULAR_CODECS).codecInfos
                .filter { !it.isEncoder && it.supportedTypes.any { t -> t.equals(mime, ignoreCase = true) } }
            fun hw(i: MediaCodecInfo) = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) i.isHardwareAccelerated else
                !i.name.startsWith("OMX.google.") && !i.name.startsWith("c2.android.")
            fun lowLatency(i: MediaCodecInfo) = Build.VERSION.SDK_INT >= Build.VERSION_CODES.R &&
                runCatching { i.getCapabilitiesForType(mime).isFeatureSupported(MediaCodecInfo.CodecCapabilities.FEATURE_LowLatency) }.getOrDefault(false)
            return (candidates.firstOrNull { hw(it) && lowLatency(it) } ?: candidates.firstOrNull { hw(it) } ?: candidates.firstOrNull())?.name
        }

        /** Codecs this device can decode in hardware — advertised to the host in CLIENT_INFO. */
        fun supportedCodecs(): List<String> = buildList {
            if (pickDecoder(MediaFormat.MIMETYPE_VIDEO_AVC) != null) add("h264")
            if (pickDecoder(MediaFormat.MIMETYPE_VIDEO_HEVC) != null) add("hevc")
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q && pickDecoder(MediaFormat.MIMETYPE_VIDEO_AV1) != null) add("av1")
        }
    }
}
