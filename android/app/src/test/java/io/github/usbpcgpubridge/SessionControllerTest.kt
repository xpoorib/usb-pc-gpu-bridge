package io.github.usbpcgpubridge

import io.github.usbpcgpubridge.protocol.BatteryInfo
import io.github.usbpcgpubridge.protocol.ClientInfo
import io.github.usbpcgpubridge.protocol.Disconnect
import io.github.usbpcgpubridge.protocol.ErrorMsg
import io.github.usbpcgpubridge.protocol.Frame
import io.github.usbpcgpubridge.protocol.MessageType
import io.github.usbpcgpubridge.protocol.ScreenInfo
import io.github.usbpcgpubridge.protocol.StreamConfig
import io.github.usbpcgpubridge.protocol.VideoFrame
import io.github.usbpcgpubridge.protocol.jsonFrame
import io.github.usbpcgpubridge.session.AudioSink
import io.github.usbpcgpubridge.session.LinkStatus
import io.github.usbpcgpubridge.session.ReconnectPolicy
import io.github.usbpcgpubridge.session.SessionController
import io.github.usbpcgpubridge.session.SessionEnvironment
import io.github.usbpcgpubridge.session.TroubleshootHint
import io.github.usbpcgpubridge.session.VideoSink
import io.github.usbpcgpubridge.transport.Connection
import io.github.usbpcgpubridge.transport.Endpoint
import io.github.usbpcgpubridge.transport.HostNotFoundException
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import kotlinx.coroutines.channels.Channel
import kotlinx.coroutines.channels.ReceiveChannel
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.runBlocking
import kotlinx.coroutines.withTimeout
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test
import java.util.concurrent.atomic.AtomicInteger

class SessionControllerTest {
    private class NoHostEnv : SessionEnvironment {
        val attempts = AtomicInteger()
        override val deviceId = "android-test"
        override val appVersion = "test"
        override var token: String? = null
        override fun clientInfo() = ClientInfo("test", 34, ScreenInfo(1920, 1080, 60, 420), listOf("h264"))
        override fun proposal() = StreamConfig()
        override fun battery() = BatteryInfo()
        override suspend fun connect(): Pair<Connection, Endpoint> { attempts.incrementAndGet(); throw HostNotFoundException() }
        override fun videoSink(): VideoSink = error("unused")
        override fun audioSink(): AudioSink? = null
    }

    @Test
    fun retriesWithBackoffThenFailsWithNoHostHint() = runBlocking {
        val env = NoHostEnv()
        val scope = CoroutineScope(SupervisorJob() + Dispatchers.Default)
        val c = SessionController(scope, env) { ReconnectPolicy(baseMs = 1, maxMs = 4, maxAttempts = 3, jitter = { 1.0 }) }
        c.start()
        val failed = withTimeout(5_000) { c.state.first { it.status is LinkStatus.Failed } }.status as LinkStatus.Failed
        assertEquals("no-host", failed.reason)
        assertEquals(TroubleshootHint.NO_HOST, failed.hint)
        assertEquals(4, env.attempts.get()) // first try + 3 retries
        scope.cancel()
    }

    /** A host that is still holding a stale session: answers every connection with busy + reconnect:true. */
    private class BusyHostEnv : SessionEnvironment {
        val attempts = AtomicInteger()
        override val deviceId = "android-test"
        override val appVersion = "test"
        override var token: String? = "tok"
        override fun clientInfo() = ClientInfo("test", 34, ScreenInfo(1920, 1080, 60, 420), listOf("h264"))
        override fun proposal() = StreamConfig()
        override fun battery() = BatteryInfo()
        override suspend fun connect(): Pair<Connection, Endpoint> {
            attempts.incrementAndGet()
            val ch = Channel<Frame>(Channel.UNLIMITED)
            ch.trySend(jsonFrame(MessageType.ERROR, ErrorMsg("busy", "Another device is already streaming.", true)))
            ch.trySend(jsonFrame(MessageType.DISCONNECT, Disconnect("busy", reconnect = true)))
            val conn = object : Connection {
                override val incoming: ReceiveChannel<Frame> = ch
                override val isOpen get() = !ch.isClosedForReceive
                override val bytesReceived = 0L
                override fun send(frame: Frame) {}
                override fun close() { ch.close() }
            }
            return conn to Endpoint.AdbReverse(19090)
        }
        override fun videoSink(): VideoSink = object : VideoSink {
            override fun configure(config: StreamConfig) {}
            override fun submit(frame: VideoFrame) = true
            override val averageDecodeMs = 0.0
            override fun release() {}
        }
        override fun audioSink(): AudioSink? = null
    }

    @Test
    fun busyHostIsRetriedNotTreatedAsCleanDisconnect() = runBlocking {
        val env = BusyHostEnv()
        val scope = CoroutineScope(SupervisorJob() + Dispatchers.Default)
        val c = SessionController(scope, env) { ReconnectPolicy(baseMs = 1, maxMs = 2, maxAttempts = 2, jitter = { 1.0 }) }
        c.start()
        val failed = withTimeout(5_000) { c.state.first { it.status is LinkStatus.Failed } }.status as LinkStatus.Failed
        assertEquals("busy", failed.reason)
        assertEquals(3, env.attempts.get()) // retried, i.e. not a terminal Clean end
        assertEquals("tok", env.token) // busy must not wipe pairing
        scope.cancel()
    }

    @Test
    fun stopReturnsToIdleAndCanRestart() = runBlocking {
        val env = NoHostEnv()
        val scope = CoroutineScope(SupervisorJob() + Dispatchers.Default)
        val c = SessionController(scope, env) { ReconnectPolicy(baseMs = 10_000, maxAttempts = 5, jitter = { 1.0 }) }
        c.start()
        withTimeout(5_000) { c.state.first { it.status is LinkStatus.Reconnecting } }
        c.stop()
        assertEquals(LinkStatus.Idle, c.state.value.status)
        assertTrue(!c.isRunning)
        c.start()
        assertTrue(c.isRunning)
        scope.cancel()
    }
}
