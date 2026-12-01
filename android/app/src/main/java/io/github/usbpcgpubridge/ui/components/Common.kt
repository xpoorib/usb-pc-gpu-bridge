package io.github.usbpcgpubridge.ui.components

import android.view.SurfaceHolder
import android.view.SurfaceView
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.semantics.LiveRegionMode
import androidx.compose.ui.semantics.liveRegion
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.compose.ui.viewinterop.AndroidView
import io.github.usbpcgpubridge.session.LinkStatus
import io.github.usbpcgpubridge.session.SessionPhase
import io.github.usbpcgpubridge.ui.theme.LocalStatusColors

/** Human text + colour for a link status; announced politely to TalkBack on change. */
@Composable
fun StatusPill(status: LinkStatus, modifier: Modifier = Modifier) {
    val c = LocalStatusColors.current
    val (text, color) = when (status) {
        LinkStatus.Idle -> "Not connected" to MaterialTheme.colorScheme.outline
        LinkStatus.Searching -> "Looking for your PC…" to c.info
        is LinkStatus.Reconnecting -> "Reconnecting (${status.attempt}/${status.maxAttempts})…" to c.warn
        is LinkStatus.Failed -> "Disconnected" to c.bad
        is LinkStatus.Phase -> when (status.phase) {
            SessionPhase.CONNECTING -> "Connecting…" to c.info
            SessionPhase.PAIRING -> "Pairing" to c.warn
            SessionPhase.NEGOTIATING -> "Starting stream…" to c.info
            SessionPhase.STREAMING -> "Connected" to c.good
            SessionPhase.PAUSED -> "Connected · paused" to c.good
            SessionPhase.ENDED -> "Disconnected" to c.bad
        }
    }
    Surface(shape = CircleShape, color = color.copy(alpha = 0.15f), modifier = modifier.semantics { liveRegion = LiveRegionMode.Polite }) {
        Row(Modifier.padding(horizontal = 12.dp, vertical = 6.dp), verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(8.dp)) {
            Box(Modifier.size(8.dp).background(color, CircleShape))
            Text(text, style = MaterialTheme.typography.labelLarge, color = color)
        }
    }
}

/** SurfaceView host for MediaCodec output. SurfaceView (not TextureView) = fewer copies, lower latency. */
@Composable
fun VideoSurface(onSurface: (android.view.Surface?) -> Unit, modifier: Modifier = Modifier) {
    AndroidView(
        modifier = modifier,
        factory = { ctx ->
            SurfaceView(ctx).apply {
                holder.addCallback(object : SurfaceHolder.Callback {
                    override fun surfaceCreated(h: SurfaceHolder) = onSurface(h.surface)
                    override fun surfaceChanged(h: SurfaceHolder, format: Int, w: Int, height: Int) {}
                    override fun surfaceDestroyed(h: SurfaceHolder) = onSurface(null)
                })
            }
        },
    )
}

@Composable
fun PinDialog(hostName: String?, onSubmit: (String) -> Unit, onCancel: () -> Unit) {
    var pin by remember { mutableStateOf("") }
    AlertDialog(
        onDismissRequest = onCancel,
        title = { Text("Pair with ${hostName ?: "your PC"}") },
        text = {
            Column(verticalArrangement = Arrangement.spacedBy(12.dp)) {
                Text("Enter the 6-digit PIN shown in the USB PC GPU Bridge window on your PC.")
                OutlinedTextField(
                    value = pin,
                    onValueChange = { v -> pin = v.filter(Char::isDigit).take(6) },
                    label = { Text("PIN") },
                    singleLine = true,
                    keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.NumberPassword),
                    textStyle = MaterialTheme.typography.headlineMedium.copy(fontFamily = FontFamily.Monospace, letterSpacing = 8.sp, textAlign = TextAlign.Center),
                    modifier = Modifier.fillMaxWidth(),
                )
            }
        },
        confirmButton = { TextButton(onClick = { onSubmit(pin) }, enabled = pin.length == 6) { Text("Pair") } },
        dismissButton = { TextButton(onClick = onCancel) { Text("Cancel") } },
    )
}

@Composable
fun SectionCard(modifier: Modifier = Modifier, content: @Composable () -> Unit) {
    Surface(modifier = modifier.fillMaxWidth(), shape = MaterialTheme.shapes.large, color = MaterialTheme.colorScheme.surfaceContainer, tonalElevation = 1.dp) {
        Box(Modifier.padding(16.dp)) { content() }
    }
}

val ScrimBlack = Color.Black.copy(alpha = 0.6f)
