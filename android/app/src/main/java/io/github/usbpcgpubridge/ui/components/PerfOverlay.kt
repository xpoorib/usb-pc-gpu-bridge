package io.github.usbpcgpubridge.ui.components

import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import io.github.usbpcgpubridge.session.OverlayStats
import io.github.usbpcgpubridge.ui.theme.LocalStatusColors
import java.util.Locale

enum class Level { GOOD, WARN, BAD }

/** Thresholds mirror the host's adaptive-quality tuning so colours agree with its decisions. */
object OverlayThresholds {
    fun fps(v: Double, target: Int) = when { v >= target * 0.95 -> Level.GOOD; v >= target * 0.75 -> Level.WARN; else -> Level.BAD }
    fun latency(ms: Double) = when { ms <= 25 -> Level.GOOD; ms <= 40 -> Level.WARN; else -> Level.BAD }
    fun loss(pct: Double) = when { pct < 0.5 -> Level.GOOD; pct < 1.5 -> Level.WARN; else -> Level.BAD }
    fun temp(c: Double) = when { c < 40 -> Level.GOOD; c < 46 -> Level.WARN; else -> Level.BAD }
}

private fun f0(v: Double) = String.format(Locale.US, "%.0f", v)
private fun f1(v: Double) = String.format(Locale.US, "%.1f", v)
fun mbps(kbps: Double) = String.format(Locale.US, "%.1f Mb/s", kbps / 1000)

@Composable
fun PerfOverlay(stats: OverlayStats, targetFps: Int, detailed: Boolean, onToggle: () -> Unit, modifier: Modifier = Modifier) {
    val colors = LocalStatusColors.current
    fun c(l: Level) = when (l) { Level.GOOD -> colors.good; Level.WARN -> colors.warn; Level.BAD -> colors.bad }
    val summary = "${f0(stats.fps)} frames per second, ${f0(stats.e2eMs)} milliseconds latency, ${mbps(stats.bitrateKbps)}"
    Column(
        modifier
            .background(Color.Black.copy(alpha = 0.55f), RoundedCornerShape(10.dp))
            .clickable(onClickLabel = if (detailed) "Show compact stats" else "Show detailed stats", onClick = onToggle)
            .padding(horizontal = 10.dp, vertical = 6.dp)
            .semantics { contentDescription = "Performance: $summary" },
        verticalArrangement = Arrangement.spacedBy(2.dp),
    ) {
        Row(horizontalArrangement = Arrangement.spacedBy(10.dp)) {
            Metric("FPS", f0(stats.fps), c(OverlayThresholds.fps(stats.fps, targetFps)))
            Metric("E2E", "${f0(stats.e2eMs)}ms", c(OverlayThresholds.latency(stats.e2eMs)))
            Metric("", mbps(stats.bitrateKbps), Color.White)
        }
        if (detailed) {
            Row(horizontalArrangement = Arrangement.spacedBy(10.dp)) {
                Metric("ENC", "${f1(stats.encodeMs)}ms", Color.White)
                Metric("DEC", "${f1(stats.decodeMs)}ms", Color.White)
                Metric("RTT", "${f1(stats.rttMs)}ms", Color.White)
            }
            Row(horizontalArrangement = Arrangement.spacedBy(10.dp)) {
                Metric("LOSS", "${f1(stats.packetLossPct)}%", c(OverlayThresholds.loss(stats.packetLossPct)))
                Metric("USB", mbps(stats.usbThroughputKbps), Color.White)
            }
            Row(horizontalArrangement = Arrangement.spacedBy(10.dp)) {
                Metric("BAT", "${f0(stats.battery.level * 100)}%${if (stats.battery.charging) "⚡" else ""}", Color.White)
                Metric("TEMP", "${f1(stats.battery.tempC)}°C", c(OverlayThresholds.temp(stats.battery.tempC)))
            }
            Text("${stats.resolution} ${stats.codec}", color = Color.White.copy(alpha = 0.7f), fontSize = 11.sp, fontFamily = FontFamily.Monospace)
        }
    }
}

@Composable
private fun Metric(label: String, value: String, color: Color) {
    Row {
        if (label.isNotEmpty()) Text("$label ", color = Color.White.copy(alpha = 0.6f), fontSize = 11.sp, fontFamily = FontFamily.Monospace)
        Text(value, color = color, fontSize = 12.sp, fontWeight = FontWeight.SemiBold, fontFamily = FontFamily.Monospace)
    }
}

