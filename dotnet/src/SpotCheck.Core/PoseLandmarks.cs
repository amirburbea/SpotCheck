namespace SpotCheck.Core;

/// <summary>
/// Canonical MediaPipe Pose 33-landmark indices and name mapping for data-driven exercise JSONs.
/// </summary>
public static class PoseLandmarks
{
    public const int LeftShoulder = 11;
    public const int RightShoulder = 12;
    public const int LeftElbow = 13;
    public const int RightElbow = 14;
    public const int LeftWrist = 15;
    public const int RightWrist = 16;
    public const int LeftHip = 23;
    public const int RightHip = 24;
    public const int LeftKnee = 25;
    public const int RightKnee = 26;
    public const int LeftAnkle = 27;
    public const int RightAnkle = 28;
    public const int LeftHeel = 29;
    public const int RightHeel = 30;
    public const int LeftFootIndex = 31;
    public const int RightFootIndex = 32;

    private static readonly Dictionary<string, int> NameToIndex = new(StringComparer.OrdinalIgnoreCase)
    {
        ["nose"] = 0,
        ["left_shoulder"] = LeftShoulder,
        ["right_shoulder"] = RightShoulder,
        ["left_elbow"] = LeftElbow,
        ["right_elbow"] = RightElbow,
        ["left_wrist"] = LeftWrist,
        ["right_wrist"] = RightWrist,
        ["left_hip"] = LeftHip,
        ["right_hip"] = RightHip,
        ["left_knee"] = LeftKnee,
        ["right_knee"] = RightKnee,
        ["left_ankle"] = LeftAnkle,
        ["right_ankle"] = RightAnkle,
        ["left_heel"] = LeftHeel,
        ["right_heel"] = RightHeel,
        ["left_foot_index"] = LeftFootIndex,
        ["right_foot_index"] = RightFootIndex,
    };

    public static bool TryGetIndex(string name, out int index) => NameToIndex.TryGetValue(name, out index);

    public static int GetIndex(string name) =>
        NameToIndex.TryGetValue(name, out int idx)
            ? idx
            : throw new KeyNotFoundException($"Unknown pose landmark name '{name}'.");

    public static (int Left, int Right) GetPair(string jointBaseName) =>
        (GetIndex($"left_{jointBaseName}"), GetIndex($"right_{jointBaseName}"));
}
