package app.spotcheck

import android.Manifest
import android.content.Intent
import android.content.IntentFilter
import android.content.pm.PackageManager
import android.os.BatteryManager
import android.os.Build
import android.os.Bundle
import android.view.KeyEvent
import android.view.WindowManager
import androidx.activity.ComponentActivity
import androidx.activity.compose.setContent
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.ui.Alignment
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.DrawerValue
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.ModalDrawerSheet
import androidx.compose.material3.ModalNavigationDrawer
import androidx.compose.material3.NavigationDrawerItem
import androidx.compose.material3.NavigationDrawerItemDefaults
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.material3.rememberDrawerState
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableFloatStateOf
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.core.content.ContextCompat
import androidx.lifecycle.lifecycleScope
import app.spotcheck.audio.AndroidAudioCueController
import app.spotcheck.audio.AudioCueController
import app.spotcheck.auth.AuthTokenProvider
import app.spotcheck.auth.DevAuthTokenProvider
import app.spotcheck.ble.BleCompanionPeripheral
import app.spotcheck.ble.BleHubCentral
import app.spotcheck.ble.BleSensorMode
import app.spotcheck.ble.CompanionLinkState
import app.spotcheck.companion.CompanionPosePipeline
import app.spotcheck.display.RearDisplayController
import app.spotcheck.net.BrainClient
import app.spotcheck.net.ConnectionState
import app.spotcheck.net.OkHttpBrainClient
import app.spotcheck.pose.CameraXMediaPipePoseSource
import app.spotcheck.pose.PoseSource
import app.spotcheck.pose.SyntheticSquatPoseSource
import app.spotcheck.ui.CompanionModeScreen
import app.spotcheck.ui.GoogleSansDisplay
import app.spotcheck.ui.GoogleSansText
import app.spotcheck.ui.ModePickerScreen
import app.spotcheck.ui.SpotCheckScreen
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch

class MainActivity : ComponentActivity() {

    private lateinit var modeStore: DeviceModeStore
    private lateinit var tokenProvider: AuthTokenProvider
    private lateinit var brainClient: BrainClient
    private lateinit var audioCues: AudioCueController
    private lateinit var rearDisplay: RearDisplayController
    private lateinit var bleHub: BleHubCentral
    private lateinit var blePeripheral: BleCompanionPeripheral
    private lateinit var companionPipeline: CompanionPosePipeline

    private var appMode by mutableStateOf(AppMode.UNSET)
    private var brainWsUrl by mutableStateOf(SharedPrefsDeviceModeStore.DEFAULT_BRAIN_WS_URL)
    private var poseSource by mutableStateOf<PoseSource?>(null)
    private var isLiveCamera by mutableStateOf(false)
    private var useRearCamera by mutableStateOf(false)
    private var repCount by mutableIntStateOf(0)
    private var lastCueText by mutableStateOf<String?>(null)
    private var highlightJoints by mutableStateOf<Set<Int>>(emptySet())
    private var isSetActive by mutableStateOf(false)
    private var selectedDurationMin by mutableStateOf<Int?>(60)
    private var batteryPct by mutableIntStateOf(100)
    private var tempC by mutableFloatStateOf(30f)

    private val requestSpotterCameraPerm = registerForActivityResult(
        ActivityResultContracts.RequestPermission(),
    ) { granted ->
        if (appMode == AppMode.SPOTTER) {
            startSpotterPoseSource(cameraGranted = granted, rearCamera = useRearCamera)
        }
    }

    private val requestHubBlePerms = registerForActivityResult(
        ActivityResultContracts.RequestMultiplePermissions(),
    ) { results ->
        if (results.values.all { it }) bleHub.startScanForCompanion()
    }

    private val requestCompanionPerms = registerForActivityResult(
        ActivityResultContracts.RequestMultiplePermissions(),
    ) { results ->
        if (appMode == AppMode.COMPANION && results.values.all { it }) {
            blePeripheral.start()
            companionPipeline.start()
        }
    }

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        window.addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON)

        modeStore = SharedPrefsDeviceModeStore(this)
        brainWsUrl = modeStore.getBrainWsUrl()
        tokenProvider = DevAuthTokenProvider()
        brainClient = OkHttpBrainClient(tokenProvider, lifecycleScope)
        audioCues = AndroidAudioCueController(this)
        rearDisplay = RearDisplayController(this, lifecycleScope)
        bleHub = BleHubCentral(this, lifecycleScope)
        blePeripheral = BleCompanionPeripheral(this, lifecycleScope)
        companionPipeline = CompanionPosePipeline(this, this) { frame ->
            blePeripheral.sendPoseFrame(frame)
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
            bleHub.companionFrames.collect { companionFrame ->
                if (appMode == AppMode.SPOTTER && isSetActive) {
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
                bleHub.setAllCompanionsMode(mode, ctrl.targetFps.takeIf { it > 0 } ?: 18)
            }
        }

        lifecycleScope.launch {
            blePeripheral.control.collect { ctrl ->
                companionPipeline.setControl(ctrl.mode, ctrl.targetFps)
            }
        }

        lifecycleScope.launch {
            rearDisplay.isActive.collect { active ->
                if (useRearCamera != active) {
                    useRearCamera = active
                    if (appMode == AppMode.SPOTTER && hasPermission(Manifest.permission.CAMERA)) {
                        startSpotterPoseSource(cameraGranted = true, rearCamera = active)
                    }
                }
            }
        }

        // Boot straight into remembered mode (or 2-card Mode Picker on first launch)
        activateMode(modeStore.getMode(), persist = false)

        setContent {
            val drawerState = rememberDrawerState(DrawerValue.Closed)
            val uiScope = rememberCoroutineScope()
            var showBrainUrlDialog by remember { mutableStateOf(false) }

            LaunchedEffect(appMode) {
                if (appMode == AppMode.COMPANION) {
                    while (true) {
                        readBatteryStats()
                        delay(10_000)
                    }
                }
            }

            if (appMode == AppMode.UNSET) {
                ModePickerScreen(onSelectMode = { chosen -> activateMode(chosen, persist = true) })
            } else {
                ModalNavigationDrawer(
                    drawerState = drawerState,
                    drawerContent = {
                        ModalDrawerSheet(
                            drawerContainerColor = Color(0xFF121614),
                            drawerContentColor = Color.White,
                        ) {
                            Column(modifier = Modifier.padding(horizontal = 20.dp, vertical = 20.dp)) {
                                Text(
                                    text = "SpotCheck",
                                    color = Color(0xFF00E676),
                                    fontFamily = GoogleSansDisplay,
                                    fontSize = 22.sp,
                                    fontWeight = FontWeight.SemiBold,
                                )
                                Text(
                                    text = if (appMode == AppMode.SPOTTER) "Spotter Mode" else "Companion Mode",
                                    color = Color(0xFF9E9E9E),
                                    fontFamily = GoogleSansText,
                                    fontSize = 13.sp,
                                )
                            }
                            HorizontalDivider(color = Color(0xFF26302A))
                            Spacer(modifier = Modifier.height(8.dp))

                            val itemColors = NavigationDrawerItemDefaults.colors(
                                unselectedContainerColor = Color.Transparent,
                                unselectedTextColor = Color.White,
                            )

                            val targetMode = if (appMode == AppMode.SPOTTER) AppMode.COMPANION else AppMode.SPOTTER
                            NavigationDrawerItem(
                                label = {
                                    Text(
                                        text = if (targetMode == AppMode.COMPANION) "Switch to Companion Mode" else "Switch to Spotter Mode",
                                        fontFamily = GoogleSansText,
                                    )
                                },
                                selected = false,
                                colors = itemColors,
                                onClick = {
                                    uiScope.launch { drawerState.close() }
                                    activateMode(targetMode, persist = true)
                                },
                            )

                            NavigationDrawerItem(
                                label = { Text("Choose Mode Screen", fontFamily = GoogleSansText) },
                                selected = false,
                                colors = itemColors,
                                onClick = {
                                    uiScope.launch { drawerState.close() }
                                    activateMode(AppMode.UNSET, persist = true)
                                },
                            )

                            if (appMode == AppMode.SPOTTER) {
                                val companionState by bleHub.linkState.collectAsState()
                                val peers by bleHub.connectedPeers.collectAsState()

                                HorizontalDivider(
                                    color = Color(0xFF26302A),
                                    modifier = Modifier.padding(vertical = 8.dp),
                                )
                                Text(
                                    text = "Companions",
                                    color = Color(0xFF9E9E9E),
                                    fontFamily = GoogleSansText,
                                    fontSize = 12.sp,
                                    modifier = Modifier.padding(horizontal = 20.dp, vertical = 4.dp),
                                )

                                NavigationDrawerItem(
                                    label = {
                                        Text(
                                            text = if (companionState == CompanionLinkState.SCANNING) "Scanning for Companion…" else "+ Add Companion",
                                            color = Color(0xFF00E676),
                                            fontFamily = GoogleSansText,
                                        )
                                    },
                                    selected = false,
                                    colors = itemColors,
                                    onClick = {
                                        val blePerms = arrayOf(
                                            Manifest.permission.BLUETOOTH_SCAN,
                                            Manifest.permission.BLUETOOTH_CONNECT,
                                        )
                                        if (blePerms.all(::hasPermission)) {
                                            bleHub.startScanForCompanion()
                                        } else {
                                            requestHubBlePerms.launch(blePerms)
                                        }
                                    },
                                )

                                for (peer in peers) {
                                    Row(
                                        modifier = Modifier
                                            .fillMaxWidth()
                                            .padding(horizontal = 24.dp, vertical = 8.dp),
                                        horizontalArrangement = Arrangement.SpaceBetween,
                                        verticalAlignment = Alignment.CenterVertically,
                                    ) {
                                        Text(
                                            text = peer.label,
                                            color = Color.White,
                                            fontFamily = GoogleSansText,
                                            fontSize = 14.sp,
                                        )
                                        Text(
                                            text = "✕",
                                            color = Color(0xFFFF8A80),
                                            fontSize = 16.sp,
                                            modifier = Modifier
                                                .clickable { bleHub.disconnectPeer(peer.address) }
                                                .padding(horizontal = 8.dp, vertical = 4.dp),
                                        )
                                    }
                                }

                                HorizontalDivider(
                                    color = Color(0xFF26302A),
                                    modifier = Modifier.padding(vertical = 8.dp),
                                )
                                NavigationDrawerItem(
                                    label = { Text("Brain Server URL", fontFamily = GoogleSansText) },
                                    selected = false,
                                    colors = itemColors,
                                    onClick = {
                                        uiScope.launch { drawerState.close() }
                                        showBrainUrlDialog = true
                                    },
                                )
                                NavigationDrawerItem(
                                    label = { Text("Sign Out (Dev Token)", color = Color(0xFF9E9E9E), fontFamily = GoogleSansText) },
                                    selected = false,
                                    colors = itemColors,
                                    onClick = {
                                        uiScope.launch { drawerState.close() }
                                        brainClient.disconnect()
                                    },
                                )
                            }
                        }
                    },
                ) {
                    when (appMode) {
                        AppMode.SPOTTER -> {
                            val activeSource = poseSource
                            val frame = activeSource?.latestFrame?.collectAsState()?.value
                            val fps = (activeSource as? CameraXMediaPipePoseSource)?.fps?.collectAsState()?.value ?: 20
                            val connState by brainClient.connectionState.collectAsState()
                            val peers by bleHub.connectedPeers.collectAsState()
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
                                companionCount = peers.size,
                                selectedDurationMin = selectedDurationMin,
                                rearDisplayAvailable = rearAvail,
                                rearDisplayActive = rearActive,
                                onOpenMenu = { uiScope.launch { drawerState.open() } },
                                onSelectDuration = { selectedDurationMin = it },
                                onToggleConnect = {
                                    if (connState == ConnectionState.CONNECTED) {
                                        brainClient.disconnect()
                                    } else {
                                        brainClient.connect(brainWsUrl, Build.MODEL, selectedDurationMin)
                                    }
                                },
                                onToggleSet = ::toggleSet,
                                onToggleRearDisplay = { rearDisplay.toggleRearDisplay() },
                            )
                        }

                        AppMode.COMPANION -> {
                            val bleState by blePeripheral.state.collectAsState()
                            val control by blePeripheral.control.collectAsState()
                            val fps by companionPipeline.fps.collectAsState()
                            val locked by companionPipeline.targetLocked.collectAsState()
                            val bytesPerSec by blePeripheral.bytesPerSec.collectAsState()

                            CompanionModeScreen(
                                bleState = bleState,
                                mode = control.mode,
                                fps = fps,
                                locked = locked,
                                bytesPerSec = bytesPerSec,
                                batteryPct = batteryPct,
                                tempC = tempC,
                                onOpenMenu = { uiScope.launch { drawerState.open() } },
                            )
                        }

                        AppMode.UNSET -> Unit
                    }
                }
            }

            if (showBrainUrlDialog) {
                var draftUrl by remember { mutableStateOf(brainWsUrl) }
                AlertDialog(
                    onDismissRequest = { showBrainUrlDialog = false },
                    title = { Text("Brain WebSocket URL", fontFamily = GoogleSansDisplay) },
                    text = {
                        OutlinedTextField(
                            value = draftUrl,
                            onValueChange = { draftUrl = it },
                            singleLine = true,
                            label = { Text("wss:// or ws:// URL", fontFamily = GoogleSansText) },
                        )
                    },
                    confirmButton = {
                        TextButton(
                            onClick = {
                                brainWsUrl = draftUrl.trim()
                                modeStore.setBrainWsUrl(brainWsUrl)
                                showBrainUrlDialog = false
                            },
                        ) { Text("Save", fontFamily = GoogleSansText) }
                    },
                    dismissButton = {
                        TextButton(onClick = { showBrainUrlDialog = false }) {
                            Text("Cancel", fontFamily = GoogleSansText)
                        }
                    },
                )
            }
        }
    }

    private fun activateMode(newMode: AppMode, persist: Boolean) {
        // Tear down any previous mode cleanly so camera & BLE never conflict.
        poseSource?.stop()
        poseSource = null
        bleHub.disconnectAll()
        brainClient.disconnect()
        companionPipeline.stop()
        blePeripheral.stop()
        isSetActive = false

        appMode = newMode
        if (persist) modeStore.setMode(newMode)

        // Dim OLED screen in Companion Mode; restore system brightness otherwise.
        window.attributes = window.attributes.apply {
            screenBrightness = if (newMode == AppMode.COMPANION) 0.08f else WindowManager.LayoutParams.BRIGHTNESS_OVERRIDE_NONE
        }

        when (newMode) {
            AppMode.SPOTTER -> {
                if (hasPermission(Manifest.permission.CAMERA)) {
                    startSpotterPoseSource(cameraGranted = true, rearCamera = useRearCamera)
                } else {
                    startSpotterPoseSource(cameraGranted = false, rearCamera = false)
                    requestSpotterCameraPerm.launch(Manifest.permission.CAMERA)
                }
            }
            AppMode.COMPANION -> {
                val perms = arrayOf(
                    Manifest.permission.CAMERA,
                    Manifest.permission.BLUETOOTH_ADVERTISE,
                    Manifest.permission.BLUETOOTH_CONNECT,
                )
                if (perms.all(::hasPermission)) {
                    blePeripheral.start()
                    companionPipeline.start()
                } else {
                    requestCompanionPerms.launch(perms)
                }
            }
            AppMode.UNSET -> Unit
        }
    }

    private fun startSpotterPoseSource(cameraGranted: Boolean, rearCamera: Boolean) {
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

    private fun hasPermission(permission: String): Boolean =
        ContextCompat.checkSelfPermission(this, permission) == PackageManager.PERMISSION_GRANTED

    private fun readBatteryStats() {
        val intent: Intent? = registerReceiver(null, IntentFilter(Intent.ACTION_BATTERY_CHANGED))
        if (intent != null) {
            val level = intent.getIntExtra(BatteryManager.EXTRA_LEVEL, -1)
            val scale = intent.getIntExtra(BatteryManager.EXTRA_SCALE, 100)
            if (level >= 0 && scale > 0) batteryPct = (level * 100) / scale
            val tenths = intent.getIntExtra(BatteryManager.EXTRA_TEMPERATURE, 300)
            tempC = tenths / 10f
        }
    }

    override fun onKeyDown(keyCode: Int, event: KeyEvent?): Boolean {
        if (appMode == AppMode.SPOTTER &&
            (keyCode == KeyEvent.KEYCODE_VOLUME_UP ||
                keyCode == KeyEvent.KEYCODE_VOLUME_DOWN ||
                keyCode == KeyEvent.KEYCODE_CAMERA)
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
            bleHub.setAllCompanionsMode(BleSensorMode.IDLE, 0)
            brainClient.endSet()
        } else {
            isSetActive = true
            repCount = 0
            lastCueText = null
            highlightJoints = emptySet()
            bleHub.setAllCompanionsMode(BleSensorMode.ACTIVE, 18)
            brainClient.startSet(exerciseId = "back_squat", weightKg = 100.0, targetReps = 5)
        }
    }

    override fun onDestroy() {
        poseSource?.stop()
        companionPipeline.stop()
        blePeripheral.stop()
        bleHub.disconnectAll()
        brainClient.disconnect()
        audioCues.shutdown()
        super.onDestroy()
    }
}
