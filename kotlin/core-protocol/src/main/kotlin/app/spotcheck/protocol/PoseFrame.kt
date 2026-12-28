package app.spotcheck.protocol

import java.nio.ByteBuffer
import java.nio.ByteOrder
import kotlin.math.round

object PoseFrameFlags {
    const val NONE: Int = 0
    const val TARGET_LOCKED: Int = 0x01
    const val HAS_WORLD: Int = 0x02
    const val MULTI_PERSON: Int = 0x04
    const val EDGE_CLIPPED: Int = 0x08
    const val IS_MIRRORED: Int = 0x10
}

data class ImageLandmark(
    val x: Float,
    val y: Float,
    val visibility: Float,
)

data class WorldLandmark(
    val x: Float,
    val y: Float,
    val z: Float,
)

/**
 * Compact 310-byte wire PoseFrame (1-byte MessageType + 12-byte header + 99B image + 198B world).
 * Designed to fit in a single BTLE GATT notification (MTU 517) and stay tiny over cellular.
 */
data class PoseFrame(
    val cameraSlot: UByte,
    val frameSeq: UInt,
    val tsDeltaMs: Int,
    val flags: Int,
    val targetScore: Float,
    val aspectRatio: Float,
    val imageLandmarks: Array<ImageLandmark>,
    val worldLandmarks: Array<WorldLandmark>? = null,
) {
    val hasWorld: Boolean get() = (flags and PoseFrameFlags.HAS_WORLD) != 0
    val isTargetLocked: Boolean get() = (flags and PoseFrameFlags.TARGET_LOCKED) != 0

    /**
     * True when at least one side of the body is visible from shoulder to ankle.
     * One side is enough because in a side view the body hides its own far side.
     */
    val isFullBodyVisible: Boolean
        get() = isTargetLocked && (isVisible(LEFT_SIDE_JOINTS) || isVisible(RIGHT_SIDE_JOINTS))

    /** Visibility of shoulder, hip, knee and ankle on each side, for debug logs. */
    fun describeBodyVisibility(): String {
        fun side(joints: IntArray) = joints.joinToString("/") { "%.2f".format(imageLandmarks[it].visibility) }
        return "fullBody=$isFullBodyVisible L=${side(LEFT_SIDE_JOINTS)} R=${side(RIGHT_SIDE_JOINTS)}"
    }

    private fun isVisible(joints: IntArray): Boolean = joints.all { imageLandmarks[it].visibility >= MIN_JOINT_VISIBILITY }

    override fun equals(other: Any?): Boolean {
        if (this === other) return true
        if (other !is PoseFrame) return false
        return cameraSlot == other.cameraSlot &&
            frameSeq == other.frameSeq &&
            tsDeltaMs == other.tsDeltaMs &&
            flags == other.flags &&
            targetScore == other.targetScore &&
            aspectRatio == other.aspectRatio &&
            imageLandmarks.contentEquals(other.imageLandmarks) &&
            (worldLandmarks?.contentEquals(other.worldLandmarks) ?: (other.worldLandmarks == null))
    }

    override fun hashCode(): Int {
        var result = cameraSlot.hashCode()
        result = 31 * result + frameSeq.hashCode()
        result = 31 * result + tsDeltaMs
        result = 31 * result + flags
        result = 31 * result + targetScore.hashCode()
        result = 31 * result + aspectRatio.hashCode()
        result = 31 * result + imageLandmarks.contentHashCode()
        result = 31 * result + (worldLandmarks?.contentHashCode() ?: 0)
        return result
    }

    companion object {
        const val LANDMARK_COUNT: Int = 33
        const val MIN_JOINT_VISIBILITY: Float = 0.55f

        // Shoulder, hip, knee, ankle.
        private val LEFT_SIDE_JOINTS = intArrayOf(11, 23, 25, 27)
        private val RIGHT_SIDE_JOINTS = intArrayOf(12, 24, 26, 28)
        const val HEADER_SIZE: Int = 12
        const val IMAGE_SECTION_SIZE: Int = LANDMARK_COUNT * 3 // 99 bytes
        const val WORLD_SECTION_SIZE: Int = LANDMARK_COUNT * 6 // 198 bytes
        const val BODY_SIZE_IMAGE_ONLY: Int = HEADER_SIZE + IMAGE_SECTION_SIZE // 111 bytes
        const val BODY_SIZE_WITH_WORLD: Int = HEADER_SIZE + IMAGE_SECTION_SIZE + WORLD_SECTION_SIZE // 309 bytes
        const val FRAME_SIZE_WITH_WORLD: Int = 1 + BODY_SIZE_WITH_WORLD // 310 bytes

        /**
         * Encodes [frame] with its leading [MessageType.POSE_FRAME] byte into [destination].
         * Accepts a reusable [ByteArray] to avoid per-frame allocations on companion sensors.
         */
        fun encodeFrame(frame: PoseFrame, destination: ByteArray, offset: Int = 0): Int {
            require(frame.imageLandmarks.size == LANDMARK_COUNT) {
                "Expected $LANDMARK_COUNT image landmarks, got ${frame.imageLandmarks.size}."
            }

            val hasWorld = frame.worldLandmarks != null && frame.worldLandmarks.size == LANDMARK_COUNT
            val totalSize = 1 + if (hasWorld) BODY_SIZE_WITH_WORLD else BODY_SIZE_IMAGE_ONLY
            require(destination.size - offset >= totalSize) {
                "Destination buffer must have at least $totalSize bytes available."
            }

            val buf = ByteBuffer.wrap(destination, offset, totalSize).order(ByteOrder.LITTLE_ENDIAN)
            buf.put(MessageType.POSE_FRAME.code.toByte())

            val effectiveFlags = if (hasWorld) {
                frame.flags or PoseFrameFlags.HAS_WORLD
            } else {
                frame.flags and PoseFrameFlags.HAS_WORLD.inv()
            }

            buf.put(frame.cameraSlot.toByte())
            buf.putInt(frame.frameSeq.toInt())
            buf.putInt(frame.tsDeltaMs)
            buf.put(effectiveFlags.toByte())
            buf.put(quantizeUnit(frame.targetScore))
            buf.put(round(frame.aspectRatio * 100f).toInt().coerceIn(0, 255).toByte())

            for (i in 0 until LANDMARK_COUNT) {
                val lm = frame.imageLandmarks[i]
                buf.put(quantizeUnit(lm.x))
                buf.put(quantizeUnit(lm.y))
                buf.put(quantizeUnit(lm.visibility))
            }

            if (hasWorld) {
                val world = frame.worldLandmarks
                for (i in 0 until LANDMARK_COUNT) {
                    val w = world[i]
                    buf.putShort(quantizeMillimeters(w.x))
                    buf.putShort(quantizeMillimeters(w.y))
                    buf.putShort(quantizeMillimeters(w.z))
                }
            }

            return totalSize
        }

        fun decodeBody(body: ByteArray, offset: Int = 0, length: Int = body.size - offset): PoseFrame {
            require(length >= BODY_SIZE_IMAGE_ONLY) {
                "PoseFrame body too short: $length bytes."
            }

            val buf = ByteBuffer.wrap(body, offset, length).order(ByteOrder.LITTLE_ENDIAN)
            val cameraSlot = buf.get().toUByte()
            val frameSeq = buf.getInt().toUInt()
            val tsDeltaMs = buf.getInt()
            val flags = buf.get().toInt() and 0xFF
            val targetScore = (buf.get().toInt() and 0xFF) / 255f
            val aspectRatio = (buf.get().toInt() and 0xFF) / 100f

            val imageLandmarks = Array(LANDMARK_COUNT) {
                ImageLandmark(
                    x = (buf.get().toInt() and 0xFF) / 255f,
                    y = (buf.get().toInt() and 0xFF) / 255f,
                    visibility = (buf.get().toInt() and 0xFF) / 255f,
                )
            }

            val worldLandmarks = if ((flags and PoseFrameFlags.HAS_WORLD) != 0) {
                require(length >= BODY_SIZE_WITH_WORLD) {
                    "PoseFrame missing world landmarks: $length bytes."
                }
                Array(LANDMARK_COUNT) {
                    WorldLandmark(
                        x = buf.getShort() / 1000f,
                        y = buf.getShort() / 1000f,
                        z = buf.getShort() / 1000f,
                    )
                }
            } else {
                null
            }

            return PoseFrame(
                cameraSlot = cameraSlot,
                frameSeq = frameSeq,
                tsDeltaMs = tsDeltaMs,
                flags = flags,
                targetScore = targetScore,
                aspectRatio = aspectRatio,
                imageLandmarks = imageLandmarks,
                worldLandmarks = worldLandmarks,
            )
        }

        // IEEE-754 half-to-even (kotlin.math.round) matches C# MathF.Round bit-for-bit.
        private fun quantizeUnit(value: Float): Byte =
            round(value * 255f).toInt().coerceIn(0, 255).toByte()

        private fun quantizeMillimeters(meters: Float): Short =
            round(meters * 1000f).toInt().coerceIn(Short.MIN_VALUE.toInt(), Short.MAX_VALUE.toInt()).toShort()
    }
}
