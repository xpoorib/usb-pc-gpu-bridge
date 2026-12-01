package io.github.usbpcgpubridge.ui.components

import android.view.HapticFeedbackConstants
import androidx.compose.foundation.Canvas
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberUpdatedState
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.drawscope.Stroke
import androidx.compose.ui.graphics.nativeCanvas
import androidx.compose.ui.input.pointer.PointerEventType
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.platform.LocalView
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import io.github.usbpcgpubridge.input.ControllerLayout
import io.github.usbpcgpubridge.input.GamepadState
import io.github.usbpcgpubridge.input.VirtualPad
import kotlin.math.min

/**
 * Full-screen touch layer: draws the virtual controller (if [showController])
 * and routes every pointer either to the pad or to passthrough.
 */
@Composable
fun TouchLayer(
    layout: ControllerLayout,
    showController: Boolean,
    deadZone: Float?,
    haptics: Boolean,
    onPad: (GamepadState) -> Unit,
    onPassthrough: (pointerId: Int, x: Float, y: Float, action: String) -> Unit,
    modifier: Modifier = Modifier,
) {
    val view = LocalView.current
    val padCb by rememberUpdatedState(onPad)
    val passCb by rememberUpdatedState(onPassthrough)
    val hapticsOn by rememberUpdatedState(haptics)
    var frame by remember { mutableIntStateOf(0) } // bump to redraw knobs
    val pad = remember {
        VirtualPad(
            layout = layout,
            onPad = { padCb(it) },
            onPassthrough = { id, x, y, a -> passCb(id, x, y, a) },
            onHaptic = { if (hapticsOn) view.performHapticFeedback(HapticFeedbackConstants.VIRTUAL_KEY) },
        )
    }
    pad.layout = if (showController) layout else ControllerLayout(buttons = emptyList(), sticks = emptyList())
    pad.stickDeadZoneOverride = deadZone
    DisposableEffect(Unit) { onDispose { pad.releaseAll() } }

    Canvas(
        modifier
            .fillMaxSize()
            .semantics { contentDescription = if (showController) "Game area with on-screen controller" else "Game area" }
            .pointerInput(Unit) {
                awaitPointerEventScope {
                    while (true) {
                        val ev = awaitPointerEvent()
                        val w = size.width.toFloat()
                        val h = size.height.toFloat()
                        for (c in ev.changes) {
                            val id = c.id.value.toInt()
                            when {
                                c.pressed && !c.previousPressed -> pad.down(id, c.position.x, c.position.y, w, h)
                                !c.pressed && c.previousPressed -> pad.up(id, c.position.x, c.position.y, w, h)
                                c.pressed && ev.type == PointerEventType.Move -> pad.move(id, c.position.x, c.position.y, w, h)
                            }
                            c.consume()
                        }
                        frame++
                    }
                }
            },
    ) {
        // Reading `frame` subscribes this draw pass to pointer updates.
        if (frame < 0 || !showController) return@Canvas
        val unit = min(size.width, size.height)
        val a = layout.opacity
        for (s in layout.sticks) {
            val centre = Offset(s.x * size.width, s.y * size.height)
            val r = s.radius * unit
            drawCircle(Color.White.copy(alpha = 0.12f * a), r, centre)
            drawCircle(Color.White.copy(alpha = 0.35f * a), r, centre, style = Stroke(width = 2f))
            val (kx, ky) = pad.knobs[s.id] ?: (0f to 0f)
            val active = s.id in pad.pressed
            drawCircle(Color.White.copy(alpha = (if (active) 0.7f else 0.4f) * a), r * 0.45f, centre + Offset(kx * r, ky * r))
        }
        val paint = android.graphics.Paint().apply {
            color = android.graphics.Color.WHITE
            textAlign = android.graphics.Paint.Align.CENTER
            isAntiAlias = true
            isFakeBoldText = true
        }
        for (b in layout.buttons) {
            val centre = Offset(b.x * size.width, b.y * size.height)
            val r = b.radius * unit
            val active = b.id in pad.pressed
            drawCircle(Color.White.copy(alpha = (if (active) 0.55f else 0.18f) * a), r, centre)
            drawCircle(Color.White.copy(alpha = 0.45f * a), r, centre, style = Stroke(width = 2f))
            paint.textSize = r * 0.8f
            paint.alpha = (255 * min(1f, a + 0.3f)).toInt()
            drawContext.canvas.nativeCanvas.drawText(b.label, centre.x, centre.y + paint.textSize / 3, paint)
        }
    }
}
