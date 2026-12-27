package app.spotcheck.protocol

import com.google.protobuf.MessageLite

/**
 * Framing helper for [1-byte MessageType][protobuf body] control messages.
 */
object FrameCodec {
    fun encodeControl(type: MessageType, message: MessageLite): ByteArray {
        val body = message.toByteArray()
        val frame = ByteArray(1 + body.size)
        frame[0] = type.code.toByte()
        body.copyInto(frame, destinationOffset = 1)
        return frame
    }

    fun messageTypeOf(frame: ByteArray): MessageType {
        require(frame.isNotEmpty()) { "Empty wire frame." }
        return MessageType.fromByte(frame[0])
    }
}
