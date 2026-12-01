package io.github.usbpcgpubridge.media

import android.Manifest
import android.annotation.SuppressLint
import android.content.Context
import android.content.pm.PackageManager
import android.media.AudioFormat
import android.media.AudioRecord
import android.media.MediaCodec
import android.media.MediaFormat
import android.media.MediaRecorder
import android.os.Build
import android.util.Log
import androidx.core.content.ContextCompat
import io.github.usbpcgpubridge.protocol.AudioFrame

/**
 * Microphone passthrough: 48 kHz mono, 10 ms frames. Encodes with the platform
 * Opus encoder when present (Android 10+), otherwise sends PCM16 (the host
 * accepts both). Uses VOICE_COMMUNICATION so echo cancellation removes game
 * audio playing from the phone speaker.
 */
class MicCapture(private val context: Context, private val onFrame: (AudioFrame) -> Unit) {
    @Volatile private var running = false
    private var thread: Thread? = null

    fun hasPermission() = ContextCompat.checkSelfPermission(context, Manifest.permission.RECORD_AUDIO) == PackageManager.PERMISSION_GRANTED

    /** Returns false (and does nothing) if the permission was denied or revoked. */
    fun start(): Boolean {
        if (running) return true
        if (!hasPermission()) return false
        running = true
        thread = Thread({ loop() }, "mic-capture").apply { isDaemon = true; start() }
        return true
    }

    fun stop() {
        running = false
        thread?.interrupt()
        thread = null
    }

    @SuppressLint("MissingPermission") // checked in start()
    private fun loop() {
        val frameSamples = RATE / 100
        val min = AudioRecord.getMinBufferSize(RATE, AudioFormat.CHANNEL_IN_MONO, AudioFormat.ENCODING_PCM_16BIT)
        val rec = try {
            AudioRecord(MediaRecorder.AudioSource.VOICE_COMMUNICATION, RATE, AudioFormat.CHANNEL_IN_MONO, AudioFormat.ENCODING_PCM_16BIT, maxOf(min, frameSamples * 2 * 4))
        } catch (e: SecurityException) {
            running = false
            return
        }
        val encoder = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) createOpusEncoder() else null
        val pcm = ByteArray(frameSamples * 2)
        val info = MediaCodec.BufferInfo()
        var pts = 0L
        try {
            rec.startRecording()
            while (running) {
                val n = rec.read(pcm, 0, pcm.size)
                if (n <= 0) continue
                if (encoder == null) {
                    onFrame(AudioFrame(AudioFrame.PCM, 1, RATE, pts, pcm.copyOf(n)))
                } else {
                    val idx = encoder.dequeueInputBuffer(5_000)
                    if (idx >= 0) {
                        encoder.getInputBuffer(idx)!!.apply { clear(); put(pcm, 0, n) }
                        encoder.queueInputBuffer(idx, 0, n, pts * 1_000_000L / RATE, 0)
                    }
                    while (true) {
                        val out = encoder.dequeueOutputBuffer(info, 0)
                        if (out < 0) break
                        if (info.flags and MediaCodec.BUFFER_FLAG_CODEC_CONFIG == 0 && info.size > 0) {
                            val b = encoder.getOutputBuffer(out)!!
                            val data = ByteArray(info.size)
                            b.position(info.offset)
                            b.get(data)
                            onFrame(AudioFrame(AudioFrame.OPUS, 1, RATE, pts, data))
                        }
                        encoder.releaseOutputBuffer(out, false)
                    }
                }
                pts += n / 2
            }
        } catch (e: Exception) {
            Log.w("MicCapture", "mic stopped", e)
        } finally {
            runCatching { rec.stop() }
            rec.release()
            encoder?.let { runCatching { it.stop() }; it.release() }
        }
    }

    private fun createOpusEncoder(): MediaCodec? = runCatching {
        MediaCodec.createEncoderByType(MediaFormat.MIMETYPE_AUDIO_OPUS).apply {
            val f = MediaFormat.createAudioFormat(MediaFormat.MIMETYPE_AUDIO_OPUS, RATE, 1)
            f.setInteger(MediaFormat.KEY_BIT_RATE, 32_000)
            configure(f, null, null, MediaCodec.CONFIGURE_FLAG_ENCODE)
            start()
        }
    }.getOrNull()

    companion object { const val RATE = 48_000 }
}
