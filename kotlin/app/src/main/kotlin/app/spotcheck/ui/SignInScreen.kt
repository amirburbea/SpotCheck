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
    val c = SpotCheckPalette.colors
    Box(
        modifier = Modifier
            .fillMaxSize()
            .background(c.background)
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
                color = c.accent,
                fontFamily = GoogleSansDisplay,
                fontSize = 34.sp,
                fontWeight = FontWeight.SemiBold,
            )
            Text(
                text = "Sign in to connect your Spotter to the Brain",
                color = c.muted,
                fontFamily = GoogleSansText,
                fontSize = 15.sp,
                textAlign = TextAlign.Center,
            )

            Spacer(modifier = Modifier.height(12.dp))

            when (authState) {
                is AuthState.Busy -> {
                    CircularProgressIndicator(
                        color = c.accent,
                        modifier = Modifier.size(36.dp),
                    )
                    Text(
                        text = authState.message,
                        color = c.muted,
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
                            containerColor = c.primaryButton,
                            contentColor = c.onPrimaryButton,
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
                            border = BorderStroke(1.dp, c.border),
                        ) {
                            Text(
                                text = "Sign in with Oracle (OCI)",
                                color = c.text,
                                fontFamily = GoogleSansText,
                                fontSize = 14.sp,
                            )
                        }
                    }

                    TextButton(onClick = onUseDevToken) {
                        Text(
                            text = "Use Dev Token (local)",
                            color = c.muted,
                            fontFamily = GoogleSansText,
                            fontSize = 14.sp,
                        )
                    }
                }

                else -> {
                    if (authState is AuthState.Error) {
                        Text(
                            text = authState.message,
                            color = c.danger,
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
                                containerColor = c.primaryButton,
                                contentColor = c.onPrimaryButton,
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
                                containerColor = c.primaryButton,
                                contentColor = c.onPrimaryButton,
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
                        border = BorderStroke(1.dp, c.border),
                    ) {
                        Text(
                            text = "Use Dev Token (local)",
                            color = c.text,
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
                    color = c.muted,
                    fontFamily = GoogleSansText,
                    fontSize = 13.sp,
                )
            }
        }
    }
}
