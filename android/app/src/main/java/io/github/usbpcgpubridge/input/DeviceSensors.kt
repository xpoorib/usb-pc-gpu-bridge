package io.github.usbpcgpubridge.input

import android.content.Context
import android.content.Intent
import android.content.IntentFilter
import android.hardware.Sensor
import android.hardware.SensorEvent
import android.hardware.SensorEventListener
import android.hardware.SensorManager
import android.os.BatteryManager
import io.github.usbpcgpubridge.protocol.BatteryInfo

/** Gyroscope + accelerometer stream for gyro aiming (only registered while enabled — saves battery). */
class GyroSource(context: Context, private val onSample: (FloatArray, FloatArray) -> Unit) : SensorEventListener {
    private val sm = context.getSystemService(Context.SENSOR_SERVICE) as SensorManager
    private val gyro = sm.getDefaultSensor(Sensor.TYPE_GYROSCOPE)
    private val accel = sm.getDefaultSensor(Sensor.TYPE_ACCELEROMETER)
    private val lastAccel = FloatArray(3)
    val available get() = gyro != null

    fun start() {
        gyro?.let { sm.registerListener(this, it, SensorManager.SENSOR_DELAY_GAME) }
        accel?.let { sm.registerListener(this, it, SensorManager.SENSOR_DELAY_GAME) }
    }

    fun stop() = sm.unregisterListener(this)

    override fun onSensorChanged(e: SensorEvent) {
        when (e.sensor.type) {
            Sensor.TYPE_ACCELEROMETER -> System.arraycopy(e.values, 0, lastAccel, 0, 3)
            Sensor.TYPE_GYROSCOPE -> onSample(lastAccel.copyOf(), e.values.copyOf(3))
        }
    }

    override fun onAccuracyChanged(sensor: Sensor?, accuracy: Int) {}
}

/** Battery level/temperature from the sticky ACTION_BATTERY_CHANGED broadcast (no permission needed). */
object BatteryReader {
    fun read(context: Context): BatteryInfo {
        val i: Intent = context.registerReceiver(null, IntentFilter(Intent.ACTION_BATTERY_CHANGED)) ?: return BatteryInfo()
        val level = i.getIntExtra(BatteryManager.EXTRA_LEVEL, -1)
        val scale = i.getIntExtra(BatteryManager.EXTRA_SCALE, 100)
        val temp = i.getIntExtra(BatteryManager.EXTRA_TEMPERATURE, 0) / 10.0
        val status = i.getIntExtra(BatteryManager.EXTRA_STATUS, -1)
        val charging = status == BatteryManager.BATTERY_STATUS_CHARGING || status == BatteryManager.BATTERY_STATUS_FULL
        return BatteryInfo(if (level >= 0) level.toDouble() / scale else 0.0, temp, charging)
    }
}
