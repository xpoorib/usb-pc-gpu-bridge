package io.github.usbpcgpubridge

import io.github.usbpcgpubridge.data.AppSettings
import io.github.usbpcgpubridge.data.OrientationMode
import io.github.usbpcgpubridge.data.Preset
import io.github.usbpcgpubridge.data.proposalFor
import io.github.usbpcgpubridge.protocol.BatteryInfo
import io.github.usbpcgpubridge.session.ReconnectPolicy
import io.github.usbpcgpubridge.session.StatsTracker
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

class SessionLogicTest {
    @Test
    fun reconnectBackoffDoublesCapsAndExhausts() {
        val p = ReconnectPolicy(jitter = { 1.0 })
        val delays = generateSequence { p.nextDelayMs() }.toList()
        assertEquals(20, delays.size)
        assertEquals(listOf(250L, 500L, 1000L, 2000L, 4000L, 8000L, 8000L), delays.take(7))
        assertTrue(p.exhausted)
        assertNull(p.nextDelayMs())
        p.reset()
        assertEquals(250L, p.nextDelayMs())
    }

    @Test
    fun reconnectJitterScalesDelay() {
        val p = ReconnectPolicy(jitter = { 0.5 })
        assertEquals(125L, p.nextDelayMs())
        assertEquals(250L, p.nextDelayMs())
    }

    @Test
    fun statsComputeFpsBitrateAndLossFromIndexGaps() {
        var t = 0L
        val s = StatsTracker { t }
        // 60 frames in one second; indices skip at i=20 and i=40 → 2 lost of 62 expected (0..61).
        var idx = 0L
        repeat(60) { i ->
            if (i > 0 && i % 20 == 0) idx++ // gap of one
            s.onVideoFrame(idx++, 10_000)
        }
        t = 1000
        assertTrue(s.tick(totalRxBytes = 700_000, decodeMs = 4.0, hostEncodeMs = 3.0, rttMs = 2.0, battery = BatteryInfo(0.5, 41.0), resolution = "1920×1080@60", codec = "HEVC"))
        val c = s.current
        assertEquals(60.0, c.fps, 0.01)
        assertEquals(4800.0, c.bitrateKbps, 0.01) // 600 kB/s
        assertEquals(2 * 100.0 / 62, c.packetLossPct, 0.01)
        assertEquals(5600.0, c.usbThroughputKbps, 0.01)
        // e2e = encode + rtt/2 + decode + frameTime/2
        assertEquals(3.0 + 1.0 + 4.0 + (1000.0 / 60) / 2, c.e2eMs, 0.01)
        assertTrue(c.tempWarn)
    }

    @Test
    fun statsTickWaitsForFullWindowAndResetIgnoresGap() {
        var t = 0L
        val s = StatsTracker { t }
        s.onVideoFrame(1, 100)
        t = 500
        assertFalse(s.tick(0, 0.0, 0.0, 0.0, BatteryInfo(), "", ""))
        s.resetSequence()
        s.onVideoFrame(500, 100) // new stream after reconfigure: not loss
        t = 1000
        assertTrue(s.tick(0, 0.0, 0.0, 0.0, BatteryInfo(), "", ""))
        assertEquals(0.0, s.current.packetLossPct, 0.0)
    }

    @Test
    fun wireStatsReportCapacityFloor() {
        var t = 0L
        val s = StatsTracker { t }
        t = 1000
        s.tick(1000, 0.0, 0.0, 0.0, BatteryInfo(), "", "")
        assertEquals(280_000.0, s.toWire(280_000.0).usbThroughputKbps, 0.0)
        assertEquals("client", s.toWire(280_000.0).side)
    }

    @Test
    fun proposalCapsToPanelAndPicksDecodableCodec() {
        // 1440p preset on a 1080-tall panel → 1080p, even dimensions.
        val q = proposalFor(AppSettings(preset = Preset.QUALITY), 2400, 1080, 120, listOf("h264", "hevc"))
        assertEquals(1080, q.height)
        assertEquals(1920, q.width)
        assertEquals("hevc", q.codec)
        assertTrue(q.tenBit)
        assertEquals(60, q.fps)

        // No HEVC decoder → H.264, and 10-bit is dropped.
        val h = proposalFor(AppSettings(preset = Preset.QUALITY, matchDeviceResolution = false), 3200, 1440, 60, listOf("h264"))
        assertEquals("h264", h.codec)
        assertFalse(h.tenBit)
        assertEquals(2560, h.width)

        // Odd panel height stays even; portrait orientation is forwarded.
        val p = proposalFor(AppSettings(preset = Preset.BALANCED, orientation = OrientationMode.PORTRAIT), 721, 1561, 60, listOf("hevc"))
        assertEquals(720, p.height)
        assertEquals(0, p.width % 2)
        assertEquals("portrait", p.orientation)

        // Explicit codec preference wins when decodable; 50 Hz panels cap fps.
        val av1 = proposalFor(AppSettings(preferredCodec = "av1"), 1920, 1080, 50, listOf("h264", "hevc", "av1"))
        assertEquals("av1", av1.codec)
        assertEquals(50, av1.fps)
    }
}
