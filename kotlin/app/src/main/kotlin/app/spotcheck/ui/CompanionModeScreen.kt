package app.spotcheck.ui

import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.navigationBarsPadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.statusBarsPadding
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import app.spotcheck.ble.BleSensorMode
import app.spotcheck.ble.PeripheralState
import app.spotcheck.companion.BodyView

@Composable
fun CompanionModeScreen(
    bleState: PeripheralState,
    mode: BleSensorMode,
    fps: Int,
    bodyView: BodyView,
    bytesPerSec: Int,
    batteryPct: Int,
    tempC: Float,
    onOpenMenu: () -> Unit,
) {
    Box(
        modifier = Modifier
            .fillMaxSize()
            .background(Color.Black)
            .statusBarsPadding()
            .navigationBarsPadding(),
    ) {
        // Subtle dim hamburger menu in top-left (zero OLED burn, instant mode switch)
        Text(
            text = "☰",
            color = Color(0xFF757575),
            fontSize = 22.sp,
            modifier = Modifier
                .align(Alignment.TopStart)
                .clickable(onClick = onOpenMenu)
                .padding(horizontal = 16.dp, vertical = 12.dp),
        )

        PrivacyBanner(
            modifier = Modifier
                .align(Alignment.TopCenter)
                .padding(top = 56.dp),
        )

        Column(
            modifier = Modifier
                .fillMaxSize()
                .padding(24.dp),
            verticalArrangement = Arrangement.spacedBy(8.dp, Alignment.CenterVertically),
            horizontalAlignment = Alignment.CenterHorizontally,
        ) {
            Text(
                text = "SpotCheck Companion",
                color = Color(0xFF60A5FA),
                fontFamily = GoogleSansDisplay,
                fontWeight = FontWeight.Medium,
                fontSize = 18.sp,
            )
            Text(
                text = when (bleState) {
                    PeripheralState.CONNECTED -> "Bluetooth: Connected"
                    PeripheralState.ADVERTISING -> "Bluetooth: Ready to pair"
                    PeripheralState.BLUETOOTH_OFF -> "Bluetooth is off. Turn it on to connect."
                    PeripheralState.STOPPED -> "Bluetooth: Starting…"
                },
                color = if (bleState == PeripheralState.CONNECTED) Color(0xFF81C784) else Color(0xFF757575),
                fontFamily = GoogleSansText,
                fontSize = 14.sp,
                modifier = Modifier.padding(top = 6.dp),
            )
            Text(
                text = when (mode) {
                    BleSensorMode.ACTIVE -> "Mode: Active · $fps fps"
                    BleSensorMode.ALIGNING -> "Mode: Aligning · $fps fps"
                    BleSensorMode.IDLE -> "Mode: Idle · 0 fps"
                },
                color = Color(0xFF9E9E9E),
                fontFamily = GoogleSansText,
                fontSize = 14.sp,
            )
            Text(
                text = when {
                    mode == BleSensorMode.IDLE -> "Tracking: Standby"
                    bodyView == BodyView.FULL -> "Tracking: Full body in view"
                    bodyView == BodyView.PARTIAL -> "Tracking: Step back, need shoulders to ankles"
                    else -> "Tracking: No one in view"
                },
                color = Color(0xFF9E9E9E),
                fontFamily = GoogleSansText,
                fontSize = 14.sp,
            )
            Text(
                text = "Upload: ${"%.1f".format(bytesPerSec / 1024f)} KB/s",
                color = Color(0xFF757575),
                fontFamily = GoogleSansText,
                fontSize = 13.sp,
            )
            Text(
                text = "Battery: $batteryPct% · ${"%.1f".format(tempC)}°C",
                color = Color(0xFF757575),
                fontFamily = GoogleSansText,
                fontSize = 13.sp,
                modifier = Modifier.padding(top = 4.dp),
            )
        }
    }
}
