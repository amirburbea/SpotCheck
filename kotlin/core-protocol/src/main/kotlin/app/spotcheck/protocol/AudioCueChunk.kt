package app.spotcheck.protocol

import java.nio.ByteBuffer
import java.nio.ByteOrder

object AudioCueChunkFlags {
    const val NONE: Int = 0
    const val FINAL_CHUNK: Int = 0x01
}

/**
 * Binary Opus audio chunk (MessageType 204, S->C).
 * Body layout: [cueId: u32 LE][chunkIndex: u16 LE][flags: u8][opusPayload...]
 */
data class AudioCueChunk(
    val cueId: UInt,
    val chunkIndex: UShort,
    val flags: Int,
    val opusPayload: ByteArray,
) {
    val isFinal: Boolean get() = (flags and AudioCueChunkFlags.FINAL_CHUNK) != 0

    override fun equals(other: Any?): Boolean {
        if (this === other) return true
        if (other !is AudioCueChunk) return false
        return cueId == other.cueId &&
            chunkIndex == other.chunkIndex &&
            flags == other.flags &&
            opusPayload.contentEquals(other.opusPayload)
    }

    override fun hashCode(): Int {
        var result = cueId.hashCode()
        result = 31 * result + chunkIndex.hashCode()
        result = 31 * result + flags
        result = 31 * result + opusPayload.contentHashCode()
        return result
    }

    companion object {
        const val HEADER_SIZE: Int = 7

        fun encodeFrame(chunk: AudioCueChunk): ByteArray {
            val totalSize = 1 + HEADER_SIZE + chunk.opusPayload.size
            val out = ByteArray(totalSize)
            val buf = ByteBuffer.wrap(out).order(ByteOrder.LITTLE_ENDIAN)
            buf.put(MessageType.AUDIO_CUE_CHUNK.code.toByte())
            buf.putInt(chunk.cueId.toInt())
            buf.putShort(chunk.chunkIndex.toShort())
            buf.put(chunk.flags.toByte())
            buf.put(chunk.opusPayload)
            return out
        }

        fun decodeBody(body: ByteArray, offset: Int = 0, length: Int = body.size - offset): AudioCueChunk {
            require(length >= HEADER_SIZE) {
                "AudioCueChunk body too short: $length bytes."
            }
            val buf = ByteBuffer.wrap(body, offset, length).order(ByteOrder.LITTLE_ENDIAN)
            val cueId = buf.getInt().toUInt()
            val chunkIndex = buf.getShort().toUShort()
            val flags = buf.get().toInt() and 0xFF
            val payload = ByteArray(length - HEADER_SIZE)
            buf.get(payload)
            return AudioCueChunk(cueId, chunkIndex, flags, payload)
        }
    }
}
