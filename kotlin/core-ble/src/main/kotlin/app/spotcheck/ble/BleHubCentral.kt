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
import kotlinx.coroutines.Job
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableSharedFlow
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.SharedFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.launch
import java.util.concurrent.ConcurrentHashMap

enum class CompanionLinkState { DISCONNECTED, SCANNING, CONNECTED }

data class ConnectedCompanionInfo(
    val address: String,
    val cameraSlot: Int,
    val label: String,
)

/**
 * Multi-companion BTLE Central hub client for SpotCheck (supports 0..N companion phones).
 * Includes a 10-second scan timeout, per-companion disconnect, dynamic camera slots (1..N),
 * MTU 517, 5-ping minimum-RTT clock sync, and ACTIVE/IDLE power-gating broadcast.
 */
@SuppressLint("MissingPermission")
class BleHubCentral(
    private val context: Context,
    private val scope: CoroutineScope,
    private val sessionStartMonoMs: Long = SystemClock.elapsedRealtime(),
) {
    private class CompanionPeer(
        val address: String,
        val cameraSlot: UByte,
        val label: String,
        var gatt: BluetoothGatt? = null,
        var poseChar: BluetoothGattCharacteristic? = null,
        var controlChar: BluetoothGattCharacteristic? = null,
        var clockChar: BluetoothGattCharacteristic? = null,
        var minRttMs: Long = Long.MAX_VALUE,
        var clockOffsetMs: Long = 0L,
        @Volatile var lastSeenMonoMs: Long = SystemClock.elapsedRealtime(),
        @Volatile var lastPoseMonoMs: Long = 0L,
        var heartbeatJob: Job? = null,
    )

    private val btManager = context.getSystemService(Context.BLUETOOTH_SERVICE) as BluetoothManager
    private val peers = ConcurrentHashMap<String, CompanionPeer>()
    private val pendingAddresses = ConcurrentHashMap.newKeySet<String>()

    private val _linkState = MutableStateFlow(CompanionLinkState.DISCONNECTED)
    val linkState: StateFlow<CompanionLinkState> = _linkState

    private val _connectedPeers = MutableStateFlow<List<ConnectedCompanionInfo>>(emptyList())
    val connectedPeers: StateFlow<List<ConnectedCompanionInfo>> = _connectedPeers

    private val _companionFrames = MutableSharedFlow<PoseFrame>(extraBufferCapacity = 64)
    val companionFrames: SharedFlow<PoseFrame> = _companionFrames

    @Volatile private var scanning = false
    @Volatile private var desiredMode = BleSensorMode.IDLE
    @Volatile private var desiredFps = 0
    private var scanTimeoutJob: Job? = null

    private val scanCallback = object : ScanCallback() {
        override fun onScanResult(callbackType: Int, result: ScanResult) {
            val addr = result.device.address
            if (peers.containsKey(addr) || !pendingAddresses.add(addr)) return

            Log.d("SpotCheckBle", "Found companion: $addr rssi=${result.rssi}")
            stopScan()

            val slot = allocateNextSlot()
            val label = result.device.name?.takeIf { it.isNotBlank() }
                ?: "Camera ${slot.toInt() + 1} (${addr.takeLast(5)})"
            val peer = CompanionPeer(addr, slot, label)
            peer.gatt = result.device.connectGatt(
                context,
                false,
                buildGattCallback(peer),
                BluetoothDevice.TRANSPORT_LE,
            )
        }

        override fun onScanFailed(errorCode: Int) {
            Log.w("SpotCheckBle", "BLE scan failed: errorCode=$errorCode")
            stopScan()
        }
    }

    private fun buildGattCallback(peer: CompanionPeer) = object : BluetoothGattCallback() {
        override fun onConnectionStateChange(g: BluetoothGatt, status: Int, newState: Int) {
            Log.d("SpotCheckBle", "Peer ${peer.address} slot=${peer.cameraSlot} status=$status newState=$newState")
            when (newState) {
                BluetoothProfile.STATE_CONNECTED -> {
                    peer.minRttMs = Long.MAX_VALUE
                    g.requestMtu(SpotCheckBleContract.REQUESTED_MTU)
                }
                BluetoothProfile.STATE_DISCONNECTED -> {
                    peer.heartbeatJob?.cancel()
                    pendingAddresses.remove(peer.address)
                    peers.remove(peer.address)
                    runCatching { g.close() }
                    refreshState()
                }
            }
        }

        override fun onMtuChanged(g: BluetoothGatt, mtu: Int, status: Int) {
            g.discoverServices()
        }

        override fun onServicesDiscovered(g: BluetoothGatt, status: Int) {
            val svc = g.getService(SpotCheckBleContract.SERVICE_UUID) ?: return
            peer.controlChar = svc.getCharacteristic(SpotCheckBleContract.SENSOR_CONTROL_WRITE_UUID)
            peer.clockChar = svc.getCharacteristic(SpotCheckBleContract.CLOCK_SYNC_RW_UUID)

            val poseChar = svc.getCharacteristic(SpotCheckBleContract.POSE_FRAME_NOTIFY_UUID)
            peer.poseChar = poseChar
            if (poseChar != null) {
                enableNotify(g, poseChar)
            }

            peers[peer.address] = peer
            peer.lastSeenMonoMs = SystemClock.elapsedRealtime()
            pendingAddresses.remove(peer.address)
            refreshState()

            peer.heartbeatJob?.cancel()
            peer.heartbeatJob = scope.launch {
                delay(250)
                peer.clockChar?.let { enableNotify(g, it) }
                delay(200)
                runClockSyncBurst(peer)
                if (desiredMode == BleSensorMode.ACTIVE) {
                    sendControlToPeer(peer, desiredMode, desiredFps)
                }
                runHeartbeatLoop(peer)
            }
        }

        override fun onCharacteristicChanged(
            g: BluetoothGatt,
            characteristic: BluetoothGattCharacteristic,
            value: ByteArray,
        ) {
            peer.lastSeenMonoMs = SystemClock.elapsedRealtime()
            when (characteristic.uuid) {
                SpotCheckBleContract.POSE_FRAME_NOTIFY_UUID -> {
                    peer.lastPoseMonoMs = SystemClock.elapsedRealtime()
                    if (value.size <= 1) return
                    runCatching {
                        val raw = PoseFrame.decodeBody(value, offset = 1, length = value.size - 1)
                        val adjustedTs = (raw.tsDeltaMs - peer.clockOffsetMs.toInt()).coerceAtLeast(0)
                        raw.copy(cameraSlot = peer.cameraSlot, tsDeltaMs = adjustedTs)
                    }.getOrNull()?.let { _companionFrames.tryEmit(it) }
                }
                SpotCheckBleContract.CLOCK_SYNC_RW_UUID -> {
                    val recvMono = SystemClock.elapsedRealtime()
                    val pong = BleClockPong.decode(value) ?: return
                    val rtt = (recvMono - pong.primaryMonoMs).coerceAtLeast(0L)
                    if (rtt < peer.minRttMs) {
                        peer.minRttMs = rtt
                        val estimatedPrimaryAtCompanion = pong.primaryMonoMs + (rtt / 2L)
                        peer.clockOffsetMs = pong.companionMonoMs - estimatedPrimaryAtCompanion
                    }
                }
            }
        }
    }

    fun startScanForCompanion(timeoutMs: Long = 10_000L) {
        if (scanning) return
        val scanner = btManager.adapter?.bluetoothLeScanner
        if (scanner == null) {
            Log.w("SpotCheckBle", "BluetoothLeScanner unavailable (adapter enabled=${btManager.adapter?.isEnabled})")
            return
        }
        Log.d("SpotCheckBle", "Starting BLE scan for ${SpotCheckBleContract.SERVICE_UUID}")
        scanning = true
        refreshState()

        val filter = ScanFilter.Builder()
            .setServiceUuid(ParcelUuid(SpotCheckBleContract.SERVICE_UUID))
            .build()
        val settings = ScanSettings.Builder()
            .setScanMode(ScanSettings.SCAN_MODE_LOW_LATENCY)
            .build()
        scanner.startScan(listOf(filter), settings, scanCallback)

        scanTimeoutJob?.cancel()
        scanTimeoutJob = scope.launch {
            delay(timeoutMs)
            if (scanning) {
                Log.d("SpotCheckBle", "BLE scan timed out after ${timeoutMs}ms")
                stopScan()
            }
        }
    }

    fun setAllCompanionsMode(mode: BleSensorMode, targetFps: Int) {
        desiredMode = mode
        desiredFps = targetFps
        for (peer in peers.values) {
            sendControlToPeer(peer, mode, targetFps)
        }
    }

    private fun sendControlToPeer(peer: CompanionPeer, mode: BleSensorMode, targetFps: Int) {
        val g = peer.gatt ?: return
        val ch = peer.controlChar ?: return
        val payload = BleSensorControlPacket(mode, targetFps).encode()
        runCatching {
            g.writeCharacteristic(ch, payload, BluetoothGattCharacteristic.WRITE_TYPE_NO_RESPONSE)
        }
    }

    fun disconnectPeer(address: String) {
        pendingAddresses.remove(address)
        val peer = peers.remove(address)
        if (peer != null) {
            peer.heartbeatJob?.cancel()
            runCatching { peer.gatt?.disconnect() }
            runCatching { peer.gatt?.close() }
        }
        refreshState()
    }

    fun disconnectAll() {
        stopScan()
        for (peer in peers.values) {
            peer.heartbeatJob?.cancel()
            runCatching { peer.gatt?.disconnect() }
            runCatching { peer.gatt?.close() }
        }
        peers.clear()
        pendingAddresses.clear()
        refreshState()
    }

    private fun stopScan() {
        scanTimeoutJob?.cancel()
        scanTimeoutJob = null
        scanning = false
        runCatching { btManager.adapter?.bluetoothLeScanner?.stopScan(scanCallback) }
        refreshState()
    }

    private fun allocateNextSlot(): UByte {
        val used = peers.values.map { it.cameraSlot.toInt() }.toSet()
        for (candidate in 1..254) {
            if (candidate !in used) return candidate.toUByte()
        }
        return 1u
    }

    private fun refreshState() {
        val list = peers.values
            .sortedBy { it.cameraSlot.toInt() }
            .map { ConnectedCompanionInfo(it.address, it.cameraSlot.toInt(), it.label) }
        _connectedPeers.value = list
        _linkState.value = when {
            scanning -> CompanionLinkState.SCANNING
            list.isNotEmpty() -> CompanionLinkState.CONNECTED
            else -> CompanionLinkState.DISCONNECTED
        }
    }

    private fun enableNotify(g: BluetoothGatt, characteristic: BluetoothGattCharacteristic) {
        g.setCharacteristicNotification(characteristic, true)
        val cccd = characteristic.getDescriptor(SpotCheckBleContract.CCCD_UUID) ?: return
        g.writeDescriptor(cccd, BluetoothGattDescriptor.ENABLE_NOTIFICATION_VALUE)
    }

    private suspend fun runClockSyncBurst(peer: CompanionPeer) {
        val g = peer.gatt ?: return
        val ch = peer.clockChar ?: return
        for (seq in 1..5) {
            val ping = BleClockPing(seq, SystemClock.elapsedRealtime()).encode()
            runCatching {
                g.writeCharacteristic(ch, ping, BluetoothGattCharacteristic.WRITE_TYPE_DEFAULT)
            }
            delay(120)
        }
    }

    private suspend fun runHeartbeatLoop(peer: CompanionPeer) {
        var seq = 100
        var tick = 0
        while (peers.containsKey(peer.address)) {
            delay(ACTIVE_RECOVERY_CHECK_MS)
            tick++
            val now = SystemClock.elapsedRealtime()
            val silenceMs = now - peer.lastSeenMonoMs
            if (silenceMs > HEARTBEAT_TIMEOUT_MS) {
                Log.w("SpotCheckBle", "Companion ${peer.address} timed out after ${silenceMs}ms; disconnecting")
                disconnectPeer(peer.address)
                return
            }

            val g = peer.gatt ?: return

            // Self-heal if Companion restarted or missed ACTIVE/CCCD while Aligning or in a Live Set.
            if (desiredMode == BleSensorMode.ACTIVE) {
                val poseSilenceMs = now - peer.lastPoseMonoMs
                if (poseSilenceMs > ACTIVE_RECOVERY_CHECK_MS) {
                    Log.w("SpotCheckBle", "Companion ${peer.address} silent for ${poseSilenceMs}ms while ACTIVE; poking")
                    peer.poseChar?.let { enableNotify(g, it) }
                    delay(120)
                    sendControlToPeer(peer, desiredMode, desiredFps)
                    if (poseSilenceMs > REDISCOVER_SILENCE_MS) {
                        Log.w("SpotCheckBle", "Re-discovering GATT services on ${peer.address}")
                        runCatching { g.discoverServices() }
                    }
                }
            }

            // Send clock heartbeat every ~10s (4 * 2.5s)
            if (tick % 4 == 0) {
                val ch = peer.clockChar ?: continue
                val ping = BleClockPing(seq++, SystemClock.elapsedRealtime()).encode()
                runCatching {
                    g.writeCharacteristic(ch, ping, BluetoothGattCharacteristic.WRITE_TYPE_DEFAULT)
                }
            }
        }
    }

    companion object {
        private const val ACTIVE_RECOVERY_CHECK_MS = 2_500L
        private const val REDISCOVER_SILENCE_MS = 6_000L
        private const val HEARTBEAT_TIMEOUT_MS = 25_000L
    }
}
