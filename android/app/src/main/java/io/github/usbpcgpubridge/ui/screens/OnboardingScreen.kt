package io.github.usbpcgpubridge.ui.screens

import android.content.ActivityNotFoundException
import android.content.Context
import android.content.Intent
import android.provider.Settings
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.CheckCircle
import androidx.compose.material.icons.filled.Usb
import androidx.compose.material3.Button
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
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
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import io.github.usbpcgpubridge.ui.components.SectionCard
import io.github.usbpcgpubridge.ui.theme.LocalStatusColors
import kotlinx.coroutines.delay

private data class Step(val title: String, val body: String, val action: Pair<String, (Context) -> Unit>? = null)

fun isUsbDebuggingEnabled(ctx: Context) = Settings.Global.getInt(ctx.contentResolver, Settings.Global.ADB_ENABLED, 0) == 1
fun isDeveloperModeEnabled(ctx: Context) = Settings.Global.getInt(ctx.contentResolver, Settings.Global.DEVELOPMENT_SETTINGS_ENABLED, 0) == 1

private fun open(ctx: Context, action: String) {
    try { ctx.startActivity(Intent(action).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)) }
    catch (_: ActivityNotFoundException) { ctx.startActivity(Intent(Settings.ACTION_SETTINGS).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)) }
}

/**
 * First-run guide. USB debugging is what lets the PC app create the ADB
 * reverse tunnel; we detect it live and tick the steps off as the user goes.
 */
@Composable
fun OnboardingScreen(expanded: Boolean, onDone: () -> Unit) {
    val ctx = LocalContext.current
    var devMode by remember { mutableStateOf(isDeveloperModeEnabled(ctx)) }
    var adb by remember { mutableStateOf(isUsbDebuggingEnabled(ctx)) }
    LaunchedEffect(Unit) { while (true) { delay(1000); devMode = isDeveloperModeEnabled(ctx); adb = isUsbDebuggingEnabled(ctx) } }

    val steps = listOf(
        Step("Install the PC app", "Download USB PC GPU Bridge for Windows from the project's GitHub Releases page and run it. It sits in the system tray."),
        Step("Enable Developer options", "Open About phone and tap Build number 7 times.", "Open About phone" to { c: Context -> open(c, Settings.ACTION_DEVICE_INFO_SETTINGS) }),
        Step("Turn on USB debugging", "In Developer options, enable USB debugging. This lets the PC create a private tunnel over the cable — nothing goes over Wi-Fi.", "Open Developer options" to { c: Context -> open(c, Settings.ACTION_APPLICATION_DEVELOPMENT_SETTINGS) }),
        Step("Plug in and allow", "Connect a data-capable USB cable (USB 3 recommended). When asked 'Allow USB debugging?', tick 'Always allow from this computer' and tap Allow."),
    )
    val done = listOf(false, devMode, adb, false)

    Box(Modifier.fillMaxSize(), contentAlignment = Alignment.TopCenter) {
        Column(
            Modifier.widthIn(max = if (expanded) 840.dp else 600.dp).verticalScroll(rememberScrollState()).padding(24.dp),
            verticalArrangement = Arrangement.spacedBy(16.dp),
        ) {
            Icon(Icons.Filled.Usb, contentDescription = null, tint = MaterialTheme.colorScheme.primary, modifier = Modifier.size(48.dp))
            Text("Play PC games on your phone", style = MaterialTheme.typography.headlineMedium, modifier = Modifier.semantics { heading() })
            Text(
                "Your PC runs the game and its GPU encodes the video. The picture streams to this phone over the USB cable, " +
                    "and your touches and controller go back. Your phone's GPU and RAM are not used for the game itself.",
                style = MaterialTheme.typography.bodyLarge, color = MaterialTheme.colorScheme.onSurfaceVariant,
            )
            steps.forEachIndexed { i, s -> StepCard(i + 1, s, done[i]) }
            Spacer(Modifier.height(8.dp))
            Row(horizontalArrangement = Arrangement.spacedBy(12.dp), modifier = Modifier.fillMaxWidth()) {
                Button(onClick = onDone, modifier = Modifier.weight(1f).height(52.dp)) { Text(if (adb) "Continue" else "Continue anyway") }
            }
            if (!adb) {
                Text(
                    "No USB debugging? The app can also connect over USB tethering: enable it in Settings › Network › Hotspot & tethering.",
                    style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant,
                )
                TextButton(onClick = { open(ctx, "android.settings.TETHER_SETTINGS") }) { Text("Open tethering settings") }
            }
        }
    }
}

@Composable
private fun StepCard(n: Int, s: Step, done: Boolean) {
    val ctx = LocalContext.current
    SectionCard {
        Row(horizontalArrangement = Arrangement.spacedBy(16.dp)) {
            if (done) {
                Icon(Icons.Filled.CheckCircle, contentDescription = "Done", tint = LocalStatusColors.current.good, modifier = Modifier.size(32.dp))
            } else {
                Surface(shape = CircleShape, color = MaterialTheme.colorScheme.secondaryContainer, modifier = Modifier.size(32.dp)) {
                    Box(contentAlignment = Alignment.Center) { Text("$n", fontWeight = FontWeight.Bold) }
                }
            }
            Column(verticalArrangement = Arrangement.spacedBy(6.dp), modifier = Modifier.weight(1f)) {
                Text(s.title, style = MaterialTheme.typography.titleMedium)
                Text(s.body, style = MaterialTheme.typography.bodyMedium, color = MaterialTheme.colorScheme.onSurfaceVariant)
                s.action?.let { (label, act) -> if (!done) OutlinedButton(onClick = { act(ctx) }) { Text(label) } }
            }
        }
    }
}
