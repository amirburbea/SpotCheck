package app.spotcheck.ui

import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.navigationBarsPadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.statusBarsPadding
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.Card
import androidx.compose.material3.CardDefaults
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import app.spotcheck.AppMode

@Composable
fun ModePickerScreen(
    onSelectMode: (AppMode) -> Unit,
) {
    Column(
        modifier = Modifier
            .fillMaxSize()
            .background(Color.Black)
            .statusBarsPadding()
            .navigationBarsPadding()
            .padding(24.dp),
        verticalArrangement = Arrangement.Center,
        horizontalAlignment = Alignment.CenterHorizontally,
    ) {
        Text(
            text = "SpotCheck",
            color = Color.White,
            fontFamily = GoogleSansDisplay,
            fontSize = 32.sp,
            fontWeight = FontWeight.SemiBold,
        )
        Text(
            text = "Choose how this phone will be used. You can switch anytime from the menu.",
            color = Color(0xFF9E9E9E),
            fontFamily = GoogleSansText,
            fontSize = 14.sp,
            modifier = Modifier.padding(top = 8.dp, bottom = 28.dp),
        )

        ModeCard(
            title = "Spotter Mode",
            subtitle = "Primary phone · Wireframe HUD, Rear Display Mode, Brain connection, headphone cues, and BTLE hub.",
            accent = Color(0xFF00E676),
            onClick = { onSelectMode(AppMode.SPOTTER) },
        )

        Spacer(modifier = Modifier.height(16.dp))

        ModeCard(
            title = "Companion Mode",
            subtitle = "Extra camera · Silent OLED-black BTLE sensor for a second angle. No sign-in or Wi-Fi required.",
            accent = Color(0xFF00E5FF),
            onClick = { onSelectMode(AppMode.COMPANION) },
        )
    }
}

@Composable
private fun ModeCard(
    title: String,
    subtitle: String,
    accent: Color,
    onClick: () -> Unit,
) {
    Card(
        modifier = Modifier
            .fillMaxWidth()
            .clickable(onClick = onClick),
        shape = RoundedCornerShape(16.dp),
        colors = CardDefaults.cardColors(containerColor = Color(0xFF121614)),
        border = BorderStroke(1.dp, accent.copy(alpha = 0.55f)),
    ) {
        Column(modifier = Modifier.padding(20.dp)) {
            Text(
                text = title,
                color = accent,
                fontFamily = GoogleSansDisplay,
                fontSize = 20.sp,
                fontWeight = FontWeight.SemiBold,
            )
            Text(
                text = subtitle,
                color = Color(0xFFBDBDBD),
                fontFamily = GoogleSansText,
                fontSize = 14.sp,
                modifier = Modifier.padding(top = 6.dp),
            )
        }
    }
}
