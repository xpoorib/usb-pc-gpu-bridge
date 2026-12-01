package io.github.usbpcgpubridge.input

import android.view.InputDevice
import android.view.KeyEvent
import android.view.MotionEvent

/**
 * Maps Bluetooth/USB controllers (Xbox, DualSense, 8BitDo…) from Android's
 * KeyEvent/MotionEvent model onto the protocol gamepad. One state per
 * InputDevice id so two physical pads become two virtual pads on the PC.
 */
class PhysicalGamepad(private val deadZone: Float = 0.08f) {
    private val states = HashMap<Int, GamepadState>()
    private val slots = HashMap<Int, Int>()

    /** Stable small index (0..3) for the host-side virtual controller. */
    fun slotFor(deviceId: Int): Int = slots.getOrPut(deviceId) { (0..3).firstOrNull { it !in slots.values } ?: 0 }

    fun onKey(e: KeyEvent): Pair<Int, GamepadState>? {
        if (!isGamepad(e.source)) return null
        val name = BUTTONS[e.keyCode] ?: return null
        val down = e.action == KeyEvent.ACTION_DOWN
        val prev = states[e.deviceId] ?: GamepadState()
        var next = prev.withButton(name, down)
        // Some pads report triggers only as buttons.
        if (e.keyCode == KeyEvent.KEYCODE_BUTTON_L2) next = next.copy(lt = if (down) 1f else 0f)
        if (e.keyCode == KeyEvent.KEYCODE_BUTTON_R2) next = next.copy(rt = if (down) 1f else 0f)
        states[e.deviceId] = next
        return slotFor(e.deviceId) to next
    }

    fun onMotion(e: MotionEvent): Pair<Int, GamepadState>? {
        if (!isGamepad(e.source) || e.action != MotionEvent.ACTION_MOVE) return null
        val prev = states[e.deviceId] ?: GamepadState()
        val (lx, ly) = StickMath.radialDeadZone(e.getAxisValue(MotionEvent.AXIS_X), e.getAxisValue(MotionEvent.AXIS_Y), deadZone)
        val (rx, ry) = StickMath.radialDeadZone(e.getAxisValue(MotionEvent.AXIS_Z), e.getAxisValue(MotionEvent.AXIS_RZ), deadZone)
        val lt = maxOf(e.getAxisValue(MotionEvent.AXIS_LTRIGGER), e.getAxisValue(MotionEvent.AXIS_BRAKE))
        val rt = maxOf(e.getAxisValue(MotionEvent.AXIS_RTRIGGER), e.getAxisValue(MotionEvent.AXIS_GAS))
        val hatX = e.getAxisValue(MotionEvent.AXIS_HAT_X)
        val hatY = e.getAxisValue(MotionEvent.AXIS_HAT_Y)
        var buttons = prev.buttons - setOf("up", "down", "left", "right")
        if (hatX < -0.5f) buttons = buttons + "left"
        if (hatX > 0.5f) buttons = buttons + "right"
        if (hatY < -0.5f) buttons = buttons + "up"
        if (hatY > 0.5f) buttons = buttons + "down"
        val next = GamepadState(lx, ly, rx, ry, lt.coerceIn(0f, 1f), rt.coerceIn(0f, 1f), buttons)
        if (!next.differsFrom(prev)) return null
        states[e.deviceId] = next
        return slotFor(e.deviceId) to next
    }

    fun onDisconnected(deviceId: Int) { states.remove(deviceId); slots.remove(deviceId) }

    companion object {
        fun isGamepad(source: Int) = source and InputDevice.SOURCE_GAMEPAD == InputDevice.SOURCE_GAMEPAD ||
            source and InputDevice.SOURCE_JOYSTICK == InputDevice.SOURCE_JOYSTICK

        private val BUTTONS = mapOf(
            KeyEvent.KEYCODE_BUTTON_A to "a", KeyEvent.KEYCODE_BUTTON_B to "b",
            KeyEvent.KEYCODE_BUTTON_X to "x", KeyEvent.KEYCODE_BUTTON_Y to "y",
            KeyEvent.KEYCODE_BUTTON_L1 to "lb", KeyEvent.KEYCODE_BUTTON_R1 to "rb",
            KeyEvent.KEYCODE_BUTTON_L2 to "lt", KeyEvent.KEYCODE_BUTTON_R2 to "rt",
            KeyEvent.KEYCODE_BUTTON_START to "start", KeyEvent.KEYCODE_BUTTON_SELECT to "select",
            KeyEvent.KEYCODE_BUTTON_MODE to "home", KeyEvent.KEYCODE_BUTTON_THUMBL to "l3",
            KeyEvent.KEYCODE_BUTTON_THUMBR to "r3", KeyEvent.KEYCODE_DPAD_UP to "up",
            KeyEvent.KEYCODE_DPAD_DOWN to "down", KeyEvent.KEYCODE_DPAD_LEFT to "left",
            KeyEvent.KEYCODE_DPAD_RIGHT to "right",
        )
    }
}
