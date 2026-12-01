package io.github.usbpcgpubridge.protocol

import java.io.DataInputStream
import java.io.EOFException
import java.io.InputStream
import java.nio.ByteBuffer
import java.nio.ByteOrder

/** Wire constants — must match protocol/spec.md, tools/src/protocol.ts and the C# host. */
object Wire {
    val MAGIC = byteArrayOf(0x42, 0x52, 0x47, 0x31) // "BRG1"
    const val VERSION: Byte = 1
    const val HEADER_SIZE = 11
    const val MAX_PAYLOAD = 16 * 1024 * 1024
}

enum class MessageType(val id: Int) {
    HELLO(1), AUTH(2), HOST_INFO(3), CLIENT_INFO(4), STREAM_CONFIG(5), CONTROL(6),
    VIDEO_FRAME(7), AUDIO_FRAME(8), INPUT_EVENT(9), INPUT_ACK(10), PING(11), PONG(12),
    STATS(13), ERROR(14), DISCONNECT(15);

    companion object {
        private val byId = entries.associateBy { it.id }
        fun of(id: Int): MessageType? = byId[id]
    }
}

class ProtocolException(message: String) : Exception(message)

class Frame(val type: MessageType, val payload: ByteArray, val encrypted: Boolean = false) {
    fun encode(): ByteArray {
        require(payload.size <= Wire.MAX_PAYLOAD) { "payload too large: ${payload.size}" }
        val buf = ByteBuffer.allocate(Wire.HEADER_SIZE + payload.size).order(ByteOrder.BIG_ENDIAN)
        buf.put(Wire.MAGIC)
        buf.put(Wire.VERSION)
        buf.put(if (encrypted) 1 else 0)
        buf.put(type.id.toByte())
        buf.putInt(payload.size)
        buf.put(payload)
        return buf.array()
    }

    val text: String get() = payload.decodeToString()
}

/**
 * Blocking frame reader for the socket thread. Uses readFully so partial TCP
 * segments are handled transparently. Unknown message types are skipped
 * (forward compatibility), malformed headers throw.
 */
class FrameReader(input: InputStream) {
    private val din = DataInputStream(input)
    private val header = ByteArray(Wire.HEADER_SIZE)

    /** Returns the next frame, or null on clean EOF. */
    fun read(): Frame? {
        while (true) {
            try {
                din.readFully(header)
            } catch (e: EOFException) {
                return null
            }
            for (i in 0 until 4) if (header[i] != Wire.MAGIC[i]) throw ProtocolException("bad magic")
            if (header[4] != Wire.VERSION) throw ProtocolException("unsupported version ${header[4]}")
            val encrypted = header[5].toInt() == 1
            val typeId = header[6].toInt() and 0xFF
            val len = ByteBuffer.wrap(header, 7, 4).order(ByteOrder.BIG_ENDIAN).int
            if (len < 0 || len > Wire.MAX_PAYLOAD) throw ProtocolException("payload length $len out of range")
            val payload = ByteArray(len)
            din.readFully(payload)
            val type = MessageType.of(typeId) ?: continue
            return Frame(type, payload, encrypted)
        }
    }
}

/** Binary VIDEO_FRAME payload (spec §4.7). */
data class VideoFrame(
    val frameIndex: Long,
    val width: Int,
    val height: Int,
    val codec: Int,
    val keyFrame: Boolean,
    val pts: Long,
    val dts: Long,
    val durationMs: Int,
    val flags: Int,
    val data: ByteArray,
) {
    val fragmented get() = flags and FLAG_FRAGMENTED != 0
    val lastFragment get() = flags and FLAG_LAST_FRAGMENT != 0

    fun pack(): ByteArray {
        val b = ByteBuffer.allocate(HEADER + data.size).order(ByteOrder.BIG_ENDIAN)
        b.putInt(frameIndex.toInt())
        b.putShort(width.toShort())
        b.putShort(height.toShort())
        b.put(codec.toByte())
        b.put(if (keyFrame) 1 else 0)
        b.putInt(pts.toInt())
        b.putInt(dts.toInt())
        b.putShort(durationMs.toShort())
        b.put(flags.toByte())
        b.put(0)
        b.position(HEADER)
        b.put(data)
        return b.array()
    }

    companion object {
        const val HEADER = 24
        const val FLAG_LAST_FRAGMENT = 1
        const val FLAG_FRAGMENTED = 2
        const val CODEC_H264 = 1
        const val CODEC_HEVC = 2
        const val CODEC_AV1 = 3

        fun unpack(p: ByteArray): VideoFrame {
            if (p.size < HEADER) throw ProtocolException("video frame too short")
            val b = ByteBuffer.wrap(p).order(ByteOrder.BIG_ENDIAN)
            return VideoFrame(
                frameIndex = b.getInt(0).toLong() and 0xFFFFFFFFL,
                width = b.getShort(4).toInt() and 0xFFFF,
                height = b.getShort(6).toInt() and 0xFFFF,
                codec = p[8].toInt() and 0xFF,
                keyFrame = p[9].toInt() == 1,
                pts = b.getInt(10).toLong() and 0xFFFFFFFFL,
                dts = b.getInt(14).toLong() and 0xFFFFFFFFL,
                durationMs = b.getShort(18).toInt() and 0xFFFF,
                flags = p[20].toInt() and 0xFF,
                data = p.copyOfRange(HEADER, p.size),
            )
        }
    }
}

/** Binary AUDIO_FRAME payload (spec §4.8). */
data class AudioFrame(val codec: Int, val channels: Int, val sampleRate: Int, val pts: Long, val data: ByteArray) {
    fun pack(): ByteArray {
        val b = ByteBuffer.allocate(HEADER + data.size).order(ByteOrder.BIG_ENDIAN)
        b.putShort(codec.toShort())
        b.putShort(channels.toShort())
        b.putInt(sampleRate)
        b.putInt(pts.toInt())
        b.put(data)
        return b.array()
    }

    companion object {
        const val HEADER = 12
        const val OPUS = 1
        const val AAC = 2
        const val PCM = 3

        fun unpack(p: ByteArray): AudioFrame {
            if (p.size < HEADER) throw ProtocolException("audio frame too short")
            val b = ByteBuffer.wrap(p).order(ByteOrder.BIG_ENDIAN)
            return AudioFrame(
                codec = b.getShort(0).toInt() and 0xFFFF,
                channels = b.getShort(2).toInt() and 0xFFFF,
                sampleRate = b.getInt(4),
                pts = b.getInt(8).toLong() and 0xFFFFFFFFL,
                data = p.copyOfRange(HEADER, p.size),
            )
        }
    }
}

/** Reassembles fragmented VIDEO_FRAMEs (spec §2.1). */
class FrameReassembler {
    private var index = -1L
    private var first: VideoFrame? = null
    private val parts = ArrayList<ByteArray>()

    fun push(f: VideoFrame): VideoFrame? {
        if (!f.fragmented && !f.lastFragment) {
            reset()
            return f
        }
        if (f.frameIndex != index) {
            reset()
            index = f.frameIndex
            first = f
        }
        parts += f.data
        if (!f.lastFragment) return null
        val total = parts.sumOf { it.size }
        val out = ByteArray(total)
        var off = 0
        for (p in parts) {
            System.arraycopy(p, 0, out, off, p.size)
            off += p.size
        }
        val head = first!!
        reset()
        return head.copy(flags = 0, data = out)
    }

    private fun reset() {
        index = -1
        first = null
        parts.clear()
    }
}
