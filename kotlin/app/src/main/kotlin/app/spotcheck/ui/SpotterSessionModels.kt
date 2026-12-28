package app.spotcheck.ui

import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import app.spotcheck.protocol.PoseFrame
import kotlinx.coroutines.delay
import kotlin.math.roundToInt

enum class WeightUnit(val label: String, val step: Double) {
    LB("lb", 5.0),
    KG("kg", 2.5),
}

const val LB_PER_KG: Double = 2.20462262185

fun kgToDisplay(weightKg: Double, unit: WeightUnit): Double = when (unit) {
    WeightUnit.KG -> (weightKg * 2.0).roundToInt() / 2.0
    WeightUnit.LB -> (weightKg * LB_PER_KG * 2.0).roundToInt() / 2.0
}

fun displayToKg(displayWeight: Double, unit: WeightUnit): Double = when (unit) {
    WeightUnit.KG -> displayWeight.coerceAtLeast(0.0)
    WeightUnit.LB -> (displayWeight.coerceAtLeast(0.0) / LB_PER_KG)
}

fun formatWeight(weightKg: Double, unit: WeightUnit, compactBodyweight: Boolean = false): String {
    if (weightKg <= 0.001) return if (compactBodyweight) "BW" else "Bodyweight"
    val v = kgToDisplay(weightKg, unit)
    val num = if (v % 1.0 == 0.0) v.toInt().toString() else String.format("%.1f", v)
    return "$num ${unit.label}"
}

enum class SpotterStep {
    LOBBY,
    UP_NEXT,
    ALIGNMENT,
    LIVE_SET,
    REST,
}

data class PlannedExercise(
    val id: String,
    val name: String,
    val equipment: String,
    val targetSets: Int,
    val targetReps: Int,
    val weightKg: Double,
    val weightUnit: WeightUnit = WeightUnit.LB,
    val restSeconds: Int,
    val cameraHint: String,
    val cues: List<String>,
    val isFirstTime: Boolean = false,
)

data class CompletedSetSummary(
    val setNumber: Int,
    val reps: Int,
    val durationSec: Int,
    val weightKg: Double,
    val formFlags: List<String>,
    val debriefText: String?,
)

fun formatClock(totalSeconds: Int): String {
    val clamped = totalSeconds.coerceAtLeast(0)
    val mins = clamped / 60
    val secs = clamped % 60
    return "$mins:${secs.toString().padStart(2, '0')}"
}

fun formatSessionClock(elapsedSeconds: Int, targetMinutes: Int?): String {
    val mins = (elapsedSeconds / 60).coerceAtLeast(0)
    return if (targetMinutes != null) "${mins}m / ${targetMinutes}m" else "${mins}m"
}

val DefaultAlphaExercises: List<PlannedExercise> = listOf(
    PlannedExercise(
        id = "back_squat",
        name = "Barbell Back Squat",
        equipment = "Squat Rack",
        targetSets = 4,
        targetReps = 5,
        weightKg = displayToKg(225.0, WeightUnit.LB),
        weightUnit = WeightUnit.LB,
        restSeconds = 120,
        cameraHint = "Place primary at 45° front-side; optional companion at 90° side.",
        cues = listOf(
            "Brace core and sit hips back between knees.",
            "Keep knees tracking over toes — avoid cave-in.",
            "Reach hip crease below knee, then drive straight up.",
        ),
        isFirstTime = false,
    ),
    PlannedExercise(
        id = "romanian_deadlift",
        name = "Romanian Deadlift",
        equipment = "Barbell",
        targetSets = 3,
        targetReps = 8,
        weightKg = displayToKg(185.0, WeightUnit.LB),
        weightUnit = WeightUnit.LB,
        restSeconds = 90,
        cameraHint = "Side 90° view captures hip hinge and neutral spine best.",
        cues = listOf(
            "Soft knee bend, push hips straight back.",
            "Keep bar close to thighs and spine neutral.",
            "Squeeze glutes at lockout without leaning back.",
        ),
        isFirstTime = true,
    ),
    PlannedExercise(
        id = "pull_up",
        name = "Pull-Up",
        equipment = "Pull-Up Bar",
        targetSets = 3,
        targetReps = 8,
        weightKg = 0.0,
        restSeconds = 90,
        cameraHint = "Front or rear view showing full arm extension at bottom.",
        cues = listOf(
            "Start from a controlled dead hang with shoulders active.",
            "Pull elbows down toward ribs until chin clears bar.",
            "Lower smoothly under control.",
        ),
        isFirstTime = false,
    ),
    PlannedExercise(
        id = "plank",
        name = "Forearm Plank",
        equipment = "Floor Mat",
        targetSets = 3,
        targetReps = 60,
        weightKg = 0.0,
        restSeconds = 60,
        cameraHint = "Low side 90° angle showing shoulders, hips, and ankles in one line.",
        cues = listOf(
            "Stack elbows directly under shoulders.",
            "Squeeze glutes and brace abs to prevent hip sag.",
            "Breathe steadily throughout the hold.",
        ),
        isFirstTime = false,
    ),
)

/** Returns [frame] until no newer one has arrived for a second, so a lifter who left stops showing as tracked. */
@Composable
fun rememberLiveFrame(frame: PoseFrame?): PoseFrame? {
    var expired by remember { mutableStateOf<PoseFrame?>(null) }
    LaunchedEffect(frame) {
        delay(1_000)
        expired = frame
    }
    return frame.takeUnless { it === expired }
}

/**
 * Simple helper to estimate whether a PoseFrame looks roughly "Front" vs "Side" based on
 * normalized shoulder width (11 <-> 12). Useful as a live hint in Alignment Mode.
 */
fun estimateCameraAngleTag(frame: PoseFrame?): String {
    if (frame == null || !frame.isTargetLocked) return "Searching…"
    val l = frame.imageLandmarks[11]
    val r = frame.imageLandmarks[12]
    if (l.visibility < 0.5f || r.visibility < 0.5f) return "Side"
    val dx = kotlin.math.abs(l.x - r.x)
    return if (dx >= 0.14f) "Front" else "Side"
}
