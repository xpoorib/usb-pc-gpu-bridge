package io.github.usbpcgpubridge.session

import io.github.usbpcgpubridge.protocol.BatteryInfo
import io.github.usbpcgpubridge.protocol.Stats

/** Everything the performance overlay shows. */
data class OverlayStats(
    val fps: Double = 0.0,
    val encodeMs: Double = 0.0,
    val decodeMs: Double = 0.0,
    val e2eMs: Double = 0.0,
    val bitrateKbps: Double = 0.0,
    val packetLossPct: Double = 0.0,
    val usbThroughputKbps: Double = 0.0,
    val rttMs: Double = 0.0,
    val battery: BatteryInfo = BatteryInfo(),
    val tempWarn: Boolean = false,
    val resolution: String = "",
    val codec: String = "",
)

/**
 * Rolling 1-second metrics computed on the client. Frame loss is estimated
 * from gaps in frameIndex (host drops are intentional, but they still cost
 * the user smoothness so we report them).
 */
class StatsTracker(private val now: () -> Long = System::currentTimeMillis) {
    private var windowStart = now()
    private var frames = 0
    private var videoBytes = 0L
    private var expected = 0L
    private var missing = 0L
    private var lastIndex = -1L
    private var lastRxBytes = 0L

    var current = OverlayStats()
        private set

    fun onVideoFrame(index: Long, bytes: Int) {
        frames++
        videoBytes += bytes
        if (lastIndex >= 0 && index > lastIndex) {
            val gap = index - lastIndex - 1
            if (gap in 1..600) missing += gap
            expected += index - lastIndex
        } else if (lastIndex < 0) {
            expected++
        }
        lastIndex = index
    }

    /** Called when the decoder is reset (new stream) so index gaps aren't counted as loss. */
    fun resetSequence() { lastIndex = -1 }

    /** Roll the window; returns true when a new 1 s sample is ready. */
    fun tick(
        totalRxBytes: Long,
        decodeMs: Double,
        hostEncodeMs: Double,
        rttMs: Double,
        battery: BatteryInfo,
        resolution: String,
        codec: String,
    ): Boolean {
        val t = now()
        val dt = t - windowStart
        if (dt < 1000) return false
        val secs = dt / 1000.0
        val fps = frames / secs
        val frameTimeMs = if (fps > 0) 1000.0 / fps else 16.7
        // e2e ≈ capture→encode + half RTT on the wire + decode + ~half a refresh until scan-out
        val e2e = hostEncodeMs + rttMs / 2 + decodeMs + frameTimeMs / 2
        current = OverlayStats(
            fps = fps,
            encodeMs = hostEncodeMs,
            decodeMs = decodeMs,
            e2eMs = e2e,
            bitrateKbps = videoBytes * 8 / 1000.0 / secs,
            packetLossPct = if (expected > 0) missing * 100.0 / expected else 0.0,
            usbThroughputKbps = (totalRxBytes - lastRxBytes) * 8 / 1000.0 / secs,
            rttMs = rttMs,
            battery = battery,
            tempWarn = battery.tempC >= TEMP_WARN_C,
            resolution = resolution,
            codec = codec,
        )
        windowStart = t
        frames = 0
        videoBytes = 0
        expected = 0
        missing = 0
        lastRxBytes = totalRxBytes
        return true
    }

    /**
     * The client reports link *capacity*, not current usage: USB 2.0 HS
     * comfortably carries ~280 Mbps, USB 3 far more. We report the larger of
     * the observed rate and a conservative floor so the host's throughput
     * clamp doesn't spiral down just because the current bitrate is low.
     */
    fun toWire(linkCapacityKbps: Double): Stats = with(current) {
        Stats(
            side = "client", fps = fps, encodeMs = encodeMs, decodeMs = decodeMs, e2eMs = e2eMs,
            bitrateKbps = bitrateKbps, packetLossPct = packetLossPct,
            usbThroughputKbps = maxOf(usbThroughputKbps, linkCapacityKbps), rttMs = rttMs,
            battery = battery, tempWarn = tempWarn,
        )
    }

    companion object { const val TEMP_WARN_C = 40.0 }
}
