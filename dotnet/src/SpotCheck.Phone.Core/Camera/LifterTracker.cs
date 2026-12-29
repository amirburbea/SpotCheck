using System.Numerics;
using SpotCheck.Protocol;

namespace SpotCheck.Phone.Core.Camera;

/// <summary>Stays with one person from picture to picture. Start a new one each time the camera turns on.</summary>
/// <param name="isSmoothed">Averages each joint with where it just was, so the skeleton doesn't shake.</param>
public sealed class LifterTracker(bool isSmoothed)
{
    private const float NewShare = 0.42f;

    /// <summary>A joint this hard to see is a guess, so it isn't averaged.</summary>
    private const float MinVisibility = 0.2f;
    private Vector2 _torso = new(0.5f, 0.5f);
    private ImageLandmark[]? _last;

    /// <summary>The index of whoever is nearest to where the lifter just was, or to the middle at first.</summary>
    /// <param name="torsos">The middle of each person's torso, from 0 to 1 across the picture. Not empty.</param>
    public int Pick(IReadOnlyList<Vector2> torsos)
    {
        int nearest = 0;
        for (int i = 1; i < torsos.Count; i++)
        {
            if (Vector2.DistanceSquared(torsos[i], this._torso) < Vector2.DistanceSquared(torsos[nearest], this._torso))
            {
                nearest = i;
            }
        }
        this._torso = torsos[nearest];
        return nearest;
    }

    public ImageLandmark[] Steady(ImageLandmark[] joints)
    {
        if (!isSmoothed)
        {
            return joints;
        }
        if (this._last is { } last)
        {
            joints = [.. joints.Select((joint, i) => joint.Visibility < MinVisibility || last[i].Visibility < MinVisibility ? joint : Blend(last[i], joint))];
        }
        this._last = joints;
        return joints;
    }

    private static ImageLandmark Blend(ImageLandmark old, ImageLandmark now) =>
        new(float.Lerp(old.X, now.X, NewShare), float.Lerp(old.Y, now.Y, NewShare), float.Lerp(old.Visibility, now.Visibility, NewShare));
}
