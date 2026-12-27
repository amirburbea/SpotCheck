package app.spotcheck.ui

import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.Button
import androidx.compose.material3.ButtonDefaults
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import app.spotcheck.auth.AuthState

@Composable
fun SignInScreen(
    authState: AuthState,
    isOidcConfigured: Boolean,
    onSignInWithOidc: () -> Unit,
    onUnlockVault: () -> Unit,
    onUseDevToken: () -> Unit,
    onSwitchToCompanion: () -> Unit,
) {
    Box(
        modifier = Modifier
            .fillMaxSize()
            .background(Color.Black)
            .padding(horizontal = 28.dp, vertical = 40.dp),
        contentAlignment = Alignment.Center,
    ) {
        Column(
            modifier = Modifier.fillMaxWidth(),
            horizontalAlignment = Alignment.CenterHorizontally,
            verticalArrangement = Arrangement.spacedBy(16.dp),
        ) {
            Text(
                text = "SpotCheck",
                color = Color(0xFF00E676),
                fontFamily = GoogleSansDisplay,
                fontSize = 34.sp,
                fontWeight = FontWeight.SemiBold,
            )
            Text(
                text = "Sign in to connect your Spotter to the Brain",
                color = Color(0xFFBDBDBD),
                fontFamily = GoogleSansText,
                fontSize = 15.sp,
                textAlign = TextAlign.Center,
            )

            Spacer(modifier = Modifier.height(12.dp))

            when (authState) {
                is AuthState.Busy -> {
                    CircularProgressIndicator(
                        color = Color(0xFF00E676),
                        modifier = Modifier.size(36.dp),
                    )
                    Text(
                        text = authState.message,
                        color = Color(0xFF9E9E9E),
                        fontFamily = GoogleSansText,
                        fontSize = 14.sp,
                    )
                }

                is AuthState.LockedVault -> {
                    Button(
                        onClick = onUnlockVault,
                        modifier = Modifier
                            .fillMaxWidth()
                            .height(52.dp),
                        shape = RoundedCornerShape(14.dp),
                        colors = ButtonDefaults.buttonColors(
                            containerColor = Color(0xFF00E676),
                            contentColor = Color.Black,
                        ),
                    ) {
                        Text(
                            text = "Unlock with Fingerprint / Screen Lock",
                            fontFamily = GoogleSansText,
                            fontWeight = FontWeight.SemiBold,
                            fontSize = 15.sp,
                        )
                    }

                    if (isOidcConfigured) {
                        OutlinedButton(
                            onClick = onSignInWithOidc,
                            modifier = Modifier
                                .fillMaxWidth()
                                .height(48.dp),
                            shape = RoundedCornerShape(14.dp),
                            border = BorderStroke(1.dp, Color(0xFF2E3B33)),
                        ) {
                            Text(
                                text = "Sign in with Oracle (OCI)",
                                color = Color.White,
                                fontFamily = GoogleSansText,
                                fontSize = 14.sp,
                            )
                        }
                    }

                    TextButton(onClick = onUseDevToken) {
                        Text(
                            text = "Use Dev Token (local)",
                            color = Color(0xFF9E9E9E),
                            fontFamily = GoogleSansText,
                            fontSize = 14.sp,
                        )
                    }
                }

                else -> {
                    if (authState is AuthState.Error) {
                        Text(
                            text = authState.message,
                            color = Color(0xFFFF8A80),
                            fontFamily = GoogleSansText,
                            fontSize = 13.sp,
                            textAlign = TextAlign.Center,
                        )
                    }

                    if (authState is AuthState.Error && authState.canUnlockVault) {
                        Button(
                            onClick = onUnlockVault,
                            modifier = Modifier
                                .fillMaxWidth()
                                .height(52.dp),
                            shape = RoundedCornerShape(14.dp),
                            colors = ButtonDefaults.buttonColors(
                                containerColor = Color(0xFF00E676),
                                contentColor = Color.Black,
                            ),
                        ) {
                            Text(
                                text = "Unlock with Fingerprint / Screen Lock",
                                fontFamily = GoogleSansText,
                                fontWeight = FontWeight.SemiBold,
                                fontSize = 15.sp,
                            )
                        }
                    }

                    if (isOidcConfigured) {
                        Button(
                            onClick = onSignInWithOidc,
                            modifier = Modifier
                                .fillMaxWidth()
                                .height(52.dp),
                            shape = RoundedCornerShape(14.dp),
                            colors = ButtonDefaults.buttonColors(
                                containerColor = Color(0xFF00E676),
                                contentColor = Color.Black,
                            ),
                        ) {
                            Text(
                                text = "Sign in with Oracle (OCI)",
                                fontFamily = GoogleSansText,
                                fontWeight = FontWeight.SemiBold,
                                fontSize = 15.sp,
                            )
                        }
                    }

                    OutlinedButton(
                        onClick = onUseDevToken,
                        modifier = Modifier
                            .fillMaxWidth()
                            .height(48.dp),
                        shape = RoundedCornerShape(14.dp),
                        border = BorderStroke(1.dp, Color(0xFF2E3B33)),
                    ) {
                        Text(
                            text = "Use Dev Token (local)",
                            color = Color.White,
                            fontFamily = GoogleSansText,
                            fontSize = 14.sp,
                        )
                    }
                }
            }

            Spacer(modifier = Modifier.height(16.dp))

            TextButton(onClick = onSwitchToCompanion) {
                Text(
                    text = "Switch to Companion Mode (no sign-in needed)",
                    color = Color(0xFF78909C),
                    fontFamily = GoogleSansText,
                    fontSize = 13.sp,
                )
            }
        }
    }
}
