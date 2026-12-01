package io.github.usbpcgpubridge.session

import kotlin.math.min
import kotlin.math.pow
import kotlin.math.roundToLong
import kotlin.random.Random

/**
 * Exponential backoff with full jitter (250 ms → 8 s cap, 20 attempts),
 * identical to tools/src/reconnect.ts and the C# ReconnectPolicy.
 */
class ReconnectPolicy(
    private val baseMs: Long = 250,
    private val maxMs: Long = 8000,
    val maxAttempts: Int = 20,
    private val jitter: () -> Double = { Random.nextDouble() },
) {
    var attempt = 0
        private set

    val exhausted get() = attempt >= maxAttempts

    /** Delay before the next attempt, or null when the budget is spent. */
    fun nextDelayMs(): Long? {
        if (attempt >= maxAttempts) return null
        attempt++
        val exp = min(maxMs.toDouble(), baseMs * 2.0.pow(attempt - 1))
        return (exp * jitter()).roundToLong()
    }

    fun reset() { attempt = 0 }
}
