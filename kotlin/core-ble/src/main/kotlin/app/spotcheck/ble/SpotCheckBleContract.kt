package app.spotcheck.ble

import java.nio.ByteBuffer
import java.nio.ByteOrder
import java.util.UUID

/**
 * Custom SpotCheck BTLE GATT Service & Characteristic contract (MTU 517).
 * Allows SpotCheck Companion (Pixel 5) to stream 310-byte PoseFrames in a single notification
 * with zero WiFi, zero SIM, and zero OIDC required on the companion device.
 */
object SpotCheckBleContract {
    val SERVICE_UUID: UUID = UUID.fromString("5907c4ec-0001-4a5b-8d10-5907c4ec0001")
    val POSE_FRAME_NOTIFY_UUID: UUID = UUID.fromString("5907c4ec-0002-4a5b-8d10-5907c4ec0001")
    val SENSOR_CONTROL_WRITE_UUID: UUID = UUID.fromString("5907c4ec-0003-4a5b-8d10-5907c4ec0001")
    val CLOCK_SYNC_RW_UUID: UUID = UUID.fromString("5907c4ec-0004-4a5b-8d10-5907c4ec0001")
    val ALIGN_TILT_NOTIFY_UUID: UUID = UUID.fromString("5907c4ec-0005-4a5b-8d10-5907c4ec0001")
    val CCCD_UUID: UUID = UUID.fromString("00002902-0000-1000-8000-00805f9b34fb")

    const val REQUESTED_MTU: Int = 517

    /**
     * Manufacturer data carrying the companion's 4-byte random ID. A phone's Bluetooth address changes each time it
     * starts advertising, so the primary phone uses this to recognise a companion that comes back.
     * 0xFFFF is the company ID reserved for uses without an assigned one.
     */
    const val COMPANION_ID_MANUFACTURER: Int = 0xFFFF
    const val COMPANION_ID_BYTES: Int = 4
}

enum class BleSensorMode(val code: Byte) {
    IDLE(0),
    ACTIVE(1),
    ALIGNING(2);

    companion object {
        fun fromByte(raw: Byte): BleSensorMode = entries.firstOrNull { it.code == raw } ?: IDLE
    }
}

data class BleSensorControlPacket(
    val mode: BleSensorMode,
    val targetFps: Int,
) {
    fun encode(): ByteArray = byteArrayOf(mode.code, targetFps.coerceIn(0, 60).toByte())

    companion object {
        fun decode(bytes: ByteArray): BleSensorControlPacket {
            if (bytes.size < 2) return BleSensorControlPacket(BleSensorMode.IDLE, 0)
            return BleSensorControlPacket(
                mode = BleSensorMode.fromByte(bytes[0]),
                targetFps = bytes[1].toInt() and 0xFF,
            )
        }
    }
}

data class BleClockPing(val seq: Int, val primaryMonoMs: Long) {
    fun encode(): ByteArray {
        val out = ByteArray(12)
        ByteBuffer.wrap(out).order(ByteOrder.LITTLE_ENDIAN).apply {
            putInt(seq)
            putLong(primaryMonoMs)
        }
        return out
    }

    companion object {
        fun decode(bytes: ByteArray): BleClockPing? {
            if (bytes.size < 12) return null
            val buf = ByteBuffer.wrap(bytes).order(ByteOrder.LITTLE_ENDIAN)
            return BleClockPing(buf.int, buf.long)
        }
    }
}

data class BleClockPong(val seq: Int, val primaryMonoMs: Long, val companionMonoMs: Long) {
    fun encode(): ByteArray {
        val out = ByteArray(20)
        ByteBuffer.wrap(out).order(ByteOrder.LITTLE_ENDIAN).apply {
            putInt(seq)
            putLong(primaryMonoMs)
            putLong(companionMonoMs)
        }
        return out
    }

    companion object {
        fun decode(bytes: ByteArray): BleClockPong? {
            if (bytes.size < 20) return null
            val buf = ByteBuffer.wrap(bytes).order(ByteOrder.LITTLE_ENDIAN)
            return BleClockPong(buf.int, buf.long, buf.long)
        }
    }
}
