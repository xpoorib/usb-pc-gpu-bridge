package io.github.usbpcgpubridge.input

import kotlin.math.min

/**
 * Multi-touch state machine for the on-screen controller. Pure Kotlin (no
 * Android types) so it is unit-tested directly.
 *
 * Each pointer is captured by whatever it first touched: a stick keeps
 * tracking its finger even when the finger slides off the stick; a pointer
 * that lands on empty space is forwarded as touch/mouse passthrough.
 */
class VirtualPad(
    var layout: ControllerLayout,
    var stickDeadZoneOverride: Float? = null,
    private val onPad: (GamepadState) -> Unit,
    private val onPassthrough: (pointerId: Int, x: Float, y: Float, action: String) -> Unit,
    private val onHaptic: () -> Unit = {},
) {
    private sealed interface Capture
    private data class StickCap(val stick: ControlStick) : Capture
    private data class ButtonCap(val button: ControlButton) : Capture
    private data object Pass : Capture

    private val captures = HashMap<Int, Capture>()
    var state = GamepadState()
        private set
    /** Current knob offsets for rendering, by stick id, in [-1,1]. */
    val knobs = HashMap<String, Pair<Float, Float>>()
    /** Pressed control ids, for rendering. */
    val pressed = HashSet<String>()

    fun down(id: Int, x: Float, y: Float, w: Float, h: Float) {
        val hit = layout.hitTest(x, y, w, h)
        val cap: Capture = layout.sticks.firstOrNull { it.id == hit }?.let(::StickCap)
            ?: layout.buttons.firstOrNull { it.id == hit }?.let(::ButtonCap)
            ?: Pass
        captures[id] = cap
        when (cap) {
            is StickCap -> { pressed += cap.stick.id; moveStick(cap.stick, x, y, w, h) }
            is ButtonCap -> { pressed += cap.button.id; setButton(cap.button.mapsTo, true); onHaptic() }
            Pass -> onPassthrough(id, x / w, y / h, "down")
        }
    }

    fun move(id: Int, x: Float, y: Float, w: Float, h: Float) {
        when (val cap = captures[id]) {
            is StickCap -> moveStick(cap.stick, x, y, w, h)
            Pass -> onPassthrough(id, x / w, y / h, "move")
            else -> Unit
        }
    }

    fun up(id: Int, x: Float, y: Float, w: Float, h: Float, cancelled: Boolean = false) {
        when (val cap = captures.remove(id)) {
            is StickCap -> { pressed -= cap.stick.id; knobs[cap.stick.id] = 0f to 0f; setStick(cap.stick.mapsTo, 0f, 0f) }
            is ButtonCap -> { pressed -= cap.button.id; setButton(cap.button.mapsTo, false) }
            Pass -> onPassthrough(id, x / w, y / h, if (cancelled) "cancel" else "up")
            null -> Unit
        }
    }

    /** Release everything (focus loss, backgrounding) so nothing sticks held on the PC. */
    fun releaseAll() {
        captures.clear(); pressed.clear(); knobs.clear()
        if (state != GamepadState()) { state = GamepadState(); onPad(state) }
    }

    private fun moveStick(s: ControlStick, x: Float, y: Float, w: Float, h: Float) {
        val r = s.radius * min(w, h)
        val (ux, uy) = StickMath.touchToStick(x - s.x * w, y - s.y * h, r)
        knobs[s.id] = ux to uy
        val (dx, dy) = StickMath.radialDeadZone(ux, uy, stickDeadZoneOverride ?: s.deadZone)
        setStick(s.mapsTo, dx, dy)
    }

    private fun setStick(which: String, x: Float, y: Float) {
        val next = if (which == "right") state.copy(rx = x, ry = y) else state.copy(lx = x, ly = y)
        emit(next)
    }

    private fun setButton(name: String, down: Boolean) {
        val next = when (name) {
            "lt" -> state.copy(lt = if (down) 1f else 0f)
            "rt" -> state.copy(rt = if (down) 1f else 0f)
            else -> state.withButton(name, down)
        }
        emit(next)
    }

    private fun emit(next: GamepadState) {
        if (next.differsFrom(state, 0.005f)) { state = next; onPad(next) }
    }
}
