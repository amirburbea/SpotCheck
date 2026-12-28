package app.spotcheck.ui

import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxHeight
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.navigationBarsPadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.statusBarsPadding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Button
import androidx.compose.material3.ButtonDefaults
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableFloatStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import app.spotcheck.net.ConnectionState
import app.spotcheck.protocol.v1.SaveStatus
import app.spotcheck.protocol.ImageLandmark
import app.spotcheck.protocol.PoseFrame
import app.spotcheck.protocol.PoseFrameFlags
import kotlinx.coroutines.delay
import kotlin.math.PI
import kotlin.math.sin

private val DurationPresets = listOf(
    30 to "30m",
    45 to "45m",
    60 to "60m",
    90 to "90m",
    120 to "2h",
    null to "Open",
)

private val CardSurface: Color
    @Composable get() = SpotCheckPalette.colors.surface
private val CardBorder: Color
    @Composable get() = SpotCheckPalette.colors.border
private val AccentGreen: Color
    @Composable get() = SpotCheckPalette.colors.accent
private val HunterButton: Color
    @Composable get() = SpotCheckPalette.colors.primaryButton
private val SoftTeal: Color
    @Composable get() = SpotCheckPalette.colors.accent
private val MutedText: Color
    @Composable get() = SpotCheckPalette.colors.muted
private val PageBg: Color
    @Composable get() = SpotCheckPalette.colors.background
private val TextPrimary: Color
    @Composable get() = SpotCheckPalette.colors.text
private val SurfaceElev: Color
    @Composable get() = SpotCheckPalette.colors.surfaceElevated
private val AccentSurface: Color
    @Composable get() = SpotCheckPalette.colors.accentSurface
private val AccentBorder: Color
    @Composable get() = SpotCheckPalette.colors.accentBorder
private val WarnColor: Color
    @Composable get() = SpotCheckPalette.colors.warn
private val DangerColor: Color
    @Composable get() = SpotCheckPalette.colors.danger

@Composable
private fun MenuButton(onOpenMenu: () -> Unit) {
    Text(
        text = "☰",
        color = Color.White,
        fontSize = 22.sp,
        modifier = Modifier
            .clickable(onClick = onOpenMenu)
            .padding(horizontal = 10.dp, vertical = 8.dp),
    )
}

@Composable
private fun ConnectionBadge(brain: BrainStatus, onClick: () -> Unit) {
    val label = if (brain.light == BrainLight.BAD) "${brain.title} · Retry" else brain.title
    val color = when (brain.light) {
        BrainLight.GOOD -> AccentGreen
        BrainLight.WAITING -> MutedText
        BrainLight.BAD -> DangerColor
    }
    Text(
        text = label,
        color = color,
        fontFamily = GoogleSansText,
        fontSize = 12.sp,
        fontWeight = FontWeight.Medium,
        modifier = Modifier
            .background(SurfaceElev, RoundedCornerShape(12.dp))
            .border(1.dp, CardBorder, RoundedCornerShape(12.dp))
            .clickable(onClick = onClick)
            .padding(horizontal = 10.dp, vertical = 5.dp),
    )
}

/**
 * Screen 1 — CUJ 2: Walk Into Gym & Start (~10 s).
 * Camera stays off here to save battery and avoid awkwardness while walking into the gym.
 */
@Composable
fun GymLobbyScreen(
    gymName: String,
    brain: BrainStatus,
    selectedDurationMin: Int?,
    companionLabels: List<String>,
    missingCompanionLabels: List<String>,
    plannedExercises: List<PlannedExercise>,
    onOpenMenu: () -> Unit,
    onTapConnection: () -> Unit,
    onSelectDuration: (Int?) -> Unit,
    onStartPlannedWorkout: () -> Unit,
    onStartFreestyleWorkout: () -> Unit,
    onOpenCompanions: () -> Unit,
) {
    Column(
        modifier = Modifier
            .fillMaxSize()
            .background(PageBg)
            .statusBarsPadding()
            .navigationBarsPadding()
            .verticalScroll(rememberScrollState())
            .padding(horizontal = 16.dp, vertical = 12.dp),
        verticalArrangement = Arrangement.spacedBy(16.dp),
    ) {
        Row(
            modifier = Modifier.fillMaxWidth(),
            horizontalArrangement = Arrangement.SpaceBetween,
            verticalAlignment = Alignment.CenterVertically,
        ) {
            Row(
                verticalAlignment = Alignment.CenterVertically,
                horizontalArrangement = Arrangement.spacedBy(12.dp),
            ) {
                Text(
                    text = "☰",
                    color = TextPrimary,
                    fontSize = 22.sp,
                    modifier = Modifier
                        .clickable(onClick = onOpenMenu)
                        .padding(horizontal = 4.dp, vertical = 2.dp),
                )
                Column(modifier = Modifier.clickable(onClick = onOpenMenu)) {
                    Text(
                        text = "SpotCheck",
                        color = AccentGreen,
                        fontFamily = GoogleSansDisplay,
                        fontSize = 22.sp,
                        fontWeight = FontWeight.SemiBold,
                    )
                    Text(
                        text = gymName,
                        color = MutedText,
                        fontFamily = GoogleSansText,
                        fontSize = 12.sp,
                    )
                }
            }
            ConnectionBadge(brain, onClick = onTapConnection)
        }

        // Desired workout duration chips (default 60m)
        Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
            Text(
                text = "Target duration",
                color = MutedText,
                fontFamily = GoogleSansText,
                fontSize = 13.sp,
            )
            Row(
                modifier = Modifier.horizontalScroll(rememberScrollState()),
                horizontalArrangement = Arrangement.spacedBy(8.dp),
            ) {
                for ((mins, label) in DurationPresets) {
                    val selected = selectedDurationMin == mins
                    Text(
                        text = if (selected) "$label ✓" else label,
                        color = if (selected) Color.White else TextPrimary,
                        fontFamily = GoogleSansText,
                        fontSize = 13.sp,
                        fontWeight = if (selected) FontWeight.SemiBold else FontWeight.Normal,
                        modifier = Modifier
                            .background(
                                if (selected) HunterButton else SurfaceElev,
                                RoundedCornerShape(14.dp),
                            )
                            .clickable { onSelectDuration(mins) }
                            .padding(horizontal = 12.dp, vertical = 7.dp),
                    )
                }
            }
        }

        // Today's planned workout card
        Surface(
            color = CardSurface,
            shape = RoundedCornerShape(16.dp),
            border = BorderStroke(1.dp, CardBorder),
            modifier = Modifier.fillMaxWidth(),
        ) {
            Column(
                modifier = Modifier.padding(16.dp),
                verticalArrangement = Arrangement.spacedBy(10.dp),
            ) {
                Text(
                    text = "Today's plan",
                    color = MutedText,
                    fontFamily = GoogleSansText,
                    fontSize = 12.sp,
                )
                Text(
                    text = "Full Body Strength",
                    color = TextPrimary,
                    fontFamily = GoogleSansDisplay,
                    fontSize = 22.sp,
                    fontWeight = FontWeight.SemiBold,
                )
                Text(
                    text = plannedExercises.joinToString(" · ") { it.name },
                    color = MutedText,
                    fontFamily = GoogleSansText,
                    fontSize = 13.sp,
                    maxLines = 2,
                    overflow = TextOverflow.Ellipsis,
                )
                Spacer(modifier = Modifier.height(4.dp))
                Button(
                    onClick = onStartPlannedWorkout,
                    modifier = Modifier
                        .fillMaxWidth()
                        .height(50.dp),
                    shape = RoundedCornerShape(14.dp),
                    colors = ButtonDefaults.buttonColors(
                        containerColor = HunterButton,
                        contentColor = Color.White,
                    ),
                ) {
                    Text(
                        text = "Start Workout",
                        fontFamily = GoogleSansText,
                        fontWeight = FontWeight.SemiBold,
                        fontSize = 15.sp,
                    )
                }
            }
        }

        // 1-tap Freestyle / One-Off session
        OutlinedButton(
            onClick = onStartFreestyleWorkout,
            modifier = Modifier
                .fillMaxWidth()
                .height(48.dp),
            shape = RoundedCornerShape(14.dp),
            border = BorderStroke(1.dp, CardBorder),
        ) {
            Text(
                text = "Freestyle / One-Off Workout",
                color = TextPrimary,
                fontFamily = GoogleSansText,
                fontSize = 14.sp,
            )
        }

        // Companion status card
        Surface(
            color = CardSurface,
            shape = RoundedCornerShape(14.dp),
            border = BorderStroke(1.dp, CardBorder),
            modifier = Modifier
                .fillMaxWidth()
                .clickable(onClick = onOpenCompanions),
        ) {
            Row(
                modifier = Modifier
                    .fillMaxWidth()
                    .padding(horizontal = 16.dp, vertical = 12.dp),
                horizontalArrangement = Arrangement.SpaceBetween,
                verticalAlignment = Alignment.CenterVertically,
            ) {
                Column {
                    Text(
                        text = "Companion cameras",
                        color = TextPrimary,
                        fontFamily = GoogleSansText,
                        fontSize = 14.sp,
                        fontWeight = FontWeight.Medium,
                    )
                    Text(
                        text = when {
                            missingCompanionLabels.isNotEmpty() -> "Reconnecting to ${missingCompanionLabels.joinToString(", ")}…"
                            companionLabels.isNotEmpty() -> "Connected: ${companionLabels.joinToString(", ")}"
                            else -> "Optional — tap to pair a second angle"
                        },
                        color = if (missingCompanionLabels.isEmpty() && companionLabels.isNotEmpty()) AccentGreen else MutedText,
                        fontFamily = GoogleSansText,
                        fontSize = 12.sp,
                    )
                }
                Text(
                    text = if (companionLabels.isEmpty() && missingCompanionLabels.isEmpty()) "+ Pair" else "Manage",
                    color = AccentGreen,
                    fontFamily = GoogleSansText,
                    fontSize = 13.sp,
                    fontWeight = FontWeight.Medium,
                )
            }
        }
    }
}

/**
 * Screen 2 — CUJ 3a: Up Next & Machine Setup (plus optional Demo/Instructions & one-off exercise picker).
 */
@Composable
fun UpNextScreen(
    exercise: PlannedExercise,
    brain: BrainStatus,
    exerciseIndex: Int,
    totalExercises: Int,
    sessionElapsedSec: Int,
    targetDurationMin: Int?,
    companionCount: Int,
    onOpenMenu: () -> Unit,
    onEndWorkout: () -> Unit,
    onAdjustWeight: (Double) -> Unit,
    onToggleWeightUnit: () -> Unit,
    onOpenInstructions: () -> Unit,
    onMarkInUse: () -> Unit,
    onMarkOutOfOrder: () -> Unit,
    onPickExercise: () -> Unit,
    onAlignCameras: () -> Unit,
    onSkipToLiveSet: () -> Unit,
    onPushToTalk: () -> Unit,
) {
    Column(
        modifier = Modifier
            .fillMaxSize()
            .background(PageBg)
            .statusBarsPadding()
            .navigationBarsPadding()
            .verticalScroll(rememberScrollState())
            .padding(horizontal = 16.dp, vertical = 12.dp),
        verticalArrangement = Arrangement.spacedBy(14.dp),
    ) {
        // Top session bar
        Row(
            modifier = Modifier.fillMaxWidth(),
            horizontalArrangement = Arrangement.SpaceBetween,
            verticalAlignment = Alignment.CenterVertically,
        ) {
            Row(
                verticalAlignment = Alignment.CenterVertically,
                horizontalArrangement = Arrangement.spacedBy(10.dp),
            ) {
                Text(
                    text = "☰",
                    color = TextPrimary,
                    fontSize = 22.sp,
                    modifier = Modifier
                        .clickable(onClick = onOpenMenu)
                        .padding(horizontal = 4.dp, vertical = 2.dp),
                )
                Text(
                    text = formatSessionClock(sessionElapsedSec, targetDurationMin),
                    color = AccentGreen,
                    fontFamily = GoogleSansText,
                    fontSize = 13.sp,
                    fontWeight = FontWeight.Medium,
                    modifier = Modifier
                        .background(AccentSurface, RoundedCornerShape(10.dp))
                        .padding(horizontal = 10.dp, vertical = 5.dp),
                )
                if (companionCount > 0) {
                    Text(
                        text = "+$companionCount cam",
                        color = SoftTeal,
                        fontFamily = GoogleSansText,
                        fontSize = 12.sp,
                    )
                }
            }
            Row(verticalAlignment = Alignment.CenterVertically) {
                BrainStatusLight(brain)
                TextButton(onClick = onEndWorkout) {
                    Text("End Workout", color = Color(0xFFFF8A80), fontFamily = GoogleSansText)
                }
            }
        }

        // Up Next Exercise card
        Surface(
            color = CardSurface,
            shape = RoundedCornerShape(18.dp),
            border = BorderStroke(1.dp, CardBorder),
            modifier = Modifier.fillMaxWidth(),
        ) {
            Column(
                modifier = Modifier.padding(18.dp),
                verticalArrangement = Arrangement.spacedBy(10.dp),
            ) {
                Row(
                    modifier = Modifier.fillMaxWidth(),
                    horizontalArrangement = Arrangement.SpaceBetween,
                    verticalAlignment = Alignment.CenterVertically,
                ) {
                    Text(
                        text = "Exercise ${exerciseIndex + 1} of $totalExercises · ${exercise.equipment}",
                        color = MutedText,
                        fontFamily = GoogleSansText,
                        fontSize = 12.sp,
                    )
                    if (exercise.isFirstTime) {
                        Text(
                            text = "New lift",
                            color = Color.Black,
                            fontFamily = GoogleSansText,
                            fontSize = 11.sp,
                            fontWeight = FontWeight.SemiBold,
                            modifier = Modifier
                                .background(Color(0xFFFFD54F), RoundedCornerShape(8.dp))
                                .padding(horizontal = 8.dp, vertical = 2.dp),
                        )
                    }
                }

                Text(
                    text = exercise.name,
                    color = TextPrimary,
                    fontFamily = GoogleSansDisplay,
                    fontSize = 26.sp,
                    fontWeight = FontWeight.SemiBold,
                )

                Text(
                    text = "${exercise.targetSets} sets × ${exercise.targetReps} reps · Rest ${formatClock(exercise.restSeconds)}",
                    color = MutedText,
                    fontFamily = GoogleSansText,
                    fontSize = 14.sp,
                )

                // Weight stepper with 1-tap lb/kg unit toggle (stored as canonical kg)
                val step = exercise.weightUnit.step
                val stepLabel = if (step % 1.0 == 0.0) step.toInt().toString() else step.toString()
                Row(
                    modifier = Modifier
                        .fillMaxWidth()
                        .background(SurfaceElev, RoundedCornerShape(12.dp))
                        .padding(horizontal = 12.dp, vertical = 8.dp),
                    horizontalArrangement = Arrangement.SpaceBetween,
                    verticalAlignment = Alignment.CenterVertically,
                ) {
                    Row(
                        verticalAlignment = Alignment.CenterVertically,
                        horizontalArrangement = Arrangement.spacedBy(8.dp),
                    ) {
                        Text(
                            text = "Load",
                            color = MutedText,
                            fontFamily = GoogleSansText,
                            fontSize = 13.sp,
                        )
                        Text(
                            text = exercise.weightUnit.label,
                            color = AccentGreen,
                            fontFamily = GoogleSansText,
                            fontSize = 12.sp,
                            fontWeight = FontWeight.SemiBold,
                            modifier = Modifier
                                .background(AccentSurface, RoundedCornerShape(8.dp))
                                .border(1.dp, AccentBorder, RoundedCornerShape(8.dp))
                                .clickable(onClick = onToggleWeightUnit)
                                .padding(horizontal = 8.dp, vertical = 3.dp),
                        )
                    }
                    Row(
                        verticalAlignment = Alignment.CenterVertically,
                        horizontalArrangement = Arrangement.spacedBy(10.dp),
                    ) {
                        OutlinedButton(onClick = { onAdjustWeight(-step) }) {
                            Text("-$stepLabel", color = TextPrimary, fontFamily = GoogleSansText)
                        }
                        Text(
                            text = formatWeight(exercise.weightKg, exercise.weightUnit),
                            color = TextPrimary,
                            fontFamily = GoogleSansDisplay,
                            fontSize = 16.sp,
                            fontWeight = FontWeight.SemiBold,
                        )
                        OutlinedButton(onClick = { onAdjustWeight(step) }) {
                            Text("+$stepLabel", color = TextPrimary, fontFamily = GoogleSansText)
                        }
                    }
                }

                // Optional demo & form instructions button
                Surface(
                    color = AccentSurface,
                    shape = RoundedCornerShape(12.dp),
                    border = BorderStroke(1.dp, AccentBorder),
                    modifier = Modifier
                        .fillMaxWidth()
                        .clickable(onClick = onOpenInstructions),
                ) {
                    Row(
                        modifier = Modifier
                            .fillMaxWidth()
                            .padding(horizontal = 14.dp, vertical = 11.dp),
                        horizontalArrangement = Arrangement.SpaceBetween,
                        verticalAlignment = Alignment.CenterVertically,
                    ) {
                        Text(
                            text = "Watch demo & form cues",
                            color = AccentGreen,
                            fontFamily = GoogleSansText,
                            fontSize = 14.sp,
                            fontWeight = FontWeight.Medium,
                        )
                        Text(
                            text = "▸",
                            color = AccentGreen,
                            fontSize = 16.sp,
                        )
                    }
                }
            }
        }

        // Equipment & Spontaneous One-Off Actions
        Row(
            modifier = Modifier.fillMaxWidth(),
            horizontalArrangement = Arrangement.spacedBy(8.dp),
        ) {
            OutlinedButton(
                onClick = onMarkInUse,
                modifier = Modifier.weight(1f),
                shape = RoundedCornerShape(12.dp),
                border = BorderStroke(1.dp, CardBorder),
            ) {
                Text("In Use", color = Color(0xFFFFD54F), fontFamily = GoogleSansText, fontSize = 13.sp)
            }
            OutlinedButton(
                onClick = onMarkOutOfOrder,
                modifier = Modifier.weight(1f),
                shape = RoundedCornerShape(12.dp),
                border = BorderStroke(1.dp, CardBorder),
            ) {
                Text("Out of Order", color = Color(0xFFFF8A80), fontFamily = GoogleSansText, fontSize = 13.sp)
            }
        }

        OutlinedButton(
            onClick = onPickExercise,
            modifier = Modifier.fillMaxWidth(),
            shape = RoundedCornerShape(12.dp),
            border = BorderStroke(1.dp, CardBorder),
        ) {
            Text("+ Pick One-Off Exercise", color = TextPrimary, fontFamily = GoogleSansText, fontSize = 14.sp)
        }

        Spacer(modifier = Modifier.height(4.dp))

        // Primary CTAs
        Button(
            onClick = onAlignCameras,
            modifier = Modifier
                .fillMaxWidth()
                .height(52.dp),
            shape = RoundedCornerShape(14.dp),
            colors = ButtonDefaults.buttonColors(
                containerColor = HunterButton,
                contentColor = Color.White,
            ),
        ) {
            Text(
                text = "Align Cameras & Start",
                fontFamily = GoogleSansText,
                fontWeight = FontWeight.SemiBold,
                fontSize = 15.sp,
            )
        }

        Row(
            modifier = Modifier.fillMaxWidth(),
            horizontalArrangement = Arrangement.spacedBy(10.dp),
        ) {
            OutlinedButton(
                onClick = onSkipToLiveSet,
                modifier = Modifier.weight(1f),
                shape = RoundedCornerShape(12.dp),
                border = BorderStroke(1.dp, CardBorder),
            ) {
                Text("Skip Alignment", color = TextPrimary, fontFamily = GoogleSansText, fontSize = 13.sp)
            }
            OutlinedButton(
                onClick = onPushToTalk,
                modifier = Modifier.weight(1f),
                shape = RoundedCornerShape(12.dp),
                border = BorderStroke(1.dp, AccentBorder),
            ) {
                Text("Ask Coach (PTT)", color = AccentGreen, fontFamily = GoogleSansText, fontSize = 13.sp)
            }
        }
    }
}

/**
 * Screen 3 — CUJ 3b: Camera Alignment Mode (single or dual wireframe with Companion).
 */
@Composable
fun CameraAlignmentScreen(
    exerciseName: String,
    brain: BrainStatus,
    onOpenMenu: () -> Unit,
    cameraHint: String,
    primaryFrame: PoseFrame?,
    companionFrame: PoseFrame?,
    hasCompanion: Boolean,
    lensLabel: String,
    fps: Int,
    rearDisplayAvailable: Boolean,
    rearDisplayActive: Boolean,
    onBackToSetup: () -> Unit,
    onToggleRearDisplay: () -> Unit,
    onReadyForSet: () -> Unit,
) {
    val primaryLocked = primaryFrame?.isFullBodyVisible == true
    val companionLocked = !hasCompanion || companionFrame?.isFullBodyVisible == true
    val allAligned = primaryLocked && companionLocked

    Column(
        modifier = Modifier
            .fillMaxSize()
            .background(Color.Black)
            .statusBarsPadding()
            .navigationBarsPadding(),
    ) {
        // Header
        Row(
            modifier = Modifier
                .fillMaxWidth()
                .padding(horizontal = 12.dp, vertical = 10.dp),
            horizontalArrangement = Arrangement.SpaceBetween,
            verticalAlignment = Alignment.CenterVertically,
        ) {
            MenuButton(onOpenMenu)
            TextButton(onClick = onBackToSetup) {
                Text("← Setup", color = Color.White, fontFamily = GoogleSansText)
            }
            Text(
                text = "Align · $exerciseName",
                color = Color.White,
                fontFamily = GoogleSansDisplay,
                fontSize = 16.sp,
                fontWeight = FontWeight.SemiBold,
                maxLines = 1,
                overflow = TextOverflow.Ellipsis,
                modifier = Modifier.weight(1f),
            )
            BrainStatusLight(brain)
            if (rearDisplayAvailable) {
                OutlinedButton(onClick = onToggleRearDisplay) {
                    Text(
                        text = if (rearDisplayActive) "Inner" else "Rear",
                        color = SoftTeal,
                        fontFamily = GoogleSansText,
                        fontSize = 12.sp,
                    )
                }
            }
        }

        PrivacyBanner()

        // Single or Dual wireframe viewport
        if (!hasCompanion) {
            Box(
                modifier = Modifier
                    .weight(1f)
                    .fillMaxWidth(),
            ) {
                WireframeCanvas(
                    frame = primaryFrame,
                    highlightJoints = emptySet(),
                    modifier = Modifier.fillMaxSize(),
                    showSafeZone = true,
                )
                Text(
                    text = "Primary ($lensLabel) · ${estimateCameraAngleTag(primaryFrame)} · ${fps} fps",
                    color = if (primaryLocked) AccentGreen else Color(0xFFFFC107),
                    fontFamily = GoogleSansText,
                    fontSize = 12.sp,
                    modifier = Modifier
                        .align(Alignment.TopStart)
                        .padding(20.dp)
                        .background(Color(0xCC000000), RoundedCornerShape(8.dp))
                        .padding(horizontal = 8.dp, vertical = 4.dp),
                )
            }
        } else {
            Row(
                modifier = Modifier
                    .weight(1f)
                    .fillMaxWidth()
                    .padding(horizontal = 8.dp),
                horizontalArrangement = Arrangement.spacedBy(8.dp),
            ) {
                Box(
                    modifier = Modifier
                        .weight(1f)
                        .fillMaxHeight(),
                ) {
                    WireframeCanvas(
                        frame = primaryFrame,
                        highlightJoints = emptySet(),
                        modifier = Modifier.fillMaxSize(),
                        showSafeZone = true,
                    )
                    Text(
                        text = "Primary · ${estimateCameraAngleTag(primaryFrame)}",
                        color = if (primaryLocked) AccentGreen else Color(0xFFFFC107),
                        fontFamily = GoogleSansText,
                        fontSize = 11.sp,
                        modifier = Modifier
                            .align(Alignment.TopStart)
                            .padding(14.dp)
                            .background(Color(0xCC000000), RoundedCornerShape(6.dp))
                            .padding(horizontal = 6.dp, vertical = 3.dp),
                    )
                }
                Box(
                    modifier = Modifier
                        .weight(1f)
                        .fillMaxHeight(),
                ) {
                    WireframeCanvas(
                        frame = companionFrame,
                        highlightJoints = emptySet(),
                        modifier = Modifier.fillMaxSize(),
                        showSafeZone = true,
                    )
                    Text(
                        text = "Companion · ${estimateCameraAngleTag(companionFrame)}",
                        color = if (companionLocked) AccentGreen else Color(0xFFFFC107),
                        fontFamily = GoogleSansText,
                        fontSize = 11.sp,
                        modifier = Modifier
                            .align(Alignment.TopStart)
                            .padding(14.dp)
                            .background(Color(0xCC000000), RoundedCornerShape(6.dp))
                            .padding(horizontal = 6.dp, vertical = 3.dp),
                    )
                }
            }
        }

        // Bottom alignment guidance + Ready CTA
        Column(
            modifier = Modifier
                .fillMaxWidth()
                .padding(horizontal = 16.dp, vertical = 14.dp),
            verticalArrangement = Arrangement.spacedBy(10.dp),
            horizontalAlignment = Alignment.CenterHorizontally,
        ) {
            Text(
                text = if (allAligned) "Full body locked in frame ✓" else cameraHint,
                color = if (allAligned) AccentGreen else Color(0xFFBDBDBD),
                fontFamily = GoogleSansText,
                fontSize = 13.sp,
            )
            Button(
                onClick = onReadyForSet,
                modifier = Modifier
                    .fillMaxWidth()
                    .height(52.dp),
                shape = RoundedCornerShape(14.dp),
                colors = ButtonDefaults.buttonColors(
                    containerColor = HunterButton,
                    contentColor = Color.White,
                ),
            ) {
                Text(
                    text = "Ready for Set",
                    fontFamily = GoogleSansText,
                    fontWeight = FontWeight.SemiBold,
                    fontSize = 15.sp,
                )
            }
        }
    }
}

/**
 * Screen 4 — CUJ 4: Live Set (maximum glanceability from 6–10 ft away).
 * Always shows BOTH the Rep Counter and an active Set Timer.
 */
@Composable
fun LiveSetScreen(
    exercise: PlannedExercise,
    brain: BrainStatus,
    onOpenMenu: () -> Unit,
    setNumber: Int,
    frame: PoseFrame?,
    repCount: Int,
    setElapsedSec: Int,
    isSetActive: Boolean,
    countdownBanner: String?,
    missingCompanionLabels: List<String>,
    lastCueText: String?,
    highlightJoints: Set<Int>,
    rearDisplayAvailable: Boolean,
    rearDisplayActive: Boolean,
    onBackToSetup: () -> Unit,
    onToggleSet: () -> Unit,
    onToggleRearDisplay: () -> Unit,
) {
    Column(
        modifier = Modifier
            .fillMaxSize()
            .background(Color.Black)
            .statusBarsPadding()
            .navigationBarsPadding(),
    ) {
        // Minimal glanceable header
        Row(
            modifier = Modifier
                .fillMaxWidth()
                .padding(horizontal = 14.dp, vertical = 10.dp),
            horizontalArrangement = Arrangement.SpaceBetween,
            verticalAlignment = Alignment.CenterVertically,
        ) {
            MenuButton(onOpenMenu)
            Column(modifier = Modifier.weight(1f)) {
                Text(
                    text = exercise.name,
                    color = Color.White,
                    fontFamily = GoogleSansDisplay,
                    fontSize = 18.sp,
                    fontWeight = FontWeight.SemiBold,
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis,
                )
                Text(
                    text = "Set $setNumber of ${exercise.targetSets} · ${formatWeight(exercise.weightKg, exercise.weightUnit)}",
                    color = MutedText,
                    fontFamily = GoogleSansText,
                    fontSize = 13.sp,
                )
            }
            Row(
                horizontalArrangement = Arrangement.spacedBy(4.dp),
                verticalAlignment = Alignment.CenterVertically,
            ) {
                BrainStatusLight(brain)
                if (rearDisplayAvailable) {
                    OutlinedButton(onClick = onToggleRearDisplay) {
                        Text(
                            text = if (rearDisplayActive) "Inner" else "Rear",
                            color = SoftTeal,
                            fontFamily = GoogleSansText,
                            fontSize = 12.sp,
                        )
                    }
                }
                if (!isSetActive) {
                    TextButton(onClick = onBackToSetup) {
                        Text("Back", color = MutedText, fontFamily = GoogleSansText)
                    }
                }
            }
        }

        PrivacyBanner()

        if (brain.light != BrainLight.GOOD) {
            Text(
                text = "${brain.title}. Reps aren't being counted.",
                color = brain.light.color,
                fontFamily = GoogleSansText,
                fontSize = 15.sp,
                modifier = Modifier.align(Alignment.CenterHorizontally),
            )
        }

        if (missingCompanionLabels.isNotEmpty()) {
            Text(
                text = "Reconnecting to ${missingCompanionLabels.joinToString(", ")}. This phone is still tracking you.",
                color = BrainLight.WAITING.color,
                fontFamily = GoogleSansText,
                fontSize = 14.sp,
                modifier = Modifier.align(Alignment.CenterHorizontally),
            )
        }

        // Full wireframe viewport with centered big countdown / Go banner
        Box(
            modifier = Modifier
                .weight(1f)
                .fillMaxWidth(),
        ) {
            WireframeCanvas(
                frame = frame,
                highlightJoints = highlightJoints,
                modifier = Modifier.fillMaxSize(),
                showSafeZone = !isSetActive,
            )

            if (!countdownBanner.isNullOrBlank()) {
                val isGo = countdownBanner.equals("Go", ignoreCase = true)
                Surface(
                    modifier = Modifier
                        .align(Alignment.Center)
                        .padding(horizontal = 24.dp),
                    shape = RoundedCornerShape(20.dp),
                    color = Color.Black.copy(alpha = 0.82f),
                    border = BorderStroke(2.dp, if (isGo) AccentGreen else HunterButton),
                ) {
                    Text(
                        text = countdownBanner,
                        color = if (isGo) AccentGreen else Color.White,
                        fontFamily = GoogleSansDisplay,
                        fontSize = if (isGo) 52.sp else 36.sp,
                        fontWeight = FontWeight.Bold,
                        modifier = Modifier.padding(horizontal = 28.dp, vertical = 18.dp),
                    )
                }
            }
        }

        // Bottom huge Reps + Set Timer + Start/End button
        Column(
            modifier = Modifier
                .fillMaxWidth()
                .padding(horizontal = 16.dp, vertical = 12.dp),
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

            // Always show BOTH Reps and Set Timer side-by-side
            Row(
                modifier = Modifier.fillMaxWidth(),
                horizontalArrangement = Arrangement.SpaceEvenly,
                verticalAlignment = Alignment.CenterVertically,
            ) {
                Column(horizontalAlignment = Alignment.CenterHorizontally) {
                    Text(
                        text = "$repCount / ${exercise.targetReps}",
                        color = Color.White,
                        fontFamily = GoogleSansDisplay,
                        fontSize = 36.sp,
                        fontWeight = FontWeight.SemiBold,
                    )
                    Text(
                        text = "Reps",
                        color = MutedText,
                        fontFamily = GoogleSansText,
                        fontSize = 12.sp,
                    )
                }
                Column(horizontalAlignment = Alignment.CenterHorizontally) {
                    Text(
                        text = formatClock(setElapsedSec),
                        color = if (isSetActive) AccentGreen else MutedText,
                        fontFamily = GoogleSansDisplay,
                        fontSize = 36.sp,
                        fontWeight = FontWeight.SemiBold,
                    )
                    Text(
                        text = "Set time",
                        color = MutedText,
                        fontFamily = GoogleSansText,
                        fontSize = 12.sp,
                    )
                }
            }

            Button(
                onClick = onToggleSet,
                modifier = Modifier
                    .fillMaxWidth()
                    .height(54.dp),
                shape = RoundedCornerShape(16.dp),
                colors = ButtonDefaults.buttonColors(
                    containerColor = if (isSetActive) Color(0xFFB83B3B) else HunterButton,
                    contentColor = Color.White,
                ),
            ) {
                Text(
                    text = when {
                        isSetActive -> "End Set"
                        !countdownBanner.isNullOrBlank() && !countdownBanner.equals("Go", ignoreCase = true) -> "Start Now"
                        else -> "Start Set"
                    },
                    fontFamily = GoogleSansDisplay,
                    fontSize = 17.sp,
                    fontWeight = FontWeight.SemiBold,
                )
            }
        }
    }
}

/**
 * Screen 5 — CUJ 5: Between-Set Rest, Adaptive Timer & Coach Debrief.
 * Always displays a live rest timer (elapsed + countdown/overtime) and supports early starts.
 */
/** Says whether the finished set is really stored, not just finished on the phone. */
@Composable
private fun SaveStatusLine(connectionState: ConnectionState, status: SaveStatus?) {
    val failed = status?.failedSets ?: 0
    val pending = status?.pendingSets ?: 0
    val (text, color) = when {
        failed > 0 -> "${countSets(failed)} couldn't be saved. Details are in the Brain's log." to DangerColor
        connectionState != ConnectionState.CONNECTED && (status == null || pending > 0) ->
            if (connectionState == ConnectionState.DISCONNECTED) {
                "Brain disconnected. Can't confirm this set was saved." to DangerColor
            } else {
                "Reconnecting to the Brain. This set isn't saved yet." to WarnColor
            }
        status == null -> "Saving…" to MutedText
        pending > 0 -> "${countSets(pending)} not saved yet. The Brain is still trying." to WarnColor
        else -> "Saved" to AccentGreen
    }
    Text(text = text, color = color, fontFamily = GoogleSansText, fontSize = 13.sp)
}

@Composable
fun RestAndCoachScreen(
    exercise: PlannedExercise,
    connectionState: ConnectionState,
    brain: BrainStatus,
    saveStatus: SaveStatus?,
    lastSet: CompletedSetSummary,
    hasMoreSets: Boolean,
    restElapsedSec: Int,
    targetRestSec: Int,
    sessionElapsedSec: Int,
    targetDurationMin: Int?,
    onOpenMenu: () -> Unit,
    onAdjustWeight: (Double) -> Unit,
    onToggleWeightUnit: () -> Unit,
    onStartNextSet: () -> Unit,
    onNextExercise: () -> Unit,
    onRealign: () -> Unit,
    onPushToTalk: () -> Unit,
) {
    val remaining = targetRestSec - restElapsedSec
    val isOvertime = remaining < 0

    Column(
        modifier = Modifier
            .fillMaxSize()
            .background(PageBg)
            .statusBarsPadding()
            .navigationBarsPadding()
            .verticalScroll(rememberScrollState())
            .padding(horizontal = 16.dp, vertical = 12.dp),
        verticalArrangement = Arrangement.spacedBy(16.dp),
    ) {
        // Top bar
        Row(
            modifier = Modifier.fillMaxWidth(),
            horizontalArrangement = Arrangement.SpaceBetween,
            verticalAlignment = Alignment.CenterVertically,
        ) {
            Row(
                verticalAlignment = Alignment.CenterVertically,
                horizontalArrangement = Arrangement.spacedBy(10.dp),
            ) {
                Text(
                    text = "☰",
                    color = TextPrimary,
                    fontSize = 22.sp,
                    modifier = Modifier
                        .clickable(onClick = onOpenMenu)
                        .padding(horizontal = 4.dp, vertical = 2.dp),
                )
                Text(
                    text = formatSessionClock(sessionElapsedSec, targetDurationMin),
                    color = AccentGreen,
                    fontFamily = GoogleSansText,
                    fontSize = 13.sp,
                    modifier = Modifier
                        .background(AccentSurface, RoundedCornerShape(10.dp))
                        .padding(horizontal = 10.dp, vertical = 5.dp),
                )
            }
            Row(verticalAlignment = Alignment.CenterVertically) {
                BrainStatusLight(brain)
                TextButton(onClick = onRealign) {
                    Text("Re-align", color = SoftTeal, fontFamily = GoogleSansText)
                }
            }
        }

        // Big Rest Timer card
        Surface(
            color = CardSurface,
            shape = RoundedCornerShape(20.dp),
            border = BorderStroke(1.dp, if (isOvertime) Color(0xFF5D4037) else CardBorder),
            modifier = Modifier.fillMaxWidth(),
        ) {
            Column(
                modifier = Modifier
                    .fillMaxWidth()
                    .padding(vertical = 22.dp, horizontal = 16.dp),
                horizontalAlignment = Alignment.CenterHorizontally,
                verticalArrangement = Arrangement.spacedBy(6.dp),
            ) {
                Text(
                    text = if (isOvertime) "Rest complete · Ready when you are" else "Rest timer",
                    color = if (isOvertime) Color(0xFFFFD54F) else MutedText,
                    fontFamily = GoogleSansText,
                    fontSize = 13.sp,
                )
                Text(
                    text = formatClock(restElapsedSec),
                    color = if (isOvertime) Color(0xFFFFD54F) else AccentGreen,
                    fontFamily = GoogleSansDisplay,
                    fontSize = 54.sp,
                    fontWeight = FontWeight.SemiBold,
                )
                Text(
                    text = if (isOvertime) {
                        "Target ${formatClock(targetRestSec)} (+${formatClock(-remaining)} over)"
                    } else {
                        "${formatClock(remaining)} remaining of ${formatClock(targetRestSec)}"
                    },
                    color = MutedText,
                    fontFamily = GoogleSansText,
                    fontSize = 13.sp,
                )
            }
        }

        // Last Set Summary & Coach Debrief
        Surface(
            color = CardSurface,
            shape = RoundedCornerShape(16.dp),
            border = BorderStroke(1.dp, CardBorder),
            modifier = Modifier.fillMaxWidth(),
        ) {
            Column(
                modifier = Modifier.padding(16.dp),
                verticalArrangement = Arrangement.spacedBy(8.dp),
            ) {
                Text(
                    text = "${exercise.name} · Set ${lastSet.setNumber} complete",
                    color = MutedText,
                    fontFamily = GoogleSansText,
                    fontSize = 12.sp,
                )
                Text(
                    text = "${lastSet.reps} reps · ${formatClock(lastSet.durationSec)} · ${formatWeight(lastSet.weightKg, exercise.weightUnit)}",
                    color = TextPrimary,
                    fontFamily = GoogleSansDisplay,
                    fontSize = 19.sp,
                    fontWeight = FontWeight.SemiBold,
                )
                SaveStatusLine(connectionState, saveStatus)
                Text(
                    text = lastSet.debriefText
                        ?: if (lastSet.formFlags.isEmpty()) {
                            "Clean reps! Keep the same groove on the next set."
                        } else {
                            "Flags: ${lastSet.formFlags.joinToString(", ")}"
                        },
                    color = WarnColor,
                    fontFamily = GoogleSansText,
                    fontSize = 14.sp,
                )

                if (hasMoreSets) {
                    val step = exercise.weightUnit.step
                    val stepLabel = if (step % 1.0 == 0.0) step.toInt().toString() else step.toString()
                    HorizontalDivider(color = CardBorder, modifier = Modifier.padding(vertical = 4.dp))
                    Row(
                        modifier = Modifier.fillMaxWidth(),
                        horizontalArrangement = Arrangement.SpaceBetween,
                        verticalAlignment = Alignment.CenterVertically,
                    ) {
                        Row(
                            verticalAlignment = Alignment.CenterVertically,
                            horizontalArrangement = Arrangement.spacedBy(8.dp),
                        ) {
                            Text("Next load", color = MutedText, fontFamily = GoogleSansText, fontSize = 13.sp)
                            Text(
                                text = exercise.weightUnit.label,
                                color = AccentGreen,
                                fontFamily = GoogleSansText,
                                fontSize = 12.sp,
                                fontWeight = FontWeight.SemiBold,
                                modifier = Modifier
                                    .background(AccentSurface, RoundedCornerShape(8.dp))
                                    .border(1.dp, AccentBorder, RoundedCornerShape(8.dp))
                                    .clickable(onClick = onToggleWeightUnit)
                                    .padding(horizontal = 8.dp, vertical = 3.dp),
                            )
                        }
                        Row(
                            verticalAlignment = Alignment.CenterVertically,
                            horizontalArrangement = Arrangement.spacedBy(8.dp),
                        ) {
                            OutlinedButton(onClick = { onAdjustWeight(-step) }) {
                                Text("-$stepLabel", color = TextPrimary, fontFamily = GoogleSansText)
                            }
                            Text(
                                text = formatWeight(exercise.weightKg, exercise.weightUnit, compactBodyweight = true),
                                color = TextPrimary,
                                fontFamily = GoogleSansDisplay,
                                fontSize = 15.sp,
                                fontWeight = FontWeight.SemiBold,
                            )
                            OutlinedButton(onClick = { onAdjustWeight(step) }) {
                                Text("+$stepLabel", color = TextPrimary, fontFamily = GoogleSansText)
                            }
                        }
                    }
                }
            }
        }

        // Actions
        if (hasMoreSets) {
            Button(
                onClick = onStartNextSet,
                modifier = Modifier
                    .fillMaxWidth()
                    .height(52.dp),
                shape = RoundedCornerShape(14.dp),
                colors = ButtonDefaults.buttonColors(
                    containerColor = HunterButton,
                    contentColor = Color.White,
                ),
            ) {
                Text(
                    text = "Start Set ${lastSet.setNumber + 1} of ${exercise.targetSets}",
                    fontFamily = GoogleSansText,
                    fontWeight = FontWeight.SemiBold,
                    fontSize = 15.sp,
                )
            }
        }

        Row(
            modifier = Modifier.fillMaxWidth(),
            horizontalArrangement = Arrangement.spacedBy(10.dp),
        ) {
            OutlinedButton(
                onClick = onNextExercise,
                modifier = Modifier.weight(1f),
                shape = RoundedCornerShape(12.dp),
                border = BorderStroke(1.dp, CardBorder),
            ) {
                Text(
                    text = if (hasMoreSets) "Finish Exercise" else "Next Exercise →",
                    color = TextPrimary,
                    fontFamily = GoogleSansText,
                )
            }
            OutlinedButton(
                onClick = onPushToTalk,
                modifier = Modifier.weight(1f),
                shape = RoundedCornerShape(12.dp),
                border = BorderStroke(1.dp, AccentBorder),
            ) {
                Text("Ask Coach (PTT)", color = AccentGreen, fontFamily = GoogleSansText)
            }
        }
    }
}

/**
 * Optional Exercise Demo & Instructions dialog/sheet launched from Screen 2 (Up Next).
 * Renders a smooth built-in looping wireframe demo today, with a clean slot to play low-bitrate
 * HEVC/MP4 demonstration clips served by the Brain once added to exercises/media/.
 */
@Composable
fun ExerciseInstructionsDialog(
    exercise: PlannedExercise,
    onDismiss: () -> Unit,
    onProceedToAlign: () -> Unit,
) {
    var phase by remember { mutableFloatStateOf(0f) }
    LaunchedEffect(Unit) {
        while (true) {
            phase = (phase + 0.06f) % (2f * PI.toFloat())
            delay(40)
        }
    }

    val demoFrame = remember(phase) { buildDemoWireframe(phase) }

    AlertDialog(
        onDismissRequest = onDismiss,
        containerColor = CardSurface,
        titleContentColor = TextPrimary,
        textContentColor = MutedText,
        title = {
            Column {
                Text(
                    text = exercise.name,
                    fontFamily = GoogleSansDisplay,
                    fontSize = 20.sp,
                    fontWeight = FontWeight.SemiBold,
                )
                Text(
                    text = "Form demo & cues",
                    color = AccentGreen,
                    fontFamily = GoogleSansText,
                    fontSize = 12.sp,
                )
            }
        },
        text = {
            Column(
                modifier = Modifier.verticalScroll(rememberScrollState()),
                verticalArrangement = Arrangement.spacedBy(10.dp),
            ) {
                Box(
                    modifier = Modifier
                        .fillMaxWidth()
                        .height(180.dp)
                        .background(Color.Black, RoundedCornerShape(12.dp))
                        .border(1.dp, CardBorder, RoundedCornerShape(12.dp)),
                ) {
                    WireframeCanvas(
                        frame = demoFrame,
                        highlightJoints = emptySet(),
                        modifier = Modifier.fillMaxSize(),
                        showSafeZone = false,
                    )
                    Text(
                        text = "Demo loop",
                        color = MutedText,
                        fontFamily = GoogleSansText,
                        fontSize = 11.sp,
                        modifier = Modifier
                            .align(Alignment.TopEnd)
                            .padding(8.dp),
                    )
                }

                Text(
                    text = "Key cues",
                    color = TextPrimary,
                    fontFamily = GoogleSansText,
                    fontWeight = FontWeight.SemiBold,
                    fontSize = 14.sp,
                )
                for (cue in exercise.cues) {
                    Text(
                        text = "• $cue",
                        fontFamily = GoogleSansText,
                        fontSize = 13.sp,
                    )
                }

                Text(
                    text = "Camera placement",
                    color = TextPrimary,
                    fontFamily = GoogleSansText,
                    fontWeight = FontWeight.SemiBold,
                    fontSize = 14.sp,
                )
                Text(
                    text = exercise.cameraHint,
                    fontFamily = GoogleSansText,
                    fontSize = 13.sp,
                )
            }
        },
        confirmButton = {
            TextButton(onClick = onProceedToAlign) {
                Text("Got it → Align", color = AccentGreen, fontFamily = GoogleSansText)
            }
        },
        dismissButton = {
            TextButton(onClick = onDismiss) {
                Text("Close", color = MutedText, fontFamily = GoogleSansText)
            }
        },
    )
}

private fun buildDemoWireframe(phase: Float): PoseFrame {
    val depth = ((sin(phase - PI.toFloat() / 2f) + 1f) * 0.5f) // 0 = standing, 1 = bottom
    val drop = depth * 0.18f
    val lms = Array(PoseFrame.LANDMARK_COUNT) { ImageLandmark(0.5f, 0.5f, 0f) }
    fun set(idx: Int, x: Float, y: Float) {
        lms[idx] = ImageLandmark(x, y, 0.99f)
    }
    set(0, 0.50f, 0.16f + drop)
    set(11, 0.42f, 0.28f + drop)
    set(12, 0.58f, 0.28f + drop)
    set(13, 0.35f, 0.38f + drop)
    set(14, 0.65f, 0.38f + drop)
    set(15, 0.36f, 0.28f + drop)
    set(16, 0.64f, 0.28f + drop)
    set(23, 0.44f, 0.52f + drop)
    set(24, 0.56f, 0.52f + drop)
    set(25, 0.40f - depth * 0.05f, 0.72f + drop * 0.15f)
    set(26, 0.60f + depth * 0.05f, 0.72f + drop * 0.15f)
    set(27, 0.43f, 0.90f)
    set(28, 0.57f, 0.90f)
    return PoseFrame(
        cameraSlot = 0u,
        frameSeq = 0u,
        tsDeltaMs = 0,
        flags = PoseFrameFlags.TARGET_LOCKED,
        targetScore = 1f,
        aspectRatio = 0.75f,
        imageLandmarks = lms,
        worldLandmarks = null,
    )
}
