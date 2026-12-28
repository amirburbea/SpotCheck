package app.spotcheck.ui

import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp

private val BannerGreen = Color(0xFF00E676)

/**
 * Tells people near the tripod what the camera is doing, in text they can read from a few steps away.
 * This is a promise: camera images must stay in memory on this phone and never be saved or sent.
 */
@Composable
fun PrivacyBanner(modifier: Modifier = Modifier) {
    Column(
        modifier = modifier
            .fillMaxWidth()
            .padding(horizontal = 16.dp, vertical = 6.dp),
        horizontalAlignment = Alignment.CenterHorizontally,
    ) {
        // Bright green on black so it can be read from a distance.
        Text(
            text = "Motion tracking only",
            color = BannerGreen,
            fontFamily = GoogleSansDisplay,
            fontSize = 24.sp,
            fontWeight = FontWeight.SemiBold,
            textAlign = TextAlign.Center,
        )
        Text(
            text = "No video is recorded or sent",
            color = BannerGreen,
            fontFamily = GoogleSansText,
            fontSize = 17.sp,
            textAlign = TextAlign.Center,
        )
    }
}
