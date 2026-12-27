package app.spotcheck.ui

import android.graphics.Typeface
import androidx.compose.ui.text.font.FontFamily

val GoogleSansText: FontFamily = runCatching {
    FontFamily(Typeface.create("google-sans-text", Typeface.NORMAL))
}.getOrDefault(FontFamily.SansSerif)

val GoogleSansDisplay: FontFamily = runCatching {
    FontFamily(Typeface.create("google-sans", Typeface.NORMAL))
}.getOrDefault(FontFamily.SansSerif)
