package io.github.usbpcgpubridge.data

import io.github.usbpcgpubridge.protocol.StreamConfig

// Pure settings model (no Android deps) — persisted by SettingsRepository, unit-tested directly.

enum class Preset(val label: String, val config: StreamConfig) {
    PERFORMANCE("Performance", StreamConfig(1280, 720, 60, 12_000, "h264")),
    BALANCED("Balanced", StreamConfig(1920, 1080, 60, 30_000, "hevc")),
    QUALITY("Quality", StreamConfig(2560, 1440, 60, 60_000, "hevc", lowLatency = false, tenBit = true)),
}

enum class ThemeMode { SYSTEM, DARK, LIGHT }

enum class OrientationMode { AUTO, LANDSCAPE, PORTRAIT }

data class AppSettings(
    val preset: Preset = Preset.BALANCED,
    val adaptive: Boolean = true,
    val matchDeviceResolution: Boolean = true,
    val preferredCodec: String = "auto",
    val showOverlay: Boolean = true,
    val overlayDetailed: Boolean = false,
    val orientation: OrientationMode = OrientationMode.LANDSCAPE,
    val micPassthrough: Boolean = false,
    val audioVolume: Float = 1f,
    val touchMode: TouchMode = TouchMode.TOUCHSCREEN,
    val haptics: Boolean = true,
    val keepScreenOn: Boolean = true,
    val theme: ThemeMode = ThemeMode.DARK,
    val onboardingDone: Boolean = false,
    val diagnosticsLogging: Boolean = false,
)

/** How touches outside the virtual controller reach the PC. */
enum class TouchMode { TOUCHSCREEN, TRACKPAD }

/**
 * Builds the STREAM_CONFIG proposal from the preset, optionally capped to the
 * panel resolution (no point encoding 1440p for a 1080p screen), with the codec
 * chosen from what this device decodes in hardware. The host has the final say
 * (StreamNegotiator) but a good proposal avoids a renegotiation round-trip.
 */
fun proposalFor(s: AppSettings, screenW: Int, screenH: Int, refreshHz: Int, decoders: List<String>): StreamConfig {
    var cfg = s.preset.config
    val shortSide = minOf(screenW, screenH)
    if (s.matchDeviceResolution && shortSide in 1 until cfg.height) {
        val h = shortSide and 1.inv()
        val w = ((h.toLong() * cfg.width / cfg.height).toInt()) and 1.inv()
        cfg = cfg.copy(width = w, height = h)
    }
    val codec = when {
        s.preferredCodec != "auto" && s.preferredCodec in decoders -> s.preferredCodec
        cfg.codec in decoders -> cfg.codec
        "hevc" in decoders -> "hevc"
        else -> "h264"
    }
    // 60 fps target; drop to the panel rate on the rare <60 Hz display.
    val fps = if (refreshHz in 1 until cfg.fps) refreshHz else cfg.fps
    return cfg.copy(
        codec = codec,
        fps = fps,
        tenBit = cfg.tenBit && codec != "h264",
        micPassthrough = s.micPassthrough,
        orientation = if (s.orientation == OrientationMode.PORTRAIT) "portrait" else "landscape",
    )
}
