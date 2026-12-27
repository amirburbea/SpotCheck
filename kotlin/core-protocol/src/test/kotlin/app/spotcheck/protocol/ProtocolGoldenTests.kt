package app.spotcheck.protocol

import app.spotcheck.protocol.v1.AudioFocusMode
import app.spotcheck.protocol.v1.CueSeverity
import app.spotcheck.protocol.v1.CoachCue
import app.spotcheck.protocol.v1.EndSetRequest
import app.spotcheck.protocol.v1.coachCue
import app.spotcheck.protocol.v1.endSetRequest
import org.junit.jupiter.api.Assertions.assertArrayEquals
import org.junit.jupiter.api.Assertions.assertEquals
import org.junit.jupiter.api.Assertions.assertFalse
import org.junit.jupiter.api.Assertions.assertNotNull
import org.junit.jupiter.api.Assertions.assertTrue
import org.junit.jupiter.api.Test
import java.io.File

class ProtocolGoldenTests {

    private fun findRepoFile(relativePath: String): File {
        var dir: File? = File(System.getProperty("user.dir")).absoluteFile
        while (dir != null) {
            val candidate = File(dir, relativePath)
            if (candidate.exists()) return candidate
            dir = dir.parentFile
        }
        error("Could not locate '$relativePath' above '${System.getProperty("user.dir")}'")
    }

    private fun createCanonicalGoldenFrame(): PoseFrame {
        val image = Array(PoseFrame.LANDMARK_COUNT) { i ->
            ImageLandmark(
                x = (i % 10) / 10f,
                y = i / 33f,
                visibility = 0.8f,
            )
        }
        val world = Array(PoseFrame.LANDMARK_COUNT) { i ->
            WorldLandmark(
                x = (i - 16) * 0.05f,
                y = -0.4f + (i * 0.02f),
                z = 0.15f,
            )
        }
        return PoseFrame(
            cameraSlot = 1u,
            frameSeq = 1001u,
            tsDeltaMs = 4567,
            flags = PoseFrameFlags.TARGET_LOCKED or PoseFrameFlags.HAS_WORLD,
            targetScore = 0.9f,
            aspectRatio = 0.75f,
            imageLandmarks = image,
            worldLandmarks = world,
        )
    }

    @Test
    fun `PoseFrame matches shared 310-byte golden binary fixture byte-for-byte`() {
        val expected = findRepoFile("tests/fixtures/pose_frame_golden.bin").readBytes()
        assertEquals(PoseFrame.FRAME_SIZE_WITH_WORLD, expected.size)

        val actual = ByteArray(PoseFrame.FRAME_SIZE_WITH_WORLD)
        val written = PoseFrame.encodeFrame(createCanonicalGoldenFrame(), actual)

        assertEquals(PoseFrame.FRAME_SIZE_WITH_WORLD, written)
        assertArrayEquals(expected, actual)

        assertEquals(MessageType.POSE_FRAME, FrameCodec.messageTypeOf(expected))
        val decoded = PoseFrame.decodeBody(expected, offset = 1, length = expected.size - 1)
        assertEquals(1.toUByte(), decoded.cameraSlot)
        assertEquals(1001u, decoded.frameSeq)
        assertEquals(4567, decoded.tsDeltaMs)
        assertTrue(decoded.isTargetLocked)
        assertTrue(decoded.hasWorld)
        assertEquals(0.75f, decoded.aspectRatio, 0.01f)
        assertNotNull(decoded.worldLandmarks)
        val world = decoded.worldLandmarks!!
        assertEquals(0.15f, world[0].z, 0.001f)
        assertEquals(-0.40f, world[0].y, 0.001f)
    }

    @Test
    fun `AudioCueChunk round-trips header and Opus payload`() {
        val opus = byteArrayOf(0x4F, 0x70, 0x75, 0x73, 0x01, 0x02, 0x03)
        val chunk = AudioCueChunk(
            cueId = 77u,
            chunkIndex = 3u,
            flags = AudioCueChunkFlags.FINAL_CHUNK,
            opusPayload = opus,
        )

        val frame = AudioCueChunk.encodeFrame(chunk)
        assertEquals(MessageType.AUDIO_CUE_CHUNK, FrameCodec.messageTypeOf(frame))

        val decoded = AudioCueChunk.decodeBody(frame, offset = 1, length = frame.size - 1)
        assertEquals(77u, decoded.cueId)
        assertEquals(3.toUShort(), decoded.chunkIndex)
        assertTrue(decoded.isFinal)
        assertArrayEquals(opus, decoded.opusPayload)
    }

    @Test
    fun `Edition 2023 protobuf control messages round-trip with explicit presence`() {
        val cue = coachCue {
            cueId = 9
            ruleId = "shallow_depth"
            text = "A little deeper"
            severity = CueSeverity.CUE_SEVERITY_WARN
            audioFocus = AudioFocusMode.AUDIO_FOCUS_MODE_DUCK
            repCount = 4
            highlightJointIndices += listOf(23, 24, 25, 26)
            hasAudioStream = false
        }

        val frame = FrameCodec.encodeControl(MessageType.COACH_CUE, cue)
        assertEquals(MessageType.COACH_CUE, FrameCodec.messageTypeOf(frame))

        val decodedCue = CoachCue.parseFrom(frame.copyOfRange(1, frame.size))
        assertEquals("shallow_depth", decodedCue.ruleId)
        assertEquals(AudioFocusMode.AUDIO_FOCUS_MODE_DUCK, decodedCue.audioFocus)
        assertEquals(listOf(23, 24, 25, 26), decodedCue.highlightJointIndicesList)

        val endSetNoRpe = endSetRequest {
            correlationId = 12
            notes = "felt fast"
        }
        assertFalse(endSetNoRpe.hasRpe())

        val endSetWithRpe = endSetRequest {
            correlationId = 13
            rpe = 8.5
        }
        val decodedEnd = EndSetRequest.parseFrom(endSetWithRpe.toByteArray())
        assertTrue(decodedEnd.hasRpe())
        assertEquals(8.5, decodedEnd.rpe, 1e-6)
    }
}
