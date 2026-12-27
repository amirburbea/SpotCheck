using Google.Protobuf;

namespace SpotCheck.Protocol;

/// <summary>
/// Framing helper for [1-byte MessageType][protobuf body] control messages.
/// </summary>
public static class FrameCodec
{
    public static byte[] EncodeControl(MessageType type, IMessage message)
    {
        int bodySize = message.CalculateSize();
        byte[] frame = new byte[1 + bodySize];
        frame[0] = (byte)type;
        if (bodySize > 0)
        {
            message.WriteTo(frame.AsSpan(1));
        }

        return frame;
    }

    public static MessageType ReadMessageType(ReadOnlySpan<byte> frame)
    {
        if (frame.IsEmpty)
        {
            throw new FormatException("Empty wire frame.");
        }

        return (MessageType)frame[0];
    }
}
