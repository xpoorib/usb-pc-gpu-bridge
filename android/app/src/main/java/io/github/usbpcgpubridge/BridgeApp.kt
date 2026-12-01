package io.github.usbpcgpubridge

import android.app.Application
import android.content.Context
import android.content.pm.PackageManager
import android.hardware.Sensor
import android.hardware.SensorManager
import android.os.Build
import android.view.Surface
import android.view.WindowManager
import io.github.usbpcgpubridge.data.AppSettings
import io.github.usbpcgpubridge.data.BridgeDatabase
import io.github.usbpcgpubridge.data.ProfileRepository
import io.github.usbpcgpubridge.data.SecureStore
import io.github.usbpcgpubridge.data.SettingsRepository
import io.github.usbpcgpubridge.data.proposalFor
import io.github.usbpcgpubridge.input.BatteryReader
import io.github.usbpcgpubridge.media.AudioPlayer
import io.github.usbpcgpubridge.media.VideoDecoder
import io.github.usbpcgpubridge.protocol.AudioInfo
import io.github.usbpcgpubridge.protocol.BatteryInfo
import io.github.usbpcgpubridge.protocol.ClientInfo
import io.github.usbpcgpubridge.protocol.FeatureInfo
import io.github.usbpcgpubridge.protocol.ScreenInfo
import io.github.usbpcgpubridge.protocol.SensorInfo
import io.github.usbpcgpubridge.protocol.StreamConfig
import io.github.usbpcgpubridge.session.AudioSink
import io.github.usbpcgpubridge.session.SessionController
import io.github.usbpcgpubridge.session.SessionEnvironment
import io.github.usbpcgpubridge.session.VideoSink
import io.github.usbpcgpubridge.transport.Connection
import io.github.usbpcgpubridge.transport.Endpoint
import io.github.usbpcgpubridge.transport.HostLocator
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.flow.SharingStarted
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.map
import kotlinx.coroutines.flow.stateIn

class BridgeApp : Application() {
    lateinit var container: AppContainer
        private set

    override fun onCreate() {
        super.onCreate()
        container = AppContainer(this)
    }
}

val Context.container: AppContainer get() = (applicationContext as BridgeApp).container

/** Manual dependency graph — small enough that a DI framework would be overhead. */
class AppContainer(private val app: Application) : SessionEnvironment {
    val scope = CoroutineScope(SupervisorJob() + Dispatchers.Default)
    val secure by lazy { SecureStore(app) }
    val settingsRepo = SettingsRepository(app)
    val settings: StateFlow<AppSettings> = settingsRepo.settings.stateIn(scope, SharingStarted.Eagerly, AppSettings())
    /** False until DataStore has delivered the persisted settings (avoids flashing onboarding). */
    val settingsLoaded: StateFlow<Boolean> = settingsRepo.settings.map { true }.stateIn(scope, SharingStarted.Eagerly, false)
    private val db by lazy { BridgeDatabase.create(app) }
    val profiles by lazy { ProfileRepository(db.profiles()) }
    val session = SessionController(scope, this)

    /** Per-launch override chosen from a game profile; cleared on manual connect. */
    @Volatile var pendingProfileConfig: StreamConfig? = null

    // --- video surface plumbing: decoders come and go per session, the Surface per screen.
    @Volatile private var surface: Surface? = null
    @Volatile private var decoder: VideoDecoder? = null
    @Volatile var audioPlayer: AudioPlayer? = null
        private set

    fun attachSurface(s: Surface?) { surface = s; decoder?.attachSurface(s) }

    // --- SessionEnvironment
    override val deviceId get() = secure.deviceId
    override val appVersion: String = BuildConfig.VERSION_NAME
    override var token: String?
        get() = secure.token
        set(v) { secure.token = v }

    override fun onPairedHost(name: String) { secure.pairedHostName = name }

    override suspend fun connect(): Pair<Connection, Endpoint> = HostLocator().connect()

    override fun videoSink(): VideoSink = VideoDecoder().also { it.attachSurface(surface); decoder = it }

    override fun audioSink(): AudioSink = AudioPlayer().also { it.setVolume(settings.value.audioVolume); audioPlayer = it }

    override fun battery(): BatteryInfo = BatteryReader.read(app)

    override fun clientInfo(): ClientInfo {
        val (w, h, hz, dpi) = displayInfo()
        val sm = app.getSystemService(Context.SENSOR_SERVICE) as SensorManager
        return ClientInfo(
            model = Build.MODEL.take(40), // model only — no serials / identifiers
            androidSdk = Build.VERSION.SDK_INT,
            screen = ScreenInfo(w, h, hz, dpi),
            decoders = VideoDecoder.supportedCodecs(),
            sensors = SensorInfo(
                gyro = sm.getDefaultSensor(Sensor.TYPE_GYROSCOPE) != null,
                accel = sm.getDefaultSensor(Sensor.TYPE_ACCELEROMETER) != null,
                bluetooth = app.packageManager.hasSystemFeature(PackageManager.FEATURE_BLUETOOTH),
            ),
            audio = AudioInfo(listOf(48_000), listOf("opus", "pcm")),
            features = FeatureInfo(micPassthrough = settings.value.micPassthrough),
        )
    }

    override fun proposal(): StreamConfig {
        val s = settings.value
        pendingProfileConfig?.let { return it.copy(micPassthrough = s.micPassthrough) }
        val (w, h, hz, _) = displayInfo()
        return proposalFor(s, w, h, hz, VideoDecoder.supportedCodecs())
    }

    private fun displayInfo(): List<Int> {
        val wm = app.getSystemService(Context.WINDOW_SERVICE) as WindowManager
        val (w, h) = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R) {
            wm.maximumWindowMetrics.bounds.let { it.width() to it.height() }
        } else {
            @Suppress("DEPRECATION")
            android.util.DisplayMetrics().also { wm.defaultDisplay.getRealMetrics(it) }.let { it.widthPixels to it.heightPixels }
        }
        @Suppress("DEPRECATION")
        val hz = wm.defaultDisplay.refreshRate.toInt()
        return listOf(maxOf(w, h), minOf(w, h), hz, app.resources.displayMetrics.densityDpi)
    }
}
