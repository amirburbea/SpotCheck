package app.spotcheck.ui

import androidx.compose.foundation.Canvas
import androidx.compose.runtime.Composable
import androidx.compose.ui.Modifier
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Size
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.PathEffect
import androidx.compose.ui.graphics.StrokeCap
import androidx.compose.ui.graphics.drawscope.Stroke
import androidx.compose.ui.unit.dp
import app.spotcheck.protocol.PoseFrame

private val SkeletonEdges = listOf(
    11 to 12, // shoulders
    11 to 13, 13 to 15, // left arm
    12 to 14, 14 to 16, // right arm
    11 to 23, 12 to 24, // torso sides
    23 to 24, // hips
    23 to 25, 25 to 27, // left leg
    24 to 26, 26 to 28, // right leg
)

/**
 * Reusable OLED-black privacy wireframe canvas (zero raw camera preview).
 * Mirrors X horizontally so both Front and Rear Display Mode behave like a natural gym mirror.
 */
@Composable
fun WireframeCanvas(
    frame: PoseFrame?,
    highlightJoints: Set<Int>,
    modifier: Modifier = Modifier,
    showSafeZone: Boolean = true,
) {
    Canvas(modifier = modifier) {
        if (showSafeZone) {
            val inset = 12.dp.toPx()
            val inSafeZone = frame != null && frame.isFullBodyVisible
            drawRect(
                color = if (inSafeZone) Color(0x6660A5FA) else Color(0x66F2C14E),
                topLeft = Offset(inset, inset),
                size = Size(size.width - inset * 2f, size.height - inset * 2f),
                style = Stroke(
                    width = 3f,
                    pathEffect = PathEffect.dashPathEffect(floatArrayOf(18f, 12f)),
                ),
            )
        }

        if (frame == null) return@Canvas
        val lms = frame.imageLandmarks

        fun pt(index: Int): Offset = Offset((1f - lms[index].x) * size.width, lms[index].y * size.height)

        // Neck line (nose to shoulder midpoint)
        if (lms[0].visibility >= 0.55f && lms[11].visibility >= 0.55f && lms[12].visibility >= 0.55f) {
            val shoulderMid = Offset(
                (1f - (lms[11].x + lms[12].x) * 0.5f) * size.width,
                (lms[11].y + lms[12].y) * 0.5f * size.height,
            )
            drawLine(
                color = Color(0xFF60A5FA),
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
                color = if (isWarn) Color(0xFFE06C65) else Color(0xFF60A5FA),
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
                color = if (isWarn) Color(0xFFE05252) else Color(0xFF93C5FD),
                radius = if (idx == 0) 16f else 8f,
                center = pt(idx),
            )
        }
    }
}
