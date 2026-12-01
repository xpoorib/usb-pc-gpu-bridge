package io.github.usbpcgpubridge.transport

import io.github.usbpcgpubridge.protocol.Frame
import io.github.usbpcgpubridge.protocol.FrameReader
import kotlinx.coroutines.channels.Channel
import kotlinx.coroutines.channels.ReceiveChannel
import java.io.BufferedOutputStream
import java.io.IOException
import java.net.InetSocketAddress
import java.net.Socket
import java.util.concurrent.atomic.AtomicBoolean
import java.util.concurrent.atomic.AtomicLong

/** One full-duplex link to the host. */
interface Connection {
    val incoming: ReceiveChannel<Frame>
    val isOpen: Boolean
    /** Total bytes received — used for the USB throughput metric. */
    val bytesReceived: Long
    fun send(frame: Frame)
    fun close()
}

/**
 * TCP over the USB tunnel. A dedicated reader thread pushes frames into an
 * unbounded channel (the session drains it immediately; video back-pressure
 * is handled by the decoder's own drop policy). Writes are synchronized so
 * input/stats/pong frames from different coroutines never interleave.
 */
class SocketConnection private constructor(private val socket: Socket) : Connection {
    private val out = BufferedOutputStream(socket.getOutputStream(), 64 * 1024)
    private val channel = Channel<Frame>(Channel.UNLIMITED)
    private val open = AtomicBoolean(true)
    private val rx = AtomicLong(0)
    override val incoming: ReceiveChannel<Frame> = channel
    override val isOpen get() = open.get()
    override val bytesReceived get() = rx.get()

    private val reader = Thread({ readLoop() }, "bridge-reader").apply {
        priority = Thread.MAX_PRIORITY
        isDaemon = true
    }

    private fun readLoop() {
        var failure: Exception? = null
        try {
            val counting = CountingInputStream(socket.getInputStream()) { rx.addAndGet(it.toLong()) }
            val fr = FrameReader(counting.buffered(256 * 1024))
            while (open.get()) {
                val f = fr.read() ?: break
                channel.trySend(f)
            }
        } catch (_: IOException) {
            // link dropped (cable pulled / host closed): treated as a clean close
        } catch (e: Exception) {
            failure = e // protocol violation: surface it to the session
        }
        if (failure != null) channel.close(failure)
        close()
    }

    init { reader.start() }

    override fun send(frame: Frame) {
        if (!open.get()) throw IOException("connection closed")
        val bytes = frame.encode()
        synchronized(out) {
            out.write(bytes)
            out.flush()
        }
    }

    override fun close() {
        if (!open.compareAndSet(true, false)) return
        channel.close()
        try { socket.close() } catch (_: IOException) {}
    }

    companion object {
        fun connect(host: String, port: Int, timeoutMs: Int = 1500): SocketConnection {
            val s = Socket()
            s.tcpNoDelay = true // latency over packet efficiency
            s.receiveBufferSize = 1 shl 20
            s.sendBufferSize = 256 * 1024
            s.setPerformancePreferences(0, 2, 1)
            s.connect(InetSocketAddress(host, port), timeoutMs)
            return SocketConnection(s)
        }
    }
}

private class CountingInputStream(private val inner: java.io.InputStream, private val onRead: (Int) -> Unit) : java.io.InputStream() {
    override fun read(): Int = inner.read().also { if (it >= 0) onRead(1) }
    override fun read(b: ByteArray, off: Int, len: Int): Int = inner.read(b, off, len).also { if (it > 0) onRead(it) }
    override fun available() = inner.available()
    override fun close() = inner.close()
}
