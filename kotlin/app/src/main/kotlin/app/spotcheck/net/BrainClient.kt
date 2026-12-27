package app.spotcheck.net

import app.spotcheck.auth.AuthTokenProvider
import app.spotcheck.protocol.FrameCodec
import app.spotcheck.protocol.MessageType
import app.spotcheck.protocol.PoseFrame
import app.spotcheck.protocol.v1.CameraAngleHint
import app.spotcheck.protocol.v1.CoachCue
import app.spotcheck.protocol.v1.SensorControl
import app.spotcheck.protocol.v1.cameraInfo
import app.spotcheck.protocol.v1.endSetRequest
import app.spotcheck.protocol.v1.registerSessionRequest
import app.spotcheck.protocol.v1.startSetRequest
import kotlinx.coroutines.CoroutineScope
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

interface BrainClient {
    val connectionState: StateFlow<ConnectionState>
    val coachCues: SharedFlow<CoachCue>
    val sensorControls: SharedFlow<SensorControl>

    fun connect(wsUrl: String, deviceId: String, targetDurationMin: Int? = 60)
    fun disconnect()
    fun sendPoseFrame(frame: PoseFrame)
    fun startSet(exerciseId: String, weightKg: Double, targetReps: Int)
    fun endSet(rpe: Double? = null)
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

    private val corrSeq = AtomicLong(1)
    private val reusablePoseBuffer = ByteArray(PoseFrame.FRAME_SIZE_WITH_WORLD)
    @Volatile private var webSocket: WebSocket? = null

    override fun connect(wsUrl: String, deviceId: String, targetDurationMin: Int?) {
        _connectionState.value = ConnectionState.CONNECTING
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
                        if (targetDurationMin != null) {
                            this.targetDurationMin = targetDurationMin
                        }
                        cameras += cameraInfo {
                            cameraSlot = 0
                            this.deviceId = deviceId
                            angleHint = CameraAngleHint.CAMERA_ANGLE_HINT_AUTO
                        }
                    }
                    webSocket.send(FrameCodec.encodeControl(MessageType.REGISTER_SESSION_REQUEST, reg).toByteString())
                }

                override fun onMessage(webSocket: WebSocket, bytes: ByteString) {
                    val raw = bytes.toByteArray()
                    if (raw.isEmpty()) return
                    val body = raw.copyOfRange(1, raw.size)
                    when (runCatching { FrameCodec.messageTypeOf(raw) }.getOrNull()) {
                        MessageType.COACH_CUE -> {
                            runCatching { CoachCue.parseFrom(body) }.getOrNull()?.let { _coachCues.tryEmit(it) }
                        }
                        MessageType.SENSOR_CONTROL -> {
                            runCatching { SensorControl.parseFrom(body) }.getOrNull()?.let { _sensorControls.tryEmit(it) }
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

    override fun disconnect() {
        webSocket?.close(1000, "user_disconnect")
        webSocket = null
        _connectionState.value = ConnectionState.DISCONNECTED
    }

    override fun sendPoseFrame(frame: PoseFrame) {
        val ws = webSocket ?: return
        synchronized(reusablePoseBuffer) {
            val written = PoseFrame.encodeFrame(frame, reusablePoseBuffer)
            ws.send(reusablePoseBuffer.toByteString(0, written))
        }
    }

    override fun startSet(exerciseId: String, weightKg: Double, targetReps: Int) {
        val req = startSetRequest {
            correlationId = corrSeq.getAndIncrement()
            this.exerciseId = exerciseId
            this.weightKg = weightKg
            this.targetReps = targetReps
            clientTimestampMs = System.currentTimeMillis()
        }
        webSocket?.send(FrameCodec.encodeControl(MessageType.START_SET_REQUEST, req).toByteString())
    }

    override fun endSet(rpe: Double?) {
        val req = endSetRequest {
            correlationId = corrSeq.getAndIncrement()
            if (rpe != null) this.rpe = rpe
            clientTimestampMs = System.currentTimeMillis()
        }
        webSocket?.send(FrameCodec.encodeControl(MessageType.END_SET_REQUEST, req).toByteString())
    }
}
