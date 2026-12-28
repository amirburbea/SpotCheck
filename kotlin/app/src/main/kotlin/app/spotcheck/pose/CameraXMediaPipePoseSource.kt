package app.spotcheck.pose

import android.content.Context
import android.graphics.Bitmap
import android.graphics.Matrix
import android.os.SystemClock
import android.util.Log
import android.util.Size
import androidx.camera.core.CameraSelector
import androidx.camera.core.ImageAnalysis
import androidx.camera.core.ImageProxy
import androidx.camera.core.resolutionselector.ResolutionSelector
import androidx.camera.core.resolutionselector.ResolutionStrategy
import androidx.camera.lifecycle.ProcessCameraProvider
import androidx.core.content.ContextCompat
import androidx.lifecycle.LifecycleOwner
import app.spotcheck.protocol.ImageLandmark
import app.spotcheck.protocol.PoseFrame
import app.spotcheck.protocol.PoseFrameFlags
import app.spotcheck.protocol.WorldLandmark
import com.google.mediapipe.framework.image.BitmapImageBuilder
import com.google.mediapipe.tasks.core.BaseOptions
import com.google.mediapipe.tasks.core.Delegate
import com.google.mediapipe.tasks.vision.core.ImageProcessingOptions
import com.google.mediapipe.tasks.vision.core.RunningMode
import com.google.mediapipe.tasks.vision.poselandmarker.PoseLandmarker
import com.google.mediapipe.tasks.vision.poselandmarker.PoseLandmarkerResult
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import java.util.concurrent.Executors
import java.util.concurrent.atomic.AtomicInteger
import kotlin.math.hypot

/**
 * Privacy-first CameraX + MediaPipe PoseLandmarker source.
 * Binds ImageAnalysis ONLY (never Preview, never VideoCapture).
 * Uses MediaPipe GPU delegate, thread-safe lifecycle shutdown, and EMA landmark smoothing.
 */
class CameraXMediaPipePoseSource(
    private val context: Context,
    private val lifecycleOwner: LifecycleOwner,
    private val cameraSlot: UByte = 0u,
    private val modelAssetPath: String = DEFAULT_MODEL_ASSET,
    private val useRearCamera: Boolean = false,
) : PoseSource {

    private val _latestFrame = MutableStateFlow<PoseFrame?>(null)
    override val latestFrame: StateFlow<PoseFrame?> = _latestFrame

    private val _fps = MutableStateFlow(0)
    val fps: StateFlow<Int> = _fps

    private val analysisExecutor = Executors.newSingleThreadExecutor()
    private val landmarkerLock = Any()
    private val frameSeq = AtomicInteger(0)
    private val sessionStartMonoMs = SystemClock.elapsedRealtime()

    @Volatile private var stopped = false
    private var landmarker: PoseLandmarker? = null
    private var cameraProvider: ProcessCameraProvider? = null
    private var imageAnalysis: ImageAnalysis? = null
    private var onFrameCallback: ((PoseFrame) -> Unit)? = null

    private var lockedTorsoX: Float? = null
    private var lockedTorsoY: Float? = null
    private var smoothedImage: Array<ImageLandmark>? = null
    @Volatile private var lastRotationDegrees: Int = 0
    private var lastAspectRatio: Float = 0.75f
    private var fpsWindowStartMs: Long = SystemClock.elapsedRealtime()
    private var fpsWindowFrames: Int = 0

    override fun start(onFrame: (PoseFrame) -> Unit) {
        stopped = false
        onFrameCallback = onFrame

        // Initialize MediaPipe GPU/CPU graph on background executor so switching modes never blocks the UI thread.
        analysisExecutor.execute {
            if (stopped) return@execute
            val created = createLandmarker(Delegate.GPU) ?: createLandmarker(Delegate.CPU)
            synchronized(landmarkerLock) {
                if (stopped) {
                    runCatching { created?.close() }
                } else {
                    landmarker = created
                }
            }
        }

        val providerFuture = ProcessCameraProvider.getInstance(context)
        providerFuture.addListener({
            if (stopped) return@addListener
            val provider = providerFuture.get()
            cameraProvider = provider

            val resolutionSelector = ResolutionSelector.Builder()
                .setResolutionStrategy(
                    ResolutionStrategy(
                        Size(480, 360),
                        ResolutionStrategy.FALLBACK_RULE_CLOSEST_HIGHER_THEN_LOWER,
                    ),
                )
                .build()

            val analysis = ImageAnalysis.Builder()
                .setResolutionSelector(resolutionSelector)
                .setOutputImageFormat(ImageAnalysis.OUTPUT_IMAGE_FORMAT_RGBA_8888)
                .setBackpressureStrategy(ImageAnalysis.STRATEGY_KEEP_ONLY_LATEST)
                .build()

            analysis.setAnalyzer(analysisExecutor) { imageProxy ->
                processImage(imageProxy)
            }
            imageAnalysis = analysis

            val selector = if (useRearCamera) {
                CameraSelector.DEFAULT_BACK_CAMERA
            } else {
                CameraSelector.DEFAULT_FRONT_CAMERA
            }

            provider.unbindAll()
            // ImageAnalysis ONLY — no Preview, no VideoCapture.
            provider.bindToLifecycle(lifecycleOwner, selector, analysis)
        }, ContextCompat.getMainExecutor(context))
    }

    override fun stop() {
        stopped = true
        imageAnalysis?.clearAnalyzer()
        imageAnalysis = null
        cameraProvider?.unbindAll()
        cameraProvider = null
        onFrameCallback = null
        lockedTorsoX = null
        lockedTorsoY = null
        smoothedImage = null
        _fps.value = 0

        analysisExecutor.execute {
            synchronized(landmarkerLock) {
                runCatching { landmarker?.close() }
                landmarker = null
            }
        }
    }

    private fun createLandmarker(delegate: Delegate): PoseLandmarker? = runCatching {
        val baseOptions = BaseOptions.builder()
            .setModelAssetPath(modelAssetPath)
            .setDelegate(delegate)
            .build()

        val options = PoseLandmarker.PoseLandmarkerOptions.builder()
            .setBaseOptions(baseOptions)
            .setRunningMode(RunningMode.LIVE_STREAM)
            .setNumPoses(2)
            .setMinPoseDetectionConfidence(0.6f)
            .setMinPosePresenceConfidence(0.6f)
            .setMinTrackingConfidence(0.6f)
            .setResultListener { result, _ -> handleResult(result) }
            .build()

        PoseLandmarker.createFromOptions(context, options)
    }.getOrNull()

    private fun processImage(imageProxy: ImageProxy) {
        try {
            if (stopped) return
            val captureMonoMs = SystemClock.elapsedRealtime()
            val rotation = imageProxy.imageInfo.rotationDegrees
            lastRotationDegrees = rotation
            val rawBitmap = imageProxy.toBitmap()

            // Explicitly rotate into upright portrait/display orientation so MediaPipe always sees
            // an upright human and returns guaranteed upright [0..1] landmarks (zero axis ambiguity).
            val uprightBitmap = if (rotation != 0) {
                val matrix = Matrix().apply { postRotate(rotation.toFloat()) }
                Bitmap.createBitmap(rawBitmap, 0, 0, rawBitmap.width, rawBitmap.height, matrix, false)
            } else {
                rawBitmap
            }

            lastAspectRatio = uprightBitmap.width.toFloat() / uprightBitmap.height.toFloat()
            val mpImage = BitmapImageBuilder(uprightBitmap).build()

            synchronized(landmarkerLock) {
                if (!stopped) {
                    runCatching { landmarker?.detectAsync(mpImage, captureMonoMs) }
                }
            }
        } finally {
            imageProxy.close()
        }
    }

    private fun handleResult(result: PoseLandmarkerResult) {
        if (stopped) return
        updateFps()
        val poses = result.landmarks()
        if (poses.isEmpty()) return

        val selectedIdx = selectTargetPoseIndex(poses)
        val selectedImg = poses[selectedIdx]
        if (selectedImg.size < PoseFrame.LANDMARK_COUNT) return

        val (cx, cy) = torsoCenter(selectedImg)
        lockedTorsoX = cx
        lockedTorsoY = cy

        val mirrorX = false // Keep wire imageLandmarks canonical; WireframeCanvas mirrors for gym-mirror UX.
        val rawImageLm = Array(PoseFrame.LANDMARK_COUNT) { i ->
            val lm = selectedImg[i]
            // MediaPipe ImageProcessingOptions.setRotationDegrees already returns upright normalized coords.
            val rawX = if (mirrorX) 1f - lm.x() else lm.x()
            val rawY = lm.y()
            val inBounds = rawX in 0f..1f && rawY in 0f..1f
            val vis = if (inBounds) lm.visibility().orElse(0.9f) else 0f
            ImageLandmark(
                x = rawX.coerceIn(0f, 1f),
                y = rawY.coerceIn(0f, 1f),
                visibility = vis,
            )
        }

        // Exponential Moving Average smoothing eliminates static wireframe jitter while keeping motion snappy.
        val prev = smoothedImage
        val alpha = 0.42f
        val imageLm = if (prev == null) {
            rawImageLm
        } else {
            Array(PoseFrame.LANDMARK_COUNT) { i ->
                val cur = rawImageLm[i]
                val old = prev[i]
                if (cur.visibility < 0.2f || old.visibility < 0.2f) {
                    cur
                } else {
                    ImageLandmark(
                        x = old.x + alpha * (cur.x - old.x),
                        y = old.y + alpha * (cur.y - old.y),
                        visibility = old.visibility + alpha * (cur.visibility - old.visibility),
                    )
                }
            }
        }
        smoothedImage = imageLm

        val worldPoses = result.worldLandmarks()
        val worldLm = if (selectedIdx < worldPoses.size && worldPoses[selectedIdx].size >= PoseFrame.LANDMARK_COUNT) {
            val w = worldPoses[selectedIdx]
            Array(PoseFrame.LANDMARK_COUNT) { i ->
                WorldLandmark(w[i].x(), w[i].y(), w[i].z())
            }
        } else {
            null
        }

        var flags = PoseFrameFlags.TARGET_LOCKED
        if (worldLm != null) flags = flags or PoseFrameFlags.HAS_WORLD
        if (poses.size > 1) flags = flags or PoseFrameFlags.MULTI_PERSON
        if (mirrorX) flags = flags or PoseFrameFlags.IS_MIRRORED

        val frame = PoseFrame(
            cameraSlot = cameraSlot,
            frameSeq = frameSeq.incrementAndGet().toUInt(),
            tsDeltaMs = (result.timestampMs() and 0x7FFFFFFFL).toInt(),
            flags = flags,
            targetScore = 0.92f,
            aspectRatio = lastAspectRatio,
            imageLandmarks = imageLm,
            worldLandmarks = worldLm,
        )

        _latestFrame.value = frame
        onFrameCallback?.invoke(frame)

        if (frame.frameSeq.toInt() % 20 == 0) {
            Log.d(
                "SpotCheckPose",
                "rot=$lastRotationDegrees rear=$useRearCamera ${frame.describeBodyVisibility()} " +
                    "nose=(${"%.2f".format(imageLm[0].x)},${"%.2f".format(imageLm[0].y)}) " +
                    "LSh=(${"%.2f".format(imageLm[11].x)},${"%.2f".format(imageLm[11].y)}) " +
                    "RSh=(${"%.2f".format(imageLm[12].x)},${"%.2f".format(imageLm[12].y)}) " +
                    "LWr=(${"%.2f".format(imageLm[15].x)},${"%.2f".format(imageLm[15].y)}) " +
                    "RWr=(${"%.2f".format(imageLm[16].x)},${"%.2f".format(imageLm[16].y)})",
            )
        }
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

    private fun selectTargetPoseIndex(poses: List<List<com.google.mediapipe.tasks.components.containers.NormalizedLandmark>>): Int {
        if (poses.size == 1) return 0
        val refX = lockedTorsoX ?: 0.5f
        val refY = lockedTorsoY ?: 0.5f

        var bestIdx = 0
        var bestDist = Float.MAX_VALUE
        for (i in poses.indices) {
            if (poses[i].size < PoseFrame.LANDMARK_COUNT) continue
            val (cx, cy) = torsoCenter(poses[i])
            val d = hypot(cx - refX, cy - refY)
            if (d < bestDist) {
                bestDist = d
                bestIdx = i
            }
        }
        return bestIdx
    }

    private fun torsoCenter(lms: List<com.google.mediapipe.tasks.components.containers.NormalizedLandmark>): Pair<Float, Float> {
        val x = (lms[11].x() + lms[12].x() + lms[23].x() + lms[24].x()) * 0.25f
        val y = (lms[11].y() + lms[12].y() + lms[23].y() + lms[24].y()) * 0.25f
        return x to y
    }

    private fun rotateNormalized(x: Float, y: Float, rotationDegrees: Int): Pair<Float, Float> =
        when (rotationDegrees) {
            90 -> (1f - y) to x
            180 -> (1f - x) to (1f - y)
            270 -> y to (1f - x)
            else -> x to y
        }

    companion object {
        const val DEFAULT_MODEL_ASSET = "pose_landmarker_full.task"

        fun isModelBundled(context: Context, assetPath: String = DEFAULT_MODEL_ASSET): Boolean =
            runCatching {
                context.assets.open(assetPath).use { true }
            }.getOrDefault(false)
    }
}
