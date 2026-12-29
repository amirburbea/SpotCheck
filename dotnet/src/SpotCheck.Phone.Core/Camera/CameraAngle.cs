using SpotCheck.Protocol;

namespace SpotCheck.Phone.Core.Camera;

public static class CameraAngle
{
    private const int LeftShoulder = 11, RightShoulder = 12;
    private const float MinVisibility = 0.5f;

    /// <summary>Of the picture's width. Shoulders look closer together from the side.</summary>
    private const float FrontShoulderWidth = 0.14f;

    /// <summary>A rough guess at where the lifter is seen from, as a hint while lining up.</summary>
    public static string Describe(PoseFrame frame)
    {
        ImageLandmark left = frame.ImageLandmarks[LeftShoulder], right = frame.ImageLandmarks[RightShoulder];
        bool seesBoth = left.Visibility >= MinVisibility && right.Visibility >= MinVisibility;
        return seesBoth && Math.Abs(left.X - right.X) >= FrontShoulderWidth ? "Front view" : "Side view";
    }
}
