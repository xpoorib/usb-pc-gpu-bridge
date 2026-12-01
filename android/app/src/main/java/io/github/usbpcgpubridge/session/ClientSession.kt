package io.github.usbpcgpubridge.session

import io.github.usbpcgpubridge.protocol.AudioFrame
import io.github.usbpcgpubridge.protocol.Auth
import io.github.usbpcgpubridge.protocol.BatteryInfo
import io.github.usbpcgpubridge.protocol.ClientInfo
import io.github.usbpcgpubridge.protocol.Control
import io.github.usbpcgpubridge.protocol.Disconnect
import io.github.usbpcgpubridge.protocol.ErrorMsg
import io.github.usbpcgpubridge.protocol.Frame
import io.github.usbpcgpubridge.protocol.FrameReassembler
import io.github.usbpcgpubridge.protocol.Hello
import io.github.usbpcgpubridge.protocol.HostInfo
import io.github.usbpcgpubridge.protocol.InputEvent
import io.github.usbpcgpubridge.protocol.MessageType
import io.github.usbpcgpubridge.protocol.PairingCrypto
import io.github.usbpcgpubridge.protocol.Ping
import io.github.usbpcgpubridge.protocol.Pong
import io.github.usbpcgpubridge.protocol.Stats
import io.github.usbpcgpubridge.protocol.StreamConfig
import io.github.usbpcgpubridge.protocol.VideoFrame
import io.github.usbpcgpubridge.protocol.json
import io.github.usbpcgpubridge.protocol.jsonFrame
import io.github.usbpcgpubridge.transport.Connection
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.TimeoutCancellationException
import kotlinx.coroutines.channels.ClosedReceiveChannelException
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import kotlinx.coroutines.withTimeout
import java.util.concurrent.atomic.AtomicInteger

/** Decoder side of the video pipeline (MediaCodec in the app, fakes in tests). */
interface VideoSink {
    /** (Re)configure for a stream; called before the first frame and on resolution/codec changes. */
    fun configure(config: StreamConfig)
    /** Submit a complete access unit. Returns false if the decoder needs a keyframe to recover. */
    fun submit(frame: VideoFrame): Boolean
    val averageDecodeMs: Double
    fun release()
}

interface AudioSink {
    fun configure(config: StreamConfig)
    fun submit(frame: AudioFrame)
    fun release()
}

/** UI callbacks. All are invoked from the session coroutine. */
interface SessionListener {
    fun onPhase(phase: SessionPhase) {}
    /** Ask the user for the 6-digit PIN shown on the PC. */
    suspend fun requestPin(): String
    fun onPaired(deviceToken: String) {}
    fun onHostInfo(info: HostInfo) {}
    fun onConfig(config: StreamConfig) {}
    fun onStats(stats: OverlayStats) {}
    fun onHostError(error: ErrorMsg) {}
}

enum class SessionPhase { CONNECTING, PAIRING, NEGOTIATING, STREAMING, PAUSED, ENDED }

sealed class SessionEnd {
    data class Clean(val reason: String) : SessionEnd()
    /** Link dropped / host gone: the controller should reconnect. */
    data class Lost(val reason: String) : SessionEnd()
    data class Rejected(val reason: String) : SessionEnd()
}

class PairingRejectedException(val reason: String) : Exception("pairing rejected: $reason")

/**
 * Client side of one connection, mirroring tools/src/session.ts
 * clientHandshake/clientNegotiate plus the streaming loop.
 */
class ClientSession(
    private val conn: Connection,
    private val deviceId: String,
    private val appVersion: String,
    private val storedToken: String?,
    private val clientInfo: ClientInfo,
    private val proposal: StreamConfig,
    private val video: VideoSink,
    private val audio: AudioSink?,
    private val listener: SessionListener,
    private val battery: () -> BatteryInfo = { BatteryInfo() },
    private val linkCapacityKbps: Double = 280_000.0,
    private val keepaliveMs: Long = 1000,
    private val maxMissedPings: Int = 2,
    private val now: () -> Long = System::currentTimeMillis,
) {
    private val inputSeq = AtomicInteger(0)
    private val reassembler = FrameReassembler()
    private val stats = StatsTracker(now)
    private var config: StreamConfig = proposal
    @Volatile private var pingsOutstanding = 0
    @Volatile private var rttMs = 0.0
    @Volatile private var hostEncodeMs = 0.0
    @Volatile private var paused = false
    private var awaitingKey = true
    var hostInfo: HostInfo? = null
        private set

    fun nextSeq() = inputSeq.incrementAndGet()

    fun sendInput(ev: InputEvent) { if (!paused) trySend(jsonFrame(MessageType.INPUT_EVENT, ev)) }

    fun sendMic(frame: AudioFrame) { if (config.micPassthrough && !paused) trySend(Frame(MessageType.AUDIO_FRAME, frame.pack())) }

    /** App backgrounded / screen locked: host stops encoding; we keep the link alive. */
    fun pause() { paused = true; trySend(jsonFrame(MessageType.CONTROL, Control("pause"))) }

    fun resume() {
        paused = false
        awaitingKey = true
        stats.resetSequence()
        trySend(jsonFrame(MessageType.CONTROL, Control("resume")))
    }

    fun requestQuality(cfg: StreamConfig) = trySend(jsonFrame(MessageType.CONTROL, Control("quality", quality = cfg)))

    fun launchGame(gameId: String) = trySend(jsonFrame(MessageType.CONTROL, Control("launch", gameId = gameId)))

    fun disconnect(reason: String = "user") {
        trySend(jsonFrame(MessageType.DISCONNECT, Disconnect(reason, reconnect = false)))
        conn.close()
    }

    private fun trySend(f: Frame) { try { conn.send(f) } catch (_: Exception) { } }

    /** Wait for the next frame of one of [types]; answers pings and surfaces errors meanwhile. */
    private suspend fun expect(vararg types: MessageType, timeoutMs: Long = 10_000): Frame = withTimeout(timeoutMs) {
        var result: Frame? = null
        while (result == null) {
            val f = conn.incoming.receive()
            when (f.type) {
                in types -> result = f
                MessageType.DISCONNECT -> throw HostDisconnected(f.json())
                MessageType.ERROR -> listener.onHostError(f.json())
                MessageType.PING -> { val p = f.json<Ping>(); trySend(jsonFrame(MessageType.PONG, Pong(p.t0, p.seq))) }
                else -> Unit
            }
        }
        result!!
    }

    private class HostDisconnected(val info: Disconnect) : Exception(info.reason)

    suspend fun run(): SessionEnd = try {
        listener.onPhase(SessionPhase.CONNECTING)
        handshake()
        negotiate()
        stream()
    } catch (e: PairingRejectedException) {
        SessionEnd.Rejected(e.reason)
    } catch (e: HostDisconnected) {
        if (e.info.reconnect) SessionEnd.Lost(e.info.reason) else SessionEnd.Clean(e.info.reason)
    } catch (e: ClosedReceiveChannelException) {
        SessionEnd.Lost("link-closed")
    } catch (e: TimeoutCancellationException) {
        SessionEnd.Lost("timeout")
    } catch (e: CancellationException) {
        throw e
    } catch (e: Exception) {
        // Protocol violation or I/O failure: drop the link and let the controller retry.
        SessionEnd.Lost(e.message ?: e.javaClass.simpleName)
    } finally {
        listener.onPhase(SessionPhase.ENDED)
        conn.close()
    }

    private suspend fun handshake() {
        conn.send(jsonFrame(MessageType.HELLO, Hello(deviceId, appVersion, 1, pairing = storedToken == null)))
        expect(MessageType.HELLO)
        conn.send(jsonFrame(MessageType.AUTH, Auth(deviceId = deviceId, token = storedToken)))
        val auth = expect(MessageType.AUTH).json<Auth>()

        val matched = auth.deviceToken ?: auth.token
        if (auth.ok == true && matched != null) {
            hostInfo = expect(MessageType.HOST_INFO).json<HostInfo>().also(listener::onHostInfo)
            return
        }
        val nonce = auth.nonce ?: throw PairingRejectedException(auth.reason ?: "no-nonce")
        listener.onPhase(SessionPhase.PAIRING)
        val pin = listener.requestPin()
        conn.send(jsonFrame(MessageType.AUTH, Auth(deviceId = deviceId, pinProof = PairingCrypto.pinProof(pin, nonce, deviceId))))
        val final = expect(MessageType.AUTH, timeoutMs = 30_000).json<Auth>()
        val token = final.deviceToken
        if (final.ok != true || token == null) throw PairingRejectedException(final.reason ?: "unknown")
        listener.onPaired(token)
        hostInfo = expect(MessageType.HOST_INFO).json<HostInfo>().also(listener::onHostInfo)
    }

    private suspend fun negotiate() {
        listener.onPhase(SessionPhase.NEGOTIATING)
        conn.send(jsonFrame(MessageType.CLIENT_INFO, clientInfo))
        conn.send(jsonFrame(MessageType.STREAM_CONFIG, proposal))
        config = expect(MessageType.STREAM_CONFIG).json()
        // The host may re-send STREAM_CONFIG before "start" if its encoder fell
        // back to another codec; always configure from the latest one.
        while (true) {
            val f = expect(MessageType.CONTROL, MessageType.STREAM_CONFIG)
            if (f.type == MessageType.STREAM_CONFIG) { config = f.json(); continue }
            val c = f.json<Control>()
            if (c.action == "start") break
        }
        listener.onConfig(config)
        video.configure(config)
        audio?.configure(config)
    }

    private suspend fun stream(): SessionEnd = coroutineScope {
        listener.onPhase(SessionPhase.STREAMING)
        val keepalive = launch {
            var seq = 0
            while (true) {
                delay(keepaliveMs)
                if (++pingsOutstanding > maxMissedPings) {
                    conn.close() // dead link → incoming closes → Lost → controller reconnects
                    break
                }
                trySend(jsonFrame(MessageType.PING, Ping(now(), ++seq)))
                val res = "${config.width}×${config.height}@${config.fps}"
                if (stats.tick(conn.bytesReceived, video.averageDecodeMs, hostEncodeMs, rttMs, battery(), res, config.codec.uppercase())) {
                    listener.onStats(stats.current)
                    trySend(jsonFrame(MessageType.STATS, stats.toWire(linkCapacityKbps)))
                }
            }
        }
        try {
            for (f in conn.incoming) {
                when (f.type) {
                    MessageType.VIDEO_FRAME -> onVideo(VideoFrame.unpack(f.payload))
                    MessageType.AUDIO_FRAME -> if (!paused) audio?.submit(AudioFrame.unpack(f.payload))
                    MessageType.PING -> { val p = f.json<Ping>(); trySend(jsonFrame(MessageType.PONG, Pong(p.t0, p.seq))) }
                    MessageType.PONG -> { rttMs = (now() - f.json<Pong>().t0).toDouble().coerceAtLeast(0.0); pingsOutstanding = 0 }
                    MessageType.STATS -> hostEncodeMs = f.json<Stats>().encodeMs
                    MessageType.STREAM_CONFIG -> applyConfig(f.json())
                    MessageType.CONTROL -> {
                        val c = f.json<Control>()
                        if (c.action == "quality" && c.quality != null) applyConfig(c.quality)
                        if (c.action == "stop") return@coroutineScope SessionEnd.Clean("host-stop")
                    }
                    MessageType.ERROR -> listener.onHostError(f.json())
                    MessageType.DISCONNECT -> {
                        val d = f.json<Disconnect>()
                        return@coroutineScope if (d.reconnect) SessionEnd.Lost(d.reason) else SessionEnd.Clean(d.reason)
                    }
                    else -> Unit
                }
            }
            SessionEnd.Lost("link-closed")
        } finally {
            keepalive.cancel()
        }
    }

    private fun onVideo(raw: VideoFrame) {
        val frame = reassembler.push(raw) ?: return
        stats.onVideoFrame(frame.frameIndex, frame.data.size)
        if (paused) return
        if (awaitingKey && !frame.keyFrame) return
        awaitingKey = false
        if (!video.submit(frame)) {
            // Decoder fell behind / errored: ask the host for an IDR and resync.
            awaitingKey = true
            trySend(jsonFrame(MessageType.ERROR, ErrorMsg("decoder-reset", "decoder requested keyframe", true)))
        }
    }

    private fun applyConfig(next: StreamConfig) {
        val needsReconfigure = next.width != config.width || next.height != config.height || next.codec != config.codec
        config = next
        listener.onConfig(next)
        if (needsReconfigure) {
            video.configure(next)
            awaitingKey = true
            stats.resetSequence()
        }
    }
}
