package io.github.usbpcgpubridge

import io.github.usbpcgpubridge.protocol.AudioFrame
import io.github.usbpcgpubridge.protocol.Frame
import io.github.usbpcgpubridge.protocol.FrameReader
import io.github.usbpcgpubridge.protocol.FrameReassembler
import io.github.usbpcgpubridge.protocol.MessageType
import io.github.usbpcgpubridge.protocol.PairingCrypto
import io.github.usbpcgpubridge.protocol.ProtocolException
import io.github.usbpcgpubridge.protocol.VideoFrame
import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Assert.fail
import org.junit.Test
import java.io.ByteArrayInputStream
import java.io.InputStream

class WireTest {
    @Test
    fun frameHeaderLayoutMatchesSpec() {
        val bytes = Frame(MessageType.PING, "{}".encodeToByteArray()).encode()
        assertEquals(13, bytes.size)
        assertArrayEquals(byteArrayOf(0x42, 0x52, 0x47, 0x31), bytes.copyOfRange(0, 4)) // "BRG1"
        assertEquals(1, bytes[4].toInt()) // version
        assertEquals(0, bytes[5].toInt()) // flags
        assertEquals(11, bytes[6].toInt()) // PING
        assertArrayEquals(byteArrayOf(0, 0, 0, 2), bytes.copyOfRange(7, 11)) // BE length
    }

    @Test
    fun readerHandlesBackToBackFramesAndEof() {
        val a = Frame(MessageType.HELLO, "a".encodeToByteArray()).encode()
        val b = Frame(MessageType.STATS, ByteArray(70_000) { it.toByte() }).encode()
        val r = FrameReader(ByteArrayInputStream(a + b))
        assertEquals(MessageType.HELLO, r.read()!!.type)
        val second = r.read()!!
        assertEquals(MessageType.STATS, second.type)
        assertEquals(70_000, second.payload.size)
        assertNull(r.read())
    }

    @Test
    fun readerSurvivesOneByteTcpSegments() {
        val data = Frame(MessageType.PONG, "{\"t0\":1}".encodeToByteArray()).encode()
        val trickle = object : InputStream() {
            var i = 0
            override fun read(): Int = if (i < data.size) data[i++].toInt() and 0xFF else -1
            override fun read(b: ByteArray, off: Int, len: Int): Int {
                if (i >= data.size) return -1
                b[off] = data[i++]
                return 1
            }
        }
        assertEquals("{\"t0\":1}", FrameReader(trickle).read()!!.text)
    }

    @Test
    fun readerSkipsUnknownTypesForForwardCompatibility() {
        val unknown = Frame(MessageType.PING, ByteArray(3)).encode().also { it[6] = 99 }
        val known = Frame(MessageType.PONG, ByteArray(0)).encode()
        assertEquals(MessageType.PONG, FrameReader(ByteArrayInputStream(unknown + known)).read()!!.type)
    }

    @Test
    fun readerRejectsBadMagicAndOversizedLength() {
        val bad = Frame(MessageType.PING, ByteArray(0)).encode().also { it[0] = 'X'.code.toByte() }
        try { FrameReader(ByteArrayInputStream(bad)).read(); fail("expected ProtocolException") } catch (_: ProtocolException) {}
        val huge = Frame(MessageType.PING, ByteArray(0)).encode().also { it[7] = 0x7F }
        try { FrameReader(ByteArrayInputStream(huge)).read(); fail("expected ProtocolException") } catch (_: ProtocolException) {}
    }

    @Test
    fun videoHeaderRoundTrip() {
        val v = VideoFrame(0xFFFF_FFF0L, 1920, 1080, VideoFrame.CODEC_HEVC, true, 123_456, 123_400, 16, 0, byteArrayOf(0, 0, 0, 1, 0x40))
        val packed = v.pack()
        assertEquals(VideoFrame.HEADER + 5, packed.size)
        assertEquals(1920, ((packed[4].toInt() and 0xFF) shl 8) or (packed[5].toInt() and 0xFF))
        val u = VideoFrame.unpack(packed)
        assertEquals(v.frameIndex, u.frameIndex)
        assertEquals(1080, u.height)
        assertTrue(u.keyFrame)
        assertEquals(123_456L, u.pts)
        assertArrayEquals(v.data, u.data)
    }

    @Test
    fun audioHeaderRoundTrip() {
        val a = AudioFrame(AudioFrame.OPUS, 2, 48_000, 960, byteArrayOf(1, 2, 3))
        val u = AudioFrame.unpack(a.pack())
        assertEquals(AudioFrame.HEADER + 3, a.pack().size)
        assertEquals(2, u.channels)
        assertEquals(48_000, u.sampleRate)
        assertEquals(960L, u.pts)
        assertArrayEquals(a.data, u.data)
    }

    @Test
    fun reassemblerJoinsFragmentsAndPassesWholeFrames() {
        val r = FrameReassembler()
        fun frag(i: Long, flags: Int, vararg d: Byte) = VideoFrame(i, 64, 64, 1, true, 0, 0, 16, flags, d)
        assertNull(r.push(frag(7, VideoFrame.FLAG_FRAGMENTED, 1, 2)))
        assertNull(r.push(frag(7, VideoFrame.FLAG_FRAGMENTED, 3)))
        val whole = r.push(frag(7, VideoFrame.FLAG_LAST_FRAGMENT, 4, 5))
        assertNotNull(whole)
        assertArrayEquals(byteArrayOf(1, 2, 3, 4, 5), whole!!.data)
        assertFalse(whole.fragmented || whole.lastFragment)
        // A non-fragmented frame passes straight through.
        assertArrayEquals(byteArrayOf(9), r.push(frag(8, 0, 9))!!.data)
    }

    @Test
    fun reassemblerDiscardsIncompleteFrameWhenNextStarts() {
        val r = FrameReassembler()
        fun frag(i: Long, flags: Int, vararg d: Byte) = VideoFrame(i, 64, 64, 1, false, 0, 0, 16, flags, d)
        assertNull(r.push(frag(1, VideoFrame.FLAG_FRAGMENTED, 1)))
        assertNull(r.push(frag(2, VideoFrame.FLAG_FRAGMENTED, 2)))
        assertArrayEquals(byteArrayOf(2, 3), r.push(frag(2, VideoFrame.FLAG_LAST_FRAGMENT, 3))!!.data)
    }

    @Test
    fun pinProofMatchesCrossImplementationVector() {
        // Same vector as tools/test and host/tests LogicTests — all three implementations must agree.
        assertEquals(
            "35d5f1ee38fb41707817a98d3c7c2cae3ed0242b84e97cce665e6e5760242ebf",
            PairingCrypto.pinProof("123456", "abcd", "phone-1"),
        )
        assertTrue(PairingCrypto.isValidPin("004211"))
        assertFalse(PairingCrypto.isValidPin("12345a"))
    }
}
