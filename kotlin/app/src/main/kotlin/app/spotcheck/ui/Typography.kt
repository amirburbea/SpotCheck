package app.spotcheck.ui

import android.graphics.Typeface
import androidx.compose.ui.text.ExperimentalTextApi
import androidx.compose.ui.text.font.Font
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.font.FontVariation
import androidx.compose.ui.text.font.FontWeight
import app.spotcheck.R

@OptIn(ExperimentalTextApi::class)
val MontserratFont: FontFamily = FontFamily(
    Font(
        resId = R.font.montserrat,
        weight = FontWeight.Medium,
        variationSettings = FontVariation.Settings(FontVariation.weight(500)),
    ),
    Font(
        resId = R.font.montserrat,
        weight = FontWeight.SemiBold,
        variationSettings = FontVariation.Settings(FontVariation.weight(600)),
    ),
    Font(
        resId = R.font.montserrat,
        weight = FontWeight.Bold,
        variationSettings = FontVariation.Settings(FontVariation.weight(700)),
    ),
)

// Display / Branding / H1 / H2 -> Montserrat; Body / UI controls -> native Google Sans Text
val GoogleSansDisplay: FontFamily = MontserratFont

val GoogleSansText: FontFamily = runCatching {
    FontFamily(Typeface.create("google-sans-text", Typeface.NORMAL))
}.getOrDefault(FontFamily.SansSerif)
