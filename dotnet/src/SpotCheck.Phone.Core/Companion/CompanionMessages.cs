using System.Buffers.Binary;

namespace SpotCheck.Phone.Core.Companion;

/// <summary>What the main phone wants from a companion. The values are the bytes sent over Bluetooth.</summary>
public enum SensorMode : byte
{
    Idle = 0,
    Active = 1,
    Aligning = 2,
}

public readonly record struct SensorControl(SensorMode Mode, int TargetFps)
{
    public static SensorControl Resting => new(SensorMode.Idle, 0);

    /// <summary>Anything short or unknown means rest, so a newer main phone can't leave the camera running by accident.</summary>
    public static SensorControl Decode(ReadOnlySpan<byte> bytes) =>
        bytes.Length >= 2 && bytes[0] <= (byte)SensorMode.Aligning ? new((SensorMode)bytes[0], bytes[1]) : Resting;
}

/// <summary>The Bluetooth service a companion offers. Must match <c>SpotCheckBleContract.kt</c> and PROTOCOL.md.</summary>
public static class CompanionService
{
    public const string ServiceId = "5907c4ec-0001-4a5b-8d10-5907c4ec0001";
    public const string PoseFrameId = "5907c4ec-0002-4a5b-8d10-5907c4ec0001";
    public const string SensorControlId = "5907c4ec-0003-4a5b-8d10-5907c4ec0001";
    public const string ClockSyncId = "5907c4ec-0004-4a5b-8d10-5907c4ec0001";

    /// <summary>Reserved for products without a company ID of their own.</summary>
    public const int CompanionIdManufacturer = 0xFFFF;
    public const int CompanionIdBytes = 4;

    private const int PingBytes = 12, PongBytes = 20;

    /// <summary>Repeats the main phone's ping (sequence and its clock), then adds this phone's clock. Null if it isn't a ping.</summary>
    public static byte[]? AnswerClockPing(ReadOnlySpan<byte> ping, long companionClockMs)
    {
        if (ping.Length < PingBytes)
        {
            return null;
        }

        byte[] pong = new byte[PongBytes];
        ping[..PingBytes].CopyTo(pong);
        BinaryPrimitives.WriteInt64LittleEndian(pong.AsSpan(PingBytes), companionClockMs);
        return pong;
    }
}
