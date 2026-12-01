package io.github.usbpcgpubridge.transport

import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import kotlinx.serialization.Serializable
import kotlinx.serialization.json.Json
import java.net.DatagramPacket
import java.net.DatagramSocket
import java.net.Inet4Address
import java.net.InetSocketAddress
import java.net.NetworkInterface
import java.net.SocketTimeoutException

@Serializable
data class Beacon(val magic: String, val host: String = "", val ip: String, val port: Int)

sealed interface Endpoint {
    val label: String
    data class AdbReverse(val port: Int) : Endpoint { override val label = "USB (ADB tunnel)" }
    data class Tether(val ip: String, val port: Int, val hostName: String) : Endpoint { override val label = "USB tethering" }
}

/**
 * Finds the PC over the cable:
 *  1. ADB reverse tunnel → 127.0.0.1:port (preferred, set up by the PC app).
 *  2. USB tethering → listen for the host's UDP beacon on the rndis/usb
 *     interface only, and accept it only if the sender is on that interface's
 *     subnet (so a beacon on Wi-Fi can never redirect us).
 */
class HostLocator(private val port: Int = DEFAULT_PORT) {
    private val json = Json { ignoreUnknownKeys = true }

    suspend fun connect(): Pair<Connection, Endpoint> = withContext(Dispatchers.IO) {
        try {
            return@withContext SocketConnection.connect("127.0.0.1", port, 800) to Endpoint.AdbReverse(port)
        } catch (_: Exception) { /* no adb reverse — try tethering */ }

        val beacon = listenForBeacon(1500) ?: throw HostNotFoundException()
        SocketConnection.connect(beacon.ip, beacon.port, 1500) to Endpoint.Tether(beacon.ip, beacon.port, beacon.host)
    }

    private fun usbInterfaces(): List<NetworkInterface> =
        NetworkInterface.getNetworkInterfaces()?.toList().orEmpty().filter { nic ->
            nic.isUp && (nic.name.startsWith("rndis") || nic.name.startsWith("usb") || nic.name.startsWith("ncm"))
        }

    fun listenForBeacon(timeoutMs: Int): Beacon? {
        val usb = usbInterfaces()
        if (usb.isEmpty()) return null
        DatagramSocket(null).use { sock ->
            sock.reuseAddress = true
            sock.bind(InetSocketAddress(BEACON_PORT))
            sock.soTimeout = timeoutMs
            val buf = ByteArray(1024)
            val deadline = System.currentTimeMillis() + timeoutMs
            while (System.currentTimeMillis() < deadline) {
                val pkt = DatagramPacket(buf, buf.size)
                try { sock.receive(pkt) } catch (_: SocketTimeoutException) { return null }
                val sender = pkt.address as? Inet4Address ?: continue
                if (!onUsbSubnet(sender, usb)) continue
                val b = runCatching { json.decodeFromString<Beacon>(String(pkt.data, 0, pkt.length)) }.getOrNull() ?: continue
                if (b.magic == "BRG1" && b.ip == sender.hostAddress) return b
            }
        }
        return null
    }

    private fun onUsbSubnet(addr: Inet4Address, nics: List<NetworkInterface>): Boolean = nics.any { nic ->
        nic.interfaceAddresses.any { ia ->
            val local = ia.address as? Inet4Address ?: return@any false
            val prefix = ia.networkPrefixLength.toInt().coerceIn(1, 32)
            val mask = (-1 shl (32 - prefix))
            (toInt(local) and mask) == (toInt(addr) and mask)
        }
    }

    private fun toInt(a: Inet4Address) = a.address.fold(0) { acc, b -> (acc shl 8) or (b.toInt() and 0xFF) }

    companion object {
        const val DEFAULT_PORT = 19090
        const val BEACON_PORT = 19091
    }
}

class HostNotFoundException : Exception("PC not found over USB")
