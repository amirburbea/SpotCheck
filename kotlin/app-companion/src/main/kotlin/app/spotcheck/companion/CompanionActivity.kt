package app.spotcheck.companion

import android.Manifest
import android.content.Intent
import android.content.IntentFilter
import android.content.pm.PackageManager
import android.graphics.Typeface
import android.os.BatteryManager
import android.os.Bundle
import android.view.WindowManager
import androidx.activity.ComponentActivity
import androidx.activity.compose.setContent
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.padding
import androidx.compose.material3.Text
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableFloatStateOf
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.core.content.ContextCompat
import androidx.lifecycle.lifecycleScope
import app.spotcheck.ble.BleCompanionPeripheral
import app.spotcheck.ble.BleSensorMode
import app.spotcheck.ble.PeripheralState
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch

private val GoogleSansText: FontFamily = runCatching {
    FontFamily(Typeface.create("google-sans-text", Typeface.NORMAL))
}.getOrDefault(FontFamily.SansSerif)

private val GoogleSansDisplay: FontFamily = runCatching {
    FontFamily(Typeface.create("google-sans", Typeface.NORMAL))
}.getOrDefault(FontFamily.SansSerif)

/**
 * Silent, pure #000000 OLED companion sensor node (Pixel 5, Android 14+).
 * Zero preview, zero audio, zero WiFi/OIDC. Streams 310B PoseFrames over BTLE GATT.
 */
class CompanionActivity : ComponentActivity() {

    private lateinit var blePeripheral: BleCompanionPeripheral
    private lateinit var posePipeline: CompanionPosePipeline

    private var batteryPct by mutableIntStateOf(100)
    private var tempC by mutableFloatStateOf(30f)

    private val requiredPermissions = arrayOf(
        Manifest.permission.CAMERA,
        Manifest.permission.BLUETOOTH_ADVERTISE,
        Manifest.permission.BLUETOOTH_CONNECT,
    )

    private val requestPermissionsLauncher = registerForActivityResult(
        ActivityResultContracts.RequestMultiplePermissions(),
    ) { results ->
        if (results.values.all { it }) {
            startSensorNode()
        }
    }

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        window.addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON)
        // Dim OLED screen to minimize power & heat during 60-minute workouts.
        window.attributes = window.attributes.apply { screenBrightness = 0.08f }

        blePeripheral = BleCompanionPeripheral(this)
        posePipeline = CompanionPosePipeline(this, this) { frame ->
            blePeripheral.sendPoseFrame(frame)
        }

        lifecycleScope.launch {
            blePeripheral.control.collect { ctrl ->
                posePipeline.setControl(ctrl.mode, ctrl.targetFps)
            }
        }

        if (requiredPermissions.all { ContextCompat.checkSelfPermission(this, it) == PackageManager.PERMISSION_GRANTED }) {
            startSensorNode()
        } else {
            requestPermissionsLauncher.launch(requiredPermissions)
        }

        setContent {
            val bleState by blePeripheral.state.collectAsState()
            val control by blePeripheral.control.collectAsState()
            val fps by posePipeline.fps.collectAsState()
            val locked by posePipeline.targetLocked.collectAsState()
            val bytesPerSec by blePeripheral.bytesPerSec.collectAsState()

            LaunchedEffect(Unit) {
                while (true) {
                    readBatteryStats()
                    delay(10_000)
                }
            }

            // Pure #000000 OLED black with dim telemetry only (no preview, no privacy worries).
            Column(
                modifier = Modifier
                    .fillMaxSize()
                    .background(Color.Black)
                    .padding(24.dp),
                verticalArrangement = Arrangement.spacedBy(8.dp, Alignment.CenterVertically),
                horizontalAlignment = Alignment.CenterHorizontally,
            ) {
                Text(
                    text = "SpotCheck Companion",
                    color = Color(0xFF4CAF50),
                    fontFamily = GoogleSansDisplay,
                    fontWeight = FontWeight.Medium,
                    fontSize = 18.sp,
                )
                Text(
                    text = when (bleState) {
                        PeripheralState.CONNECTED -> "Bluetooth: Connected"
                        PeripheralState.ADVERTISING -> "Bluetooth: Ready to pair"
                        PeripheralState.STOPPED -> "Bluetooth: Stopped"
                    },
                    color = if (bleState == PeripheralState.CONNECTED) Color(0xFF81C784) else Color(0xFF757575),
                    fontFamily = GoogleSansText,
                    fontSize = 14.sp,
                    modifier = Modifier.padding(top = 6.dp),
                )
                Text(
                    text = when (control.mode) {
                        BleSensorMode.ACTIVE -> "Mode: Active · $fps fps"
                        BleSensorMode.ALIGNING -> "Mode: Aligning · $fps fps"
                        BleSensorMode.IDLE -> "Mode: Idle · 0 fps"
                    },
                    color = Color(0xFF9E9E9E),
                    fontFamily = GoogleSansText,
                    fontSize = 14.sp,
                )
                Text(
                    text = if (locked) "Tracking: Locked" else "Tracking: Standby",
                    color = Color(0xFF9E9E9E),
                    fontFamily = GoogleSansText,
                    fontSize = 14.sp,
                )
                Text(
                    text = "Upload: ${"%.1f".format(bytesPerSec / 1024f)} KB/s",
                    color = Color(0xFF757575),
                    fontFamily = GoogleSansText,
                    fontSize = 13.sp,
                )
                Text(
                    text = "Battery: $batteryPct% · ${"%.1f".format(tempC)}°C",
                    color = Color(0xFF757575),
                    fontFamily = GoogleSansText,
                    fontSize = 13.sp,
                    modifier = Modifier.padding(top = 4.dp),
                )
            }
        }
    }

    private fun startSensorNode() {
        blePeripheral.start()
        posePipeline.start()
    }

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

    override fun onDestroy() {
        posePipeline.stop()
        blePeripheral.stop()
        super.onDestroy()
    }
}
