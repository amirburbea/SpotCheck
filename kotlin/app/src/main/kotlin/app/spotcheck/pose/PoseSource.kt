package app.spotcheck.pose

import android.os.SystemClock
import app.spotcheck.protocol.ImageLandmark
import app.spotcheck.protocol.PoseFrame
import app.spotcheck.protocol.PoseFrameFlags
import app.spotcheck.protocol.WorldLandmark
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Job
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.isActive
import kotlinx.coroutines.launch
import kotlin.math.PI
import kotlin.math.cos
import kotlin.math.sin

/**
 * Decoupled pose stream source. Swap SyntheticDemoPoseSource -> CameraX + MediaPipe PoseLandmarker
 * (ImageAnalysis-only, zero Preview/VideoCapture) without changing UI or BrainClient.
 */
interface PoseSource {
    val latestFrame: StateFlow<PoseFrame?>
    fun start(onFrame: (PoseFrame) -> Unit)
    fun stop()
}

/**
 * Alpha smoke-test pose source that emits a smooth animated wireframe squat at 20 fps so you can
 * test Rear Display Mode, wireframe rendering, and live wss:// Brain rep-counting immediately.
 */
class SyntheticSquatPoseSource(
    private val scope: CoroutineScope,
) : PoseSource {
    private val _latestFrame = MutableStateFlow<PoseFrame?>(null)
    override val latestFrame: StateFlow<PoseFrame?> = _latestFrame

    private var job: Job? = null

    override fun start(onFrame: (PoseFrame) -> Unit) {
        if (job != null) return
        job = scope.launch {
            var seq = 1u
            var animMs = 0
            while (isActive) {
                val phase = (animMs % 3000) / 3000f * (2f * PI.toFloat())
                val squatDepth = (1f - cos(phase)) * 0.5f // 0 = standing, 1 = bottom
                val monoMs = (SystemClock.elapsedRealtime() and 0x7FFFFFFFL).toInt()
                val frame = buildAnimatedFrame(seq++, monoMs, squatDepth)
                _latestFrame.value = frame
                onFrame(frame)
                animMs += 50
                delay(50) // 20 fps
            }
        }
    }

    override fun stop() {
        job?.cancel()
        job = null
    }

    private fun buildAnimatedFrame(seq: UInt, tsDeltaMs: Int, depth: Float): PoseFrame {
        val hipDrop = depth * 0.14f
        val kneeBend = depth * 0.05f
        val img = Array(PoseFrame.LANDMARK_COUNT) { ImageLandmark(0.5f, 0.5f, 0.95f) }

        // Head / torso / limbs in normalized [0..1] canvas coordinates
        img[0] = ImageLandmark(0.50f, 0.18f + hipDrop, 0.98f) // nose
        img[11] = ImageLandmark(0.40f, 0.30f + hipDrop, 0.98f) // left_shoulder
        img[12] = ImageLandmark(0.60f, 0.30f + hipDrop, 0.98f) // right_shoulder
        img[13] = ImageLandmark(0.34f, 0.42f + hipDrop, 0.95f) // left_elbow
        img[14] = ImageLandmark(0.66f, 0.42f + hipDrop, 0.95f) // right_elbow
        img[15] = ImageLandmark(0.32f, 0.52f + hipDrop, 0.92f) // left_wrist
        img[16] = ImageLandmark(0.68f, 0.52f + hipDrop, 0.92f) // right_wrist
        img[23] = ImageLandmark(0.43f, 0.54f + hipDrop, 0.98f) // left_hip
        img[24] = ImageLandmark(0.57f, 0.54f + hipDrop, 0.98f) // right_hip
        img[25] = ImageLandmark(0.41f - kneeBend, 0.72f + hipDrop * 0.35f, 0.98f) // left_knee
        img[26] = ImageLandmark(0.59f + kneeBend, 0.72f + hipDrop * 0.35f, 0.98f) // right_knee
        img[27] = ImageLandmark(0.42f, 0.88f, 0.98f) // left_ankle
        img[28] = ImageLandmark(0.58f, 0.88f, 0.98f) // right_ankle

        // Metric world landmarks matching kneeAngle from 170 deg (standing) -> 85 deg (deep squat)
        val kneeDeg = 170f - (depth * 85f)
        val rad = kneeDeg * (PI.toFloat() / 180f)
        val world = Array(PoseFrame.LANDMARK_COUNT) { WorldLandmark(0f, 0f, 0f) }
        world[11] = WorldLandmark(-0.18f, -1.0f, 0f)
        world[12] = WorldLandmark(0.18f, -1.0f, 0f)
        world[23] = WorldLandmark(-0.15f, -0.5f, 0f)
        world[24] = WorldLandmark(0.15f, -0.5f, 0f)
        world[25] = WorldLandmark(-0.15f, 0f, 0f)
        world[26] = WorldLandmark(0.15f, 0f, 0f)
        world[27] = WorldLandmark(-0.15f, -0.5f * cos(rad), 0.5f * sin(rad))
        world[28] = WorldLandmark(0.15f, -0.5f * cos(rad), 0.5f * sin(rad))

        return PoseFrame(
            cameraSlot = 0u,
            frameSeq = seq,
            tsDeltaMs = tsDeltaMs,
            flags = PoseFrameFlags.TARGET_LOCKED or PoseFrameFlags.HAS_WORLD,
            targetScore = 0.96f,
            aspectRatio = 0.75f,
            imageLandmarks = img,
            worldLandmarks = world,
        )
    }
}
