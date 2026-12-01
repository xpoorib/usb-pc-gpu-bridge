package io.github.usbpcgpubridge.input

import io.github.usbpcgpubridge.protocol.InputEvent
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.buildJsonObject
import kotlinx.serialization.json.put
import java.util.UUID

/** Builds protocol INPUT_EVENTs (spec §4.9) with monotonically increasing sequence numbers. */
class InputEncoder(private val nextSeq: () -> Int, private val now: () -> Long = System::currentTimeMillis) {
    private fun ev(kind: String, data: JsonObject) = InputEvent(UUID.randomUUID().toString(), now(), nextSeq(), kind, data)

    fun touch(pointerId: Int, x: Float, y: Float, action: String, pressure: Float = 1f) = ev("touch", buildJsonObject {
        put("pointerId", pointerId); put("x", x.coerceIn(0f, 1f)); put("y", y.coerceIn(0f, 1f))
        put("action", action); put("pressure", pressure.coerceIn(0f, 1f))
    })

    fun mouseRelative(dx: Float, dy: Float, buttons: Int = 0, wheel: Float = 0f) = ev("mouse", buildJsonObject {
        put("dx", dx); put("dy", dy); put("buttons", buttons); put("wheel", wheel)
    })

    fun key(androidKeyCode: Int, down: Boolean, modifiers: Int = 0) = ev("key", buildJsonObject {
        put("keyCode", androidKeyCode); put("down", down); put("modifiers", modifiers)
    })

    fun gamepad(state: GamepadState, deviceId: Int = 0) = ev("gamepad", state.toJson(deviceId))

    fun gyro(ax: Float, ay: Float, az: Float, gx: Float, gy: Float, gz: Float) = ev("gyro", buildJsonObject {
        put("ax", ax); put("ay", ay); put("az", az); put("gx", gx); put("gy", gy); put("gz", gz)
    })

    fun battery(level: Double, tempC: Double, charging: Boolean) = ev("battery", buildJsonObject {
        put("level", level); put("tempC", tempC); put("charging", charging)
    })
}
