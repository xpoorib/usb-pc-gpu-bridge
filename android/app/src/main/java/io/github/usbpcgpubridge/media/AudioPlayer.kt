package io.github.usbpcgpubridge.media

import android.media.AudioAttributes
import android.media.AudioFormat
import android.media.AudioTrack
import android.media.MediaCodec
import android.media.MediaFormat
import android.util.Log
import io.github.usbpcgpubridge.protocol.AudioFrame
import io.github.usbpcgpubridge.protocol.StreamConfig
import io.github.usbpcgpubridge.session.AudioSink
import java.nio.ByteBuffer
import java.nio.ByteOrder
import java.util.concurrent.LinkedBlockingQueue
import java.util.concurrent.TimeUnit

/**
 * Opus → PCM via MediaCodec, played on a low-latency AudioTrack. Keeps at most
 * ~[MAX_BUFFER_MS] of audio queued; anything older is dropped so audio never
 * drifts behind the video.
 */
class AudioPlayer : AudioSink {
    private val queue = LinkedBlockingQueue<AudioFrame>(64)
    @Volatile private var running = true
    @Volatile private var volume = 1f
    private var track: AudioTrack? = null
    private var decoder: MediaCodec? = null
    private var channels = 2
    private var sampleRate = 48_000
    private var framesWritten = 0L

    private val thread = Thread({ loop() }, "audio-player").apply {
        priority = Thread.MAX_PRIORITY - 1
        isDaemon = true
        start()
    }

    fun setVolume(v: Float) { volume = v.coerceIn(0f, 1f); track?.setVolume(volume) }

    override fun configure(config: StreamConfig) {
        channels = config.audioChannels.coerceIn(1, 2)
        sampleRate = config.audioSampleRate
    }

    override fun submit(frame: AudioFrame) {
        if (!queue.offer(frame)) { queue.clear(); queue.offer(frame) }
    }

    private fun loop() {
        val info = MediaCodec.BufferInfo()
        while (running) {
            try {
                val f = queue.poll(20, TimeUnit.MILLISECONDS) ?: continue
                ensureTrack(f)
                when (f.codec) {
                    AudioFrame.OPUS -> decodeOpus(f, info)
                    AudioFrame.PCM -> write(ByteBuffer.wrap(f.data), f.data.size)
                }
            } catch (_: InterruptedException) {
                return
            } catch (e: Exception) {
                Log.w(TAG, "audio error; resetting", e)
                releaseAll()
            }
        }
    }

    private fun ensureTrack(f: AudioFrame) {
        if (track != null && f.channels == channels && f.sampleRate == sampleRate) return
        releaseAll()
        channels = f.channels.coerceIn(1, 2)
        sampleRate = f.sampleRate
        val mask = if (channels == 1) AudioFormat.CHANNEL_OUT_MONO else AudioFormat.CHANNEL_OUT_STEREO
        val min = AudioTrack.getMinBufferSize(sampleRate, mask, AudioFormat.ENCODING_PCM_16BIT)
        track = AudioTrack.Builder()
            .setAudioAttributes(AudioAttributes.Builder().setUsage(AudioAttributes.USAGE_GAME).setContentType(AudioAttributes.CONTENT_TYPE_MUSIC).build())
            .setAudioFormat(AudioFormat.Builder().setEncoding(AudioFormat.ENCODING_PCM_16BIT).setSampleRate(sampleRate).setChannelMask(mask).build())
            .setBufferSizeInBytes(min * 2)
            .setPerformanceMode(AudioTrack.PERFORMANCE_MODE_LOW_LATENCY)
            .setTransferMode(AudioTrack.MODE_STREAM)
            .build()
            .also { it.setVolume(volume); it.play() }
        framesWritten = 0
        if (f.codec == AudioFrame.OPUS) {
            decoder = MediaCodec.createDecoderByType(MediaFormat.MIMETYPE_AUDIO_OPUS).apply {
                val fmt = MediaFormat.createAudioFormat(MediaFormat.MIMETYPE_AUDIO_OPUS, sampleRate, channels)
                fmt.setByteBuffer("csd-0", opusHead(channels, sampleRate))
                fmt.setByteBuffer("csd-1", longLe(PRE_SKIP * 1_000_000_000L / 48_000))
                fmt.setByteBuffer("csd-2", longLe(80_000_000L))
                configure(fmt, null, null, 0)
                start()
            }
        }
    }

    private fun decodeOpus(f: AudioFrame, info: MediaCodec.BufferInfo) {
        val d = decoder ?: return
        val idx = d.dequeueInputBuffer(5_000)
        if (idx >= 0) {
            d.getInputBuffer(idx)!!.apply { clear(); put(f.data) }
            d.queueInputBuffer(idx, 0, f.data.size, f.pts * 1_000_000L / sampleRate, 0)
        }
        while (true) {
            val out = d.dequeueOutputBuffer(info, 0)
            if (out < 0) break
            val buf = d.getOutputBuffer(out)!!
            buf.position(info.offset).limit(info.offset + info.size)
            write(buf, info.size)
            d.releaseOutputBuffer(out, false)
        }
    }

    private fun write(buf: ByteBuffer, size: Int) {
        val t = track ?: return
        val frameBytes = 2 * channels
        val queuedMs = (framesWritten - t.playbackHeadPosition.toLong()) * 1000 / sampleRate
        if (queuedMs > MAX_BUFFER_MS) return // drop to catch up with live
        val n = t.write(buf, size, AudioTrack.WRITE_NON_BLOCKING)
        if (n > 0) framesWritten += n / frameBytes
    }

    private fun releaseAll() {
        decoder?.let { runCatching { it.stop() }; runCatching { it.release() } }
        decoder = null
        track?.let { runCatching { it.stop() }; runCatching { it.release() } }
        track = null
    }

    override fun release() {
        running = false
        thread.interrupt()
        runCatching { thread.join(300) }
        releaseAll()
    }

    companion object {
        private const val TAG = "AudioPlayer"
        private const val MAX_BUFFER_MS = 80
        private const val PRE_SKIP = 312

        fun opusHead(channels: Int, rate: Int): ByteBuffer = ByteBuffer.allocate(19).order(ByteOrder.LITTLE_ENDIAN).apply {
            put("OpusHead".toByteArray(Charsets.US_ASCII))
            put(1) // version
            put(channels.toByte())
            putShort(PRE_SKIP.toShort())
            putInt(rate)
            putShort(0) // output gain
            put(0) // channel mapping family
            flip()
        }

        private fun longLe(v: Long): ByteBuffer = ByteBuffer.allocate(8).order(ByteOrder.LITTLE_ENDIAN).putLong(v).apply { flip() }
    }
}
