package io.github.usbpcgpubridge.input

import kotlinx.serialization.Serializable
import kotlin.math.hypot
import kotlin.math.min

/** Positions are normalized to the stream area (0..1), radii to its shorter side. */
@Serializable
data class ControlButton(val id: String, val label: String, val x: Float, val y: Float, val radius: Float, val mapsTo: String)

@Serializable
data class ControlStick(val id: String, val x: Float, val y: Float, val radius: Float, val deadZone: Float = 0.12f, val mapsTo: String = "left")

@Serializable
data class ControllerLayout(
    val id: String = "default-xbox",
    val name: String = "Xbox-style",
    val opacity: Float = 0.6f,
    val buttons: List<ControlButton> = emptyList(),
    val sticks: List<ControlStick> = emptyList(),
    val haptics: Boolean = true,
) {
    /** Returns the id of the control under (x,y) in pixels, or null. Sticks win over buttons. */
    fun hitTest(px: Float, py: Float, w: Float, h: Float): String? {
        val unit = min(w, h)
        sticks.firstOrNull { hypot(px - it.x * w, py - it.y * h) <= it.radius * unit * 1.6f }?.let { return it.id }
        return buttons.firstOrNull { hypot(px - it.x * w, py - it.y * h) <= it.radius * unit * 1.25f }?.id
    }

    companion object {
        /** Mirrors host/src/Host.Config ProfileFactory.DefaultControllerLayout. */
        val Default = ControllerLayout(
            sticks = listOf(
                ControlStick("ls", 0.16f, 0.70f, 0.10f, 0.12f, "left"),
                ControlStick("rs", 0.72f, 0.78f, 0.09f, 0.12f, "right"),
            ),
            buttons = listOf(
                ControlButton("a", "A", 0.88f, 0.70f, 0.045f, "a"),
                ControlButton("b", "B", 0.94f, 0.58f, 0.045f, "b"),
                ControlButton("x", "X", 0.82f, 0.58f, 0.045f, "x"),
                ControlButton("y", "Y", 0.88f, 0.46f, 0.045f, "y"),
                ControlButton("lb", "LB", 0.08f, 0.30f, 0.05f, "lb"),
                ControlButton("rb", "RB", 0.92f, 0.30f, 0.05f, "rb"),
                ControlButton("lt", "LT", 0.08f, 0.15f, 0.05f, "lt"),
                ControlButton("rt", "RT", 0.92f, 0.15f, 0.05f, "rt"),
                ControlButton("select", "View", 0.42f, 0.12f, 0.035f, "select"),
                ControlButton("start", "Menu", 0.58f, 0.12f, 0.035f, "start"),
                ControlButton("up", "▲", 0.30f, 0.68f, 0.035f, "up"),
                ControlButton("down", "▼", 0.30f, 0.88f, 0.035f, "down"),
                ControlButton("left", "◀", 0.25f, 0.78f, 0.035f, "left"),
                ControlButton("right", "▶", 0.35f, 0.78f, 0.035f, "right"),
            ),
        )
    }
}
