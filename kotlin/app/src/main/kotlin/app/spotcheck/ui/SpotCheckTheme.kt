package app.spotcheck.ui

import androidx.compose.foundation.isSystemInDarkTheme
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.darkColorScheme
import androidx.compose.material3.lightColorScheme
import androidx.compose.runtime.Composable
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.Immutable
import androidx.compose.runtime.staticCompositionLocalOf
import androidx.compose.ui.graphics.Color

enum class ThemePreference(val label: String) {
    SYSTEM("System"),
    LIGHT("Light"),
    DARK("Dark"),
}

@Immutable
data class SpotCheckColors(
    val isDark: Boolean,
    val background: Color,
    val surface: Color,
    val surfaceElevated: Color,
    val border: Color,
    val text: Color,
    val muted: Color,
    val primaryButton: Color,
    val onPrimaryButton: Color,
    val accent: Color,
    val accentSurface: Color,
    val accentBorder: Color,
    val warn: Color,
    val danger: Color,
)

val LightSpotCheckColors = SpotCheckColors(
    isDark = false,
    background = Color(0xFFF6F8FA),
    surface = Color(0xFFFFFFFF),
    surfaceElevated = Color(0xFFEEF2F6),
    border = Color(0xFFD5DEE8),
    text = Color(0xFF111827),
    muted = Color(0xFF5A6675),
    primaryButton = Color(0xFF1A73E8),
    onPrimaryButton = Color.White,
    accent = Color(0xFF1A73E8),
    accentSurface = Color(0xFFE8F0FE),
    accentBorder = Color(0xFFBBD3FA),
    warn = Color(0xFFB26A00),
    danger = Color(0xFFC62828),
)

val DarkSpotCheckColors = SpotCheckColors(
    isDark = true,
    background = Color(0xFF0A0D10),
    surface = Color(0xFF12171D),
    surfaceElevated = Color(0xFF1A212B),
    border = Color(0xFF263140),
    text = Color(0xFFF2F6FA),
    muted = Color(0xFF94A3B8),
    primaryButton = Color(0xFF2563EB),
    onPrimaryButton = Color.White,
    accent = Color(0xFF60A5FA),
    accentSurface = Color(0xFF142238),
    accentBorder = Color(0xFF26436E),
    warn = Color(0xFFF2C14E),
    danger = Color(0xFFE07A73),
)

val LocalSpotCheckColors = staticCompositionLocalOf { DarkSpotCheckColors }

object SpotCheckPalette {
    val colors: SpotCheckColors
        @Composable get() = LocalSpotCheckColors.current
}

@Composable
fun SpotCheckTheme(
    preference: ThemePreference,
    content: @Composable () -> Unit,
) {
    val useDark = when (preference) {
        ThemePreference.DARK -> true
        ThemePreference.LIGHT -> false
        ThemePreference.SYSTEM -> isSystemInDarkTheme()
    }
    val palette = if (useDark) DarkSpotCheckColors else LightSpotCheckColors
    val m3Scheme = if (useDark) {
        darkColorScheme(
            primary = palette.primaryButton,
            onPrimary = palette.onPrimaryButton,
            background = palette.background,
            surface = palette.surface,
            onBackground = palette.text,
            onSurface = palette.text,
        )
    } else {
        lightColorScheme(
            primary = palette.primaryButton,
            onPrimary = palette.onPrimaryButton,
            background = palette.background,
            surface = palette.surface,
            onBackground = palette.text,
            onSurface = palette.text,
        )
    }

    CompositionLocalProvider(LocalSpotCheckColors provides palette) {
        MaterialTheme(colorScheme = m3Scheme, content = content)
    }
}
