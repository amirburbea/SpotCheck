package app.spotcheck.ble

import android.annotation.SuppressLint
import android.bluetooth.BluetoothDevice
import android.bluetooth.BluetoothGatt
import android.bluetooth.BluetoothGattCharacteristic
import android.bluetooth.BluetoothGattDescriptor
import android.bluetooth.BluetoothGattServer
import android.bluetooth.BluetoothGattServerCallback
import android.bluetooth.BluetoothGattService
import android.bluetooth.BluetoothManager
import android.bluetooth.BluetoothProfile
import android.bluetooth.le.AdvertiseCallback
import android.bluetooth.le.AdvertiseData
import android.bluetooth.le.AdvertiseSettings
import android.bluetooth.le.BluetoothLeAdvertiser
import android.content.Context
import android.os.ParcelUuid
import android.os.SystemClock
import android.util.Log
import app.spotcheck.protocol.PoseFrame
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Job
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.isActive
import kotlinx.coroutines.launch
import java.security.SecureRandom

enum class PeripheralState { STOPPED, BLUETOOTH_OFF, ADVERTISING, CONNECTED }

/**
 * BTLE GATT Server + Advertiser for SpotCheck Companion (Pixel 5).
 * Streams single-packet 310-byte PoseFrames and responds immediately to monotonic clock-sync pings.
 * Between [start] and [stop] it comes back by itself whenever Bluetooth does.
 */
@SuppressLint("MissingPermission")
class BleCompanionPeripheral(
    private val context: Context,
    private val scope: CoroutineScope,
) {

    private val btManager = context.getSystemService(Context.BLUETOOTH_SERVICE) as BluetoothManager
    private val reusableFrameBuf = ByteArray(PoseFrame.FRAME_SIZE_WITH_WORLD)

    private val _state = MutableStateFlow(PeripheralState.STOPPED)
    val state: StateFlow<PeripheralState> = _state

    private val _control = MutableStateFlow(BleSensorControlPacket(BleSensorMode.IDLE, 0))
    val control: StateFlow<BleSensorControlPacket> = _control

    private val _bytesPerSec = MutableStateFlow(0)
    val bytesPerSec: StateFlow<Int> = _bytesPerSec

    private var gattServer: BluetoothGattServer? = null
    private var advertiser: BluetoothLeAdvertiser? = null
    private var poseCharacteristic: BluetoothGattCharacteristic? = null
    private var clockCharacteristic: BluetoothGattCharacteristic? = null
    @Volatile private var connectedHub: BluetoothDevice? = null
    @Volatile private var poseNotificationsEnabled = false
    @Volatile private var lastHubActivityMonoMs = 0L
    private var watchdogJob: Job? = null
    private var retryJob: Job? = null
    @Volatile private var wanted = false
    private val bluetoothSwitch = BluetoothSwitch(context) { isOn ->
        if (wanted) {
            closeServer()
            if (isOn) openServer() else _state.value = PeripheralState.BLUETOOTH_OFF
        }
    }

    private var rateWindowStartMs = SystemClock.elapsedRealtime()
    private var rateWindowBytes = 0

    private val advertiseCallback = object : AdvertiseCallback() {
        override fun onStartSuccess(settingsInEffect: AdvertiseSettings?) {
            if (connectedHub == null) _state.value = PeripheralState.ADVERTISING
        }

        override fun onStartFailure(errorCode: Int) {
            if (errorCode == ADVERTISE_FAILED_ALREADY_STARTED) {
                onStartSuccess(null)
                return
            }
            Log.w("SpotCheckBle", "Advertising failed: errorCode=$errorCode; retrying")
            retryLater()
        }
    }

    private val gattCallback = object : BluetoothGattServerCallback() {
        override fun onConnectionStateChange(device: BluetoothDevice, status: Int, newState: Int) {
            when (newState) {
                BluetoothProfile.STATE_CONNECTED -> {
                    connectedHub = device
                    lastHubActivityMonoMs = SystemClock.elapsedRealtime()
                    _state.value = PeripheralState.CONNECTED
                    startWatchdog()
                }
                BluetoothProfile.STATE_DISCONNECTED -> {
                    if (connectedHub?.address == device.address) {
                        clearConnectedHub()
                    }
                }
            }
        }

        override fun onDescriptorWriteRequest(
            device: BluetoothDevice,
            requestId: Int,
            descriptor: BluetoothGattDescriptor,
            preparedWrite: Boolean,
            responseNeeded: Boolean,
            offset: Int,
            value: ByteArray,
        ) {
            lastHubActivityMonoMs = SystemClock.elapsedRealtime()
            if (descriptor.uuid == SpotCheckBleContract.CCCD_UUID &&
                descriptor.characteristic.uuid == SpotCheckBleContract.POSE_FRAME_NOTIFY_UUID
            ) {
                poseNotificationsEnabled = value.contentEquals(BluetoothGattDescriptor.ENABLE_NOTIFICATION_VALUE)
            }
            if (responseNeeded) {
                gattServer?.sendResponse(device, requestId, BluetoothGatt.GATT_SUCCESS, 0, null)
            }
        }

        override fun onCharacteristicWriteRequest(
            device: BluetoothDevice,
            requestId: Int,
            characteristic: BluetoothGattCharacteristic,
            preparedWrite: Boolean,
            responseNeeded: Boolean,
            offset: Int,
            value: ByteArray,
        ) {
            lastHubActivityMonoMs = SystemClock.elapsedRealtime()
            when (characteristic.uuid) {
                SpotCheckBleContract.SENSOR_CONTROL_WRITE_UUID -> {
                    _control.value = BleSensorControlPacket.decode(value)
                }
                SpotCheckBleContract.CLOCK_SYNC_RW_UUID -> {
                    val nowMono = SystemClock.elapsedRealtime()
                    val ping = BleClockPing.decode(value)
                    val clkChar = clockCharacteristic
                    if (ping != null && clkChar != null) {
                        val pong = BleClockPong(ping.seq, ping.primaryMonoMs, nowMono).encode()
                        gattServer?.notifyCharacteristicChanged(device, clkChar, false, pong)
                    }
                }
            }
            if (responseNeeded) {
                gattServer?.sendResponse(device, requestId, BluetoothGatt.GATT_SUCCESS, 0, null)
            }
        }
    }

    fun start() {
        wanted = true
        openServer()
    }

    private fun openServer() {
        if (gattServer != null) return
        if (btManager.adapter?.isEnabled != true) {
            _state.value = PeripheralState.BLUETOOTH_OFF
            return
        }

        val server = runCatching { btManager.openGattServer(context, gattCallback) }.getOrNull()
        if (server == null) {
            retryLater()
            return
        }
        gattServer = server

        val service = BluetoothGattService(
            SpotCheckBleContract.SERVICE_UUID,
            BluetoothGattService.SERVICE_TYPE_PRIMARY,
        )

        val poseChar = BluetoothGattCharacteristic(
            SpotCheckBleContract.POSE_FRAME_NOTIFY_UUID,
            BluetoothGattCharacteristic.PROPERTY_NOTIFY,
            0,
        ).apply {
            addDescriptor(
                BluetoothGattDescriptor(
                    SpotCheckBleContract.CCCD_UUID,
                    BluetoothGattDescriptor.PERMISSION_READ or BluetoothGattDescriptor.PERMISSION_WRITE,
                ),
            )
        }
        poseCharacteristic = poseChar

        val controlChar = BluetoothGattCharacteristic(
            SpotCheckBleContract.SENSOR_CONTROL_WRITE_UUID,
            BluetoothGattCharacteristic.PROPERTY_WRITE or BluetoothGattCharacteristic.PROPERTY_WRITE_NO_RESPONSE,
            BluetoothGattCharacteristic.PERMISSION_WRITE,
        )

        val clockChar = BluetoothGattCharacteristic(
            SpotCheckBleContract.CLOCK_SYNC_RW_UUID,
            BluetoothGattCharacteristic.PROPERTY_WRITE or BluetoothGattCharacteristic.PROPERTY_NOTIFY,
            BluetoothGattCharacteristic.PERMISSION_WRITE,
        ).apply {
            addDescriptor(
                BluetoothGattDescriptor(
                    SpotCheckBleContract.CCCD_UUID,
                    BluetoothGattDescriptor.PERMISSION_READ or BluetoothGattDescriptor.PERMISSION_WRITE,
                ),
            )
        }
        clockCharacteristic = clockChar

        service.addCharacteristic(poseChar)
        service.addCharacteristic(controlChar)
        service.addCharacteristic(clockChar)
        server.addService(service)
        startAdvertising()
    }

    /** Bluetooth can refuse for a moment, for example right after it is turned on. */
    private fun retryLater() {
        _state.value = PeripheralState.STOPPED
        retryJob?.cancel()
        retryJob = scope.launch {
            delay(RETRY_DELAY_MS)
            if (wanted && connectedHub == null) {
                closeServer()
                openServer()
            }
        }
    }

    private fun startAdvertising() {
        val adapter = btManager.adapter ?: return
        advertiser = adapter.bluetoothLeAdvertiser
        val settings = AdvertiseSettings.Builder()
            .setAdvertiseMode(AdvertiseSettings.ADVERTISE_MODE_LOW_LATENCY)
            .setConnectable(true)
            .setTimeout(0)
            .setTxPowerLevel(AdvertiseSettings.ADVERTISE_TX_POWER_MEDIUM)
            .build()

        val data = AdvertiseData.Builder()
            .setIncludeDeviceName(false)
            .addServiceUuid(ParcelUuid(SpotCheckBleContract.SERVICE_UUID))
            .addManufacturerData(SpotCheckBleContract.COMPANION_ID_MANUFACTURER, companionId())
            .build()

        // Put device name in the 31-byte Scan Response so the hub reliably sees "Pixel 5".
        val scanResponse = AdvertiseData.Builder()
            .setIncludeDeviceName(true)
            .build()

        runCatching { advertiser?.startAdvertising(settings, data, scanResponse, advertiseCallback) }
            .onFailure { retryLater() }
    }

    /** Random, and replaced after half a day, so it survives an app restart mid-workout but cannot track the phone. */
    private fun companionId(): ByteArray {
        val prefs = context.getSharedPreferences("spotcheck_ble", Context.MODE_PRIVATE)
        val now = System.currentTimeMillis()
        val saved = prefs.getString("companion_id", null)
        if (saved != null && now - prefs.getLong("companion_id_at", 0L) in 0 until COMPANION_ID_LIFETIME_MS) {
            return saved.hexToByteArray()
        }
        val fresh = ByteArray(SpotCheckBleContract.COMPANION_ID_BYTES).also { SecureRandom().nextBytes(it) }
        prefs.edit().putString("companion_id", fresh.toHexString()).putLong("companion_id_at", now).apply()
        return fresh
    }

    fun sendPoseFrame(frame: PoseFrame): Boolean {
        val hub = connectedHub ?: return false
        val server = gattServer ?: return false
        val poseChar = poseCharacteristic ?: return false
        if (!poseNotificationsEnabled) return false

        val payload = synchronized(reusableFrameBuf) {
            val written = PoseFrame.encodeFrame(frame, reusableFrameBuf)
            reusableFrameBuf.copyOf(written)
        }

        val status = server.notifyCharacteristicChanged(hub, poseChar, false, payload)
        if (status == BluetoothGatt.GATT_SUCCESS) {
            trackRate(payload.size)
            return true
        }
        return false
    }

    fun stop() {
        wanted = false
        closeServer()
        _state.value = PeripheralState.STOPPED
    }

    fun close() {
        stop()
        bluetoothSwitch.close()
    }

    private fun closeServer() {
        retryJob?.cancel()
        retryJob = null
        watchdogJob?.cancel()
        watchdogJob = null
        runCatching { advertiser?.stopAdvertising(advertiseCallback) }
        advertiser = null
        // Explicitly cancel active BLE link before closing GATT server so Hub gets instant disconnect.
        connectedHub?.let { hub -> runCatching { gattServer?.cancelConnection(hub) } }
        runCatching { gattServer?.close() }
        gattServer = null
        connectedHub = null
        poseNotificationsEnabled = false
        _control.value = BleSensorControlPacket(BleSensorMode.IDLE, 0)
        _bytesPerSec.value = 0
    }

    private fun startWatchdog() {
        watchdogJob?.cancel()
        watchdogJob = scope.launch {
            while (isActive && connectedHub != null) {
                delay(WATCHDOG_CHECK_MS)
                val silenceMs = SystemClock.elapsedRealtime() - lastHubActivityMonoMs
                if (silenceMs > HUB_SILENCE_TIMEOUT_MS) {
                    Log.w("SpotCheckBle", "Hub silent for ${silenceMs}ms; resetting companion to IDLE/advertising")
                    val stale = connectedHub
                    clearConnectedHub()
                    stale?.let { runCatching { gattServer?.cancelConnection(it) } }
                    return@launch
                }
            }
        }
    }

    private fun clearConnectedHub() {
        watchdogJob?.cancel()
        watchdogJob = null
        connectedHub = null
        poseNotificationsEnabled = false
        _control.value = BleSensorControlPacket(BleSensorMode.IDLE, 0)
        _bytesPerSec.value = 0
        if (gattServer != null) {
            // Some phones stop advertising once connected, so start again to be found.
            _state.value = PeripheralState.STOPPED
            runCatching { advertiser?.stopAdvertising(advertiseCallback) }
            startAdvertising()
        }
    }

    companion object {
        private const val WATCHDOG_CHECK_MS = 5_000L
        private const val HUB_SILENCE_TIMEOUT_MS = 25_000L
        private const val RETRY_DELAY_MS = 2_000L
        private const val COMPANION_ID_LIFETIME_MS = 12 * 60 * 60_000L
    }

    private fun trackRate(bytes: Int) {
        rateWindowBytes += bytes
        val now = SystemClock.elapsedRealtime()
        val elapsed = now - rateWindowStartMs
        if (elapsed >= 1000L) {
            _bytesPerSec.value = ((rateWindowBytes * 1000L) / elapsed).toInt()
            rateWindowBytes = 0
            rateWindowStartMs = now
        }
    }
}
