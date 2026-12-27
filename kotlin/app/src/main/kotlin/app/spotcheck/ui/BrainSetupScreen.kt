package app.spotcheck.ui

import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.navigationBarsPadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.statusBarsPadding
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.Button
import androidx.compose.material3.ButtonDefaults
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp

@Composable
fun BrainSetupScreen(
    initialUrl: String,
    isConnecting: Boolean,
    errorMessage: String?,
    onConnect: (String) -> Unit,
    onSwitchToCompanion: () -> Unit,
) {
    val c = SpotCheckPalette.colors
    var urlInput by remember(initialUrl) { mutableStateOf(initialUrl) }

    Box(
        modifier = Modifier
            .fillMaxSize()
            .background(c.background)
            .statusBarsPadding()
            .navigationBarsPadding()
            .padding(horizontal = 28.dp, vertical = 40.dp),
        contentAlignment = Alignment.Center,
    ) {
        Column(
            modifier = Modifier.fillMaxWidth(),
            horizontalAlignment = Alignment.CenterHorizontally,
            verticalArrangement = Arrangement.spacedBy(14.dp),
        ) {
            Text(
                text = "Connect to Brain",
                color = c.accent,
                fontFamily = GoogleSansDisplay,
                fontSize = 30.sp,
                fontWeight = FontWeight.SemiBold,
            )
            Text(
                text = "Enter your SpotCheck Brain server address to discover sign-in settings and load your gyms.",
                color = c.muted,
                fontFamily = GoogleSansText,
                fontSize = 14.sp,
                textAlign = TextAlign.Center,
            )

            Spacer(modifier = Modifier.height(6.dp))

            OutlinedTextField(
                value = urlInput,
                onValueChange = { urlInput = it },
                enabled = !isConnecting,
                singleLine = true,
                modifier = Modifier.fillMaxWidth(),
                label = { Text("Brain Server URL", fontFamily = GoogleSansText) },
                placeholder = { Text("https://spotcheck.home.arpa or http://127.0.0.1:5000", fontFamily = GoogleSansText) },
            )

            if (!errorMessage.isNullOrBlank()) {
                Text(
                    text = errorMessage,
                    color = c.danger,
                    fontFamily = GoogleSansText,
                    fontSize = 13.sp,
                    textAlign = TextAlign.Center,
                )
            }

            Button(
                onClick = { onConnect(urlInput) },
                enabled = !isConnecting && urlInput.isNotBlank(),
                modifier = Modifier
                    .fillMaxWidth()
                    .height(52.dp),
                shape = RoundedCornerShape(14.dp),
                colors = ButtonDefaults.buttonColors(
                    containerColor = c.primaryButton,
                    contentColor = c.onPrimaryButton,
                ),
            ) {
                if (isConnecting) {
                    CircularProgressIndicator(
                        color = c.onPrimaryButton,
                        strokeWidth = 2.dp,
                        modifier = Modifier.size(20.dp),
                    )
                } else {
                    Text(
                        text = "Connect & Continue",
                        fontFamily = GoogleSansText,
                        fontWeight = FontWeight.SemiBold,
                        fontSize = 15.sp,
                    )
                }
            }

            Spacer(modifier = Modifier.height(10.dp))

            TextButton(onClick = onSwitchToCompanion, enabled = !isConnecting) {
                Text(
                    text = "Use as Companion Camera instead (no server needed)",
                    color = c.muted,
                    fontFamily = GoogleSansText,
                    fontSize = 13.sp,
                )
            }
        }
    }
}
