package io.github.usbpcgpubridge.ui.screens

import android.Manifest
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.selection.toggleable
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.ListItem
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.SegmentedButton
import androidx.compose.material3.SegmentedButtonDefaults
import androidx.compose.material3.SingleChoiceSegmentedButtonRow
import androidx.compose.material3.Slider
import androidx.compose.material3.Switch
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.heading
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.unit.dp
import io.github.usbpcgpubridge.BuildConfig
import io.github.usbpcgpubridge.data.AppSettings
import io.github.usbpcgpubridge.data.OrientationMode
import io.github.usbpcgpubridge.data.Preset
import io.github.usbpcgpubridge.data.ThemeMode
import io.github.usbpcgpubridge.data.TouchMode

@Composable
fun SettingsScreen(
    s: AppSettings,
    pairedHost: String?,
    onChange: ((AppSettings) -> AppSettings) -> Unit,
    onVolume: (Float) -> Unit,
    onUnpair: () -> Unit,
    onShowOnboarding: () -> Unit,
) {
    val micLauncher = rememberLauncherForActivityResult(ActivityResultContracts.RequestPermission()) { granted ->
        onChange { it.copy(micPassthrough = granted) }
    }
    var confirmUnpair by remember { mutableStateOf(false) }

    Box(Modifier.fillMaxSize(), contentAlignment = Alignment.TopCenter) {
        Column(Modifier.widthIn(max = 720.dp).verticalScroll(rememberScrollState()).padding(vertical = 8.dp)) {
            Header("Stream quality")
            Choice("Preset", Preset.entries, s.preset, { it.label }) { v -> onChange { it.copy(preset = v) } }
            Text(
                when (s.preset) {
                    Preset.PERFORMANCE -> "720p · H.264 · 12 Mb/s — lowest latency, coolest phone."
                    Preset.BALANCED -> "1080p · HEVC · 30 Mb/s — recommended."
                    Preset.QUALITY -> "1440p · HEVC 10-bit · 60 Mb/s — needs a USB 3 cable."
                },
                style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant,
                modifier = Modifier.padding(horizontal = 16.dp),
            )
            Toggle("Adaptive quality", "Lower resolution/bitrate automatically on latency, loss or heat", s.adaptive) { v -> onChange { it.copy(adaptive = v) } }
            Toggle("Match phone resolution", "Never stream above this screen's resolution", s.matchDeviceResolution) { v -> onChange { it.copy(matchDeviceResolution = v) } }
            Choice("Codec", listOf("auto", "h264", "hevc", "av1"), s.preferredCodec, { it.uppercase().replace("AUTO", "Auto") }) { v -> onChange { it.copy(preferredCodec = v) } }
            HorizontalDivider(Modifier.padding(vertical = 8.dp))

            Header("Display")
            Choice("Orientation", OrientationMode.entries, s.orientation, { it.name.lowercase().replaceFirstChar(Char::uppercase) }) { v -> onChange { it.copy(orientation = v) } }
            Toggle("Performance overlay", "FPS, latency, bitrate, loss, USB throughput, temperature", s.showOverlay) { v -> onChange { it.copy(showOverlay = v) } }
            Toggle("Keep screen on while streaming", null, s.keepScreenOn) { v -> onChange { it.copy(keepScreenOn = v) } }
            Choice("Theme", ThemeMode.entries, s.theme, { it.name.lowercase().replaceFirstChar(Char::uppercase) }) { v -> onChange { it.copy(theme = v) } }
            HorizontalDivider(Modifier.padding(vertical = 8.dp))

            Header("Input & audio")
            Choice("Touch", TouchMode.entries, s.touchMode, { if (it == TouchMode.TOUCHSCREEN) "Direct touch" else "Trackpad" }) { v -> onChange { it.copy(touchMode = v) } }
            Toggle("Haptic feedback", null, s.haptics) { v -> onChange { it.copy(haptics = v) } }
            Toggle("Microphone passthrough", "Send your voice to the PC as a microphone", s.micPassthrough) { v ->
                if (v) micLauncher.launch(Manifest.permission.RECORD_AUDIO) else onChange { it.copy(micPassthrough = false) }
            }
            ListItem(headlineContent = { Text("Game volume") }, supportingContent = { Slider(value = s.audioVolume, onValueChange = onVolume) })
            HorizontalDivider(Modifier.padding(vertical = 8.dp))

            Header("Privacy & pairing")
            Toggle("Diagnostic logging", "Keeps a local, redacted log for bug reports. Nothing is uploaded.", s.diagnosticsLogging) { v -> onChange { it.copy(diagnosticsLogging = v) } }
            ListItem(
                headlineContent = { Text(if (pairedHost != null) "Unpair from $pairedHost" else "Not paired") },
                supportingContent = { Text("Removes this phone's key. You'll need a new PIN to reconnect.") },
                modifier = Modifier.clickable(enabled = pairedHost != null, role = Role.Button) { confirmUnpair = true },
            )
            ListItem(headlineContent = { Text("Setup guide") }, modifier = Modifier.clickable(role = Role.Button, onClick = onShowOnboarding))
            ListItem(headlineContent = { Text("Version") }, supportingContent = { Text("${BuildConfig.VERSION_NAME} · MIT licence · open source") })
        }
    }
    if (confirmUnpair) {
        AlertDialog(
            onDismissRequest = { confirmUnpair = false },
            title = { Text("Unpair this phone?") },
            text = { Text("The PC will no longer accept this phone until you pair again.") },
            confirmButton = { TextButton(onClick = { confirmUnpair = false; onUnpair() }) { Text("Unpair") } },
            dismissButton = { TextButton(onClick = { confirmUnpair = false }) { Text("Cancel") } },
        )
    }
}

@Composable
private fun Header(text: String) = Text(
    text, style = MaterialTheme.typography.titleSmall, color = MaterialTheme.colorScheme.primary,
    modifier = Modifier.padding(horizontal = 16.dp, vertical = 8.dp).semantics { heading() },
)

@Composable
private fun Toggle(title: String, subtitle: String?, checked: Boolean, onChange: (Boolean) -> Unit) {
    ListItem(
        headlineContent = { Text(title) },
        supportingContent = if (subtitle != null) ({ Text(subtitle) }) else null,
        trailingContent = { Switch(checked = checked, onCheckedChange = null) },
        modifier = Modifier.toggleable(value = checked, role = Role.Switch, onValueChange = onChange),
    )
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
private fun <T> Choice(title: String, options: List<T>, selected: T, label: (T) -> String, onSelect: (T) -> Unit) {
    Column(Modifier.padding(horizontal = 16.dp, vertical = 8.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
        Text(title, style = MaterialTheme.typography.bodyLarge)
        SingleChoiceSegmentedButtonRow {
            options.forEachIndexed { i, o ->
                SegmentedButton(
                    selected = o == selected,
                    onClick = { onSelect(o) },
                    shape = SegmentedButtonDefaults.itemShape(i, options.size),
                ) { Text(label(o), maxLines = 1) }
            }
        }
    }
}
