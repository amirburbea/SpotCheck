package app.spotcheck

import android.Manifest
import android.bluetooth.BluetoothAdapter
import android.content.Intent
import android.content.IntentFilter
import android.content.pm.PackageManager
import android.net.ConnectivityManager
import android.net.Network
import android.os.BatteryManager
import android.os.Build
import android.os.Bundle
import android.view.KeyEvent
import android.view.WindowManager
import androidx.activity.compose.setContent
import androidx.activity.result.contract.ActivityResultContracts
import androidx.fragment.app.FragmentActivity
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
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
import androidx.compose.runtime.key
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
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.lifecycleScope
import androidx.lifecycle.repeatOnLifecycle
import app.spotcheck.audio.AndroidAudioCueController
import app.spotcheck.audio.AudioCueController
import app.spotcheck.auth.AppAuthSessionManager
import app.spotcheck.auth.AuthState
import app.spotcheck.auth.OidcConfig
import app.spotcheck.ble.BleCompanionPeripheral
import app.spotcheck.ble.BleHubCentral
import app.spotcheck.ble.BleSensorMode
import app.spotcheck.ble.CompanionLinkState
import app.spotcheck.companion.CompanionPosePipeline
import app.spotcheck.display.RearDisplayController
import app.spotcheck.net.AccountBootstrapResult
import app.spotcheck.net.BrainClient
import app.spotcheck.net.BrainHubClient
import app.spotcheck.net.CameraRegistration
import app.spotcheck.net.ConnectionState
import app.spotcheck.net.HubAccountProfile
import app.spotcheck.net.OkHttpBrainClient
import app.spotcheck.protocol.v1.CameraAngleHint
import app.spotcheck.pose.CameraXMediaPipePoseSource
import app.spotcheck.pose.PoseSource
import app.spotcheck.pose.SyntheticSquatPoseSource
import app.spotcheck.ui.BrainSetupScreen
import app.spotcheck.ui.BrainStatusDetails
import app.spotcheck.ui.CameraAlignmentScreen
import app.spotcheck.ui.CompanionModeScreen
import app.spotcheck.ui.CompletedSetSummary
import app.spotcheck.ui.DefaultAlphaExercises
import app.spotcheck.ui.EmbeddedWebRoute
import app.spotcheck.ui.EmbeddedWebScreen
import app.spotcheck.ui.ExerciseInstructionsDialog
import app.spotcheck.ui.GoogleSansDisplay
import app.spotcheck.ui.GoogleSansText
import app.spotcheck.ui.GymLobbyScreen
import app.spotcheck.ui.LiveSetScreen
import app.spotcheck.ui.ModePickerScreen
import app.spotcheck.ui.PlannedExercise
import app.spotcheck.ui.RestAndCoachScreen
import app.spotcheck.ui.SignInScreen
import app.spotcheck.ui.SpotCheckPalette
import app.spotcheck.ui.SpotCheckTheme
import app.spotcheck.ui.SpotterStep
import app.spotcheck.ui.ThemePreference
import app.spotcheck.ui.UpNextScreen
import app.spotcheck.ui.WeightUnit
import app.spotcheck.ui.brainStatusOf
import app.spotcheck.ui.displayToKg
import app.spotcheck.ui.kgToDisplay
import app.spotcheck.ui.rememberLiveFrame
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch

class MainActivity : FragmentActivity() {

    private lateinit var modeStore: DeviceModeStore
    private lateinit var authManager: AppAuthSessionManager
    private lateinit var brainClient: BrainClient
    private val hubClient = BrainHubClient()
    private lateinit var audioCues: AudioCueController
    private lateinit var rearDisplay: RearDisplayController
    private lateinit var bleHub: BleHubCentral
    private lateinit var blePeripheral: BleCompanionPeripheral
    private lateinit var companionPipeline: CompanionPosePipeline

    private var appMode by mutableStateOf(AppMode.UNSET)
    private var themePref by mutableStateOf(ThemePreference.SYSTEM)
    private var spotterStep by mutableStateOf(SpotterStep.LOBBY)
    private var brainConfigured by mutableStateOf(false)
    private var brainBaseUrl by mutableStateOf(SharedPrefsDeviceModeStore.DEFAULT_BRAIN_BASE_URL)
    private var brainWsUrl by mutableStateOf(SharedPrefsDeviceModeStore.DEFAULT_BRAIN_WS_URL)
    private var brainSetupConnecting by mutableStateOf(false)
    private var brainSetupError by mutableStateOf<String?>(null)
    private var hubProfile by mutableStateOf<HubAccountProfile?>(null)
    private var activeWebRoute by mutableStateOf<EmbeddedWebRoute?>(null)
    private var poseSource by mutableStateOf<PoseSource?>(null)
    private var latestCompanionFrame by mutableStateOf<app.spotcheck.protocol.PoseFrame?>(null)
    private var isLiveCamera by mutableStateOf(false)

    /** Null while the first check runs. */
    private var brainReachable by mutableStateOf<Boolean?>(null)
    private var reachabilityCheck by mutableIntStateOf(0)
    private val networkCallback = object : ConnectivityManager.NetworkCallback() {
        override fun onAvailable(network: Network) = brainClient.retryNow()
    }
    private var useRearCamera by mutableStateOf(false)
    private var repCount by mutableIntStateOf(0)
    private var lastCueText by mutableStateOf<String?>(null)
    private var highlightJoints by mutableStateOf<Set<Int>>(emptySet())
    private var isSetActive by mutableStateOf(false)
    private var countdownSec by mutableIntStateOf(0)
    private var showGoBanner by mutableStateOf(false)
    private var lastRemoteKeyMs: Long = 0L
    private var selectedDurationMin by mutableStateOf<Int?>(60)
    private var batteryPct by mutableIntStateOf(100)
    private var tempC by mutableFloatStateOf(30f)

    // CUJ workout session state
    private var availableGyms by mutableStateOf<List<String>>(emptyList())
    private var selectedGymName by mutableStateOf("No gym selected")
    private var workoutExercises by mutableStateOf(DefaultAlphaExercises)
    private var currentExerciseIndex by mutableIntStateOf(0)
    private var currentSetNumber by mutableIntStateOf(1)
    private var sessionElapsedSec by mutableIntStateOf(0)
    private var setElapsedSec by mutableIntStateOf(0)
    private var restElapsedSec by mutableIntStateOf(0)
    private var lastCompletedSet by mutableStateOf<CompletedSetSummary?>(null)
    private var showInstructionsDialog by mutableStateOf(false)
    private var showExercisePickerDialog by mutableStateOf(false)

    private val requestSpotterCameraPerm = registerForActivityResult(
        ActivityResultContracts.RequestPermission(),
    ) { granted ->
        if (appMode == AppMode.SPOTTER) {
            startSpotterPoseSource(cameraGranted = granted, rearCamera = useRearCamera)
        }
    }

    private var afterLocalNetworkAnswer: ((Boolean) -> Unit)? = null
    private val requestLocalNetworkPerm = registerForActivityResult(
        ActivityResultContracts.RequestPermission(),
    ) { granted ->
        afterLocalNetworkAnswer?.invoke(granted)
        afterLocalNetworkAnswer = null
    }

    private val requestHubBlePerms = registerForActivityResult(
        ActivityResultContracts.RequestMultiplePermissions(),
    ) { results ->
        if (results.values.all { it }) pairCompanion()
    }

    private val requestBluetoothOn = registerForActivityResult(
        ActivityResultContracts.StartActivityForResult(),
    ) { result ->
        if (result.resultCode == RESULT_OK) bleHub.startScanForCompanion()
    }

    private fun pairCompanion() {
        if (bleHub.isBluetoothOn) {
            bleHub.startScanForCompanion()
        } else {
            requestBluetoothOn.launch(Intent(BluetoothAdapter.ACTION_REQUEST_ENABLE))
        }
    }

    private val requestCompanionPerms = registerForActivityResult(
        ActivityResultContracts.RequestMultiplePermissions(),
    ) { results ->
        if (appMode == AppMode.COMPANION && results.values.all { it }) {
            blePeripheral.start()
            companionPipeline.start()
        }
    }

    private val oidcAuthLauncher = registerForActivityResult(
        ActivityResultContracts.StartActivityForResult(),
    ) { result ->
        lifecycleScope.launch {
            authManager.handleAuthorizationResult(result.data)
        }
    }

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        window.addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON)

        modeStore = SharedPrefsDeviceModeStore(this)
        brainConfigured = modeStore.hasConfiguredBrainUrl()
        brainBaseUrl = modeStore.getBrainBaseUrl()
        brainWsUrl = modeStore.getBrainWsUrl()
        themePref = modeStore.getThemePreference()
        val initialOidc = modeStore.getCachedOidcConfig() ?: OidcConfig()
        authManager = AppAuthSessionManager(this, initialConfig = initialOidc)
        brainClient = OkHttpBrainClient(authManager, lifecycleScope)
        getSystemService(ConnectivityManager::class.java).registerDefaultNetworkCallback(networkCallback)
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
                if (cue.text.isNotBlank()) {
                    lastCueText = cue.text
                    highlightJoints = cue.highlightJointIndicesList.toSet()
                    audioCues.speakCue(cue.text, cue.audioFocus)
                } else if (cue.ruleId == "rep_completed") {
                    highlightJoints = emptySet()
                }
            }
        }

        lifecycleScope.launch {
            bleHub.companionFrames.collect { companionFrame ->
                if (appMode == AppMode.SPOTTER) {
                    latestCompanionFrame = companionFrame
                    if (isSetActive) {
                        brainClient.sendPoseFrame(companionFrame)
                    }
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
            SpotCheckTheme(preference = themePref) {
            val palette = SpotCheckPalette.colors
            val drawerState = rememberDrawerState(DrawerValue.Closed)
            val uiScope = rememberCoroutineScope()
            var showBrainUrlDialog by remember { mutableStateOf(false) }
            val authState by authManager.state.collectAsState()
            val offerBiometricSave by authManager.offerBiometricSave.collectAsState()
            var autoUnlockPrompted by remember { mutableStateOf(false) }
            val connState by brainClient.connectionState.collectAsState()
            val saveStatus by brainClient.saveStatus.collectAsState()
            val brain = brainStatusOf(connState, brainReachable, inWorkout = spotterStep != SpotterStep.LOBBY)

            LaunchedEffect(appMode, brainConfigured, authState, spotterStep) {
                if (appMode == AppMode.SPOTTER && brainConfigured) {
                    if (authState is AuthState.LockedVault && !autoUnlockPrompted) {
                        autoUnlockPrompted = true
                        authManager.unlockWithBiometrics(this@MainActivity) { block ->
                            lifecycleScope.launch { block() }
                        }
                    } else if (authState is AuthState.SignedIn) {
                        val needsCamera = spotterStep == SpotterStep.ALIGNMENT || spotterStep == SpotterStep.LIVE_SET
                        if (needsCamera && poseSource == null) {
                            ensureSpotterCameraStarted()
                        } else if (!needsCamera && poseSource != null) {
                            poseSource?.stop()
                            poseSource = null
                        }
                        if (spotterStep == SpotterStep.ALIGNMENT) {
                            bleHub.setAllCompanionsMode(BleSensorMode.ACTIVE, 15)
                        } else if (!isSetActive) {
                            bleHub.setAllCompanionsMode(BleSensorMode.IDLE, 0)
                            latestCompanionFrame = null
                        }
                    }
                }
            }

            // Hub Bootstrap: fetch real profile + gyms immediately after sign-in
            LaunchedEffect(appMode, brainConfigured, authState, brainBaseUrl) {
                if (appMode == AppMode.SPOTTER && brainConfigured && authState is AuthState.SignedIn) {
                    bootstrapHubAfterSignIn()
                }
            }

            // Lobby: say whether the Brain answers, without opening a workout
            LaunchedEffect(appMode, brainConfigured, authState is AuthState.SignedIn, spotterStep, brainBaseUrl, reachabilityCheck) {
                if (appMode == AppMode.SPOTTER && brainConfigured && authState is AuthState.SignedIn && spotterStep == SpotterStep.LOBBY) {
                    brainReachable = null
                    repeatOnLifecycle(Lifecycle.State.STARTED) {
                        while (true) {
                            brainReachable = hubClient.isReachable(brainBaseUrl)
                            delay(10_000)
                        }
                    }
                }
            }

            // Session elapsed timer (runs across Setup, Alignment, Live Set, and Rest)
            LaunchedEffect(appMode, spotterStep) {
                if (appMode == AppMode.SPOTTER && spotterStep != SpotterStep.LOBBY) {
                    while (true) {
                        delay(1_000)
                        sessionElapsedSec += 1
                    }
                }
            }

            // 3-second pre-set countdown ("Starting in 0:03" -> "Go")
            LaunchedEffect(appMode, spotterStep, countdownSec) {
                if (appMode == AppMode.SPOTTER && spotterStep == SpotterStep.LIVE_SET && countdownSec > 0) {
                    delay(1_000)
                    val next = countdownSec - 1
                    countdownSec = next
                    if (next == 0 && !isSetActive) {
                        startActiveSet()
                    }
                }
            }

            // Auto-clear red joint highlights and cue text so faults don't linger all set
            LaunchedEffect(highlightJoints) {
                if (highlightJoints.isNotEmpty()) {
                    delay(2_500)
                    highlightJoints = emptySet()
                }
            }

            LaunchedEffect(lastCueText) {
                if (!lastCueText.isNullOrBlank()) {
                    delay(3_500)
                    lastCueText = null
                }
            }

            // Brief "Go" banner flash right as the set begins
            LaunchedEffect(showGoBanner) {
                if (showGoBanner) {
                    delay(1_500)
                    showGoBanner = false
                }
            }

            // Active Set timer (runs during Live Set)
            LaunchedEffect(appMode, spotterStep, isSetActive) {
                if (appMode == AppMode.SPOTTER && spotterStep == SpotterStep.LIVE_SET && isSetActive) {
                    while (true) {
                        delay(1_000)
                        setElapsedSec += 1
                    }
                }
            }

            // Between-Set Rest timer (runs on Rest screen)
            LaunchedEffect(appMode, spotterStep) {
                if (appMode == AppMode.SPOTTER && spotterStep == SpotterStep.REST) {
                    while (true) {
                        delay(1_000)
                        restElapsedSec += 1
                    }
                }
            }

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
            } else if (appMode == AppMode.SPOTTER && !brainConfigured) {
                BrainSetupScreen(
                    initialUrl = brainBaseUrl,
                    isConnecting = brainSetupConnecting,
                    errorMessage = brainSetupError,
                    onConnect = { url -> connectAndConfigureBrain(url) },
                    onSwitchToCompanion = { activateMode(AppMode.COMPANION, persist = true) },
                )
            } else if (appMode == AppMode.SPOTTER && authState !is AuthState.SignedIn) {
                SignInScreen(
                    brainBaseUrl = brainBaseUrl,
                    authState = authState,
                    isOidcConfigured = authManager.config.isConfigured,
                    onSignInWithOidc = {
                        lifecycleScope.launch {
                            runCatching { authManager.createAuthorizationIntent() }
                                .onSuccess { intent -> oidcAuthLauncher.launch(intent) }
                                .onFailure { err ->
                                    authManager.signOut()
                                    lastCueText = err.message
                                }
                        }
                    },
                    onUnlockVault = {
                        authManager.unlockWithBiometrics(this@MainActivity) { block ->
                            lifecycleScope.launch { block() }
                        }
                    },
                    onChangeBrainUrl = {
                        brainSetupError = null
                        brainConfigured = false
                    },
                    onSwitchToCompanion = { activateMode(AppMode.COMPANION, persist = true) },
                )
            } else {
                ModalNavigationDrawer(
                    drawerState = drawerState,
                    gesturesEnabled = drawerState.isOpen,
                    drawerContent = {
                        ModalDrawerSheet(
                            drawerContainerColor = palette.surface,
                            drawerContentColor = palette.text,
                        ) {
                            Column(modifier = Modifier.verticalScroll(rememberScrollState())) {
                            Column(modifier = Modifier.padding(horizontal = 20.dp, vertical = 20.dp)) {
                                Text(
                                    text = "SpotCheck",
                                    color = palette.accent,
                                    fontFamily = GoogleSansDisplay,
                                    fontSize = 22.sp,
                                    fontWeight = FontWeight.SemiBold,
                                )
                                Text(
                                    text = if (appMode == AppMode.SPOTTER) "Spotter Mode" else "Companion Mode",
                                    color = palette.muted,
                                    fontFamily = GoogleSansText,
                                    fontSize = 13.sp,
                                )
                                if (appMode == AppMode.SPOTTER && authState is AuthState.SignedIn) {
                                    Text(
                                        text = hubProfile?.displayName ?: (authState as AuthState.SignedIn).displayName,
                                        color = palette.muted,
                                        fontFamily = GoogleSansText,
                                        fontSize = 12.sp,
                                    )
                                }
                            }
                            HorizontalDivider(color = palette.border)
                            if (appMode == AppMode.SPOTTER) {
                                BrainStatusDetails(
                                    status = brain,
                                    baseUrl = brainBaseUrl,
                                    saveStatus = saveStatus,
                                    onCheckNow = {
                                        withNetworkAccess(brainBaseUrl) {
                                            reachabilityCheck++
                                            brainClient.retryNow()
                                        }
                                    },
                                )
                                HorizontalDivider(color = palette.border)
                            }
                            Spacer(modifier = Modifier.height(8.dp))

                            val itemColors = NavigationDrawerItemDefaults.colors(
                                unselectedContainerColor = Color.Transparent,
                                unselectedTextColor = palette.text,
                            )

                            if (appMode == AppMode.SPOTTER && activeWebRoute != null) {
                                NavigationDrawerItem(
                                    label = {
                                        Text(
                                            text = "← Back to Workout",
                                            color = palette.accent,
                                            fontFamily = GoogleSansText,
                                            fontWeight = FontWeight.SemiBold,
                                        )
                                    },
                                    selected = false,
                                    colors = itemColors,
                                    onClick = {
                                        activeWebRoute = null
                                        uiScope.launch { drawerState.close() }
                                        lifecycleScope.launch { bootstrapHubAfterSignIn() }
                                    },
                                )
                                HorizontalDivider(
                                    color = palette.border,
                                    modifier = Modifier.padding(vertical = 4.dp),
                                )
                            }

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
                                val companions by bleHub.companions.collectAsState()

                                HorizontalDivider(
                                    color = palette.border,
                                    modifier = Modifier.padding(vertical = 8.dp),
                                )
                                Text(
                                    text = "Theme",
                                    color = palette.muted,
                                    fontFamily = GoogleSansText,
                                    fontSize = 12.sp,
                                    modifier = Modifier.padding(horizontal = 20.dp, vertical = 4.dp),
                                )
                                Row(
                                    modifier = Modifier
                                        .fillMaxWidth()
                                        .padding(horizontal = 20.dp, vertical = 4.dp),
                                    horizontalArrangement = Arrangement.spacedBy(8.dp),
                                ) {
                                    for (opt in ThemePreference.entries) {
                                        val active = themePref == opt
                                        Text(
                                            text = opt.label,
                                            color = if (active) palette.onPrimaryButton else palette.text,
                                            fontFamily = GoogleSansText,
                                            fontSize = 12.sp,
                                            fontWeight = if (active) FontWeight.SemiBold else FontWeight.Normal,
                                            modifier = Modifier
                                                .background(
                                                    if (active) palette.primaryButton else palette.surfaceElevated,
                                                    RoundedCornerShape(10.dp),
                                                )
                                                .clickable {
                                                    themePref = opt
                                                    modeStore.setThemePreference(opt)
                                                }
                                                .padding(horizontal = 10.dp, vertical = 6.dp),
                                        )
                                    }
                                }

                                HorizontalDivider(
                                    color = palette.border,
                                    modifier = Modifier.padding(vertical = 8.dp),
                                )
                                Text(
                                    text = "Gym",
                                    color = palette.muted,
                                    fontFamily = GoogleSansText,
                                    fontSize = 12.sp,
                                    modifier = Modifier.padding(horizontal = 20.dp, vertical = 4.dp),
                                )
                                if (availableGyms.isEmpty()) {
                                    NavigationDrawerItem(
                                        label = {
                                            Text(
                                                text = "No gyms yet — open Gym Builder",
                                                color = palette.muted,
                                                fontFamily = GoogleSansText,
                                            )
                                        },
                                        selected = false,
                                        colors = itemColors,
                                        onClick = {
                                            uiScope.launch { drawerState.close() }
                                            activeWebRoute = EmbeddedWebRoute("Gym Builder", "/gyms")
                                        },
                                    )
                                } else {
                                    for (gym in availableGyms) {
                                        val isCurrent = gym == selectedGymName
                                        NavigationDrawerItem(
                                            label = {
                                                Text(
                                                    text = if (isCurrent) "$gym ✓" else gym,
                                                    color = if (isCurrent) palette.accent else palette.text,
                                                    fontFamily = GoogleSansText,
                                                )
                                            },
                                            selected = false,
                                            colors = itemColors,
                                            onClick = {
                                                selectedGymName = gym
                                                uiScope.launch { drawerState.close() }
                                            },
                                        )
                                    }
                                }

                                HorizontalDivider(
                                    color = palette.border,
                                    modifier = Modifier.padding(vertical = 8.dp),
                                )
                                Text(
                                    text = "Companions",
                                    color = palette.muted,
                                    fontFamily = GoogleSansText,
                                    fontSize = 12.sp,
                                    modifier = Modifier.padding(horizontal = 20.dp, vertical = 4.dp),
                                )

                                NavigationDrawerItem(
                                    label = {
                                        Text(
                                            text = if (companionState == CompanionLinkState.SCANNING) "Scanning for Companion…" else "+ Add Companion",
                                            color = palette.accent,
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
                                            pairCompanion()
                                        } else {
                                            requestHubBlePerms.launch(blePerms)
                                        }
                                    },
                                )

                                for (companion in companions) {
                                    Row(
                                        modifier = Modifier
                                            .fillMaxWidth()
                                            .padding(horizontal = 24.dp, vertical = 8.dp),
                                        horizontalArrangement = Arrangement.SpaceBetween,
                                        verticalAlignment = Alignment.CenterVertically,
                                    ) {
                                        Text(
                                            text = if (companion.isConnected) companion.label else "${companion.label} · Reconnecting…",
                                            color = if (companion.isConnected) palette.text else palette.muted,
                                            fontFamily = GoogleSansText,
                                            fontSize = 14.sp,
                                        )
                                        Text(
                                            text = "✕",
                                            color = palette.danger,
                                            fontSize = 16.sp,
                                            modifier = Modifier
                                                .clickable { bleHub.disconnectPeer(companion.key) }
                                                .padding(horizontal = 8.dp, vertical = 4.dp),
                                        )
                                    }
                                }

                                HorizontalDivider(
                                    color = palette.border,
                                    modifier = Modifier.padding(vertical = 8.dp),
                                )
                                Text(
                                    text = "Manage",
                                    color = palette.muted,
                                    fontFamily = GoogleSansText,
                                    fontSize = 12.sp,
                                    modifier = Modifier.padding(horizontal = 20.dp, vertical = 4.dp),
                                )
                                NavigationDrawerItem(
                                    label = { Text("Gym Builder", fontFamily = GoogleSansText) },
                                    selected = false,
                                    colors = itemColors,
                                    onClick = {
                                        uiScope.launch { drawerState.close() }
                                        activeWebRoute = EmbeddedWebRoute("Gym Builder", "/gyms")
                                    },
                                )
                                NavigationDrawerItem(
                                    label = { Text("Profile & Goals", fontFamily = GoogleSansText) },
                                    selected = false,
                                    colors = itemColors,
                                    onClick = {
                                        uiScope.launch { drawerState.close() }
                                        activeWebRoute = EmbeddedWebRoute("Profile & Goals", "/profile")
                                    },
                                )
                                if (hubProfile == null || hubProfile!!.isAdminOrOwner) {
                                    NavigationDrawerItem(
                                        label = { Text("Hub Admin", fontFamily = GoogleSansText) },
                                        selected = false,
                                        colors = itemColors,
                                        onClick = {
                                            uiScope.launch { drawerState.close() }
                                            activeWebRoute = EmbeddedWebRoute("Hub Admin", "/admin")
                                        },
                                    )
                                }

                                HorizontalDivider(
                                    color = palette.border,
                                    modifier = Modifier.padding(vertical = 8.dp),
                                )
                                NavigationDrawerItem(
                                    label = { Text("Brain Server URL", fontFamily = GoogleSansText) },
                                    selected = false,
                                    colors = itemColors,
                                    onClick = {
                                        uiScope.launch { drawerState.close() }
                                        brainSetupError = null
                                        showBrainUrlDialog = true
                                    },
                                )
                                NavigationDrawerItem(
                                    label = { Text("Sign out", color = palette.danger, fontFamily = GoogleSansText) },
                                    selected = false,
                                    colors = itemColors,
                                    onClick = {
                                        uiScope.launch { drawerState.close() }
                                        signOutAndReset()
                                    },
                                )
                            }
                            }
                        }
                    },
                ) {
                    when (appMode) {
                        AppMode.SPOTTER -> {
                            val webRoute = activeWebRoute
                            if (webRoute != null) {
                                key(webRoute.path, themePref) {
                                    EmbeddedWebScreen(
                                        title = webRoute.title,
                                        brain = brain,
                                        baseUrl = brainBaseUrl,
                                        path = webRoute.path,
                                        oidcIdentity = hubProfile?.oidcIdentity
                                            ?: (authState as? AuthState.SignedIn)?.displayName
                                            ?: "Athlete",
                                        themePreference = themePref,
                                        getAccessToken = { authManager.getAccessToken() },
                                        onOpenMenu = { uiScope.launch { drawerState.open() } },
                                        onClose = {
                                            activeWebRoute = null
                                            lifecycleScope.launch { bootstrapHubAfterSignIn() }
                                        },
                                    )
                                }
                            } else {
                            val activeSource = poseSource
                            val frame = rememberLiveFrame(activeSource?.latestFrame?.collectAsState()?.value)
                            val companionFrame = rememberLiveFrame(latestCompanionFrame)
                            val fps = (activeSource as? CameraXMediaPipePoseSource)?.fps?.collectAsState()?.value ?: 20
                            val companions by bleHub.companions.collectAsState()
                            val connectedCompanions = companions.filter { it.isConnected }
                            val rearAvail by rearDisplay.isAvailable.collectAsState()
                            val rearActive by rearDisplay.isActive.collectAsState()
                            val currentExercise = workoutExercises[currentExerciseIndex.coerceIn(0, workoutExercises.lastIndex)]

                            when (spotterStep) {
                                SpotterStep.LOBBY -> GymLobbyScreen(
                                    gymName = selectedGymName,
                                    brain = brain,
                                    selectedDurationMin = selectedDurationMin,
                                    companionLabels = connectedCompanions.map { it.label },
                                    missingCompanionLabels = companions.filter { !it.isConnected }.map { it.label },
                                    plannedExercises = workoutExercises,
                                    onOpenMenu = { uiScope.launch { drawerState.open() } },
                                    onTapConnection = { withNetworkAccess(brainBaseUrl) { reachabilityCheck++ } },
                                    onSelectDuration = { selectedDurationMin = it },
                                    onStartPlannedWorkout = {
                                        sessionElapsedSec = 0
                                        currentExerciseIndex = 0
                                        currentSetNumber = 1
                                        if (connState == ConnectionState.DISCONNECTED) {
                                            brainClient.connect(brainWsUrl, Build.MODEL, selectedDurationMin)
                                        }
                                        spotterStep = SpotterStep.UP_NEXT
                                    },
                                    onStartFreestyleWorkout = {
                                        sessionElapsedSec = 0
                                        currentSetNumber = 1
                                        if (connState == ConnectionState.DISCONNECTED) {
                                            brainClient.connect(brainWsUrl, Build.MODEL, selectedDurationMin)
                                        }
                                        spotterStep = SpotterStep.UP_NEXT
                                        showExercisePickerDialog = true
                                    },
                                    onOpenCompanions = { uiScope.launch { drawerState.open() } },
                                )

                                SpotterStep.UP_NEXT -> UpNextScreen(
                                    exercise = currentExercise,
                                    brain = brain,
                                    exerciseIndex = currentExerciseIndex,
                                    totalExercises = workoutExercises.size,
                                    sessionElapsedSec = sessionElapsedSec,
                                    targetDurationMin = selectedDurationMin,
                                    companionCount = connectedCompanions.size,
                                    onOpenMenu = { uiScope.launch { drawerState.open() } },
                                    onEndWorkout = {
                                        isSetActive = false
                                        brainClient.endSession()
                                        brainClient.disconnect()
                                        spotterStep = SpotterStep.LOBBY
                                    },
                                    onAdjustWeight = ::adjustCurrentExerciseWeight,
                                    onToggleWeightUnit = ::toggleCurrentExerciseWeightUnit,
                                    onOpenInstructions = { showInstructionsDialog = true },
                                    onMarkInUse = ::advanceToNextExercise,
                                    onMarkOutOfOrder = ::advanceToNextExercise,
                                    onPickExercise = { showExercisePickerDialog = true },
                                    onAlignCameras = { spotterStep = SpotterStep.ALIGNMENT },
                                    onSkipToLiveSet = {
                                        beginSetCountdown()
                                    },
                                    onPushToTalk = {
                                        lastCueText = "Push-to-Talk voice coaching coming next!"
                                    },
                                )

                                SpotterStep.ALIGNMENT -> CameraAlignmentScreen(
                                    exerciseName = currentExercise.name,
                                    brain = brain,
                                    onOpenMenu = { uiScope.launch { drawerState.open() } },
                                    cameraHint = currentExercise.cameraHint,
                                    primaryFrame = frame,
                                    companionFrame = companionFrame,
                                    hasCompanion = connectedCompanions.isNotEmpty(),
                                    lensLabel = if (useRearCamera) "Rear 1x" else "Front",
                                    fps = fps,
                                    rearDisplayAvailable = rearAvail,
                                    rearDisplayActive = rearActive,
                                    onBackToSetup = { spotterStep = SpotterStep.UP_NEXT },
                                    onToggleRearDisplay = { rearDisplay.toggleRearDisplay() },
                                    onReadyForSet = {
                                        val cams = buildList {
                                            add(
                                                CameraRegistration(
                                                    cameraSlot = 0,
                                                    deviceId = Build.MODEL,
                                                    angleHint = CameraAngleHint.CAMERA_ANGLE_HINT_FRONT,
                                                ),
                                            )
                                            // Includes one that dropped out, so its angle is known when it returns.
                                            for (companion in companions) {
                                                add(
                                                    CameraRegistration(
                                                        cameraSlot = companion.cameraSlot,
                                                        deviceId = companion.label,
                                                        angleHint = CameraAngleHint.CAMERA_ANGLE_HINT_LEFT,
                                                    ),
                                                )
                                            }
                                        }
                                        brainClient.registerCameras(cams, selectedDurationMin)
                                        beginSetCountdown()
                                    },
                                )

                                SpotterStep.LIVE_SET -> LiveSetScreen(
                                    exercise = currentExercise,
                                    brain = brain,
                                    onOpenMenu = { uiScope.launch { drawerState.open() } },
                                    setNumber = currentSetNumber,
                                    frame = frame,
                                    repCount = repCount,
                                    setElapsedSec = setElapsedSec,
                                    isSetActive = isSetActive,
                                    countdownBanner = when {
                                        countdownSec > 0 -> "Starting in 0:0$countdownSec"
                                        showGoBanner -> "Go"
                                        else -> null
                                    },
                                    missingCompanionLabels = companions.filter { !it.isConnected }.map { it.label },
                                    lastCueText = lastCueText,
                                    highlightJoints = highlightJoints,
                                    rearDisplayAvailable = rearAvail,
                                    rearDisplayActive = rearActive,
                                    onBackToSetup = {
                                        countdownSec = 0
                                        showGoBanner = false
                                        spotterStep = SpotterStep.UP_NEXT
                                    },
                                    onToggleSet = ::toggleSet,
                                    onToggleRearDisplay = { rearDisplay.toggleRearDisplay() },
                                )

                                SpotterStep.REST -> RestAndCoachScreen(
                                    exercise = currentExercise,
                                    connectionState = connState,
                                    brain = brain,
                                    saveStatus = saveStatus,
                                    lastSet = lastCompletedSet ?: CompletedSetSummary(
                                        setNumber = currentSetNumber,
                                        reps = repCount,
                                        durationSec = setElapsedSec,
                                        weightKg = currentExercise.weightKg,
                                        formFlags = emptyList(),
                                        debriefText = lastCueText,
                                    ),
                                    hasMoreSets = currentSetNumber < currentExercise.targetSets,
                                    restElapsedSec = restElapsedSec,
                                    targetRestSec = currentExercise.restSeconds,
                                    sessionElapsedSec = sessionElapsedSec,
                                    targetDurationMin = selectedDurationMin,
                                    onOpenMenu = { uiScope.launch { drawerState.open() } },
                                    onAdjustWeight = ::adjustCurrentExerciseWeight,
                                    onToggleWeightUnit = ::toggleCurrentExerciseWeightUnit,
                                    onStartNextSet = {
                                        currentSetNumber += 1
                                        beginSetCountdown()
                                    },
                                    onNextExercise = {
                                        advanceToNextExercise()
                                        spotterStep = SpotterStep.UP_NEXT
                                    },
                                    onRealign = { spotterStep = SpotterStep.ALIGNMENT },
                                    onPushToTalk = {
                                        lastCueText = "Push-to-Talk voice coaching coming next!"
                                    },
                                )
                            }

                            if (showInstructionsDialog) {
                                ExerciseInstructionsDialog(
                                    exercise = currentExercise,
                                    onDismiss = { showInstructionsDialog = false },
                                    onProceedToAlign = {
                                        showInstructionsDialog = false
                                        spotterStep = SpotterStep.ALIGNMENT
                                    },
                                )
                            }

                            if (showExercisePickerDialog) {
                                AlertDialog(
                                    onDismissRequest = { showExercisePickerDialog = false },
                                    containerColor = palette.surface,
                                    titleContentColor = palette.text,
                                    title = { Text("Pick an exercise", fontFamily = GoogleSansDisplay) },
                                    text = {
                                        Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                                            workoutExercises.forEachIndexed { idx, ex ->
                                                Text(
                                                    text = "${ex.name} (${ex.equipment})",
                                                    color = if (idx == currentExerciseIndex) palette.accent else palette.text,
                                                    fontFamily = GoogleSansText,
                                                    fontSize = 15.sp,
                                                    modifier = Modifier
                                                        .fillMaxWidth()
                                                        .clickable {
                                                            currentExerciseIndex = idx
                                                            currentSetNumber = 1
                                                            showExercisePickerDialog = false
                                                        }
                                                        .padding(vertical = 8.dp),
                                                )
                                            }
                                        }
                                    },
                                    confirmButton = {
                                        TextButton(onClick = { showExercisePickerDialog = false }) {
                                            Text("Close", fontFamily = GoogleSansText)
                                        }
                                    },
                                )
                            }
                            }
                        }

                        AppMode.COMPANION -> {
                            val bleState by blePeripheral.state.collectAsState()
                            val control by blePeripheral.control.collectAsState()
                            val fps by companionPipeline.fps.collectAsState()
                            val bodyView by companionPipeline.bodyView.collectAsState()
                            val bytesPerSec by blePeripheral.bytesPerSec.collectAsState()

                            CompanionModeScreen(
                                bleState = bleState,
                                mode = control.mode,
                                fps = fps,
                                bodyView = bodyView,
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

            if (offerBiometricSave) {
                AlertDialog(
                    onDismissRequest = { authManager.dismissBiometricSaveOffer() },
                    title = { Text("Save sign-in?", fontFamily = GoogleSansDisplay) },
                    text = {
                        Text(
                            text = "Use your fingerprint or screen lock to unlock SpotCheck next time without signing in again.",
                            fontFamily = GoogleSansText,
                        )
                    },
                    confirmButton = {
                        TextButton(
                            onClick = {
                                authManager.saveRefreshTokenToVault(this@MainActivity) { err ->
                                    lastCueText = err
                                }
                            },
                        ) {
                            Text("Save", fontFamily = GoogleSansText)
                        }
                    },
                    dismissButton = {
                        TextButton(onClick = { authManager.dismissBiometricSaveOffer() }) {
                            Text("Not now", fontFamily = GoogleSansText)
                        }
                    },
                )
            }

            if (showBrainUrlDialog) {
                var draftUrl by remember { mutableStateOf(brainBaseUrl) }
                AlertDialog(
                    onDismissRequest = { showBrainUrlDialog = false },
                    title = { Text("Brain Server URL", fontFamily = GoogleSansDisplay) },
                    text = {
                        OutlinedTextField(
                            value = draftUrl,
                            onValueChange = { draftUrl = it },
                            singleLine = true,
                            label = { Text("https:// or http:// URL", fontFamily = GoogleSansText) },
                            isError = brainSetupError != null,
                            supportingText = brainSetupError?.let { error ->
                                { Text("Not saved: $error", fontFamily = GoogleSansText) }
                            },
                        )
                    },
                    confirmButton = {
                        TextButton(
                            enabled = !brainSetupConnecting,
                            onClick = { connectAndConfigureBrain(draftUrl) { showBrainUrlDialog = false } },
                        ) {
                            Text(
                                text = if (brainSetupConnecting) "Connecting…" else "Connect & Save",
                                fontFamily = GoogleSansText,
                            )
                        }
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
    }

    private fun activateMode(newMode: AppMode, persist: Boolean) {
        // The menu is reachable during a set, so save that set before leaving.
        if (isSetActive) brainClient.endSet()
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
                spotterStep = SpotterStep.LOBBY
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

    private fun ensureSpotterCameraStarted() {
        if (hasPermission(Manifest.permission.CAMERA)) {
            startSpotterPoseSource(cameraGranted = true, rearCamera = useRearCamera)
        } else {
            startSpotterPoseSource(cameraGranted = false, rearCamera = false)
            requestSpotterCameraPerm.launch(Manifest.permission.CAMERA)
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

    /** Asks for home-network access first when Android needs it for [url], then reports whether it is allowed. */
    private fun withNetworkAccess(url: String, then: (Boolean) -> Unit) {
        if (Build.VERSION.SDK_INT < 37 ||
            !BrainHubClient.isLocalNetworkUrl(url) ||
            hasPermission(Manifest.permission.ACCESS_LOCAL_NETWORK)
        ) {
            then(true)
            return
        }
        afterLocalNetworkAnswer = then
        requestLocalNetworkPerm.launch(Manifest.permission.ACCESS_LOCAL_NETWORK)
    }

    private fun connectAndConfigureBrain(rawUrl: String, onSaved: () -> Unit = {}) = withNetworkAccess(rawUrl) { allowed ->
        if (allowed) {
            checkAndSaveBrain(rawUrl, onSaved)
        } else {
            brainSetupError = "Allow Nearby devices for SpotCheck in Android settings, so it can reach a Brain on your network."
        }
    }

    private fun checkAndSaveBrain(rawUrl: String, onSaved: () -> Unit) {
        brainSetupConnecting = true
        brainSetupError = null
        lifecycleScope.launch {
            val result = hubClient.fetchAuthConfig(rawUrl)
            brainSetupConnecting = false
            result.onSuccess { discovery ->
                brainBaseUrl = discovery.baseUrl
                brainWsUrl = discovery.wsUrl
                modeStore.setBrainUrl(discovery.baseUrl)
                discovery.oidcConfig?.let { oidc ->
                    modeStore.setCachedOidcConfig(oidc)
                    authManager.updateConfig(oidc)
                }
                brainConfigured = true
                brainClient.moveTo(brainWsUrl)
                onSaved()
            }.onFailure { err ->
                brainSetupError = err.message ?: "Could not connect to SpotCheck Brain."
            }
        }
    }

    /**
     * Ends the workout and forgets everything tied to this account, because someone else may sign in next.
     * A set in progress is ended first so its reps are saved.
     */
    private fun signOutAndReset() {
        if (isSetActive) brainClient.endSet()
        if (spotterStep != SpotterStep.LOBBY) brainClient.endSession()
        brainClient.disconnect()
        bleHub.setAllCompanionsMode(BleSensorMode.IDLE, 0)
        poseSource?.stop()
        poseSource = null
        latestCompanionFrame = null

        isSetActive = false
        spotterStep = SpotterStep.LOBBY
        currentExerciseIndex = 0
        currentSetNumber = 1
        repCount = 0
        sessionElapsedSec = 0
        setElapsedSec = 0
        restElapsedSec = 0
        lastCompletedSet = null
        lastCueText = null
        highlightJoints = emptySet()
        showInstructionsDialog = false
        showExercisePickerDialog = false

        workoutExercises = DefaultAlphaExercises
        selectedDurationMin = 60
        availableGyms = emptyList()
        selectedGymName = "No gym selected"
        hubProfile = null
        activeWebRoute = null
        authManager.signOut()
    }

    private suspend fun bootstrapHubAfterSignIn() {
        val token = runCatching { authManager.getAccessToken() }.getOrNull() ?: return
        when (val res = hubClient.fetchAccountMe(brainBaseUrl, token)) {
            is AccountBootstrapResult.AccessDenied -> {
                hubProfile = null
                activeWebRoute = EmbeddedWebRoute("Join SpotCheck Hub", "/enroll")
            }
            is AccountBootstrapResult.Enrolled -> {
                val profile = res.profile
                hubProfile = profile
                selectedDurationMin = profile.defaultDurationMin
                workoutExercises = workoutExercises.map { ex ->
                    if (ex.equipment.contains("Kettlebell", ignoreCase = true)) ex
                    else ex.copy(weightUnit = profile.defaultWeightUnit)
                }
                val gyms = hubClient.fetchGyms(brainBaseUrl, token)
                availableGyms = gyms.map { it.name }
                selectedGymName = when {
                    availableGyms.isEmpty() -> "No gym selected"
                    selectedGymName in availableGyms -> selectedGymName
                    else -> availableGyms.first()
                }
            }
            is AccountBootstrapResult.Unreachable -> {
                // Keep local defaults if Postgres/API is offline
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
            if (event != null && event.repeatCount > 0) return true
            val nowMs = android.os.SystemClock.elapsedRealtime()
            if (nowMs - lastRemoteKeyMs < 1_000L) return true
            lastRemoteKeyMs = nowMs

            when (spotterStep) {
                SpotterStep.LIVE_SET -> {
                    toggleSet()
                    return true
                }
                SpotterStep.REST -> {
                    val currentExercise = workoutExercises[currentExerciseIndex.coerceIn(0, workoutExercises.lastIndex)]
                    if (currentSetNumber < currentExercise.targetSets) {
                        currentSetNumber += 1
                        countdownSec = 0
                        spotterStep = SpotterStep.LIVE_SET
                        startActiveSet()
                        return true
                    }
                }
                else -> Unit
            }
        }
        return super.onKeyDown(keyCode, event)
    }

    private fun adjustCurrentExerciseWeight(deltaInDisplayUnit: Double) {
        val idx = currentExerciseIndex.coerceIn(0, workoutExercises.lastIndex)
        val updated = workoutExercises.toMutableList()
        val ex = updated[idx]
        val nextDisplay = (kgToDisplay(ex.weightKg, ex.weightUnit) + deltaInDisplayUnit).coerceAtLeast(0.0)
        updated[idx] = ex.copy(weightKg = displayToKg(nextDisplay, ex.weightUnit))
        workoutExercises = updated
    }

    private fun toggleCurrentExerciseWeightUnit() {
        val idx = currentExerciseIndex.coerceIn(0, workoutExercises.lastIndex)
        val updated = workoutExercises.toMutableList()
        val ex = updated[idx]
        val nextUnit = if (ex.weightUnit == WeightUnit.LB) WeightUnit.KG else WeightUnit.LB
        updated[idx] = ex.copy(weightUnit = nextUnit)
        workoutExercises = updated
    }

    private fun advanceToNextExercise() {
        currentExerciseIndex = (currentExerciseIndex + 1) % workoutExercises.size
        currentSetNumber = 1
        repCount = 0
        setElapsedSec = 0
        restElapsedSec = 0
        lastCueText = null
        highlightJoints = emptySet()
    }

    private fun beginSetCountdown(seconds: Int = 3) {
        repCount = 0
        setElapsedSec = 0
        lastCueText = null
        highlightJoints = emptySet()
        showGoBanner = false
        countdownSec = seconds
        spotterStep = SpotterStep.LIVE_SET
        bleHub.setAllCompanionsMode(BleSensorMode.ACTIVE, 18)
    }

    private fun startActiveSet() {
        val currentExercise = workoutExercises[currentExerciseIndex.coerceIn(0, workoutExercises.lastIndex)]
        countdownSec = 0
        isSetActive = true
        repCount = 0
        setElapsedSec = 0
        lastCueText = null
        highlightJoints = emptySet()
        showGoBanner = true
        bleHub.setAllCompanionsMode(BleSensorMode.ACTIVE, 18)
        brainClient.startSet(
            exerciseId = currentExercise.id,
            weightKg = currentExercise.weightKg,
            targetReps = currentExercise.targetReps,
        )
        audioCues.speakCue("Go", app.spotcheck.protocol.v1.AudioFocusMode.AUDIO_FOCUS_MODE_DUCK)
    }

    private fun toggleSet() {
        val currentExercise = workoutExercises[currentExerciseIndex.coerceIn(0, workoutExercises.lastIndex)]
        if (isSetActive) {
            isSetActive = false
            countdownSec = 0
            showGoBanner = false
            highlightJoints = emptySet()
            bleHub.setAllCompanionsMode(BleSensorMode.IDLE, 0)
            brainClient.endSet()
            audioCues.speakCue("Set ended", app.spotcheck.protocol.v1.AudioFocusMode.AUDIO_FOCUS_MODE_DUCK)
            lastCompletedSet = CompletedSetSummary(
                setNumber = currentSetNumber,
                reps = repCount,
                durationSec = setElapsedSec,
                weightKg = currentExercise.weightKg,
                formFlags = emptyList(),
                debriefText = lastCueText,
            )
            restElapsedSec = 0
            spotterStep = SpotterStep.REST
        } else {
            startActiveSet()
        }
    }

    override fun onDestroy() {
        getSystemService(ConnectivityManager::class.java).unregisterNetworkCallback(networkCallback)
        poseSource?.stop()
        companionPipeline.stop()
        blePeripheral.close()
        bleHub.close()
        brainClient.disconnect()
        audioCues.shutdown()
        authManager.dispose()
        super.onDestroy()
    }
}
