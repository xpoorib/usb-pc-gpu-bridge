package io.github.usbpcgpubridge.data

import android.content.Context
import android.content.SharedPreferences
import android.util.Log
import androidx.security.crypto.EncryptedSharedPreferences
import androidx.security.crypto.MasterKey
import java.security.SecureRandom

/**
 * Device identity and pairing token, encrypted at rest with an AES-256 key
 * held in the Android Keystore (EncryptedSharedPreferences). Never logged.
 * Excluded from cloud backup via res/xml/backup_rules.xml so a restored
 * device must re-pair instead of impersonating the old one.
 */
class SecureStore(context: Context) {
    private val prefs: SharedPreferences = open(context)

    /** Stable random id; deliberately not derived from hardware ids (no PII). */
    val deviceId: String
        get() = prefs.getString(KEY_DEVICE_ID, null) ?: synchronized(this) {
            prefs.getString(KEY_DEVICE_ID, null) ?: ("android-" + randomHex(8)).also {
                prefs.edit().putString(KEY_DEVICE_ID, it).apply()
            }
        }

    var token: String?
        get() = prefs.getString(KEY_TOKEN, null)
        set(v) { prefs.edit().apply { if (v == null) remove(KEY_TOKEN) else putString(KEY_TOKEN, v) }.apply() }

    var pairedHostName: String?
        get() = prefs.getString(KEY_HOST, null)
        set(v) { prefs.edit().putString(KEY_HOST, v).apply() }

    /** Forget pairing (e.g. host revoked us); device id is kept. */
    fun unpair() { prefs.edit().remove(KEY_TOKEN).remove(KEY_HOST).apply() }

    companion object {
        private const val FILE = "secure_identity"
        private const val KEY_DEVICE_ID = "device_id"
        private const val KEY_TOKEN = "device_token"
        private const val KEY_HOST = "paired_host"

        private fun open(context: Context): SharedPreferences {
            fun create(): SharedPreferences {
                val key = MasterKey.Builder(context).setKeyScheme(MasterKey.KeyScheme.AES256_GCM).build()
                return EncryptedSharedPreferences.create(
                    context, FILE, key,
                    EncryptedSharedPreferences.PrefKeyEncryptionScheme.AES256_SIV,
                    EncryptedSharedPreferences.PrefValueEncryptionScheme.AES256_GCM,
                )
            }
            return try {
                create()
            } catch (e: Exception) {
                // Keystore key lost (e.g. lock-screen reset): the ciphertext is unrecoverable.
                // Wipe and start fresh — the user just re-pairs. Never fall back to plaintext.
                Log.w("SecureStore", "encrypted store unreadable; resetting identity")
                context.deleteSharedPreferences(FILE)
                create()
            }
        }

        fun randomHex(bytes: Int): String {
            val b = ByteArray(bytes).also { SecureRandom().nextBytes(it) }
            return b.joinToString("") { "%02x".format(it) }
        }
    }
}
