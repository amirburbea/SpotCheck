package app.spotcheck.ble

import android.annotation.SuppressLint
import android.bluetooth.BluetoothDevice
import android.bluetooth.BluetoothGatt
import android.bluetooth.BluetoothGattCallback
import android.bluetooth.BluetoothGattCharacteristic
import android.bluetooth.BluetoothGattDescriptor
import android.bluetooth.BluetoothManager
import android.bluetooth.BluetoothProfile
import android.bluetooth.le.ScanCallback
import android.bluetooth.le.ScanFilter
import android.bluetooth.le.ScanResult
import android.bluetooth.le.ScanSettings
import android.content.Context
import android.os.ParcelUuid
import android.os.SystemClock
import android.util.Log
import app.spotcheck.protocol.PoseFrame
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableSharedFlow
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.SharedFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.launch

enum class CompanionLinkState { DISCONNECTED, SCANNING, CONNECTING, CONNECTED }

/**
 * BTLE Central hub client for SpotCheck (Pixel 10 Pro Fold).
 * Discovers SpotCheck Companion, negotiates MTU 517, runs 5-ping minimum-RTT clock sync,
 * rewrites Companion PoseFrame timestamps into Primary's monotonic session timeline,
 * and sends ACTIVE/IDLE power-gating commands.
 */
@SuppressLint("MissingPermission")
class BleHubCentral(
    private val context: Context,
    private val scope: CoroutineScope,
    private val sessionStartMonoMs: Long = SystemClock.elapsedRealtime(),
) {
    private val btManager = context.getSystemService(Context.BLUETOOTH_SERVICE) as BluetoothManager

    private val _linkState = MutableStateFlow(CompanionLinkState.DISCONNECTED)
    val linkState: StateFlow<CompanionLinkState> = _linkState

    private val _companionFrames = MutableSharedFlow<PoseFrame>(extraBufferCapacity = 32)
    val companionFrames: SharedFlow<PoseFrame> = _companionFrames

    private val _clockOffsetMs = MutableStateFlow(0L)
    val clockOffsetMs: StateFlow<Long> = _clockOffsetMs

    private var gatt: BluetoothGatt? = null
    private var controlChar: BluetoothGattCharacteristic? = null
    private var clockChar: BluetoothGattCharacteristic? = null
    private var minRttMs: Long = Long.MAX_VALUE

    private val scanCallback = object : ScanCallback() {
        override fun onScanResult(callbackType: Int, result: ScanResult) {
            Log.d("SpotCheckBle", "Found companion: ${result.device.address} rssi=${result.rssi}")
            stopScan()
            _linkState.value = CompanionLinkState.CONNECTING
            gatt = result.device.connectGatt(context, false, gattCallback, BluetoothDevice.TRANSPORT_LE)
        }

        override fun onScanFailed(errorCode: Int) {
            Log.w("SpotCheckBle", "BLE scan failed: errorCode=$errorCode")
            _linkState.value = CompanionLinkState.DISCONNECTED
        }
    }

    private val gattCallback = object : BluetoothGattCallback() {
        override fun onConnectionStateChange(g: BluetoothGatt, status: Int, newState: Int) {
            Log.d("SpotCheckBle", "onConnectionStateChange status=$status newState=$newState")
            when (newState) {
                BluetoothProfile.STATE_CONNECTED -> {
                    minRttMs = Long.MAX_VALUE
                    g.requestMtu(SpotCheckBleContract.REQUESTED_MTU)
                }
                BluetoothProfile.STATE_DISCONNECTED -> {
                    _linkState.value = CompanionLinkState.DISCONNECTED
                    controlChar = null
                    clockChar = null
                    g.close()
                    gatt = null
                }
            }
        }

        override fun onMtuChanged(g: BluetoothGatt, mtu: Int, status: Int) {
            g.discoverServices()
        }

        override fun onServicesDiscovered(g: BluetoothGatt, status: Int) {
            val svc = g.getService(SpotCheckBleContract.SERVICE_UUID) ?: return
            controlChar = svc.getCharacteristic(SpotCheckBleContract.SENSOR_CONTROL_WRITE_UUID)
            clockChar = svc.getCharacteristic(SpotCheckBleContract.CLOCK_SYNC_RW_UUID)

            val poseChar = svc.getCharacteristic(SpotCheckBleContract.POSE_FRAME_NOTIFY_UUID)
            if (poseChar != null) {
                enableNotify(g, poseChar)
            }

            _linkState.value = CompanionLinkState.CONNECTED
            scope.launch {
                delay(250)
                clockChar?.let { enableNotify(g, it) }
                delay(200)
                runClockSyncBurst()
            }
        }

        override fun onCharacteristicChanged(
            g: BluetoothGatt,
            characteristic: BluetoothGattCharacteristic,
            value: ByteArray,
        ) {
            when (characteristic.uuid) {
                SpotCheckBleContract.POSE_FRAME_NOTIFY_UUID -> {
                    if (value.size <= 1) return
                    runCatching {
                        val raw = PoseFrame.decodeBody(value, offset = 1, length = value.size - 1)
                        // Rewrite Companion monotonic timestamp into Primary's session-relative timeline.
                        val adjustedTs = (raw.tsDeltaMs - _clockOffsetMs.value.toInt()).coerceAtLeast(0)
                        raw.copy(cameraSlot = 1u, tsDeltaMs = adjustedTs)
                    }.getOrNull()?.let { _companionFrames.tryEmit(it) }
                }
                SpotCheckBleContract.CLOCK_SYNC_RW_UUID -> {
                    val recvMono = SystemClock.elapsedRealtime()
                    val pong = BleClockPong.decode(value) ?: return
                    val rtt = (recvMono - pong.primaryMonoMs).coerceAtLeast(0L)
                    if (rtt < minRttMs) {
                        minRttMs = rtt
                        val estimatedPrimaryAtCompanion = pong.primaryMonoMs + (rtt / 2L)
                        val companionSessionDelta = pong.companionMonoMs - estimatedPrimaryAtCompanion
                        _clockOffsetMs.value = companionSessionDelta
                    }
                }
            }
        }
    }

    fun startScanAndConnect() {
        val scanner = btManager.adapter?.bluetoothLeScanner
        if (scanner == null) {
            Log.w("SpotCheckBle", "BluetoothLeScanner unavailable (adapter enabled=${btManager.adapter?.isEnabled})")
            return
        }
        Log.d("SpotCheckBle", "Starting BLE scan for ${SpotCheckBleContract.SERVICE_UUID}")
        _linkState.value = CompanionLinkState.SCANNING
        val filter = ScanFilter.Builder()
            .setServiceUuid(ParcelUuid(SpotCheckBleContract.SERVICE_UUID))
            .build()
        val settings = ScanSettings.Builder()
            .setScanMode(ScanSettings.SCAN_MODE_LOW_LATENCY)
            .build()
        scanner.startScan(listOf(filter), settings, scanCallback)
    }

    fun setCompanionMode(mode: BleSensorMode, targetFps: Int) {
        val g = gatt ?: return
        val ch = controlChar ?: return
        val payload = BleSensorControlPacket(mode, targetFps).encode()
        g.writeCharacteristic(ch, payload, BluetoothGattCharacteristic.WRITE_TYPE_NO_RESPONSE)
    }

    fun disconnect() {
        stopScan()
        gatt?.close()
        gatt = null
        controlChar = null
        clockChar = null
        _linkState.value = CompanionLinkState.DISCONNECTED
    }

    private fun stopScan() {
        runCatching { btManager.adapter?.bluetoothLeScanner?.stopScan(scanCallback) }
    }

    private fun enableNotify(g: BluetoothGatt, characteristic: BluetoothGattCharacteristic) {
        g.setCharacteristicNotification(characteristic, true)
        val cccd = characteristic.getDescriptor(SpotCheckBleContract.CCCD_UUID) ?: return
        g.writeDescriptor(cccd, BluetoothGattDescriptor.ENABLE_NOTIFICATION_VALUE)
    }

    private suspend fun runClockSyncBurst() {
        val g = gatt ?: return
        val ch = clockChar ?: return
        for (seq in 1..5) {
            val ping = BleClockPing(seq, SystemClock.elapsedRealtime() - sessionStartMonoMs).encode()
            g.writeCharacteristic(ch, ping, BluetoothGattCharacteristic.WRITE_TYPE_DEFAULT)
            delay(120)
        }
    }
}
