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

/**
 * Multi-companion BTLE Central hub client for SpotCheck (supports 0..N companion phones).
 * Includes a 10-second scan timeout, per-companion disconnect, dynamic camera slots (1..N),
 * MTU 517, 5-ping minimum-RTT clock sync, and ACTIVE/IDLE power-gating broadcast.
 * A paired companion that drops out is looked for until it returns, and gets its camera slot back.
 * [scope] must run on the main thread.
 */
@SuppressLint("MissingPermission")
class BleHubCentral(
    private val context: Context,
    private val scope: CoroutineScope,
    private val sessionStartMonoMs: Long = SystemClock.elapsedRealtime(),
) {
    private class CompanionPeer(
        val key: String,
        val address: String,
        val cameraSlot: UByte,
        val label: String,
        @Volatile var gatt: BluetoothGatt? = null,
        var poseChar: BluetoothGattCharacteristic? = null,
        var controlChar: BluetoothGattCharacteristic? = null,
        var clockChar: BluetoothGattCharacteristic? = null,
        @Volatile var minRttMs: Long = Long.MAX_VALUE,
        @Volatile var clockOffsetMs: Long = 0L,
        @Volatile var lastSeenMonoMs: Long = SystemClock.elapsedRealtime(),
        @Volatile var lastPoseMonoMs: Long = 0L,
        var heartbeatJob: Job? = null,
        var connectTimeoutJob: Job? = null,
    )

    private val btManager = context.getSystemService(Context.BLUETOOTH_SERVICE) as BluetoothManager
    private val peers = ConcurrentHashMap<String, CompanionPeer>()
    private val roster = CompanionRoster()
    @Volatile private var connecting: CompanionPeer? = null

    private val _linkState = MutableStateFlow(CompanionLinkState.DISCONNECTED)
    val linkState: StateFlow<CompanionLinkState> = _linkState

    private val _companions = MutableStateFlow<List<PairedCompanion>>(emptyList())

    /** Every paired companion, including any that dropped out and are being looked for. */
    val companions: StateFlow<List<PairedCompanion>> = _companions

    private val _companionFrames = MutableSharedFlow<PoseFrame>(extraBufferCapacity = 64)
    val companionFrames: SharedFlow<PoseFrame> = _companionFrames

    @Volatile private var scanning = false
    @Volatile private var desiredMode = BleSensorMode.IDLE
    @Volatile private var desiredFps = 0
    @Volatile private var activeSinceMonoMs = 0L
    private var scanTimeoutJob: Job? = null
    @Volatile private var pairingNew = false
    private var recoveryJob: Job? = null
    @Volatile private var lastQuickRetryMonoMs = -QUICK_RETRY_INTERVAL_MS

    private val bluetoothSwitch = BluetoothSwitch(context) { isOn ->
        if (isOn) {
            restartRecovery()
        } else {
            stopScan()
            (peers.values + listOfNotNull(connecting)).forEach { lose(it, "Bluetooth turned off") }
        }
    }

    val isBluetoothOn: Boolean get() = btManager.adapter?.isEnabled == true

    private val scanCallback = object : ScanCallback() {
        override fun onScanResult(callbackType: Int, result: ScanResult) {
            val address = result.device.address
            val id = result.scanRecord?.getManufacturerSpecificData(SpotCheckBleContract.COMPANION_ID_MANUFACTURER)
                ?.takeIf { it.size == SpotCheckBleContract.COMPANION_ID_BYTES }
            val key = id?.toHexString() ?: address
            if (connecting != null || !roster.shouldConnect(key, pairingNew)) return

            Log.d("SpotCheckBle", "Found companion: $key rssi=${result.rssi}")
            val slot = roster.slotFor(key)
            val label = roster.all().firstOrNull { it.key == key }?.label
                ?: result.device.name?.takeIf { it.isNotBlank() }
                ?: "Camera ${slot + 1}"
            val peer = CompanionPeer(key, address, slot.toUByte(), label)
            connecting = peer
            stopScan()

            peer.gatt = result.device.connectGatt(
                context,
                false,
                buildGattCallback(peer),
                BluetoothDevice.TRANSPORT_LE,
            )
            peer.connectTimeoutJob = scope.launch {
                delay(CONNECT_TIMEOUT_MS)
                if (connecting === peer) lose(peer, "could not connect")
            }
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
                BluetoothProfile.STATE_DISCONNECTED -> lose(peer, "link closed, status=$status")
            }
        }

        override fun onMtuChanged(g: BluetoothGatt, mtu: Int, status: Int) {
            g.discoverServices()
        }

        /** The link can outlive the companion app. When the app restarts, its characteristics must be looked up again. */
        override fun onServiceChanged(g: BluetoothGatt) {
            Log.d("SpotCheckBle", "Companion ${peer.key} services changed; looking them up again")
            g.discoverServices()
        }

        override fun onServicesDiscovered(g: BluetoothGatt, status: Int) {
            val svc = g.getService(SpotCheckBleContract.SERVICE_UUID)
            if (svc == null) {
                // The companion app closed but may be about to reopen, so leave a paired one to the silence timeout.
                if (connecting === peer) lose(peer, "not a companion")
                return
            }
            peer.controlChar = svc.getCharacteristic(SpotCheckBleContract.SENSOR_CONTROL_WRITE_UUID)
            peer.clockChar = svc.getCharacteristic(SpotCheckBleContract.CLOCK_SYNC_RW_UUID)

            val poseChar = svc.getCharacteristic(SpotCheckBleContract.POSE_FRAME_NOTIFY_UUID)
            peer.poseChar = poseChar
            if (poseChar != null) {
                enableNotify(g, poseChar)
            }

            // Only the first discovery counts as a sign of life: a repeat can be answered from Android's cache.
            if (connecting === peer) {
                peer.lastSeenMonoMs = SystemClock.elapsedRealtime()
                peer.lastPoseMonoMs = peer.lastSeenMonoMs
                peers[peer.key] = peer
                roster.connected(peer.key, peer.cameraSlot.toInt(), peer.label)
                connecting = null
                peer.connectTimeoutJob?.cancel()
                refreshState()
            } else if (peers[peer.key] !== peer) {
                return
            }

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
                    // Without a clock offset the frame's time would be wrong, which could miscount reps.
                    if (value.size <= 1 || peer.minRttMs == Long.MAX_VALUE) return
                    peer.lastPoseMonoMs = SystemClock.elapsedRealtime()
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

    /** Looks for a companion the lifter hasn't paired yet. */
    fun startScanForCompanion(timeoutMs: Long = 10_000L) {
        if (connecting != null) return // Otherwise pairing would stay open for a later search.
        pairingNew = true
        beginScan(timeoutMs)
    }

    private fun beginScan(timeoutMs: Long) {
        if (connecting != null) return
        if (scanning) {
            scheduleScanEnd(timeoutMs) // A search for a missing companion is running, so widen it.
            refreshState()
            return
        }
        val scanner = btManager.adapter?.bluetoothLeScanner
        if (scanner == null) {
            Log.w("SpotCheckBle", "BluetoothLeScanner unavailable (adapter enabled=${btManager.adapter?.isEnabled})")
            pairingNew = false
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
        runCatching { scanner.startScan(listOf(filter), settings, scanCallback) }.onFailure {
            Log.w("SpotCheckBle", "BLE scan could not start", it)
            stopScan()
            return
        }
        scheduleScanEnd(timeoutMs)
    }

    private fun scheduleScanEnd(timeoutMs: Long) {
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
        if (mode == BleSensorMode.ACTIVE && desiredMode != BleSensorMode.ACTIVE) activeSinceMonoMs = SystemClock.elapsedRealtime()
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

    /** Unpairs [key]: it is no longer looked for. */
    fun disconnectPeer(key: String) {
        roster.forget(key)
        release(peers.remove(key))
        connecting?.takeIf { it.key == key }?.let {
            connecting = null
            release(it)
        }
        refreshState()
    }

    fun disconnectAll() {
        recoveryJob?.cancel()
        recoveryJob = null
        roster.clear()
        stopScan()
        val open = peers.values + listOfNotNull(connecting)
        peers.clear()
        connecting = null
        open.forEach(::release)
        refreshState()
    }

    fun close() {
        disconnectAll()
        bluetoothSwitch.close()
    }

    private fun release(peer: CompanionPeer?) {
        peer ?: return
        peer.heartbeatJob?.cancel()
        peer.connectTimeoutJob?.cancel()
        runCatching { peer.gatt?.disconnect() }
        runCatching { peer.gatt?.close() }
    }

    /** Drops a broken link. A companion that was paired is then looked for until it returns. */
    private fun lose(peer: CompanionPeer, reason: String) {
        val wasConnecting = connecting === peer
        if (wasConnecting) connecting = null
        if (!peers.remove(peer.key, peer) && !wasConnecting) return
        Log.w("SpotCheckBle", "Lost companion ${peer.key} (slot ${peer.cameraSlot}): $reason")
        release(peer)
        roster.lost(peer.key, SystemClock.elapsedRealtime())
        refreshState()
        // The first try at a companion that just restarted often fails, so try once more soon. After that, wait for
        // the next scheduled scan instead of starting too many.
        val now = SystemClock.elapsedRealtime()
        if (!wasConnecting) {
            scope.launch { restartRecovery() }
        } else if (now - lastQuickRetryMonoMs > QUICK_RETRY_INTERVAL_MS) {
            lastQuickRetryMonoMs = now
            scope.launch { restartRecovery(QUICK_RETRY_DELAY_MS) }
        }
    }

    private fun restartRecovery(delayMs: Long = 0L) {
        recoveryJob?.cancel()
        recoveryJob = scope.launch {
            delay(delayMs)
            while (true) {
                val now = SystemClock.elapsedRealtime()
                val missing = roster.missing(now)
                refreshState()
                if (missing.isEmpty()) break
                if (isBluetoothOn && !scanning) beginScan(RECOVERY_SCAN_MS)
                val searchedMs = now - missing.maxOf { it.missingSinceMs ?: now }
                delay(RECOVERY_SCAN_MS + if (searchedMs < RECOVERY_SLOW_AFTER_MS) RECOVERY_PAUSE_MS else RECOVERY_SLOW_PAUSE_MS)
            }
        }
    }

    private fun stopScan() {
        scanTimeoutJob?.cancel()
        scanTimeoutJob = null
        scanning = false
        pairingNew = false
        runCatching { btManager.adapter?.bluetoothLeScanner?.stopScan(scanCallback) }
        refreshState()
    }

    private fun refreshState() {
        _companions.value = roster.all()
        _linkState.value = when {
            scanning && pairingNew -> CompanionLinkState.SCANNING
            peers.isNotEmpty() -> CompanionLinkState.CONNECTED
            else -> CompanionLinkState.DISCONNECTED
        }
    }

    private fun enableNotify(g: BluetoothGatt, characteristic: BluetoothGattCharacteristic) {
        g.setCharacteristicNotification(characteristic, true)
        val cccd = characteristic.getDescriptor(SpotCheckBleContract.CCCD_UUID) ?: return
        g.writeDescriptor(cccd, BluetoothGattDescriptor.ENABLE_NOTIFICATION_VALUE)
    }

    private suspend fun runClockSyncBurst(peer: CompanionPeer) {
        for (seq in 1..5) {
            sendClockPing(peer, seq)
            delay(120)
        }
    }

    private suspend fun runHeartbeatLoop(peer: CompanionPeer) {
        var seq = 100
        var tick = 0
        while (peers[peer.key] === peer) {
            delay(ACTIVE_RECOVERY_CHECK_MS)
            tick++
            val now = SystemClock.elapsedRealtime()
            val silenceMs = now - peer.lastSeenMonoMs
            // Android doesn't always report a closed link, for example when the companion's Bluetooth is turned off.
            if (silenceMs > SILENCE_TIMEOUT_MS) {
                lose(peer, "silent for ${silenceMs}ms")
                return
            }

            val g = peer.gatt ?: return

            // Self-heal if Companion restarted or missed ACTIVE/CCCD while Aligning or in a Live Set.
            if (desiredMode == BleSensorMode.ACTIVE) {
                val poseSilenceMs = now - maxOf(peer.lastPoseMonoMs, activeSinceMonoMs)
                if (poseSilenceMs > ACTIVE_RECOVERY_CHECK_MS) {
                    Log.w("SpotCheckBle", "Companion ${peer.address} silent for ${poseSilenceMs}ms while ACTIVE; poking")
                    peer.poseChar?.let { enableNotify(g, it) }
                    delay(120)
                    sendControlToPeer(peer, desiredMode, desiredFps)
                    delay(120)
                    sendClockPing(peer, seq++) // A companion that is still there answers this.
                    if (poseSilenceMs > REDISCOVER_SILENCE_MS) {
                        Log.w("SpotCheckBle", "Re-discovering GATT services on ${peer.address}")
                        delay(500)
                        runCatching { g.discoverServices() }
                    }
                    continue
                }
            }

            // An idle companion only speaks when asked. A streaming one just needs a clock check every ~10s (4 * 2.5s).
            if (desiredMode != BleSensorMode.ACTIVE || tick % 4 == 0) {
                sendClockPing(peer, seq++)
            }
        }
    }

    private fun sendClockPing(peer: CompanionPeer, seq: Int) {
        val g = peer.gatt ?: return
        val ch = peer.clockChar ?: return
        val ping = BleClockPing(seq, SystemClock.elapsedRealtime()).encode()
        runCatching { g.writeCharacteristic(ch, ping, BluetoothGattCharacteristic.WRITE_TYPE_DEFAULT) }
    }

    companion object {
        private const val ACTIVE_RECOVERY_CHECK_MS = 2_500L
        private const val REDISCOVER_SILENCE_MS = 6_000L
        private const val SILENCE_TIMEOUT_MS = 8_000L
        private const val CONNECT_TIMEOUT_MS = 12_000L

        // Android quietly ignores an app that starts more than 5 scans in 30 seconds.
        private const val QUICK_RETRY_DELAY_MS = 2_000L
        private const val QUICK_RETRY_INTERVAL_MS = 30_000L
        private const val RECOVERY_SCAN_MS = 8_000L
        private const val RECOVERY_PAUSE_MS = 2_500L
        private const val RECOVERY_SLOW_PAUSE_MS = 22_000L
        private const val RECOVERY_SLOW_AFTER_MS = 2 * 60_000L
    }
}
