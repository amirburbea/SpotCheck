using System.Numerics;

namespace SpotCheck.Core;

/// <summary>
/// Deterministic vector math primitives operating on upright canonical world landmarks (meters).
/// </summary>
public static class FormMath
{
    /// <summary>
    /// Computes the interior angle at vertex <paramref name="b"/> (in degrees, 0..180).
    /// </summary>
    public static float Angle3Pt(Vector3 a, Vector3 b, Vector3 c)
    {
        Vector3 ba = a - b;
        Vector3 bc = c - b;

        float denom = ba.Length() * bc.Length();
        if (denom <= 1e-6f)
        {
            return 0f;
        }

        float cos = Math.Clamp(Vector3.Dot(ba, bc) / denom, -1f, 1f);
        return MathF.Acos(cos) * (180f / MathF.PI);
    }

    /// <summary>
    /// Computes the angle between segment (from -&gt; to) and upright vertical (0..180 degrees).
    /// Assumes -Y is up in MediaPipe world coordinates; override <paramref name="up"/> if needed.
    /// </summary>
    public static float AngleToVertical(Vector3 from, Vector3 to, Vector3? up = null)
    {
        Vector3 segment = to - from;
        float len = segment.Length();
        if (len <= 1e-6f)
        {
            return 0f;
        }

        Vector3 vertical = Vector3.Normalize(up ?? new Vector3(0f, -1f, 0f));
        float cos = Math.Clamp(Vector3.Dot(segment / len, vertical), -1f, 1f);
        return MathF.Acos(cos) * (180f / MathF.PI);
    }
}
