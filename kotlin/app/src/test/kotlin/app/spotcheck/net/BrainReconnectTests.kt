package app.spotcheck.net

import app.spotcheck.auth.AuthTokenProvider
import app.spotcheck.protocol.FrameCodec
import app.spotcheck.protocol.MessageType
import app.spotcheck.protocol.v1.CameraAngleHint
import app.spotcheck.protocol.v1.EndSetRequest
import app.spotcheck.protocol.v1.RegisterSessionRequest
import app.spotcheck.protocol.v1.StartSetRequest
import app.spotcheck.protocol.v1.ackResponse
import app.spotcheck.protocol.v1.registerSessionResponse
import app.spotcheck.protocol.v1.saveStatus
import app.spotcheck.protocol.v1.startSetResponse
import com.google.protobuf.MessageLite
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import okhttp3.Response
import okhttp3.WebSocket
import okhttp3.WebSocketListener
import okhttp3.mockwebserver.MockResponse
import okhttp3.mockwebserver.MockWebServer
import okio.ByteString
import okio.ByteString.Companion.toByteString
import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test
import java.net.InetAddress
import java.net.ServerSocket
import java.net.Socket
import java.util.concurrent.CopyOnWriteArrayList
import java.util.concurrent.LinkedBlockingQueue
import java.util.concurrent.TimeUnit
import javax.net.ServerSocketFactory

/** Runs the real client against a local server that drops, refuses, and forgets. */
class BrainReconnectTests {

    private class Received(val type: MessageType, val body: ByteArray)

    /** One accepted connection. It registers workouts by itself and leaves every other reply to the test. */
    private class FakeBrain(private val sessionId: String) : WebSocketListener() {
        val received = LinkedBlockingQueue<Received>()
        @Volatile lateinit var socket: WebSocket

        override fun onOpen(webSocket: WebSocket, response: Response) {
            socket = webSocket
        }

        override fun onMessage(webSocket: WebSocket, bytes: ByteString) {
            val raw = bytes.toByteArray()
            val type = FrameCodec.messageTypeOf(raw)
            if (type == MessageType.CLOCK_SYNC_PING) return
            val body = raw.copyOfRange(1, raw.size)
            received.add(Received(type, body))
            if (type == MessageType.REGISTER_SESSION_REQUEST) {
                reply(MessageType.REGISTER_SESSION_RESPONSE, registerSessionResponse {
                    correlationId = RegisterSessionRequest.parseFrom(body).correlationId
                    sessionId = this@FakeBrain.sessionId
                    sessionStartEpochMs = 1_000L
                })
            }
        }

        fun reply(type: MessageType, message: MessageLite) {
            socket.send(FrameCodec.encodeControl(type, message).toByteString())
        }

        fun next(type: MessageType): ByteArray {
            val message = received.poll(5, TimeUnit.SECONDS) ?: error("Expected $type but nothing arrived")
            assertEquals(type, message.type)
            return message.body
        }

        fun assertQuiet() = assertNull(received.poll(400, TimeUnit.MILLISECONDS)?.type)
    }

    private val accepted = CopyOnWriteArrayList<Socket>()
    private val server = MockWebServer().apply {
        serverSocketFactory = object : ServerSocketFactory() {
            override fun createServerSocket() = object : ServerSocket() {
                override fun accept(): Socket = super.accept().also { accepted.add(it) }
            }
            override fun createServerSocket(port: Int) = throw UnsupportedOperationException()
            override fun createServerSocket(port: Int, backlog: Int) = throw UnsupportedOperationException()
            override fun createServerSocket(port: Int, backlog: Int, address: InetAddress?) = throw UnsupportedOperationException()
        }
    }
    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.Default)
    private val tokens = object : AuthTokenProvider {
        override suspend fun getAccessToken(): String = "test"
    }
    private val client = OkHttpBrainClient(tokens, scope, firstRetryDelayMs = 50L)

    @After
    fun tearDown() {
        client.disconnect()
        scope.cancel()
        runCatching { server.shutdown() }
    }

    private fun accept(sessionId: String = "workout-1"): FakeBrain =
        FakeBrain(sessionId).also { server.enqueue(MockResponse().withWebSocketUpgrade(it)) }

    /** Ends the TCP connection with no WebSocket goodbye, as a WiFi drop would. */
    private fun cutNetwork() = accepted.last().close()

    private fun connect() = client.connect(server.url("/ws").toString(), "phone", 60)

    private fun waitUntil(what: String, condition: () -> Boolean) {
        val deadline = System.nanoTime() + TimeUnit.SECONDS.toNanos(5)
        while (!condition()) {
            check(System.nanoTime() < deadline) { "Timed out waiting until $what" }
            Thread.sleep(10)
        }
    }

    private fun waitFor(state: ConnectionState) = waitUntil("$state") { client.connectionState.value == state }

    private fun connected(brain: FakeBrain): RegisterSessionRequest {
        val registration = RegisterSessionRequest.parseFrom(brain.next(MessageType.REGISTER_SESSION_REQUEST))
        waitFor(ConnectionState.CONNECTED)
        return registration
    }

    private fun startAnsweredSet(brain: FakeBrain): StartSetRequest {
        client.startSet("back_squat", 100.0, 5)
        val start = StartSetRequest.parseFrom(brain.next(MessageType.START_SET_REQUEST))
        brain.reply(MessageType.START_SET_RESPONSE, startSetResponse { correlationId = start.correlationId })
        Thread.sleep(150)
        return start
    }

    @Test
    fun `a dropped workout reconnects with the same cameras and does not restart the set`() {
        val first = accept()
        val second = accept()
        connect()
        connected(first)
        client.registerCameras(
            listOf(
                CameraRegistration(0, "phone", CameraAngleHint.CAMERA_ANGLE_HINT_FRONT),
                CameraRegistration(1, "companion", CameraAngleHint.CAMERA_ANGLE_HINT_LEFT),
            ),
            45,
        )
        first.next(MessageType.REGISTER_SESSION_REQUEST)
        startAnsweredSet(first)

        cutNetwork()

        val registration = connected(second)
        assertEquals(listOf("phone", "companion"), registration.camerasList.map { it.deviceId })
        assertEquals(45, registration.targetDurationMin)
        second.assertQuiet()
    }

    @Test
    fun `ending a set while disconnected reaches the brain after reconnecting`() {
        val first = accept()
        connect()
        connected(first)
        startAnsweredSet(first)

        cutNetwork()
        waitFor(ConnectionState.RECONNECTING)
        client.endSet()
        val second = accept()

        connected(second)
        val end = EndSetRequest.parseFrom(second.next(MessageType.END_SET_REQUEST))
        assertTrue(end.clientTimestampMs > 0)

        // This report is about earlier sets, so it must not show the resent set as saved.
        second.reply(MessageType.SAVE_STATUS, saveStatus { pendingSets = 0 })
        Thread.sleep(200)
        assertNull(client.saveStatus.value)
        second.reply(MessageType.ACK_RESPONSE, ackResponse { correlationId = end.correlationId })
        waitUntil("the save is reported") { client.saveStatus.value?.pendingSets == 0 }
    }

    @Test
    fun `moving to another address keeps the cameras and a set ended offline`() {
        val first = accept()
        connect()
        connected(first)
        startAnsweredSet(first)
        cutNetwork()
        waitFor(ConnectionState.RECONNECTING)
        client.endSet()

        val second = accept()
        client.moveTo(server.url("/moved").toString())

        assertEquals("phone", connected(second).camerasList.single().deviceId)
        second.next(MessageType.END_SET_REQUEST)
        val paths = List(server.requestCount) { server.takeRequest().path }
        assertTrue("/moved" in paths)
    }

    @Test
    fun `a request the brain never answered is sent again`() {
        val first = accept()
        val second = accept()
        connect()
        connected(first)
        client.startSet("back_squat", 100.0, 5)
        val lost = StartSetRequest.parseFrom(first.next(MessageType.START_SET_REQUEST))

        cutNetwork()

        connected(second)
        assertEquals(lost, StartSetRequest.parseFrom(second.next(MessageType.START_SET_REQUEST)))
        second.assertQuiet()
    }

    @Test
    fun `a restarted brain is told about the set in progress`() {
        val first = accept("before-restart")
        val second = accept("after-restart")
        connect()
        connected(first)
        val start = startAnsweredSet(first)

        first.socket.close(1001, "shutting down")

        connected(second)
        assertEquals(start, StartSetRequest.parseFrom(second.next(MessageType.START_SET_REQUEST)))
    }

    @Test
    fun `a brain that is down at first is retried`() {
        repeat(3) { server.enqueue(MockResponse().setResponseCode(503)) }
        val brain = accept()
        connect()
        connected(brain)
    }

    @Test
    fun `a refused account is not retried`() {
        server.enqueue(MockResponse().setResponseCode(403))
        connect()
        waitUntil("the refusal arrives") { server.requestCount == 1 && client.connectionState.value == ConnectionState.DISCONNECTED }
        Thread.sleep(400)
        assertEquals(1, server.requestCount)
    }

    @Test
    fun `ending the workout delivers the goodbye and stays disconnected`() {
        val brain = accept()
        connect()
        connected(brain)
        client.endSession()
        client.disconnect()
        brain.next(MessageType.END_SESSION_REQUEST)
        Thread.sleep(400)
        assertEquals(1, server.requestCount)
        assertEquals(ConnectionState.DISCONNECTED, client.connectionState.value)
    }
}
