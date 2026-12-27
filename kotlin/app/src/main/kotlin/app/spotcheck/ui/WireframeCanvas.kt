package app.spotcheck.ui

import android.graphics.Typeface
import androidx.compose.foundation.Canvas
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.navigationBarsPadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.statusBarsPadding
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.Button
import androidx.compose.material3.ButtonDefaults
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Size
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.PathEffect
import androidx.compose.ui.graphics.StrokeCap
import androidx.compose.ui.graphics.drawscope.Stroke
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import app.spotcheck.ble.CompanionLinkState
import app.spotcheck.net.ConnectionState
import app.spotcheck.protocol.PoseFrame

private val GoogleSansText: FontFamily = runCatching {
    FontFamily(Typeface.create("google-sans-text", Typeface.NORMAL))
}.getOrDefault(FontFamily.SansSerif)

private val GoogleSansDisplay: FontFamily = runCatching {
    FontFamily(Typeface.create("google-sans", Typeface.NORMAL))
}.getOrDefault(FontFamily.SansSerif)

private val SkeletonEdges = listOf(
    11 to 12, // shoulders
    11 to 13, 13 to 15, // left arm
    12 to 14, 14 to 16, // right arm
    11 to 23, 12 to 24, // torso sides
    23 to 24, // hips
    23 to 25, 25 to 27, // left leg
    24 to 26, 26 to 28, // right leg
)

private val DurationPresets = listOf(
    30 to "30m",
    45 to "45m",
    60 to "60m",
    90 to "90m",
    120 to "2h",
    null to "Open",
)

@Composable
fun SpotCheckScreen(
    frame: PoseFrame?,
    connectionState: ConnectionState,
    repCount: Int,
    lastCueText: String?,
    highlightJoints: Set<Int>,
    isSetActive: Boolean,
    isLiveCamera: Boolean,
    lensLabel: String,
    fps: Int,
    companionLinkState: CompanionLinkState,
    selectedDurationMin: Int?,
    rearDisplayAvailable: Boolean,
    rearDisplayActive: Boolean,
    onSelectDuration: (Int?) -> Unit,
    onToggleConnect: () -> Unit,
    onToggleCompanion: () -> Unit,
    onToggleSet: () -> Unit,
    onToggleRearDisplay: () -> Unit,
) {
    Box(
        modifier = Modifier
            .fillMaxSize()
            .background(Color.Black)
            .statusBarsPadding()
            .navigationBarsPadding(),
    ) {
        WireframeCanvas(
            frame = frame,
            highlightJoints = highlightJoints,
            modifier = Modifier.fillMaxSize(),
        )

        // Top privacy & connection HUD
        Row(
            modifier = Modifier
                .fillMaxWidth()
                .padding(horizontal = 16.dp, vertical = 14.dp),
            horizontalArrangement = Arrangement.SpaceBetween,
            verticalAlignment = Alignment.CenterVertically,
        ) {
            Text(
                text = if (isLiveCamera) "Pose only · $lensLabel · ${fps} fps" else "Demo wireframe · No video",
                color = Color(0xFF00E676),
                fontFamily = GoogleSansText,
                fontSize = 13.sp,
                fontWeight = FontWeight.Medium,
                modifier = Modifier
                    .background(Color(0xFF102016), RoundedCornerShape(8.dp))
                    .padding(horizontal = 10.dp, vertical = 5.dp),
            )
            Text(
                text = when (connectionState) {
                    ConnectionState.CONNECTED -> "Connected"
                    ConnectionState.CONNECTING -> "Connecting…"
                    ConnectionState.RECONNECTING -> "Reconnecting…"
                    ConnectionState.DISCONNECTED -> "Disconnected"
                },
                color = when (connectionState) {
                    ConnectionState.CONNECTED -> Color(0xFF00E676)
                    ConnectionState.CONNECTING, ConnectionState.RECONNECTING -> Color(0xFFFFC107)
                    ConnectionState.DISCONNECTED -> Color(0xFF9E9E9E)
                },
                fontFamily = GoogleSansText,
                fontSize = 13.sp,
                fontWeight = FontWeight.Medium,
            )
        }

        // Bottom live controls & rep counter
        Column(
            modifier = Modifier
                .align(Alignment.BottomCenter)
                .fillMaxWidth()
                .padding(16.dp),
            horizontalAlignment = Alignment.CenterHorizontally,
            verticalArrangement = Arrangement.spacedBy(10.dp),
        ) {
            if (!lastCueText.isNullOrBlank()) {
                Text(
                    text = lastCueText,
                    color = Color(0xFFFFD54F),
                    fontFamily = GoogleSansDisplay,
                    fontSize = 18.sp,
                    fontWeight = FontWeight.SemiBold,
                )
            }

            Text(
                text = "Reps: $repCount",
                color = Color.White,
                fontFamily = GoogleSansDisplay,
                fontSize = 28.sp,
                fontWeight = FontWeight.SemiBold,
            )

            // 1-tap session duration chips (pre-selected to 60m default; shown before connecting)
            if (connectionState == ConnectionState.DISCONNECTED) {
                Row(
                    modifier = Modifier.horizontalScroll(rememberScrollState()),
                    horizontalArrangement = Arrangement.spacedBy(8.dp),
                ) {
                    for ((mins, label) in DurationPresets) {
                        val selected = selectedDurationMin == mins
                        Text(
                            text = if (selected) "$label ✓" else label,
                            color = if (selected) Color.Black else Color.LightGray,
                            fontFamily = GoogleSansText,
                            fontSize = 12.sp,
                            fontWeight = if (selected) FontWeight.SemiBold else FontWeight.Normal,
                            modifier = Modifier
                                .background(
                                    if (selected) Color(0xFF00E676) else Color(0xFF1F1F1F),
                                    RoundedCornerShape(14.dp),
                                )
                                .clickable { onSelectDuration(mins) }
                                .padding(horizontal = 10.dp, vertical = 5.dp),
                        )
                    }
                }
            }

            Row(
                horizontalArrangement = Arrangement.spacedBy(10.dp),
                verticalAlignment = Alignment.CenterVertically,
            ) {
                OutlinedButton(onClick = onToggleConnect) {
                    Text(
                        text = if (connectionState == ConnectionState.CONNECTED) "Disconnect" else "Connect",
                        color = Color.White,
                        fontFamily = GoogleSansText,
                    )
                }

                Button(
                    onClick = onToggleSet,
                    colors = ButtonDefaults.buttonColors(
                        containerColor = if (isSetActive) Color(0xFFD32F2F) else Color(0xFF00C853),
                    ),
                ) {
                    Text(
                        text = if (isSetActive) "End Set" else "Start Set",
                        fontFamily = GoogleSansText,
                    )
                }

                OutlinedButton(onClick = onToggleCompanion) {
                    Text(
                        text = when (companionLinkState) {
                            CompanionLinkState.CONNECTED -> "Cam 2 ✓"
                            CompanionLinkState.SCANNING, CompanionLinkState.CONNECTING -> "Cam 2…"
                            CompanionLinkState.DISCONNECTED -> "+ Cam 2"
                        },
                        color = if (companionLinkState == CompanionLinkState.CONNECTED) Color(0xFF00E676) else Color.White,
                        fontFamily = GoogleSansText,
                    )
                }

                if (rearDisplayAvailable) {
                    OutlinedButton(onClick = onToggleRearDisplay) {
                        Text(
                            text = if (rearDisplayActive) "Inner" else "Rear",
                            color = Color.Cyan,
                            fontFamily = GoogleSansText,
                        )
                    }
                }
            }
        }
    }
}

@Composable
private fun WireframeCanvas(
    frame: PoseFrame?,
    highlightJoints: Set<Int>,
    modifier: Modifier = Modifier,
) {
    Canvas(modifier = modifier) {
        val marginX = size.width * 0.08f
        val marginY = size.height * 0.12f
        val inSafeZone = frame != null && frame.isTargetLocked

        // Safe-zone framing guide (replaces raw video preview for alignment)
        drawRect(
            color = if (inSafeZone) Color(0x6600E676) else Color(0x66FFC107),
            topLeft = Offset(marginX, marginY),
            size = Size(size.width - marginX * 2f, size.height - marginY * 2f),
            style = Stroke(
                width = 3f,
                pathEffect = PathEffect.dashPathEffect(floatArrayOf(18f, 12f)),
            ),
        )

        if (frame == null) return@Canvas
        val lms = frame.imageLandmarks

        // Mirror horizontally so both Front and Rear Display Mode behave like a natural gym mirror.
        fun pt(index: Int): Offset = Offset((1f - lms[index].x) * size.width, lms[index].y * size.height)

        // Neck line (connects nose to shoulder midpoint so upper-body close-ups read clearly)
        if (lms[0].visibility >= 0.55f && lms[11].visibility >= 0.55f && lms[12].visibility >= 0.55f) {
            val shoulderMid = Offset(
                (1f - (lms[11].x + lms[12].x) * 0.5f) * size.width,
                (lms[11].y + lms[12].y) * 0.5f * size.height,
            )
            drawLine(
                color = Color(0xFF00E5FF),
                start = pt(0),
                end = shoulderMid,
                strokeWidth = 7f,
                cap = StrokeCap.Round,
            )
        }

        // Bones (require solid 0.55+ visibility so off-screen limbs don't hallucinate)
        for ((a, b) in SkeletonEdges) {
            if (lms[a].visibility < 0.55f || lms[b].visibility < 0.55f) continue
            val isWarn = a in highlightJoints || b in highlightJoints
            drawLine(
                color = if (isWarn) Color(0xFFFF5252) else Color(0xFF00E5FF),
                start = pt(a),
                end = pt(b),
                strokeWidth = if (isWarn) 10f else 7f,
                cap = StrokeCap.Round,
            )
        }

        // Key joints + head marker
        val visibleJoints = listOf(0, 11, 12, 13, 14, 15, 16, 23, 24, 25, 26, 27, 28)
        for (idx in visibleJoints) {
            if (lms[idx].visibility < 0.55f) continue
            val isWarn = idx in highlightJoints
            drawCircle(
                color = if (isWarn) Color(0xFFFF1744) else Color(0xFF00E676),
                radius = if (idx == 0) 18f else 9f,
                center = pt(idx),
            )
        }
    }
}
