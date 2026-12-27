package app.spotcheck.protocol

/**
 * Single-byte wire message discriminant prefixed to every WebSocket binary frame.
 * Bands: 1-100 C->S requests, 101-200 S->C responses, 201-255 binary/pushed frames.
 */
enum class MessageType(val code: UByte) {
    RESERVED(0u),

    // Client -> Server requests (Protobuf)
    AUTHENTICATE_REQUEST(1u),
    REGISTER_SESSION_REQUEST(2u),
    CLOCK_SYNC_PING(3u),
    START_SET_REQUEST(4u),
    END_SET_REQUEST(5u),
    EQUIPMENT_STATUS_REQUEST(6u),
    VOICE_QUERY_REQUEST(7u),
    END_SESSION_REQUEST(8u),

    // Server -> Client responses (Protobuf)
    AUTHENTICATE_RESPONSE(101u),
    ERROR_RESPONSE(102u),
    ACK_RESPONSE(103u),
    REGISTER_SESSION_RESPONSE(104u),
    CLOCK_SYNC_PONG(105u),
    START_SET_RESPONSE(106u),

    // Binary / pushed updates
    POSE_FRAME(201u),
    COACH_CUE(202u),
    SENSOR_CONTROL(203u),
    AUDIO_CUE_CHUNK(204u),
    SAVE_STATUS(205u);

    companion object {
        private val byCode = entries.associateBy { it.code }

        fun fromByte(raw: Byte): MessageType =
            byCode[raw.toUByte()]
                ?: throw IllegalArgumentException("Unknown MessageType byte: ${raw.toInt() and 0xFF}")
    }
}
