package app.spotcheck.net

import android.os.SystemClock
import app.spotcheck.auth.AuthTokenProvider
import app.spotcheck.protocol.FrameCodec
import app.spotcheck.protocol.MessageType
import app.spotcheck.protocol.PoseFrame
import app.spotcheck.protocol.v1.CameraAngleHint
import app.spotcheck.protocol.v1.ClockSyncPong
import app.spotcheck.protocol.v1.AckResponse
import app.spotcheck.protocol.v1.CoachCue
import app.spotcheck.protocol.v1.ErrorResponse
import app.spotcheck.protocol.v1.RegisterSessionResponse
import app.spotcheck.protocol.v1.SaveStatus
import app.spotcheck.protocol.v1.SensorControl
import app.spotcheck.protocol.v1.StartSetResponse
import app.spotcheck.protocol.v1.cameraInfo
import app.spotcheck.protocol.v1.clockSyncPing
import app.spotcheck.protocol.v1.endSessionRequest
import app.spotcheck.protocol.v1.endSetRequest
import app.spotcheck.protocol.v1.registerSessionRequest
import app.spotcheck.protocol.v1.startSetRequest
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Job
import kotlinx.coroutines.channels.Channel
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableSharedFlow
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.SharedFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.launch
import kotlinx.coroutines.withTimeoutOrNull
import okhttp3.OkHttpClient
import okhttp3.Request
import okhttp3.Response
import okhttp3.WebSocket
import okhttp3.WebSocketListener
import okio.ByteString
import okio.ByteString.Companion.toByteString
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicLong
import kotlin.random.Random

enum class ConnectionState { DISCONNECTED, CONNECTING, CONNECTED, RECONNECTING }

data class CameraRegistration(
    val cameraSlot: Int,
    val deviceId: String,
    val angleHint: CameraAngleHint,
)

private const val MAX_RETRY_DELAY_MS = 10_000L

/** Tells the Brain the workout has no time limit; leaving the field out would mean 60 minutes. */
private const val OPEN_ENDED_DURATION_MIN = 0

/** A null `targetDurationMin` means an open-ended workout. */
interface BrainClient {
    val connectionState: StateFlow<ConnectionState>
    val coachCues: SharedFlow<CoachCue>
    val sensorControls: SharedFlow<SensorControl>

    /** Null until the Brain reports on the set that just ended. */
    val saveStatus: StateFlow<SaveStatus?>

    /** Starts or resumes a workout, and keeps reconnecting after drops until [disconnect]. */
    fun connect(wsUrl: String, deviceId: String, targetDurationMin: Int? = 60)

    /** Carries on the current workout at another address, keeping its cameras and unanswered requests. */
    fun moveTo(wsUrl: String)

    /** Skips the wait before the next reconnect attempt, for example when the network returns. */
    fun retryNow()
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
    private val firstRetryDelayMs: Long = 500L,
) : BrainClient {

    private val client = OkHttpClient.Builder()
        .pingInterval(5, TimeUnit.SECONDS) // A dead link is noticed within about 10 seconds.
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
    private val retrySignal = Channel<Unit>(Channel.CONFLATED)
    private var connection: Job? = null

    private enum class SocketEnd { DROPPED, REFUSED }

    private class BrainRequest(val type: MessageType, val bytes: ByteString)

    // Guarded by lock.
    private val lock = Any()
    private var generation = 0
    private var cameras: List<CameraRegistration> = emptyList()
    private var targetDurationMin = OPEN_ENDED_DURATION_MIN
    private var brainSessionId: String? = null

    /** Requests the Brain has not answered yet, oldest first. They are sent again after a reconnect. */
    private val unanswered = LinkedHashMap<Long, BrainRequest>()
    private var activeSetStart: Pair<Long, BrainRequest>? = null

    /** An End Set sent again after a reconnect. Until it is answered, save reports are about earlier sets. */
    private var resentEndSetId: Long? = null
    private var heldSaveStatus: SaveStatus? = null

    /** Non-null only while the Brain has this workout registered on a live socket. */
    @Volatile private var webSocket: WebSocket? = null

    // Shared Brain session time-zero clock state:
    // Both Primary and Companion frames arrive with tsDeltaMs in Primary's elapsedRealtime().
    // We map Primary's elapsedRealtime() -> Brain's wall clock -> (brainCaptureMs - sessionStartEpochMs).
    @Volatile private var sessionStartEpochMs: Long = 0L
    @Volatile private var brainWallOffsetMs: Long = 0L
    @Volatile private var bestBrainRttMs: Long = Long.MAX_VALUE

    override fun connect(wsUrl: String, deviceId: String, targetDurationMin: Int?) {
        disconnect()
        val current = synchronized(lock) {
            cameras = listOf(CameraRegistration(0, deviceId, CameraAngleHint.CAMERA_ANGLE_HINT_FRONT))
            this.targetDurationMin = targetDurationMin ?: OPEN_ENDED_DURATION_MIN
            generation
        }
        _connectionState.value = ConnectionState.CONNECTING
        connection = scope.launch { stayConnected(wsUrl, current) }
    }

    override fun moveTo(wsUrl: String) {
        if (connection == null) return
        connection?.cancel()
        val current = synchronized(lock) {
            webSocket = null
            ++generation
        }
        _connectionState.value = ConnectionState.RECONNECTING
        connection = scope.launch { stayConnected(wsUrl, current) }
    }

    override fun retryNow() {
        retrySignal.trySend(Unit)
    }

    override fun disconnect() {
        synchronized(lock) {
            generation++
            webSocket = null
            brainSessionId = null
            unanswered.clear()
            activeSetStart = null
            resentEndSetId = null
            heldSaveStatus = null
        }
        connection?.cancel()
        connection = null
        _connectionState.value = ConnectionState.DISCONNECTED
    }

    private suspend fun stayConnected(wsUrl: String, current: Int) {
        var failures = 0
        while (true) {
            val registered = CompletableDeferred<Unit>()
            if (runSocket(wsUrl, current, registered) == SocketEnd.REFUSED) {
                _connectionState.value = ConnectionState.DISCONNECTED
                return
            }

            _connectionState.value = ConnectionState.RECONNECTING
            if (registered.isCompleted) failures = 0
            val delayMs = (firstRetryDelayMs shl failures.coerceAtMost(5)).coerceAtMost(MAX_RETRY_DELAY_MS)
            failures++
            withTimeoutOrNull((delayMs * Random.nextDouble(0.8, 1.2)).toLong()) { retrySignal.receive() }
        }
    }

    /** Opens one socket and suspends until it ends. Cancelling closes it politely, after anything already queued. */
    private suspend fun runSocket(wsUrl: String, current: Int, registered: CompletableDeferred<Unit>): SocketEnd {
        val token = try {
            tokenProvider.getAccessToken()
        } catch (e: CancellationException) {
            throw e
        } catch (_: Exception) {
            return SocketEnd.DROPPED // Renewing the sign-in needs the network too.
        }

        bestBrainRttMs = Long.MAX_VALUE
        val ended = CompletableDeferred<SocketEnd>()
        val request = Request.Builder()
            .url(wsUrl)
            .header("Authorization", "Bearer $token")
            .build()
        val socket = client.newWebSocket(request, SocketListener(current, registered, ended))
        try {
            return ended.await()
        } finally {
            synchronized(lock) { if (webSocket === socket) webSocket = null }
            if (ended.isCompleted) socket.cancel() else socket.close(1000, "user_disconnect")
        }
    }

    private inner class SocketListener(
        private val current: Int,
        private val registered: CompletableDeferred<Unit>,
        private val ended: CompletableDeferred<SocketEnd>,
    ) : WebSocketListener() {
        override fun onOpen(webSocket: WebSocket, response: Response) {
            webSocket.send(synchronized(lock) { registration() })
            scope.launch { runBrainClockSyncBurst(webSocket) }
        }

        override fun onMessage(webSocket: WebSocket, bytes: ByteString) {
            val raw = bytes.toByteArray()
            if (raw.isEmpty() || synchronized(lock) { current != generation }) return
            val body = raw.copyOfRange(1, raw.size)
            when (runCatching { FrameCodec.messageTypeOf(raw) }.getOrNull()) {
                MessageType.REGISTER_SESSION_RESPONSE -> {
                    runCatching { RegisterSessionResponse.parseFrom(body) }.getOrNull()?.let { onRegistered(webSocket, it) }
                }
                MessageType.START_SET_RESPONSE -> {
                    runCatching { StartSetResponse.parseFrom(body) }.getOrNull()?.let { onAnswered(it.correlationId) }
                }
                MessageType.ACK_RESPONSE -> {
                    runCatching { AckResponse.parseFrom(body) }.getOrNull()?.let { onAnswered(it.correlationId) }
                }
                MessageType.ERROR_RESPONSE -> {
                    runCatching { ErrorResponse.parseFrom(body) }.getOrNull()?.let { onAnswered(it.correlationId) }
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
                    runCatching { SaveStatus.parseFrom(body) }.getOrNull()?.let { onSaveStatus(it) }
                }
                else -> Unit
            }
        }

        private fun onRegistered(socket: WebSocket, resp: RegisterSessionResponse) {
            synchronized(lock) {
                if (current != generation) return
                if (resp.sessionStartEpochMs > 0L) sessionStartEpochMs = resp.sessionStartEpochMs
                // Registering cameras mid-workout is answered the same way; only the first answer opens the link.
                if (!registered.complete(Unit)) return

                // A different id means the Brain restarted and forgot the set in progress, so start it again there.
                val start = activeSetStart
                if (brainSessionId != null && brainSessionId != resp.sessionId && start != null && start.first !in unanswered) {
                    val later = LinkedHashMap(unanswered)
                    unanswered.clear()
                    unanswered[start.first] = start.second
                    unanswered.putAll(later)
                }
                brainSessionId = resp.sessionId

                for ((id, request) in unanswered) {
                    if (request.type == MessageType.END_SET_REQUEST) resentEndSetId = id
                    socket.send(request.bytes)
                }
                webSocket = socket
                _connectionState.value = ConnectionState.CONNECTED
            }
        }

        override fun onClosing(webSocket: WebSocket, code: Int, reason: String) {
            ended.complete(SocketEnd.DROPPED)
        }

        override fun onClosed(webSocket: WebSocket, code: Int, reason: String) {
            ended.complete(SocketEnd.DROPPED)
        }

        override fun onFailure(webSocket: WebSocket, t: Throwable, response: Response?) {
            // Signed out or not a member any more: trying again cannot help.
            val refused = response?.code == 401 || response?.code == 403
            ended.complete(if (refused) SocketEnd.REFUSED else SocketEnd.DROPPED)
        }
    }

    private fun onAnswered(correlationId: Long) {
        synchronized(lock) {
            unanswered.remove(correlationId)
            if (resentEndSetId == correlationId) {
                resentEndSetId = null
                heldSaveStatus?.let { _saveStatus.value = it }
                heldSaveStatus = null
            }
        }
    }

    private fun onSaveStatus(status: SaveStatus) {
        synchronized(lock) {
            if (resentEndSetId != null) heldSaveStatus = status else _saveStatus.value = status
        }
    }

    private fun registration(): ByteString {
        val reg = registerSessionRequest {
            correlationId = corrSeq.getAndIncrement()
            targetDurationMin = this@OkHttpBrainClient.targetDurationMin
            for (cam in this@OkHttpBrainClient.cameras) {
                cameras += cameraInfo {
                    cameraSlot = cam.cameraSlot
                    deviceId = cam.deviceId
                    angleHint = cam.angleHint
                }
            }
        }
        return FrameCodec.encodeControl(MessageType.REGISTER_SESSION_REQUEST, reg).toByteString()
    }

    override fun registerCameras(cameras: List<CameraRegistration>, targetDurationMin: Int?) {
        synchronized(lock) {
            this.cameras = cameras
            this.targetDurationMin = targetDurationMin ?: OPEN_ENDED_DURATION_MIN
            webSocket?.send(registration())
        }
    }

    /** Sends now if connected. Either way it is kept until the Brain answers, so a drop cannot lose it. */
    private fun sendUntilAnswered(correlationId: Long, type: MessageType, bytes: ByteArray): BrainRequest {
        val request = BrainRequest(type, bytes.toByteString())
        unanswered[correlationId] = request
        webSocket?.send(request.bytes)
        return request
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
        synchronized(lock) {
            val sent = sendUntilAnswered(req.correlationId, MessageType.START_SET_REQUEST, FrameCodec.encodeControl(MessageType.START_SET_REQUEST, req))
            activeSetStart = req.correlationId to sent
        }
    }

    override fun endSet(rpe: Double?) {
        _saveStatus.value = null
        val req = endSetRequest {
            correlationId = corrSeq.getAndIncrement()
            if (rpe != null) this.rpe = rpe
            clientTimestampMs = estimatedBrainNowMs()
        }
        synchronized(lock) {
            activeSetStart = null
            sendUntilAnswered(req.correlationId, MessageType.END_SET_REQUEST, FrameCodec.encodeControl(MessageType.END_SET_REQUEST, req))
        }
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
