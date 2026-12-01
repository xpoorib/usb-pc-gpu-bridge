package io.github.usbpcgpubridge.ui.screens

import android.Manifest
import android.app.Activity
import android.content.pm.ActivityInfo
import android.view.WindowManager
import androidx.activity.compose.BackHandler
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.BoxWithConstraints
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.Close
import androidx.compose.material.icons.filled.MoreVert
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.FilterChip
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.IconButtonDefaults
import androidx.compose.material3.ListItem
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.ModalBottomSheet
import androidx.compose.material3.Slider
import androidx.compose.material3.Switch
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.unit.dp
import androidx.core.view.WindowCompat
import androidx.core.view.WindowInsetsCompat
import androidx.core.view.WindowInsetsControllerCompat
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.LifecycleEventObserver
import androidx.lifecycle.compose.LocalLifecycleOwner
import io.github.usbpcgpubridge.data.AppSettings
import io.github.usbpcgpubridge.data.OrientationMode
import io.github.usbpcgpubridge.data.Preset
import io.github.usbpcgpubridge.data.TouchMode
import io.github.usbpcgpubridge.input.ControllerLayout
import io.github.usbpcgpubridge.input.GamepadState
import io.github.usbpcgpubridge.session.LinkStatus
import io.github.usbpcgpubridge.session.SessionPhase
import io.github.usbpcgpubridge.session.SessionUiState
import io.github.usbpcgpubridge.ui.components.PerfOverlay
import io.github.usbpcgpubridge.ui.components.ScrimBlack
import io.github.usbpcgpubridge.ui.components.StatusPill
import io.github.usbpcgpubridge.ui.components.TouchLayer
import io.github.usbpcgpubridge.ui.components.VideoSurface

data class StreamCallbacks(
    val onSurface: (android.view.Surface?) -> Unit,
    val onVisible: () -> Unit,
    val onHidden: () -> Unit,
    val onPad: (GamepadState) -> Unit,
    val onPassthrough: (Int, Float, Float, String) -> Unit,
    val onSettings: ((AppSettings) -> AppSettings) -> Unit,
    val onVolume: (Float) -> Unit,
    val onPreset: (Preset) -> Unit,
    val onMicGranted: () -> Unit,
    val onDisconnect: () -> Unit,
    val onExit: () -> Unit,
)

@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun StreamScreen(
    state: SessionUiState,
    settings: AppSettings,
    layout: ControllerLayout,
    showController: Boolean,
    deadZone: Float?,
    cb: StreamCallbacks,
) {
    val activity = LocalContext.current as Activity
    ImmersiveMode(activity, settings.orientation, settings.keepScreenOn)

    // Pause the host encoder whenever we are not visible (home, lock screen, recents).
    val owner = LocalLifecycleOwner.current
    DisposableEffect(owner) {
        val obs = LifecycleEventObserver { _, e ->
            when (e) {
                Lifecycle.Event.ON_START -> cb.onVisible()
                Lifecycle.Event.ON_STOP -> cb.onHidden()
                else -> Unit
            }
        }
        owner.lifecycle.addObserver(obs) // replays ON_START immediately if already started
        onDispose { owner.lifecycle.removeObserver(obs); cb.onHidden() }
    }

    val micLauncher = rememberLauncherForActivityResult(ActivityResultContracts.RequestPermission()) { granted ->
        if (granted) cb.onMicGranted() else cb.onSettings { it.copy(micPassthrough = false) }
    }

    var menu by rememberSaveable { mutableStateOf(false) }
    var confirmExit by remember { mutableStateOf(false) }
    var controllerVisible by rememberSaveable { mutableStateOf(showController) }
    BackHandler { confirmExit = true }

    val cfg = state.config
    BoxWithConstraints(Modifier.fillMaxSize().background(Color.Black)) {
        // Aspect-fit the video so touch coordinates map 1:1 onto the PC screen.
        val density = LocalDensity.current
        val boxW = constraints.maxWidth.toFloat()
        val boxH = constraints.maxHeight.toFloat()
        val aspect = if (cfg != null && cfg.height > 0) cfg.width.toFloat() / cfg.height else 16f / 9f
        val (vw, vh) = if (boxW / boxH > aspect) (boxH * aspect) to boxH else boxW to (boxW / aspect)
        with(density) {
            VideoSurface(cb.onSurface, Modifier.size(vw.toDp(), vh.toDp()).align(Alignment.Center))
        }
        // Touch layer spans the whole screen (controls can sit in the letterbox);
        // passthrough coordinates are remapped onto the video rect.
        val offX = (boxW - vw) / 2
        val offY = (boxH - vh) / 2
        TouchLayer(
            layout = layout,
            showController = controllerVisible,
            deadZone = deadZone,
            haptics = settings.haptics,
            onPad = cb.onPad,
            onPassthrough = { id, nx, ny, a ->
                val x = ((nx * boxW - offX) / vw).coerceIn(0f, 1f)
                val y = ((ny * boxH - offY) / vh).coerceIn(0f, 1f)
                cb.onPassthrough(id, x, y, a)
            },
        )

        if (settings.showOverlay) {
            PerfOverlay(
                state.stats, cfg?.fps ?: 60, settings.overlayDetailed,
                onToggle = { cb.onSettings { it.copy(overlayDetailed = !it.overlayDetailed) } },
                modifier = Modifier.align(Alignment.TopStart).padding(8.dp),
            )
        }
        IconButton(
            onClick = { menu = true },
            colors = IconButtonDefaults.iconButtonColors(containerColor = ScrimBlack, contentColor = Color.White),
            modifier = Modifier.align(Alignment.TopEnd).padding(8.dp),
        ) { Icon(Icons.Filled.MoreVert, contentDescription = "Stream menu") }

        val status = state.status
        val live = (status as? LinkStatus.Phase)?.phase.let { it == SessionPhase.STREAMING || it == SessionPhase.PAUSED }
        if (!live) {
            Column(
                Modifier.align(Alignment.Center).background(ScrimBlack, MaterialTheme.shapes.large).padding(24.dp),
                horizontalAlignment = Alignment.CenterHorizontally, verticalArrangement = Arrangement.spacedBy(12.dp),
            ) {
                if (status !is LinkStatus.Failed) CircularProgressIndicator()
                StatusPill(status)
                if (status is LinkStatus.Failed) {
                    Text(failureText(status), color = Color.White)
                    TextButton(onClick = cb.onExit) { Text("Back") }
                }
            }
        }
        state.lastHostError?.takeIf { it.code == "launch-failed" || it.code == "unknown-game" }?.let {
            Text(
                "Couldn't launch: ${it.message}", color = Color.White,
                modifier = Modifier.align(Alignment.BottomCenter).padding(16.dp).background(ScrimBlack, MaterialTheme.shapes.small).padding(12.dp),
            )
        }
    }

    if (menu) {
        ModalBottomSheet(onDismissRequest = { menu = false }) {
            Column(Modifier.fillMaxWidth().padding(bottom = 24.dp)) {
                Text("Quality", style = MaterialTheme.typography.titleSmall, modifier = Modifier.padding(horizontal = 24.dp))
                Row(Modifier.padding(horizontal = 16.dp), horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                    Preset.entries.forEach { p ->
                        FilterChip(selected = settings.preset == p, onClick = { cb.onPreset(p) }, label = { Text(p.label) })
                    }
                }
                ToggleRow("On-screen controller", controllerVisible) { controllerVisible = it }
                ToggleRow("Performance overlay", settings.showOverlay) { v -> cb.onSettings { it.copy(showOverlay = v) } }
                ToggleRow("Trackpad mode", settings.touchMode == TouchMode.TRACKPAD) { v -> cb.onSettings { it.copy(touchMode = if (v) TouchMode.TRACKPAD else TouchMode.TOUCHSCREEN) } }
                ToggleRow("Microphone", settings.micPassthrough) { v ->
                    cb.onSettings { it.copy(micPassthrough = v) }
                    if (v) micLauncher.launch(Manifest.permission.RECORD_AUDIO)
                }
                ListItem(headlineContent = { Text("Volume") }, supportingContent = {
                    Slider(value = settings.audioVolume, onValueChange = cb.onVolume)
                })
                ListItem(
                    headlineContent = { Text("End session", color = MaterialTheme.colorScheme.error) },
                    leadingContent = { Icon(Icons.Filled.Close, contentDescription = null, tint = MaterialTheme.colorScheme.error) },
                    modifier = Modifier.clickable(role = Role.Button) { menu = false; cb.onDisconnect() },
                )
            }
        }
    }
    if (confirmExit) {
        AlertDialog(
            onDismissRequest = { confirmExit = false },
            title = { Text("Leave stream?") },
            text = { Text("The PC keeps running. You can come back from the library.") },
            confirmButton = { TextButton(onClick = { confirmExit = false; cb.onExit() }) { Text("Leave") } },
            dismissButton = { TextButton(onClick = { confirmExit = false }) { Text("Stay") } },
        )
    }
}

@Composable
private fun ToggleRow(label: String, checked: Boolean, onChange: (Boolean) -> Unit) {
    ListItem(headlineContent = { Text(label) }, trailingContent = { Switch(checked = checked, onCheckedChange = onChange) })
}

/** Hides system bars, locks orientation, keeps the screen on — restored when leaving the stream. */
@Composable
private fun ImmersiveMode(activity: Activity, orientation: OrientationMode, keepOn: Boolean) {
    DisposableEffect(orientation, keepOn) {
        val window = activity.window
        val ctl = WindowCompat.getInsetsController(window, window.decorView)
        ctl.systemBarsBehavior = WindowInsetsControllerCompat.BEHAVIOR_SHOW_TRANSIENT_BARS_BY_SWIPE
        ctl.hide(WindowInsetsCompat.Type.systemBars())
        if (keepOn) window.addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON)
        val prev = activity.requestedOrientation
        activity.requestedOrientation = when (orientation) {
            OrientationMode.LANDSCAPE -> ActivityInfo.SCREEN_ORIENTATION_SENSOR_LANDSCAPE
            OrientationMode.PORTRAIT -> ActivityInfo.SCREEN_ORIENTATION_SENSOR_PORTRAIT
            OrientationMode.AUTO -> ActivityInfo.SCREEN_ORIENTATION_FULL_USER
        }
        onDispose {
            ctl.show(WindowInsetsCompat.Type.systemBars())
            window.clearFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON)
            activity.requestedOrientation = prev
        }
    }
}
