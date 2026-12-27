using System.Numerics;
using SpotCheck.Core;
using SpotCheck.Protocol;
using Xunit;

namespace SpotCheck.Core.Tests;

public sealed class ProtocolAndMathTests
{
    [Fact]
    public void PoseFrame_RoundTripWithWorld_FitsIn310Bytes()
    {
        ImageLandmark[] image = Enumerable.Range(0, PoseFrame.LandmarkCount)
            .Select(i => new ImageLandmark(i / 32f, (32 - i) / 32f, 0.9f))
            .ToArray();
        Vector3[] world = Enumerable.Range(0, PoseFrame.LandmarkCount)
            .Select(i => new Vector3(i * 0.01f, -0.5f, 0.25f))
            .ToArray();

        PoseFrame input = new()
        {
            CameraSlot = 1,
            FrameSeq = 42,
            TsDeltaMs = 12345,
            Flags = PoseFrameFlags.TargetLocked | PoseFrameFlags.MultiPerson,
            TargetScore = 0.95f,
            AspectRatio = 0.75f,
            ImageLandmarks = image,
            WorldLandmarks = world,
        };

        Span<byte> buffer = stackalloc byte[PoseFrame.FrameSizeWithWorld];
        int written = PoseFrame.EncodeFrame(input, buffer);

        Assert.Equal(PoseFrame.FrameSizeWithWorld, written);
        Assert.Equal((byte)MessageType.PoseFrame, buffer[0]);

        PoseFrame decoded = PoseFrame.DecodeBody(buffer[1..written]);
        Assert.Equal((byte)1, decoded.CameraSlot);
        Assert.Equal(42u, decoded.FrameSeq);
        Assert.Equal(12345, decoded.TsDeltaMs);
        Assert.True(decoded.Flags.HasFlag(PoseFrameFlags.TargetLocked));
        Assert.True(decoded.Flags.HasFlag(PoseFrameFlags.HasWorld));
        Assert.True(decoded.Flags.HasFlag(PoseFrameFlags.MultiPerson));
        Assert.Equal(0.75f, decoded.AspectRatio, precision: 2);
        Assert.NotNull(decoded.WorldLandmarks);
        Assert.Equal(0.25f, decoded.WorldLandmarks![0].Z, precision: 3);
        Assert.Equal(-0.5f, decoded.WorldLandmarks[0].Y, precision: 3);
    }

    [Fact]
    public void FormMath_Angle3Pt_ReturnsRightAngle()
    {
        float deg = FormMath.Angle3Pt(
            new Vector3(0f, 1f, 0f),
            new Vector3(0f, 0f, 0f),
            new Vector3(1f, 0f, 0f));

        Assert.Equal(90f, deg, precision: 2);
    }

    [Fact]
    public void FormMath_AngleToVertical_ReturnsZeroWhenUpright()
    {
        float deg = FormMath.AngleToVertical(
            new Vector3(0f, 0f, 0f),
            new Vector3(0f, -1f, 0f));

        Assert.Equal(0f, deg, precision: 2);
    }

    [Fact]
    public void AudioCueChunk_RoundTrip_PreservesHeaderAndPayload()
    {
        byte[] opus = [0x4F, 0x70, 0x75, 0x73, 0x01, 0x02, 0x03];
        AudioCueChunk chunk = new()
        {
            CueId = 77,
            ChunkIndex = 3,
            Flags = AudioCueChunkFlags.FinalChunk,
            OpusPayload = opus,
        };

        byte[] buf = new byte[1 + AudioCueChunk.HeaderSize + opus.Length];
        int written = AudioCueChunk.EncodeFrame(chunk, buf);

        Assert.Equal(buf.Length, written);
        Assert.Equal((byte)MessageType.AudioCueChunk, buf[0]);

        AudioCueChunk decoded = AudioCueChunk.DecodeBody(buf.AsSpan(1, written - 1));
        Assert.Equal(77u, decoded.CueId);
        Assert.Equal((ushort)3, decoded.ChunkIndex);
        Assert.True(decoded.IsFinal);
        Assert.Equal(opus, decoded.OpusPayload);
    }
}
