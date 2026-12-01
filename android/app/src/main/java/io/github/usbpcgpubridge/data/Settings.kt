package io.github.usbpcgpubridge.data

import android.content.Context
import androidx.datastore.preferences.core.Preferences
import androidx.datastore.preferences.core.booleanPreferencesKey
import androidx.datastore.preferences.core.edit
import androidx.datastore.preferences.core.floatPreferencesKey
import androidx.datastore.preferences.core.intPreferencesKey
import androidx.datastore.preferences.core.stringPreferencesKey
import androidx.datastore.preferences.preferencesDataStore
import kotlinx.coroutines.flow.Flow
import kotlinx.coroutines.flow.map

private val Context.dataStore by preferencesDataStore("settings")

/** Non-secret preferences only (DataStore). Secrets live in [SecureStore]. */
class SettingsRepository(private val context: Context) {
    private object K {
        val preset = stringPreferencesKey("preset")
        val adaptive = booleanPreferencesKey("adaptive")
        val matchRes = booleanPreferencesKey("match_res")
        val codec = stringPreferencesKey("codec")
        val overlay = booleanPreferencesKey("overlay")
        val overlayDetailed = booleanPreferencesKey("overlay_detailed")
        val orientation = stringPreferencesKey("orientation")
        val mic = booleanPreferencesKey("mic")
        val volume = floatPreferencesKey("volume")
        val touch = stringPreferencesKey("touch")
        val haptics = booleanPreferencesKey("haptics")
        val screenOn = booleanPreferencesKey("screen_on")
        val theme = stringPreferencesKey("theme")
        val onboarding = booleanPreferencesKey("onboarding")
        val diag = booleanPreferencesKey("diag")
        val schema = intPreferencesKey("schema")
    }

    val settings: Flow<AppSettings> = context.dataStore.data.map(::read)

    suspend fun update(transform: (AppSettings) -> AppSettings) {
        context.dataStore.edit { p ->
            val n = transform(read(p))
            p[K.preset] = n.preset.name
            p[K.adaptive] = n.adaptive
            p[K.matchRes] = n.matchDeviceResolution
            p[K.codec] = n.preferredCodec
            p[K.overlay] = n.showOverlay
            p[K.overlayDetailed] = n.overlayDetailed
            p[K.orientation] = n.orientation.name
            p[K.mic] = n.micPassthrough
            p[K.volume] = n.audioVolume
            p[K.touch] = n.touchMode.name
            p[K.haptics] = n.haptics
            p[K.screenOn] = n.keepScreenOn
            p[K.theme] = n.theme.name
            p[K.onboarding] = n.onboardingDone
            p[K.diag] = n.diagnosticsLogging
            p[K.schema] = SCHEMA
        }
    }

    private fun read(p: Preferences): AppSettings {
        val d = AppSettings()
        return AppSettings(
            preset = enumOr(p[K.preset], d.preset),
            adaptive = p[K.adaptive] ?: d.adaptive,
            matchDeviceResolution = p[K.matchRes] ?: d.matchDeviceResolution,
            preferredCodec = p[K.codec] ?: d.preferredCodec,
            showOverlay = p[K.overlay] ?: d.showOverlay,
            overlayDetailed = p[K.overlayDetailed] ?: d.overlayDetailed,
            orientation = enumOr(p[K.orientation], d.orientation),
            micPassthrough = p[K.mic] ?: d.micPassthrough,
            audioVolume = p[K.volume] ?: d.audioVolume,
            touchMode = enumOr(p[K.touch], d.touchMode),
            haptics = p[K.haptics] ?: d.haptics,
            keepScreenOn = p[K.screenOn] ?: d.keepScreenOn,
            theme = enumOr(p[K.theme], d.theme),
            onboardingDone = p[K.onboarding] ?: d.onboardingDone,
            diagnosticsLogging = p[K.diag] ?: d.diagnosticsLogging,
        )
    }

    private inline fun <reified E : Enum<E>> enumOr(v: String?, d: E): E =
        v?.let { runCatching { enumValueOf<E>(it) }.getOrNull() } ?: d

    private companion object { const val SCHEMA = 1 }
}
