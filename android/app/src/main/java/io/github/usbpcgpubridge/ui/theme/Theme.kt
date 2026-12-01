package io.github.usbpcgpubridge.ui.theme

import android.os.Build
import androidx.compose.foundation.isSystemInDarkTheme
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Shapes
import androidx.compose.material3.darkColorScheme
import androidx.compose.material3.dynamicDarkColorScheme
import androidx.compose.material3.dynamicLightColorScheme
import androidx.compose.material3.lightColorScheme
import androidx.compose.runtime.Composable
import androidx.compose.runtime.Immutable
import androidx.compose.runtime.staticCompositionLocalOf
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.unit.dp
import io.github.usbpcgpubridge.data.ThemeMode

// Brand: electric green on near-black — high contrast, readable over game video.
private val Green = Color(0xFF3DDC84)
private val GreenDim = Color(0xFF00A35A)
private val Cyan = Color(0xFF4FC3F7)
private val Amber = Color(0xFFFFB74D)
private val Red = Color(0xFFFF5370)

private val Dark = darkColorScheme(
    primary = Green, onPrimary = Color(0xFF00210F), primaryContainer = Color(0xFF00522B), onPrimaryContainer = Color(0xFF9DF7BC),
    secondary = Cyan, onSecondary = Color(0xFF00222F), secondaryContainer = Color(0xFF004D66), onSecondaryContainer = Color(0xFFC2E8FF),
    tertiary = Amber, onTertiary = Color(0xFF2E1500),
    error = Red, onError = Color(0xFF3B0011),
    background = Color(0xFF0B0F0D), onBackground = Color(0xFFE2E3DF),
    surface = Color(0xFF0B0F0D), onSurface = Color(0xFFE2E3DF),
    surfaceVariant = Color(0xFF1E2621), onSurfaceVariant = Color(0xFFBFC9C0),
    surfaceContainerLowest = Color(0xFF070A08), surfaceContainerLow = Color(0xFF121714),
    surfaceContainer = Color(0xFF161C18), surfaceContainerHigh = Color(0xFF1D2420), surfaceContainerHighest = Color(0xFF262E29),
    outline = Color(0xFF89938A), outlineVariant = Color(0xFF3F4941),
)

private val Light = lightColorScheme(
    primary = GreenDim, onPrimary = Color.White, primaryContainer = Color(0xFF9DF7BC), onPrimaryContainer = Color(0xFF00210F),
    secondary = Color(0xFF00658A), tertiary = Color(0xFF8A5100), error = Color(0xFFBA1A1A),
)

/** Semantic status colours used by pills, overlay and health indicators. */
@Immutable
data class StatusColors(val good: Color, val warn: Color, val bad: Color, val info: Color)

val LocalStatusColors = staticCompositionLocalOf { StatusColors(Green, Amber, Red, Cyan) }

@Composable
fun BridgeTheme(mode: ThemeMode = ThemeMode.DARK, dynamicColor: Boolean = false, content: @Composable () -> Unit) {
    val dark = when (mode) {
        ThemeMode.DARK -> true
        ThemeMode.LIGHT -> false
        ThemeMode.SYSTEM -> isSystemInDarkTheme()
    }
    val ctx = LocalContext.current
    val scheme = when {
        dynamicColor && Build.VERSION.SDK_INT >= Build.VERSION_CODES.S -> if (dark) dynamicDarkColorScheme(ctx) else dynamicLightColorScheme(ctx)
        dark -> Dark
        else -> Light
    }
    MaterialTheme(
        colorScheme = scheme,
        shapes = Shapes(
            small = RoundedCornerShape(10.dp),
            medium = RoundedCornerShape(16.dp),
            large = RoundedCornerShape(24.dp),
        ),
        content = content,
    )
}
