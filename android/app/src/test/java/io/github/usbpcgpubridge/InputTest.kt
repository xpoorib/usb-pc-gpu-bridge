package io.github.usbpcgpubridge

import io.github.usbpcgpubridge.input.ControlButton
import io.github.usbpcgpubridge.input.ControlStick
import io.github.usbpcgpubridge.input.ControllerLayout
import io.github.usbpcgpubridge.input.GamepadState
import io.github.usbpcgpubridge.input.StickMath
import io.github.usbpcgpubridge.input.VirtualPad
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

class InputTest {
    private val layout = ControllerLayout(
        sticks = listOf(ControlStick("ls", 0.2f, 0.5f, 0.1f, 0.2f, "left")),
        buttons = listOf(ControlButton("a", "A", 0.8f, 0.5f, 0.05f, "a"), ControlButton("rt", "RT", 0.9f, 0.1f, 0.05f, "rt")),
    )
    private val w = 2000f
    private val h = 1000f // unit = 1000 px → stick radius 100 px

    private class Recorder {
        val pads = ArrayList<GamepadState>()
        val touches = ArrayList<String>()
        var haptics = 0
    }

    private fun pad(r: Recorder) = VirtualPad(layout, onPad = { r.pads += it }, onPassthrough = { id, x, y, a -> r.touches += "$id:$a:${"%.2f".format(java.util.Locale.US, x)},${"%.2f".format(java.util.Locale.US, y)}" }, onHaptic = { r.haptics++ })

    @Test
    fun radialDeadZoneZeroesInsideAndRescalesOutside() {
        assertEquals(0f to 0f, StickMath.radialDeadZone(0.1f, 0.1f, 0.2f))
        val (x, y) = StickMath.radialDeadZone(1f, 0f, 0.2f)
        assertEquals(1f, x, 1e-6f)
        assertEquals(0f, y, 1e-6f)
        val (hx, _) = StickMath.radialDeadZone(0.6f, 0f, 0.2f)
        assertEquals(0.5f, hx, 1e-6f) // (0.6-0.2)/(1-0.2)
        val (cx, cy) = StickMath.radialDeadZone(3f, 4f, 0.1f) // clamps magnitude to 1
        assertEquals(0.6f, cx, 1e-5f)
        assertEquals(0.8f, cy, 1e-5f)
    }

    @Test
    fun touchToStickClampsToRadius() {
        val (x, y) = StickMath.touchToStick(300f, 0f, 100f)
        assertEquals(1f, x, 1e-6f)
        assertEquals(0f, y, 1e-6f)
        val (hx, hy) = StickMath.touchToStick(0f, 50f, 100f)
        assertEquals(0f, hx, 1e-6f)
        assertEquals(0.5f, hy, 1e-6f)
    }

    @Test
    fun buttonPressAndReleaseEmitStateWithHaptic() {
        val r = Recorder()
        val p = pad(r)
        p.down(1, 1600f, 500f, w, h)
        assertTrue("a" in r.pads.last().buttons)
        assertEquals(1, r.haptics)
        p.up(1, 1600f, 500f, w, h)
        assertFalse("a" in r.pads.last().buttons)
        assertTrue(r.touches.isEmpty())
    }

    @Test
    fun triggerButtonDrivesAnalogTrigger() {
        val r = Recorder()
        val p = pad(r)
        p.down(3, 1800f, 100f, w, h)
        assertEquals(1f, r.pads.last().rt, 0f)
        assertFalse("rt" in r.pads.last().buttons)
        p.up(3, 1800f, 100f, w, h)
        assertEquals(0f, r.pads.last().rt, 0f)
    }

    @Test
    fun stickAppliesDeadZoneAndKeepsFingerCaptured() {
        val r = Recorder()
        val p = pad(r)
        p.down(2, 400f, 500f, w, h) // dead centre
        assertTrue(r.pads.isEmpty()) // no change from neutral → nothing sent
        p.move(2, 410f, 500f, w, h) // 0.1 < 0.2 dead zone
        assertTrue(r.pads.isEmpty())
        p.move(2, 900f, 500f, w, h) // far outside the stick: still captured, clamped to full right
        assertEquals(1f, r.pads.last().lx, 1e-5f)
        p.move(2, 400f, 600f, w, h) // full down (protocol Y is down-positive)
        assertEquals(1f, r.pads.last().ly, 1e-5f)
        assertEquals(0f, r.pads.last().lx, 1e-5f)
        p.up(2, 400f, 600f, w, h)
        assertEquals(GamepadState(), r.pads.last())
    }

    @Test
    fun emptySpaceIsPassthroughWithNormalizedCoordinates() {
        val r = Recorder()
        val p = pad(r)
        p.down(5, 1000f, 250f, w, h)
        p.move(5, 1100f, 250f, w, h)
        p.up(5, 1100f, 250f, w, h, cancelled = true)
        assertEquals(listOf("5:down:0.50,0.25", "5:move:0.55,0.25", "5:cancel:0.55,0.25"), r.touches)
        assertTrue(r.pads.isEmpty())
    }

    @Test
    fun multiTouchStickPlusButtonAndReleaseAll() {
        val r = Recorder()
        val p = pad(r)
        p.down(1, 400f, 400f, w, h) // stick up
        p.down(2, 1600f, 500f, w, h) // A
        val s = r.pads.last()
        assertEquals(-1f, s.ly, 1e-5f)
        assertTrue("a" in s.buttons)
        p.releaseAll()
        assertEquals(GamepadState(), r.pads.last())
        assertTrue(p.pressed.isEmpty())
    }

    @Test
    fun hitTestPrefersSticksAndMissesEmptySpace() {
        assertEquals("ls", layout.hitTest(420f, 520f, w, h))
        assertEquals("a", layout.hitTest(1600f, 500f, w, h))
        assertNull(layout.hitTest(1000f, 900f, w, h))
        assertEquals(14, ControllerLayout.Default.buttons.size)
    }

    @Test
    fun gamepadJsonCarriesAllSpecButtons() {
        val json = GamepadState(lx = 0.5f, buttons = setOf("a")).toJson(2)
        assertTrue(json.containsKey("axes"))
        assertTrue(json.containsKey("buttons"))
        assertTrue(json.containsKey("deviceId"))
    }

    @Test
    fun differsFromIgnoresNoise() {
        val a = GamepadState(lx = 0.500f)
        assertFalse(a.differsFrom(a.copy(lx = 0.505f)))
        assertTrue(a.differsFrom(a.copy(lx = 0.52f)))
        assertTrue(a.differsFrom(a.withButton("b", true)))
    }
}
