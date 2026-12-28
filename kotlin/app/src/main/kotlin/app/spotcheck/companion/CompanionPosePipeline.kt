package app.spotcheck.companion

import android.content.Context
import android.graphics.Bitmap
import android.graphics.Matrix
import android.os.SystemClock
import android.util.Log
import android.util.Size
import android.view.OrientationEventListener
import android.view.Surface
import androidx.camera.core.CameraSelector
import androidx.camera.core.ImageAnalysis
import androidx.camera.core.ImageProxy
import androidx.camera.core.resolutionselector.ResolutionSelector
import androidx.camera.core.resolutionselector.ResolutionStrategy
import androidx.camera.lifecycle.ProcessCameraProvider
import androidx.core.content.ContextCompat
import androidx.lifecycle.LifecycleOwner
import app.spotcheck.ble.BleSensorMode
import app.spotcheck.protocol.ImageLandmark
import app.spotcheck.protocol.PoseFrame
import app.spotcheck.protocol.PoseFrameFlags
import app.spotcheck.protocol.WorldLandmark
import com.google.mediapipe.framework.image.BitmapImageBuilder
import com.google.mediapipe.tasks.core.BaseOptions
import com.google.mediapipe.tasks.core.Delegate
import com.google.mediapipe.tasks.vision.core.RunningMode
import com.google.mediapipe.tasks.vision.poselandmarker.PoseLandmarker
import com.google.mediapipe.tasks.vision.poselandmarker.PoseLandmarkerResult
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import java.util.concurrent.Executors
import java.util.concurrent.atomic.AtomicInteger

/** How much of the lifter the companion camera can see. */
enum class BodyView { NONE, PARTIAL, FULL }

/**
 * Low-power silent sensor pose pipeline used when SpotCheck runs in Companion Mode.
 * - ImageAnalysis ONLY (no Preview, no VideoCapture)
 * - Uses Lite pose model @ 480x360 capped at 15-20 fps
 * - Sleeps at 0 fps inference automatically during IDLE between sets
 */
class CompanionPosePipeline(
    private val context: Context,
    private val lifecycleOwner: LifecycleOwner,
    private val onPoseFrame: (PoseFrame) -> Unit,
) {
    private val executor = Executors.newSingleThreadExecutor()
    private val lock = Any()
    private val seq = AtomicInteger(0)

    private val _fps = MutableStateFlow(0)
    val fps: StateFlow<Int> = _fps

    private val _bodyView = MutableStateFlow(BodyView.NONE)
    val bodyView: StateFlow<BodyView> = _bodyView

    @Volatile private var stopped = false
    @Volatile private var mode = BleSensorMode.IDLE
    @Volatile private var minFrameIntervalMs = 55L
    @Volatile private var lastProcessedMs = 0L

    private var landmarker: PoseLandmarker? = null
    private var provider: ProcessCameraProvider? = null
    private var analysis: ImageAnalysis? = null
    private var orientationListener: OrientationEventListener? = null
    private var lastAspectRatio = 0.75f
    private var fpsWindowStartMs = SystemClock.elapsedRealtime()
    private var fpsWindowFrames = 0

    fun setControl(newMode: BleSensorMode, targetFps: Int) {
        mode = newMode
        val clamped = targetFps.coerceIn(1, 24)
        minFrameIntervalMs = if (newMode == BleSensorMode.IDLE) Long.MAX_VALUE else (1000L / clamped)
        if (newMode == BleSensorMode.IDLE) {
            _fps.value = 0
            _bodyView.value = BodyView.NONE
        }
    }

    fun start() {
        stopped = false
        executor.execute {
            if (stopped) return@execute
            val created = createLandmarker(Delegate.GPU) ?: createLandmarker(Delegate.CPU)
            synchronized(lock) {
                if (stopped) {
                    runCatching { created?.close() }
                } else {
                    landmarker = created
                }
            }
        }

        val future = ProcessCameraProvider.getInstance(context)
        future.addListener({
            if (stopped) return@addListener
            val p = future.get()
            provider = p

            val res = ResolutionSelector.Builder()
                .setResolutionStrategy(
                    ResolutionStrategy(Size(480, 360), ResolutionStrategy.FALLBACK_RULE_CLOSEST_HIGHER_THEN_LOWER),
                )
                .build()

            val imgAnalysis = ImageAnalysis.Builder()
                .setResolutionSelector(res)
                .setOutputImageFormat(ImageAnalysis.OUTPUT_IMAGE_FORMAT_RGBA_8888)
                .setBackpressureStrategy(ImageAnalysis.STRATEGY_KEEP_ONLY_LATEST)
                .build()

            imgAnalysis.setAnalyzer(executor) { proxy -> analyze(proxy) }
            analysis = imgAnalysis

            orientationListener?.disable()
            orientationListener = object : OrientationEventListener(context) {
                override fun onOrientationChanged(orientation: Int) {
                    if (orientation == ORIENTATION_UNKNOWN) return
                    val rotation = when (orientation) {
                        in 45..134 -> Surface.ROTATION_270
                        in 135..224 -> Surface.ROTATION_180
                        in 225..314 -> Surface.ROTATION_90
                        else -> Surface.ROTATION_0
                    }
                    analysis?.targetRotation = rotation
                }
            }.also { it.enable() }

            p.unbindAll()
            // Front camera, so the companion's screen (tracking status, privacy banner) faces the lifter.
            p.bindToLifecycle(lifecycleOwner, CameraSelector.DEFAULT_FRONT_CAMERA, imgAnalysis)
        }, ContextCompat.getMainExecutor(context))
    }

    fun stop() {
        stopped = true
        orientationListener?.disable()
        orientationListener = null
        analysis?.clearAnalyzer()
        analysis = null
        provider?.unbindAll()
        provider = null
        _fps.value = 0

        executor.execute {
            synchronized(lock) {
                runCatching { landmarker?.close() }
                landmarker = null
            }
        }
    }

    private fun createLandmarker(delegate: Delegate): PoseLandmarker? = runCatching {
        val base = BaseOptions.builder()
            .setModelAssetPath("pose_landmarker_lite.task")
            .setDelegate(delegate)
            .build()

        val opts = PoseLandmarker.PoseLandmarkerOptions.builder()
            .setBaseOptions(base)
            .setRunningMode(RunningMode.LIVE_STREAM)
            .setNumPoses(2)
            .setMinPoseDetectionConfidence(0.55f)
            .setMinPosePresenceConfidence(0.55f)
            .setMinTrackingConfidence(0.55f)
            .setResultListener { res, _ -> onResult(res) }
            .build()

        PoseLandmarker.createFromOptions(context, opts)
    }.getOrNull()

    private fun analyze(proxy: ImageProxy) {
        try {
            if (stopped || mode == BleSensorMode.IDLE) return

            val now = SystemClock.elapsedRealtime()
            if (now - lastProcessedMs < minFrameIntervalMs) return
            lastProcessedMs = now

            val rot = proxy.imageInfo.rotationDegrees
            val raw = proxy.toBitmap()
            val upright = if (rot != 0) {
                val m = Matrix().apply { postRotate(rot.toFloat()) }
                Bitmap.createBitmap(raw, 0, 0, raw.width, raw.height, m, false)
            } else {
                raw
            }

            lastAspectRatio = upright.width.toFloat() / upright.height.toFloat()
            val mpImage = BitmapImageBuilder(upright).build()

            synchronized(lock) {
                if (!stopped) {
                    runCatching { landmarker?.detectAsync(mpImage, now) }
                }
            }
        } finally {
            proxy.close()
        }
    }

    private fun onResult(result: PoseLandmarkerResult) {
        if (stopped || mode == BleSensorMode.IDLE) return
        updateFps()

        val poses = result.landmarks()
        if (poses.isEmpty()) {
            _bodyView.value = BodyView.NONE
            return
        }

        val lms = poses[0]
        if (lms.size < PoseFrame.LANDMARK_COUNT) return

        val imageLm = Array(PoseFrame.LANDMARK_COUNT) { i ->
            val lm = lms[i]
            val inBounds = lm.x() in 0f..1f && lm.y() in 0f..1f
            ImageLandmark(
                x = lm.x().coerceIn(0f, 1f),
                y = lm.y().coerceIn(0f, 1f),
                visibility = if (inBounds) lm.visibility().orElse(0.9f) else 0f,
            )
        }

        val worldPoses = result.worldLandmarks()
        val worldLm = if (worldPoses.isNotEmpty() && worldPoses[0].size >= PoseFrame.LANDMARK_COUNT) {
            val w = worldPoses[0]
            Array(PoseFrame.LANDMARK_COUNT) { i -> WorldLandmark(w[i].x(), w[i].y(), w[i].z()) }
        } else {
            null
        }

        var flags = PoseFrameFlags.TARGET_LOCKED
        if (worldLm != null) flags = flags or PoseFrameFlags.HAS_WORLD
        if (poses.size > 1) flags = flags or PoseFrameFlags.MULTI_PERSON

        val frame = PoseFrame(
            cameraSlot = 1u,
            frameSeq = seq.incrementAndGet().toUInt(),
            tsDeltaMs = (result.timestampMs() and 0x7FFFFFFFL).toInt(),
            flags = flags,
            targetScore = 0.9f,
            aspectRatio = lastAspectRatio,
            imageLandmarks = imageLm,
            worldLandmarks = worldLm,
        )
        _bodyView.value = if (frame.isFullBodyVisible) BodyView.FULL else BodyView.PARTIAL
        if (frame.frameSeq.toInt() % 20 == 0) {
            Log.d("SpotCheckPose", "companion ${frame.describeBodyVisibility()}")
        }
        onPoseFrame(frame)
    }

    private fun updateFps() {
        fpsWindowFrames++
        val now = SystemClock.elapsedRealtime()
        val elapsed = now - fpsWindowStartMs
        if (elapsed >= 1000L) {
            _fps.value = ((fpsWindowFrames * 1000L) / elapsed).toInt()
            fpsWindowFrames = 0
            fpsWindowStartMs = now
        }
    }
}
