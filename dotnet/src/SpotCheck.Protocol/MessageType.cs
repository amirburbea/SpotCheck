namespace SpotCheck.Protocol;

/// <summary>
/// Single-byte wire message discriminant prefixed to every WebSocket binary frame.
/// Bands: 1-100 C-&gt;S requests, 101-200 S-&gt;C responses, 201-255 binary/pushed frames.
/// </summary>
public enum MessageType : byte
{
    Reserved = 0,

    // Client -> Server requests (Protobuf)
    AuthenticateRequest = 1,
    RegisterSessionRequest = 2,
    ClockSyncPing = 3,
    StartSetRequest = 4,
    EndSetRequest = 5,
    EquipmentStatusRequest = 6,
    VoiceQueryRequest = 7,
    EndSessionRequest = 8,

    // Server -> Client responses (Protobuf)
    AuthenticateResponse = 101,
    ErrorResponse = 102,
    AckResponse = 103,
    RegisterSessionResponse = 104,
    ClockSyncPong = 105,
    StartSetResponse = 106,

    // Binary / pushed updates
    PoseFrame = 201,
    CoachCue = 202,
    SensorControl = 203,
    AudioCueChunk = 204,
    SaveStatus = 205,
}
