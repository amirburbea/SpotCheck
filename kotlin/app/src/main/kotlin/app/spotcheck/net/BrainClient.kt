package app.spotcheck.net

import android.os.SystemClock
import app.spotcheck.auth.AuthTokenProvider
import app.spotcheck.protocol.FrameCodec
import app.spotcheck.protocol.MessageType
import app.spotcheck.protocol.PoseFrame
import app.spotcheck.protocol.v1.CameraAngleHint
import app.spotcheck.protocol.v1.ClockSyncPong
import app.spotcheck.protocol.v1.CoachCue
import app.spotcheck.protocol.v1.RegisterSessionResponse
import app.spotcheck.protocol.v1.SaveStatus
import app.spotcheck.protocol.v1.SensorControl
import app.spotcheck.protocol.v1.cameraInfo
import app.spotcheck.protocol.v1.clockSyncPing
import app.spotcheck.protocol.v1.endSessionRequest
import app.spotcheck.protocol.v1.endSetRequest
import app.spotcheck.protocol.v1.registerSessionRequest
import app.spotcheck.protocol.v1.startSetRequest
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableSharedFlow
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.SharedFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.launch
import okhttp3.OkHttpClient
import okhttp3.Request
import okhttp3.Response
import okhttp3.WebSocket
import okhttp3.WebSocketListener
import okio.ByteString
import okio.ByteString.Companion.toByteString
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicLong

enum class ConnectionState { DISCONNECTED, CONNECTING, CONNECTED, RECONNECTING }

data class CameraRegistration(
    val cameraSlot: Int,
    val deviceId: String,
    val angleHint: CameraAngleHint,
)

/** Tells the Brain the workout has no time limit; leaving the field out would mean 60 minutes. */
private const val OPEN_ENDED_DURATION_MIN = 0

/** A null `targetDurationMin` means an open-ended workout. */
interface BrainClient {
    val connectionState: StateFlow<ConnectionState>
    val coachCues: SharedFlow<CoachCue>
    val sensorControls: SharedFlow<SensorControl>

    /** Null until the Brain reports on the set that just ended. */
    val saveStatus: StateFlow<SaveStatus?>

    fun connect(wsUrl: String, deviceId: String, targetDurationMin: Int? = 60)
    fun registerCameras(cameras: List<CameraRegistration>, targetDurationMin: Int?)
    fun disconnect()
    fun sendPoseFrame(frame: PoseFrame)
    fun startSet(exerciseId: String, weightKg: Double, targetReps: Int)
    fun endSet(rpe: Double? = null)
    fun endSession()
}

class OkHttpBrainClient(
    private val tokenProvider: AuthTokenProvider,
    private val scope: CoroutineScope,
) : BrainClient {

    private val client = OkHttpClient.Builder()
        .pingInterval(15, TimeUnit.SECONDS)
        .readTimeout(0, TimeUnit.MILLISECONDS)
        .build()

    private val _connectionState = MutableStateFlow(ConnectionState.DISCONNECTED)
    override val connectionState: StateFlow<ConnectionState> = _connectionState

    private val _coachCues = MutableSharedFlow<CoachCue>(extraBufferCapacity = 16)
    override val coachCues: SharedFlow<CoachCue> = _coachCues

    private val _sensorControls = MutableSharedFlow<SensorControl>(extraBufferCapacity = 16)
    override val sensorControls: SharedFlow<SensorControl> = _sensorControls

    private val _saveStatus = MutableStateFlow<SaveStatus?>(null)
    override val saveStatus: StateFlow<SaveStatus?> = _saveStatus

    private val corrSeq = AtomicLong(1)
    private val reusablePoseBuffer = ByteArray(PoseFrame.FRAME_SIZE_WITH_WORLD)
    @Volatile private var webSocket: WebSocket? = null

    // Shared Brain session time-zero clock state:
    // Both Primary and Companion frames arrive with tsDeltaMs in Primary's elapsedRealtime().
    // We map Primary's elapsedRealtime() -> Brain's wall clock -> (brainCaptureMs - sessionStartEpochMs).
    @Volatile private var sessionStartEpochMs: Long = 0L
    @Volatile private var brainWallOffsetMs: Long = 0L
    @Volatile private var bestBrainRttMs: Long = Long.MAX_VALUE

    override fun connect(wsUrl: String, deviceId: String, targetDurationMin: Int?) {
        _connectionState.value = ConnectionState.CONNECTING
        bestBrainRttMs = Long.MAX_VALUE
        scope.launch {
            val token = tokenProvider.getAccessToken()
            val req = Request.Builder()
                .url(wsUrl)
                .header("Authorization", "Bearer $token")
                .build()

            webSocket = client.newWebSocket(req, object : WebSocketListener() {
                override fun onOpen(webSocket: WebSocket, response: Response) {
                    _connectionState.value = ConnectionState.CONNECTED
                    val reg = registerSessionRequest {
                        correlationId = corrSeq.getAndIncrement()
                        this.targetDurationMin = targetDurationMin ?: OPEN_ENDED_DURATION_MIN
                        cameras += cameraInfo {
                            cameraSlot = 0
                            this.deviceId = deviceId
                            angleHint = CameraAngleHint.CAMERA_ANGLE_HINT_FRONT
                        }
                    }
                    webSocket.send(FrameCodec.encodeControl(MessageType.REGISTER_SESSION_REQUEST, reg).toByteString())
                    scope.launch { runBrainClockSyncBurst(webSocket) }
                }

                override fun onMessage(webSocket: WebSocket, bytes: ByteString) {
                    val raw = bytes.toByteArray()
                    if (raw.isEmpty()) return
                    val body = raw.copyOfRange(1, raw.size)
                    when (runCatching { FrameCodec.messageTypeOf(raw) }.getOrNull()) {
                        MessageType.REGISTER_SESSION_RESPONSE -> {
                            runCatching { RegisterSessionResponse.parseFrom(body) }.getOrNull()?.let { resp ->
                                if (resp.sessionStartEpochMs > 0L) {
                                    sessionStartEpochMs = resp.sessionStartEpochMs
                                }
                            }
                        }
                        MessageType.CLOCK_SYNC_PONG -> {
                            val recvWallMs = System.currentTimeMillis()
                            runCatching { ClockSyncPong.parseFrom(body) }.getOrNull()?.let { pong ->
                                val rtt = (recvWallMs - pong.clientSentMs).coerceAtLeast(0L)
                                if (rtt < bestBrainRttMs) {
                                    bestBrainRttMs = rtt
                                    val serverMid = (pong.serverReceivedMs + pong.serverSentMs) / 2L
                                    val clientMid = (pong.clientSentMs + recvWallMs) / 2L
                                    brainWallOffsetMs = serverMid - clientMid
                                }
                            }
                        }
                        MessageType.COACH_CUE -> {
                            runCatching { CoachCue.parseFrom(body) }.getOrNull()?.let { _coachCues.tryEmit(it) }
                        }
                        MessageType.SENSOR_CONTROL -> {
                            runCatching { SensorControl.parseFrom(body) }.getOrNull()?.let { _sensorControls.tryEmit(it) }
                        }
                        MessageType.SAVE_STATUS -> {
                            runCatching { SaveStatus.parseFrom(body) }.getOrNull()?.let { _saveStatus.value = it }
                        }
                        else -> Unit
                    }
                }

                override fun onClosed(webSocket: WebSocket, code: Int, reason: String) {
                    _connectionState.value = ConnectionState.DISCONNECTED
                }

                override fun onFailure(webSocket: WebSocket, t: Throwable, response: Response?) {
                    _connectionState.value = ConnectionState.RECONNECTING
                }
            })
        }
    }

    override fun registerCameras(cameras: List<CameraRegistration>, targetDurationMin: Int?) {
        val ws = webSocket ?: return
        val reg = registerSessionRequest {
            correlationId = corrSeq.getAndIncrement()
            this.targetDurationMin = targetDurationMin ?: OPEN_ENDED_DURATION_MIN
            for (cam in cameras) {
                this.cameras += cameraInfo {
                    cameraSlot = cam.cameraSlot
                    deviceId = cam.deviceId
                    angleHint = cam.angleHint
                }
            }
        }
        ws.send(FrameCodec.encodeControl(MessageType.REGISTER_SESSION_REQUEST, reg).toByteString())
    }

    override fun disconnect() {
        webSocket?.close(1000, "user_disconnect")
        webSocket = null
        _connectionState.value = ConnectionState.DISCONNECTED
    }

    override fun sendPoseFrame(frame: PoseFrame) {
        val ws = webSocket ?: return
        val syncedFrame = toBrainSessionTime(frame)
        synchronized(reusablePoseBuffer) {
            val written = PoseFrame.encodeFrame(syncedFrame, reusablePoseBuffer)
            ws.send(reusablePoseBuffer.toByteString(0, written))
        }
    }

    override fun startSet(exerciseId: String, weightKg: Double, targetReps: Int) {
        val req = startSetRequest {
            correlationId = corrSeq.getAndIncrement()
            this.exerciseId = exerciseId
            this.weightKg = weightKg
            this.targetReps = targetReps
            clientTimestampMs = estimatedBrainNowMs()
        }
        webSocket?.send(FrameCodec.encodeControl(MessageType.START_SET_REQUEST, req).toByteString())
    }

    override fun endSet(rpe: Double?) {
        _saveStatus.value = null
        val req = endSetRequest {
            correlationId = corrSeq.getAndIncrement()
            if (rpe != null) this.rpe = rpe
            clientTimestampMs = estimatedBrainNowMs()
        }
        webSocket?.send(FrameCodec.encodeControl(MessageType.END_SET_REQUEST, req).toByteString())
    }

    override fun endSession() {
        val req = endSessionRequest {
            correlationId = corrSeq.getAndIncrement()
            clientTimestampMs = estimatedBrainNowMs()
        }
        webSocket?.send(FrameCodec.encodeControl(MessageType.END_SESSION_REQUEST, req).toByteString())
        sessionStartEpochMs = 0L
    }

    private fun estimatedBrainNowMs(): Long = System.currentTimeMillis() + brainWallOffsetMs

    private fun toBrainSessionTime(frame: PoseFrame): PoseFrame {
        val startEpoch = sessionStartEpochMs
        if (startEpoch <= 0L) {
            return frame
        }
        val nowMono = SystemClock.elapsedRealtime() and 0x7FFFFFFFL
        val primaryMono = frame.tsDeltaMs.toLong()
        val ageMs = (nowMono - primaryMono).coerceIn(0L, 10_000L)
        val brainCaptureMs = estimatedBrainNowMs() - ageMs
        val deltaMs = (brainCaptureMs - startEpoch).coerceAtLeast(0L).toInt()
        return frame.copy(tsDeltaMs = deltaMs)
    }

    private suspend fun runBrainClockSyncBurst(ws: WebSocket) {
        repeat(3) {
            val ping = clockSyncPing {
                correlationId = corrSeq.getAndIncrement()
                clientSentMs = System.currentTimeMillis()
            }
            ws.send(FrameCodec.encodeControl(MessageType.CLOCK_SYNC_PING, ping).toByteString())
            delay(150)
        }
    }
}
