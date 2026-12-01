package io.github.usbpcgpubridge.protocol

import javax.crypto.Mac
import javax.crypto.spec.SecretKeySpec

/** proof = hex(HMAC-SHA256(key = deviceId, message = pin + nonce)) — identical on all three implementations. */
object PairingCrypto {
    fun pinProof(pin: String, nonce: String, deviceId: String): String {
        val mac = Mac.getInstance("HmacSHA256")
        mac.init(SecretKeySpec(deviceId.encodeToByteArray(), "HmacSHA256"))
        return mac.doFinal((pin + nonce).encodeToByteArray()).joinToString("") { "%02x".format(it) }
    }

    fun isValidPin(pin: String) = pin.length == 6 && pin.all { it.isDigit() }
}
