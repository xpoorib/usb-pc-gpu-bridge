package io.github.usbpcgpubridge.ui.screens

import android.content.ClipData
import android.content.ClipboardManager
import android.content.Context
import android.content.IntentFilter
import android.os.Build
import android.widget.Toast
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.filled.Help
import androidx.compose.material.icons.filled.CheckCircle
import androidx.compose.material.icons.filled.Error
import androidx.compose.material3.Button
import androidx.compose.material3.Icon
import androidx.compose.material3.ListItem
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.semantics.heading
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.unit.dp
import androidx.core.content.ContextCompat
import io.github.usbpcgpubridge.BuildConfig
import io.github.usbpcgpubridge.media.VideoDecoder
import io.github.usbpcgpubridge.session.LinkStatus
import io.github.usbpcgpubridge.session.SessionUiState
import io.github.usbpcgpubridge.session.TroubleshootHint
import io.github.usbpcgpubridge.ui.components.SectionCard
import io.github.usbpcgpubridge.ui.theme.LocalStatusColors
import kotlinx.coroutines.delay
import java.net.NetworkInterface

data class HealthCheck(val label: String, val ok: Boolean?, val fix: String)

/** USB state comes from a sticky hidden broadcast; it's widely available but not guaranteed (null = unknown). */
private fun usbConnected(ctx: Context): Boolean? =
    ContextCompat.registerReceiver(ctx, null, IntentFilter("android.hardware.usb.action.USB_STATE"), ContextCompat.RECEIVER_NOT_EXPORTED)
        ?.getBooleanExtra("connected", false)

private fun tetherUp(): Boolean = runCatching {
    NetworkInterface.getNetworkInterfaces()?.toList().orEmpty().any { it.isUp && (it.name.startsWith("rndis") || it.name.startsWith("usb") || it.name.startsWith("ncm")) }
}.getOrDefault(false)

fun runHealthChecks(ctx: Context): List<HealthCheck> {
    val adb = isUsbDebuggingEnabled(ctx)
    val tether = tetherUp()
    val decoders = VideoDecoder.supportedCodecs()
    return listOf(
        HealthCheck("USB cable connected", usbConnected(ctx), "Use a data cable (charge-only cables won't work). Try another port, ideally USB 3 directly on the PC."),
        HealthCheck("USB debugging enabled", adb, "Settings › Developer options › USB debugging. Accept the 'Allow USB debugging' prompt on the phone."),
        HealthCheck("Tunnel available", adb || tether, "Either USB debugging (preferred) or USB tethering must be on so the PC can reach this phone."),
        HealthCheck("Hardware video decoder", decoders.isNotEmpty(), "No H.264/HEVC hardware decoder found — this device can't stream smoothly."),
    )
}

@Composable
fun TroubleshootScreen(state: SessionUiState, onRetry: () -> Unit) {
    val ctx = LocalContext.current
    var checks by remember { mutableStateOf(runHealthChecks(ctx)) }
    LaunchedEffect(Unit) { while (true) { delay(1500); checks = runHealthChecks(ctx) } }
    val failed = state.status as? LinkStatus.Failed

    Box(Modifier.fillMaxSize(), contentAlignment = Alignment.TopCenter) {
        Column(Modifier.widthIn(max = 720.dp).verticalScroll(rememberScrollState()).padding(16.dp), verticalArrangement = Arrangement.spacedBy(12.dp)) {
            Text("Troubleshooting", style = MaterialTheme.typography.headlineSmall, modifier = Modifier.semantics { heading() })
            failed?.let { f ->
                SectionCard {
                    Column(verticalArrangement = Arrangement.spacedBy(6.dp)) {
                        Text(failureText(f), style = MaterialTheme.typography.titleMedium, color = MaterialTheme.colorScheme.error)
                        Text(hintFor(f.hint), style = MaterialTheme.typography.bodyMedium)
                    }
                }
            }
            SectionCard {
                Column {
                    Text("Phone checks", style = MaterialTheme.typography.titleMedium)
                    checks.forEach { c -> CheckRow(c) }
                }
            }
            SectionCard {
                Column(verticalArrangement = Arrangement.spacedBy(6.dp)) {
                    Text("On the PC", style = MaterialTheme.typography.titleMedium)
                    listOf(
                        "The USB PC GPU Bridge app is running (tray icon) and its Home tab says 'USB tunnel ready'.",
                        "If it says the phone is unauthorized, unlock the phone and accept the 'Allow USB debugging' prompt.",
                        "If it says offline, unplug and replug the cable (avoid hubs and front-panel ports).",
                        "GPU drivers are up to date — NVENC, AMF and Quick Sync need a recent driver.",
                        "Controller input needs the free ViGEmBus driver; the PC app shows a warning if it's missing.",
                    ).forEach { Text("• $it", style = MaterialTheme.typography.bodyMedium) }
                }
            }
            Row(horizontalArrangement = Arrangement.spacedBy(12.dp)) {
                Button(onClick = onRetry) { Text("Retry connection") }
                OutlinedButton(onClick = { copyDiagnostics(ctx, state, checks) }) { Text("Copy diagnostics") }
            }
        }
    }
}

@Composable
private fun CheckRow(c: HealthCheck) {
    val colors = LocalStatusColors.current
    ListItem(
        headlineContent = { Text(c.label) },
        supportingContent = if (c.ok != true) ({ Text(c.fix) }) else null,
        leadingContent = {
            when (c.ok) {
                true -> Icon(Icons.Filled.CheckCircle, contentDescription = "OK", tint = colors.good)
                false -> Icon(Icons.Filled.Error, contentDescription = "Problem", tint = colors.bad)
                null -> Icon(Icons.AutoMirrored.Filled.Help, contentDescription = "Unknown", tint = colors.warn)
            }
        },
    )
}

private fun hintFor(h: TroubleshootHint) = when (h) {
    TroubleshootHint.NO_HOST -> "The phone couldn't reach the PC app over the cable. Work through the checks below."
    TroubleshootHint.PAIRING_REJECTED -> "Pairing failed. Open the PC app, check the PIN it shows, and connect again."
    TroubleshootHint.HOST_ENDED -> "The PC ended the session."
    TroubleshootHint.LINK_LOST -> "The link kept dropping. Try a different cable or port, and avoid USB hubs."
    TroubleshootHint.DECODER -> "The video decoder failed. Try the Performance preset or switch codec to H.264."
}

/** Redacted summary: no device ids, tokens, IPs or host names. */
private fun copyDiagnostics(ctx: Context, s: SessionUiState, checks: List<HealthCheck>) {
    val text = buildString {
        appendLine("USB PC GPU Bridge ${BuildConfig.VERSION_NAME} · Android ${Build.VERSION.SDK_INT} · ${Build.MANUFACTURER} ${Build.MODEL}")
        appendLine("status=${s.status::class.simpleName} ${(s.status as? LinkStatus.Failed)?.reason ?: ""}")
        appendLine("endpoint=${s.endpoint ?: "-"} decoders=${VideoDecoder.supportedCodecs()}")
        s.config?.let { appendLine("config=${it.width}x${it.height}@${it.fps} ${it.codec} ${it.bitrateKbps}kbps") }
        appendLine("stats=fps ${"%.0f".format(s.stats.fps)} e2e ${"%.0f".format(s.stats.e2eMs)}ms loss ${"%.1f".format(s.stats.packetLossPct)}%")
        s.lastHostError?.let { appendLine("hostError=${it.code}") }
        checks.forEach { appendLine("check ${it.label}=${it.ok}") }
    }
    (ctx.getSystemService(Context.CLIPBOARD_SERVICE) as ClipboardManager).setPrimaryClip(ClipData.newPlainText("diagnostics", text))
    if (Build.VERSION.SDK_INT < Build.VERSION_CODES.TIRAMISU) Toast.makeText(ctx, "Diagnostics copied", Toast.LENGTH_SHORT).show()
}
