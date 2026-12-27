package app.spotcheck

import android.Manifest
import android.content.pm.PackageManager
import android.os.Build
import android.os.Bundle
import android.view.KeyEvent
import android.view.WindowManager
import androidx.activity.ComponentActivity
import androidx.activity.compose.setContent
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.core.content.ContextCompat
import androidx.lifecycle.lifecycleScope
import app.spotcheck.audio.AndroidAudioCueController
import app.spotcheck.audio.AudioCueController
import app.spotcheck.auth.AuthTokenProvider
import app.spotcheck.auth.DevAuthTokenProvider
import app.spotcheck.ble.BleHubCentral
import app.spotcheck.ble.BleSensorMode
import app.spotcheck.ble.CompanionLinkState
import app.spotcheck.display.RearDisplayController
import app.spotcheck.net.BrainClient
import app.spotcheck.net.ConnectionState
import app.spotcheck.net.OkHttpBrainClient
import app.spotcheck.pose.CameraXMediaPipePoseSource
import app.spotcheck.pose.PoseSource
import app.spotcheck.pose.SyntheticSquatPoseSource
import app.spotcheck.ui.SpotCheckScreen
import kotlinx.coroutines.launch

class MainActivity : ComponentActivity() {

    private lateinit var tokenProvider: AuthTokenProvider
    private lateinit var brainClient: BrainClient
    private lateinit var audioCues: AudioCueController
    private lateinit var rearDisplay: RearDisplayController
    private lateinit var bleHub: BleHubCentral

    private var poseSource by mutableStateOf<PoseSource?>(null)
    private var isLiveCamera by mutableStateOf(false)
    private var useRearCamera by mutableStateOf(false)
    private var cameraPermissionGranted by mutableStateOf(false)
    private var repCount by mutableIntStateOf(0)
    private var lastCueText by mutableStateOf<String?>(null)
    private var highlightJoints by mutableStateOf<Set<Int>>(emptySet())
    private var isSetActive by mutableStateOf(false)
    private var selectedDurationMin by mutableStateOf<Int?>(60)

    // Uses 127.0.0.1:5000 over `adb reverse tcp:5000 tcp:5000`; swap for Tailscale wss:// in gym.
    private val defaultBrainWsUrl = "ws://127.0.0.1:5000/ws"

    private val requestCameraPermission = registerForActivityResult(
        ActivityResultContracts.RequestPermission(),
    ) { granted ->
        cameraPermissionGranted = granted
        startBestAvailablePoseSource(cameraGranted = granted, rearCamera = useRearCamera)
    }

    private val requestBlePermissions = registerForActivityResult(
        ActivityResultContracts.RequestMultiplePermissions(),
    ) { results ->
        if (results.values.all { it }) {
            bleHub.startScanAndConnect()
        }
    }

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        window.addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON)

        tokenProvider = DevAuthTokenProvider()
        brainClient = OkHttpBrainClient(tokenProvider, lifecycleScope)
        audioCues = AndroidAudioCueController(this)
        rearDisplay = RearDisplayController(this, lifecycleScope)
        bleHub = BleHubCentral(this, lifecycleScope)

        lifecycleScope.launch {
            bleHub.companionFrames.collect { companionFrame ->
                if (isSetActive) {
                    brainClient.sendPoseFrame(companionFrame)
                }
            }
        }

        lifecycleScope.launch {
            brainClient.sensorControls.collect { ctrl ->
                val mode = when (ctrl.mode) {
                    app.spotcheck.protocol.v1.SensorMode.SENSOR_MODE_ACTIVE -> BleSensorMode.ACTIVE
                    else -> BleSensorMode.IDLE
                }
                bleHub.setCompanionMode(mode, ctrl.targetFps.takeIf { it > 0 } ?: 18)
            }
        }

        lifecycleScope.launch {
            brainClient.coachCues.collect { cue ->
                repCount = cue.repCount
                lastCueText = cue.text
                highlightJoints = cue.highlightJointIndicesList.toSet()
                audioCues.speakCue(cue.text, cue.audioFocus)
            }
        }

        lifecycleScope.launch {
            rearDisplay.isActive.collect { active ->
                if (useRearCamera != active) {
                    useRearCamera = active
                    if (cameraPermissionGranted) {
                        startBestAvailablePoseSource(cameraGranted = true, rearCamera = active)
                    }
                }
            }
        }

        val hasCamera = ContextCompat.checkSelfPermission(this, Manifest.permission.CAMERA) ==
            PackageManager.PERMISSION_GRANTED
        cameraPermissionGranted = hasCamera
        if (hasCamera) {
            startBestAvailablePoseSource(cameraGranted = true, rearCamera = useRearCamera)
        } else {
            startBestAvailablePoseSource(cameraGranted = false, rearCamera = false)
            requestCameraPermission.launch(Manifest.permission.CAMERA)
        }

        setContent {
            val activeSource = poseSource
            val frame = activeSource?.latestFrame?.collectAsState()?.value
            val fps = (activeSource as? CameraXMediaPipePoseSource)?.fps?.collectAsState()?.value ?: 20
            val connState by brainClient.connectionState.collectAsState()
            val companionState by bleHub.linkState.collectAsState()
            val rearAvail by rearDisplay.isAvailable.collectAsState()
            val rearActive by rearDisplay.isActive.collectAsState()

            SpotCheckScreen(
                frame = frame,
                connectionState = connState,
                repCount = repCount,
                lastCueText = lastCueText,
                highlightJoints = highlightJoints,
                isSetActive = isSetActive,
                isLiveCamera = isLiveCamera,
                lensLabel = if (useRearCamera) "Rear 1x" else "Front",
                fps = fps,
                companionLinkState = companionState,
                selectedDurationMin = selectedDurationMin,
                rearDisplayAvailable = rearAvail,
                rearDisplayActive = rearActive,
                onSelectDuration = { selectedDurationMin = it },
                onToggleConnect = {
                    if (connState == ConnectionState.CONNECTED) {
                        brainClient.disconnect()
                    } else {
                        brainClient.connect(defaultBrainWsUrl, Build.MODEL, selectedDurationMin)
                    }
                },
                onToggleCompanion = {
                    if (companionState == CompanionLinkState.DISCONNECTED) {
                        val blePerms = arrayOf(
                            Manifest.permission.BLUETOOTH_SCAN,
                            Manifest.permission.BLUETOOTH_CONNECT,
                        )
                        if (blePerms.all { ContextCompat.checkSelfPermission(this, it) == PackageManager.PERMISSION_GRANTED }) {
                            bleHub.startScanAndConnect()
                        } else {
                            requestBlePermissions.launch(blePerms)
                        }
                    } else {
                        bleHub.disconnect()
                    }
                },
                onToggleSet = ::toggleSet,
                onToggleRearDisplay = { rearDisplay.toggleRearDisplay() },
            )
        }
    }

    private fun startBestAvailablePoseSource(cameraGranted: Boolean, rearCamera: Boolean) {
        poseSource?.stop()
        val canUseRealPose = cameraGranted && CameraXMediaPipePoseSource.isModelBundled(this)
        val source: PoseSource = if (canUseRealPose) {
            isLiveCamera = true
            CameraXMediaPipePoseSource(this, this, useRearCamera = rearCamera)
        } else {
            isLiveCamera = false
            SyntheticSquatPoseSource(lifecycleScope)
        }
        poseSource = source
        source.start { frame ->
            if (isSetActive) {
                brainClient.sendPoseFrame(frame)
            }
        }
    }

    override fun onKeyDown(keyCode: Int, event: KeyEvent?): Boolean {
        if (keyCode == KeyEvent.KEYCODE_VOLUME_UP ||
            keyCode == KeyEvent.KEYCODE_VOLUME_DOWN ||
            keyCode == KeyEvent.KEYCODE_CAMERA
        ) {
            toggleSet()
            return true
        }
        return super.onKeyDown(keyCode, event)
    }

    private fun toggleSet() {
        if (isSetActive) {
            isSetActive = false
            highlightJoints = emptySet()
            bleHub.setCompanionMode(BleSensorMode.IDLE, 0)
            brainClient.endSet()
        } else {
            isSetActive = true
            repCount = 0
            lastCueText = null
            highlightJoints = emptySet()
            bleHub.setCompanionMode(BleSensorMode.ACTIVE, 18)
            brainClient.startSet(exerciseId = "back_squat", weightKg = 100.0, targetReps = 5)
        }
    }

    override fun onDestroy() {
        poseSource?.stop()
        bleHub.disconnect()
        brainClient.disconnect()
        audioCues.shutdown()
        super.onDestroy()
    }
}
