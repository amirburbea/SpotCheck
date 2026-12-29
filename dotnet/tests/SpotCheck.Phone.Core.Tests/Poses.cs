using System.Numerics;
using SpotCheck.Protocol;

namespace SpotCheck.Phone.Core.Tests;

internal static class Poses
{
    /// <summary>Someone facing the camera, in view from head to foot.</summary>
    public static PoseFrame Standing(uint seq = 1)
    {
        ImageLandmark[] joints = [.. Enumerable.Repeat(new ImageLandmark(0.5f, 0.5f, 0.9f), PoseFrame.LandmarkCount)];
        joints[11] = new(0.6f, 0.3f, 0.9f);
        joints[12] = new(0.4f, 0.3f, 0.9f);
        return new() { FrameSeq = seq, Flags = PoseFrameFlags.TargetLocked, AspectRatio = 0.75f, ImageLandmarks = joints, WorldLandmarks = new Vector3[PoseFrame.LandmarkCount] };
    }
}
