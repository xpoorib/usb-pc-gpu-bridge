package io.github.usbpcgpubridge.protocol

import kotlinx.serialization.Serializable
import kotlinx.serialization.encodeToString
import kotlinx.serialization.json.Json
import kotlinx.serialization.json.JsonObject

/** camelCase JSON, unknown keys ignored, nulls omitted — matches the host's ProtocolJson. */
val ProtocolJson = Json {
    ignoreUnknownKeys = true
    explicitNulls = false
    encodeDefaults = true
    coerceInputValues = true
}

inline fun <reified T> jsonFrame(type: MessageType, value: T): Frame =
    Frame(type, ProtocolJson.encodeToString(value).encodeToByteArray())

inline fun <reified T> Frame.json(): T = ProtocolJson.decodeFromString(text)

@Serializable data class Capabilities(val usbTether: Boolean = true, val aoa: Boolean = false)

@Serializable
data class Hello(
    val deviceId: String,
    val appVersion: String = "",
    val protocolVersion: Int = 1,
    val pairing: Boolean = false,
    val capabilities: Capabilities = Capabilities(),
)

@Serializable
data class Auth(
    val deviceId: String = "",
    val token: String? = null,
    val pinProof: String? = null,
    val nonce: String? = null,
    val ok: Boolean? = null,
    val deviceToken: String? = null,
    val reason: String? = null,
)

@Serializable
data class StreamConfig(
    val width: Int = 1920,
    val height: Int = 1080,
    val fps: Int = 60,
    val bitrateKbps: Int = 30000,
    val codec: String = "hevc",
    val audioCodec: String = "opus",
    val audioSampleRate: Int = 48000,
    val audioChannels: Int = 2,
    val micPassthrough: Boolean = false,
    val orientation: String = "landscape",
    val lowLatency: Boolean = true,
    val tenBit: Boolean = false,
    val controllerLayoutId: String = "default-xbox",
)

@Serializable data class GameEntry(val id: String, val name: String, val type: String = "custom")

@Serializable data class GpuInfo(val vendor: String = "", val name: String = "", val encoders: List<String> = emptyList())

@Serializable data class AudioInfo(val sampleRates: List<Int> = emptyList(), val codecs: List<String> = emptyList())

@Serializable data class UsbInfo(val `interface`: String = "", val throughputKbps: Int = 0)

@Serializable
data class HostInfo(
    val hostName: String = "",
    val gpu: GpuInfo = GpuInfo(),
    val encoders: List<String> = emptyList(),
    val audio: AudioInfo = AudioInfo(),
    val maxBitrateKbps: Int = 0,
    val games: List<GameEntry> = emptyList(),
    val usb: UsbInfo = UsbInfo(),
)

@Serializable data class ScreenInfo(val width: Int, val height: Int, val refreshHz: Int, val density: Int)

@Serializable data class SensorInfo(val gyro: Boolean = false, val accel: Boolean = false, val bluetooth: Boolean = false)

@Serializable
data class FeatureInfo(val virtualGamepad: Boolean = true, val peripheralGamepad: Boolean = true, val micPassthrough: Boolean = false)

@Serializable
data class ClientInfo(
    val model: String,
    val androidSdk: Int,
    val screen: ScreenInfo,
    val decoders: List<String>,
    val sensors: SensorInfo = SensorInfo(),
    val audio: AudioInfo = AudioInfo(listOf(48000), listOf("opus")),
    val features: FeatureInfo = FeatureInfo(),
)

@Serializable
data class Control(val action: String, val pin: String? = null, val quality: StreamConfig? = null, val gameId: String? = null)

@Serializable data class InputEvent(val id: String, val ts: Long, val seq: Int, val kind: String, val data: JsonObject)

@Serializable data class InputAck(val id: String, val ok: Boolean)

@Serializable data class Ping(val t0: Long, val seq: Int)

@Serializable data class Pong(val t0: Long, val seq: Int)

@Serializable data class BatteryInfo(val level: Double = 0.0, val tempC: Double = 0.0, val charging: Boolean = false)

@Serializable
data class Stats(
    val side: String,
    val fps: Double = 0.0,
    val encodeMs: Double = 0.0,
    val decodeMs: Double = 0.0,
    val e2eMs: Double = 0.0,
    val bitrateKbps: Double = 0.0,
    val packetLossPct: Double = 0.0,
    val usbThroughputKbps: Double = 0.0,
    val rttMs: Double = 0.0,
    val battery: BatteryInfo = BatteryInfo(),
    val tempWarn: Boolean = false,
)

@Serializable data class ErrorMsg(val code: String, val message: String, val recoverable: Boolean = true)

@Serializable data class Disconnect(val reason: String, val reconnect: Boolean = false)
