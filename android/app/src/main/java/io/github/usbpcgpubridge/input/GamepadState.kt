package io.github.usbpcgpubridge.input

import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.buildJsonObject
import kotlinx.serialization.json.put
import kotlinx.serialization.json.putJsonObject
import kotlin.math.abs
import kotlin.math.hypot

/** Immutable gamepad snapshot in protocol terms (axes in [-1,1], triggers in [0,1]). */
data class GamepadState(
    val lx: Float = 0f, val ly: Float = 0f, val rx: Float = 0f, val ry: Float = 0f,
    val lt: Float = 0f, val rt: Float = 0f,
    val buttons: Set<String> = emptySet(),
) {
    fun withButton(name: String, down: Boolean) = copy(buttons = if (down) buttons + name else buttons - name)

    /** True if the change is large enough to be worth sending (filters sensor noise). */
    fun differsFrom(o: GamepadState, epsilon: Float = 0.01f) = buttons != o.buttons ||
        abs(lx - o.lx) > epsilon || abs(ly - o.ly) > epsilon || abs(rx - o.rx) > epsilon ||
        abs(ry - o.ry) > epsilon || abs(lt - o.lt) > epsilon || abs(rt - o.rt) > epsilon

    fun toJson(deviceId: Int): JsonObject = buildJsonObject {
        put("deviceId", deviceId)
        putJsonObject("axes") {
            put("lx", lx); put("ly", ly); put("rx", rx); put("ry", ry); put("lt", lt); put("rt", rt)
        }
        putJsonObject("buttons") { ALL_BUTTONS.forEach { put(it, it in buttons) } }
    }

    companion object {
        val ALL_BUTTONS = listOf("a", "b", "x", "y", "lb", "rb", "start", "select", "home", "l3", "r3", "up", "down", "left", "right")
    }
}

object StickMath {
    /** Radial dead zone with rescale (matches host InputMath.RadialDeadZone). */
    fun radialDeadZone(x: Float, y: Float, deadZone: Float): Pair<Float, Float> {
        val mag = hypot(x, y)
        if (mag <= deadZone || mag == 0f) return 0f to 0f
        val scaled = (minOf(1f, mag) - deadZone) / (1f - deadZone)
        return (x / mag * scaled) to (y / mag * scaled)
    }

    /** Converts a touch offset from the stick centre to a unit vector clamped to the stick radius. */
    fun touchToStick(dx: Float, dy: Float, radiusPx: Float): Pair<Float, Float> {
        val mag = hypot(dx, dy)
        if (mag == 0f) return 0f to 0f
        val k = minOf(1f, mag / radiusPx) / mag
        return (dx * k) to (dy * k)
    }
}
