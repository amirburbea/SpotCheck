using System.Buffers.Binary;
using System.Numerics;

namespace SpotCheck.Protocol;

[Flags]
public enum PoseFrameFlags : byte
{
    None = 0,
    TargetLocked = 0x01,
    HasWorld = 0x02,
    MultiPerson = 0x04,
    EdgeClipped = 0x08,
    IsMirrored = 0x10,
}

public readonly record struct ImageLandmark(float X, float Y, float Visibility);

/// <summary>
/// Compact 310-byte wire PoseFrame (1-byte MessageType + 11-byte header + 99B image + 198B world).
/// Designed to fit in a single BTLE GATT notification (MTU 517) and stay tiny over cellular.
/// </summary>
public sealed class PoseFrame
{
    public const int LandmarkCount = 33;
    public const int HeaderSize = 12;
    public const int ImageSectionSize = LandmarkCount * 3; // 99 bytes (u8 x, u8 y, u8 vis)
    public const int WorldSectionSize = LandmarkCount * 6; // 198 bytes (i16 x, i16 y, i16 z mm)
    public const int BodySizeImageOnly = HeaderSize + ImageSectionSize; // 111 bytes
    public const int BodySizeWithWorld = HeaderSize + ImageSectionSize + WorldSectionSize; // 309 bytes
    public const int FrameSizeWithWorld = 1 + BodySizeWithWorld; // 310 bytes

    public byte CameraSlot { get; init; }
    public uint FrameSeq { get; init; }
    public int TsDeltaMs { get; init; }
    public PoseFrameFlags Flags { get; init; }
    public float TargetScore { get; init; }
    public float AspectRatio { get; init; }
    public required ImageLandmark[] ImageLandmarks { get; init; }
    public Vector3[]? WorldLandmarks { get; init; }

    public static int EncodeFrame(PoseFrame frame, Span<byte> destination)
    {
        if (frame.ImageLandmarks.Length != LandmarkCount)
        {
            throw new ArgumentException($"Expected {LandmarkCount} image landmarks.", nameof(frame));
        }

        bool hasWorld = frame.WorldLandmarks is { Length: LandmarkCount };
        int totalSize = 1 + (hasWorld ? BodySizeWithWorld : BodySizeImageOnly);
        if (destination.Length < totalSize)
        {
            throw new ArgumentException($"Destination buffer must be at least {totalSize} bytes.", nameof(destination));
        }

        destination[0] = (byte)MessageType.PoseFrame;
        Span<byte> body = destination[1..];

        PoseFrameFlags flags = hasWorld
            ? frame.Flags | PoseFrameFlags.HasWorld
            : frame.Flags & ~PoseFrameFlags.HasWorld;

        body[0] = frame.CameraSlot;
        BinaryPrimitives.WriteUInt32LittleEndian(body[1..5], frame.FrameSeq);
        BinaryPrimitives.WriteInt32LittleEndian(body[5..9], frame.TsDeltaMs);
        body[9] = (byte)flags;
        body[10] = QuantizeUnit(frame.TargetScore);
        body[11] = (byte)Math.Clamp((int)MathF.Round(frame.AspectRatio * 100f), 0, 255);

        int offset = HeaderSize;
        for (int i = 0; i < LandmarkCount; i++)
        {
            ImageLandmark lm = frame.ImageLandmarks[i];
            body[offset++] = QuantizeUnit(lm.X);
            body[offset++] = QuantizeUnit(lm.Y);
            body[offset++] = QuantizeUnit(lm.Visibility);
        }

        if (hasWorld)
        {
            for (int i = 0; i < LandmarkCount; i++)
            {
                Vector3 w = frame.WorldLandmarks![i];
                BinaryPrimitives.WriteInt16LittleEndian(body.Slice(offset, 2), QuantizeMillimeters(w.X));
                BinaryPrimitives.WriteInt16LittleEndian(body.Slice(offset + 2, 2), QuantizeMillimeters(w.Y));
                BinaryPrimitives.WriteInt16LittleEndian(body.Slice(offset + 4, 2), QuantizeMillimeters(w.Z));
                offset += 6;
            }
        }

        return totalSize;
    }

    public static PoseFrame DecodeBody(ReadOnlySpan<byte> body)
    {
        if (body.Length < BodySizeImageOnly)
        {
            throw new FormatException($"PoseFrame body too short: {body.Length} bytes.");
        }

        byte cameraSlot = body[0];
        uint frameSeq = BinaryPrimitives.ReadUInt32LittleEndian(body[1..5]);
        int tsDeltaMs = BinaryPrimitives.ReadInt32LittleEndian(body[5..9]);
        PoseFrameFlags flags = (PoseFrameFlags)body[9];
        float targetScore = body[10] / 255f;
        float aspectRatio = body[11] / 100f;

        ImageLandmark[] imageLandmarks = new ImageLandmark[LandmarkCount];
        int offset = HeaderSize;
        for (int i = 0; i < LandmarkCount; i++)
        {
            imageLandmarks[i] = new ImageLandmark(
                body[offset] / 255f,
                body[offset + 1] / 255f,
                body[offset + 2] / 255f);
            offset += 3;
        }

        Vector3[]? worldLandmarks = null;
        if (flags.HasFlag(PoseFrameFlags.HasWorld))
        {
            if (body.Length < BodySizeWithWorld)
            {
                throw new FormatException($"PoseFrame missing world landmarks: {body.Length} bytes.");
            }

            worldLandmarks = new Vector3[LandmarkCount];
            for (int i = 0; i < LandmarkCount; i++)
            {
                short xMm = BinaryPrimitives.ReadInt16LittleEndian(body.Slice(offset, 2));
                short yMm = BinaryPrimitives.ReadInt16LittleEndian(body.Slice(offset + 2, 2));
                short zMm = BinaryPrimitives.ReadInt16LittleEndian(body.Slice(offset + 4, 2));
                worldLandmarks[i] = new Vector3(xMm / 1000f, yMm / 1000f, zMm / 1000f);
                offset += 6;
            }
        }

        return new PoseFrame
        {
            CameraSlot = cameraSlot,
            FrameSeq = frameSeq,
            TsDeltaMs = tsDeltaMs,
            Flags = flags,
            TargetScore = targetScore,
            AspectRatio = aspectRatio,
            ImageLandmarks = imageLandmarks,
            WorldLandmarks = worldLandmarks,
        };
    }

    private static byte QuantizeUnit(float value) =>
        (byte)Math.Clamp((int)MathF.Round(value * 255f), 0, 255);

    private static short QuantizeMillimeters(float meters) =>
        (short)Math.Clamp((int)MathF.Round(meters * 1000f), short.MinValue, short.MaxValue);
}
