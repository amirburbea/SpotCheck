using SpotCheck.Protocol;

namespace SpotCheck.Phone.Core.Companion;

/// <summary>How much of the lifter the camera can see.</summary>
public enum BodyView
{
    None,
    Partial,
    Full,
}

public static class BodyViews
{
    private const float MinVisibility = 0.55f;

    // Shoulder, hip, knee and ankle.
    private static readonly int[] LeftSide = [11, 23, 25, 27];
    private static readonly int[] RightSide = [12, 24, 26, 28];

    /// <summary>Full needs one whole side of the body, shoulder to ankle, because a side view hides the other one.</summary>
    public static BodyView Of(PoseFrame? frame) => frame switch
    {
        null => BodyView.None,
        _ when frame.Flags.HasFlag(PoseFrameFlags.TargetLocked) && (Sees(frame, LeftSide) || Sees(frame, RightSide)) => BodyView.Full,
        _ => BodyView.Partial,
    };

    private static bool Sees(PoseFrame frame, int[] joints) =>
        joints.All(joint => frame.ImageLandmarks[joint].Visibility >= MinVisibility);
}
