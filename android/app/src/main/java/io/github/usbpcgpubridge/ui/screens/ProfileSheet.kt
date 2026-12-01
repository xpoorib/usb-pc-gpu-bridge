package io.github.usbpcgpubridge.ui.screens

import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.selection.toggleable
import androidx.compose.material3.Button
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.FilterChip
import androidx.compose.material3.ListItem
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.ModalBottomSheet
import androidx.compose.material3.Slider
import androidx.compose.material3.Switch
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.unit.dp
import io.github.usbpcgpubridge.data.GameProfile
import io.github.usbpcgpubridge.data.Preset
import io.github.usbpcgpubridge.protocol.GameEntry
import io.github.usbpcgpubridge.protocol.StreamConfig
import java.util.Locale

/** Per-game client profile editor (quality preset, controller, gyro, dead zone). */
@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun ProfileSheet(game: GameEntry, existing: GameProfile?, hasGyro: Boolean, defaultConfig: StreamConfig, onSave: (GameProfile) -> Unit, onDelete: () -> Unit, onDismiss: () -> Unit) {
    var p by remember { mutableStateOf(existing ?: GameProfile(game.id, game.name, defaultConfig)) }
    val preset = Preset.entries.firstOrNull { it.config.width == p.config.width && it.config.codec == p.config.codec && it.config.bitrateKbps == p.config.bitrateKbps }

    ModalBottomSheet(onDismissRequest = onDismiss) {
        Column(Modifier.fillMaxWidth().padding(16.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
            Text("${game.name} profile", style = MaterialTheme.typography.titleLarge)
            Text("Quality", style = MaterialTheme.typography.titleSmall)
            Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                Preset.entries.forEach { pr ->
                    FilterChip(selected = preset == pr, onClick = { p = p.copy(config = pr.config.copy(orientation = p.config.orientation)) }, label = { Text(pr.label) })
                }
            }
            Text("Orientation", style = MaterialTheme.typography.titleSmall)
            Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                listOf("landscape", "portrait").forEach { o ->
                    FilterChip(selected = p.config.orientation == o, onClick = { p = p.copy(config = p.config.copy(orientation = o)) }, label = { Text(o.replaceFirstChar(Char::uppercase)) })
                }
            }
            SwitchRow("On-screen controller", p.showVirtualController) { p = p.copy(showVirtualController = it) }
            if (hasGyro) SwitchRow("Gyro aiming (right stick)", p.gyroAim) { p = p.copy(gyroAim = it) }
            ListItem(
                headlineContent = { Text("Stick dead zone: ${String.format(Locale.US, "%.0f", p.stickDeadZone * 100)}%") },
                supportingContent = {
                    Slider(
                        value = p.stickDeadZone, onValueChange = { p = p.copy(stickDeadZone = it) }, valueRange = 0f..0.4f, steps = 7,
                        modifier = Modifier.semantics { contentDescription = "Stick dead zone" },
                    )
                },
            )
            Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                Button(onClick = { onSave(p); onDismiss() }) { Text("Save") }
                if (existing != null) TextButton(onClick = { onDelete(); onDismiss() }) { Text("Reset to default") }
            }
        }
    }
}

@Composable
private fun SwitchRow(label: String, checked: Boolean, onChange: (Boolean) -> Unit) {
    ListItem(
        headlineContent = { Text(label) },
        trailingContent = { Switch(checked = checked, onCheckedChange = null) },
        modifier = Modifier.toggleable(value = checked, role = Role.Switch, onValueChange = onChange),
    )
}
