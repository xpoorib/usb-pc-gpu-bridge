package io.github.usbpcgpubridge.ui

import android.app.Application
import android.view.KeyEvent
import android.view.MotionEvent
import androidx.lifecycle.AndroidViewModel
import androidx.lifecycle.viewModelScope
import io.github.usbpcgpubridge.container
import io.github.usbpcgpubridge.data.AppSettings
import io.github.usbpcgpubridge.data.GameProfile
import io.github.usbpcgpubridge.data.TouchMode
import io.github.usbpcgpubridge.input.ControllerLayout
import io.github.usbpcgpubridge.input.GamepadState
import io.github.usbpcgpubridge.input.GyroSource
import io.github.usbpcgpubridge.input.InputEncoder
import io.github.usbpcgpubridge.input.PhysicalGamepad
import io.github.usbpcgpubridge.media.MicCapture
import io.github.usbpcgpubridge.protocol.GameEntry
import io.github.usbpcgpubridge.session.SessionUiState
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.SharingStarted
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.stateIn
import kotlinx.coroutines.launch
import kotlin.math.abs

class BridgeViewModel(app: Application) : AndroidViewModel(app) {
    private val c = app.container
    val session: StateFlow<SessionUiState> = c.session.state
    val settings: StateFlow<AppSettings> = c.settings
    val settingsLoaded: StateFlow<Boolean> = c.settingsLoaded
    val profiles: StateFlow<List<GameProfile>> = c.profiles.profiles.stateIn(viewModelScope, SharingStarted.WhileSubscribed(5000), emptyList())

    private val _activeProfile = MutableStateFlow<GameProfile?>(null)
    /** Profile of the game currently being played (controls layout, gyro, dead zone). */
    val activeProfile = _activeProfile.asStateFlow()
    private val _layout = MutableStateFlow(ControllerLayout.Default)
    val layout = _layout.asStateFlow()

    private val physical = PhysicalGamepad()
    private val mic = MicCapture(app) { f -> c.session.sendMic(f) }
    private val gyro = GyroSource(app) { a, g -> send { it.gyro(a[0], a[1], a[2], g[0], g[1], g[2]) } }
    private var lastTrackpad: Pair<Float, Float>? = null
    val pairedHost get() = c.secure.pairedHostName
    val hasGyro get() = gyro.available

    private fun send(build: (InputEncoder) -> io.github.usbpcgpubridge.protocol.InputEvent) =
        c.session.sendInput { seq -> build(InputEncoder(seq)) }

    // --- connection
    fun connect() {
        c.pendingProfileConfig = null
        // Stay paused (host encoder idle) until the stream screen is actually visible.
        if (!streamVisible) c.session.pause()
        c.session.start()
    }
    fun disconnect() { stopStreamingExtras(); c.session.stop() }
    fun submitPin(pin: String) = c.session.submitPin(pin)
    fun cancelPairing() = c.session.cancelPairing()
    fun unpair() { c.session.stop(); c.secure.unpair() }

    /** One-click launch: apply the game's profile (if any), then ask the host to start it. */
    fun launch(game: GameEntry?) = viewModelScope.launch {
        val base = c.session.state.value.config ?: c.proposal()
        val profile = c.profiles.resolve(game?.id, base)
        _activeProfile.value = profile
        _layout.value = c.profiles.layout(profile.layoutId)
        if (profile.gameId != GameProfile.DEFAULT_ID && profile.config != base) c.session.requestQuality(profile.config)
        game?.let { c.session.launchGame(it.id) }
    }

    /** Quick quality switch from the in-stream menu, keeping the current orientation/mic. */
    fun requestPreset(p: io.github.usbpcgpubridge.data.Preset) {
        val cur = c.session.state.value.config ?: return
        c.session.requestQuality(p.config.copy(orientation = cur.orientation, micPassthrough = cur.micPassthrough, codec = if (p.config.codec == cur.codec || cur.codec == "h264") cur.codec else p.config.codec))
    }

    fun saveProfile(p: GameProfile) = viewModelScope.launch { c.profiles.save(p) }
    fun deleteProfile(id: String) = viewModelScope.launch { c.profiles.delete(id) }
    fun updateSettings(t: (AppSettings) -> AppSettings) = viewModelScope.launch { c.settingsRepo.update(t) }
    fun setVolume(v: Float) { c.audioPlayer?.setVolume(v); updateSettings { it.copy(audioVolume = v) } }

    // --- stream lifecycle
    fun attachSurface(s: android.view.Surface?) = c.attachSurface(s)

    /** True while the stream screen is in the foreground (hardware input goes to the PC). */
    @Volatile var streamVisible = false
        private set

    fun onStreamVisible() {
        streamVisible = true
        c.session.resume()
        if (_activeProfile.value?.gyroAim == true) gyro.start()
        if (settings.value.micPassthrough) mic.start()
    }

    fun onStreamHidden() {
        streamVisible = false
        stopStreamingExtras()
        c.session.pause()
    }

    private fun stopStreamingExtras() { gyro.stop(); mic.stop(); lastTrackpad = null }

    fun micPermissionGranted() { if (settings.value.micPassthrough) mic.start() }

    // --- input
    fun onVirtualPad(state: GamepadState) = send { it.gamepad(state, deviceId = 0) }

    fun onPassthrough(id: Int, x: Float, y: Float, action: String) {
        if (settings.value.touchMode == TouchMode.TOUCHSCREEN) {
            send { it.touch(id, x, y, action) }
            return
        }
        // Trackpad: relative motion, tap = left click.
        when (action) {
            "down" -> lastTrackpad = x to y
            "move" -> lastTrackpad?.let { (px, py) ->
                val dx = (x - px) * TRACKPAD_GAIN
                val dy = (y - py) * TRACKPAD_GAIN
                if (abs(dx) + abs(dy) > 0.2f) { send { it.mouseRelative(dx, dy) }; lastTrackpad = x to y }
            }
            "up" -> { lastTrackpad = null; send { it.mouseRelative(0f, 0f, buttons = 1) }; send { it.mouseRelative(0f, 0f, buttons = 0) } }
            else -> lastTrackpad = null
        }
    }

    /** Physical controllers and hardware keyboards; returns true if consumed. */
    fun onKeyEvent(e: KeyEvent): Boolean {
        physical.onKey(e)?.let { (slot, st) -> send { it.gamepad(st, slot + 1) }; return true }
        if (e.repeatCount > 0 || e.keyCode == KeyEvent.KEYCODE_BACK || e.keyCode == KeyEvent.KEYCODE_VOLUME_UP || e.keyCode == KeyEvent.KEYCODE_VOLUME_DOWN) return false
        if (e.action != KeyEvent.ACTION_DOWN && e.action != KeyEvent.ACTION_UP) return false
        send { it.key(e.keyCode, e.action == KeyEvent.ACTION_DOWN, e.metaState) }
        return true
    }

    fun onGenericMotion(e: MotionEvent): Boolean {
        physical.onMotion(e)?.let { (slot, st) -> send { it.gamepad(st, slot + 1) }; return true }
        return false
    }

    override fun onCleared() { stopStreamingExtras() }

    companion object { private const val TRACKPAD_GAIN = 1600f }
}
