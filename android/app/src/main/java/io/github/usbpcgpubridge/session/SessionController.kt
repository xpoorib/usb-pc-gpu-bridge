package io.github.usbpcgpubridge.session

import io.github.usbpcgpubridge.protocol.AudioFrame
import io.github.usbpcgpubridge.protocol.BatteryInfo
import io.github.usbpcgpubridge.protocol.ClientInfo
import io.github.usbpcgpubridge.protocol.ErrorMsg
import io.github.usbpcgpubridge.protocol.HostInfo
import io.github.usbpcgpubridge.protocol.InputEvent
import io.github.usbpcgpubridge.protocol.StreamConfig
import io.github.usbpcgpubridge.transport.Connection
import io.github.usbpcgpubridge.transport.Endpoint
import io.github.usbpcgpubridge.transport.HostNotFoundException
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Job
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.update
import kotlinx.coroutines.launch

/** High-level link status shown throughout the UI. */
sealed interface LinkStatus {
    data object Idle : LinkStatus
    data object Searching : LinkStatus
    data class Phase(val phase: SessionPhase) : LinkStatus
    data class Reconnecting(val attempt: Int, val maxAttempts: Int, val inMs: Long, val reason: String) : LinkStatus
    data class Failed(val reason: String, val hint: TroubleshootHint) : LinkStatus
}

/** Maps failure reasons onto troubleshooting guidance (see ui/screens/TroubleshootScreen). */
enum class TroubleshootHint { NO_HOST, PAIRING_REJECTED, HOST_ENDED, LINK_LOST, DECODER }

data class SessionUiState(
    val status: LinkStatus = LinkStatus.Idle,
    val endpoint: String? = null,
    val hostInfo: HostInfo? = null,
    val config: StreamConfig? = null,
    val stats: OverlayStats = OverlayStats(),
    val lastHostError: ErrorMsg? = null,
    val pinRequested: Boolean = false,
    val pairedHost: String? = null,
)

/** Everything the controller needs from the platform, injectable for tests. */
interface SessionEnvironment {
    val deviceId: String
    val appVersion: String
    var token: String?
    fun clientInfo(): ClientInfo
    fun proposal(): StreamConfig
    fun battery(): BatteryInfo
    suspend fun connect(): Pair<Connection, Endpoint>
    fun videoSink(): VideoSink
    fun audioSink(): AudioSink?
    fun onPairedHost(name: String) {}
}

/**
 * Owns the connect → session → reconnect loop. A dropped link (cable wiggle,
 * host restart, adb server restart) is retried with [ReconnectPolicy]; a clean
 * user/host stop or a pairing rejection ends the loop.
 */
class SessionController(
    private val scope: CoroutineScope,
    private val env: SessionEnvironment,
    private val policyFactory: () -> ReconnectPolicy = { ReconnectPolicy() },
) {
    private val _state = MutableStateFlow(SessionUiState())
    val state: StateFlow<SessionUiState> = _state.asStateFlow()

    @Volatile private var session: ClientSession? = null
    private var loop: Job? = null
    private var pin: CompletableDeferred<String>? = null
    @Volatile private var wantPaused = false

    val isRunning get() = loop?.isActive == true

    fun start() {
        if (isRunning) return
        loop = scope.launch { runLoop() }
    }

    fun stop(reason: String = "user") {
        session?.disconnect(reason)
        loop?.cancel()
        loop = null
        pin?.cancel()
        _state.update { it.copy(status = LinkStatus.Idle, pinRequested = false, stats = OverlayStats()) }
    }

    fun submitPin(value: String) { pin?.complete(value) }
    fun cancelPairing() { pin?.cancel(); stop("pair-cancel") }

    fun sendInput(build: (nextSeq: () -> Int) -> InputEvent) {
        val s = session ?: return
        s.sendInput(build(s::nextSeq))
    }

    fun sendMic(frame: AudioFrame) { session?.sendMic(frame) }
    fun requestQuality(cfg: StreamConfig) { session?.requestQuality(cfg) }
    fun launchGame(gameId: String) { session?.launchGame(gameId) }

    /** Backgrounded / screen off / leaving the stream screen. */
    fun pause() { wantPaused = true; session?.pause(); setPhaseIfStreaming(SessionPhase.PAUSED) }
    fun resume() { wantPaused = false; session?.resume(); setPhaseIfStreaming(SessionPhase.STREAMING) }

    private fun setPhaseIfStreaming(p: SessionPhase) = _state.update {
        val cur = (it.status as? LinkStatus.Phase)?.phase
        if (cur == SessionPhase.STREAMING || cur == SessionPhase.PAUSED) it.copy(status = LinkStatus.Phase(p)) else it
    }

    private suspend fun runLoop() {
        val policy = policyFactory()
        while (true) {
            _state.update { it.copy(status = LinkStatus.Searching) }
            val end: SessionEnd = try {
                val (conn, endpoint) = env.connect()
                _state.update { it.copy(endpoint = endpoint.label) }
                runSession(conn, onStreaming = { policy.reset() })
            } catch (e: CancellationException) {
                throw e
            } catch (e: HostNotFoundException) {
                SessionEnd.Lost("no-host")
            } catch (e: Exception) {
                SessionEnd.Lost(e.message ?: "connect-failed")
            }
            session = null

            when (end) {
                is SessionEnd.Clean -> {
                    _state.update { it.copy(status = LinkStatus.Failed(end.reason, TroubleshootHint.HOST_ENDED)) }
                    return
                }
                is SessionEnd.Rejected -> {
                    if (end.reason == "revoked" || end.reason == "bad-token") env.token = null
                    _state.update { it.copy(status = LinkStatus.Failed(end.reason, TroubleshootHint.PAIRING_REJECTED), pinRequested = false) }
                    return
                }
                is SessionEnd.Lost -> {
                    val delayMs = policy.nextDelayMs()
                    if (delayMs == null) {
                        val hint = if (end.reason == "no-host") TroubleshootHint.NO_HOST else TroubleshootHint.LINK_LOST
                        _state.update { it.copy(status = LinkStatus.Failed(end.reason, hint)) }
                        return
                    }
                    _state.update { it.copy(status = LinkStatus.Reconnecting(policy.attempt, policy.maxAttempts, delayMs, end.reason)) }
                    delay(delayMs)
                }
            }
        }
    }

    private suspend fun runSession(conn: Connection, onStreaming: () -> Unit): SessionEnd {
        val video = env.videoSink()
        val audio = env.audioSink()
        val s = ClientSession(
            conn = conn,
            deviceId = env.deviceId,
            appVersion = env.appVersion,
            storedToken = env.token,
            clientInfo = env.clientInfo(),
            proposal = env.proposal(),
            video = video,
            audio = audio,
            battery = env::battery,
            listener = object : SessionListener {
                override fun onPhase(phase: SessionPhase) {
                    if (phase == SessionPhase.STREAMING) {
                        onStreaming()
                        if (wantPaused) session?.pause()
                    }
                    val shown = if (phase == SessionPhase.STREAMING && wantPaused) SessionPhase.PAUSED else phase
                    if (phase != SessionPhase.ENDED) _state.update { it.copy(status = LinkStatus.Phase(shown), pinRequested = phase == SessionPhase.PAIRING && it.pinRequested) }
                }
                override suspend fun requestPin(): String {
                    val d = CompletableDeferred<String>()
                    pin = d
                    _state.update { it.copy(pinRequested = true) }
                    return try { d.await() } finally { _state.update { it.copy(pinRequested = false) } }
                }
                override fun onPaired(deviceToken: String) { env.token = deviceToken }
                override fun onHostInfo(info: HostInfo) {
                    env.onPairedHost(info.hostName)
                    _state.update { it.copy(hostInfo = info, pairedHost = info.hostName) }
                }
                override fun onConfig(config: StreamConfig) = _state.update { it.copy(config = config) }
                override fun onStats(stats: OverlayStats) = _state.update { it.copy(stats = stats) }
                override fun onHostError(error: ErrorMsg) = _state.update { it.copy(lastHostError = error) }
            },
        )
        session = s
        return try {
            s.run()
        } finally {
            video.release()
            audio?.release()
        }
    }
}
