using System.Numerics;
using SpotCheck.Phone.Core.Camera;
using SpotCheck.Protocol;
using Xunit;

namespace SpotCheck.Phone.Core.Tests;

public sealed class LifterTrackerTests
{
    [Fact]
    public void It_starts_with_whoever_is_nearest_the_middle_and_stays_with_them()
    {
        LifterTracker tracker = new(isSmoothed: false);
        Assert.Equal(1, tracker.Pick([new(0.1f, 0.5f), new(0.6f, 0.5f)]));
        // The model listed them the other way round, and a passer-by is now nearer the middle.
        Assert.Equal(0, tracker.Pick([new(0.7f, 0.5f), new(0.5f, 0.5f)]));
        Assert.Equal(0, tracker.Pick([new(0.72f, 0.5f)]));
        Assert.Equal(1, tracker.Pick([new(0.3f, 0.5f), new(0.75f, 0.5f)]));
    }

    [Fact]
    public void Joints_are_steadied_unless_they_are_guesses()
    {
        LifterTracker tracker = new(isSmoothed: true);
        tracker.Steady(Joints(0.5f, 0.9f));
        Assert.Equal(0.542f, tracker.Steady(Joints(0.6f, 0.9f))[0].X, 0.0001f);
        Assert.Equal(0.1f, tracker.Steady(Joints(0.1f, 0.1f))[0].X);
        Assert.Equal(0.8f, tracker.Steady(Joints(0.8f, 0.9f))[0].X);
    }

    [Fact]
    public void A_companion_sends_joints_as_they_are()
    {
        LifterTracker tracker = new(isSmoothed: false);
        tracker.Steady(Joints(0.5f, 0.9f));
        Assert.Equal(0.6f, tracker.Steady(Joints(0.6f, 0.9f))[0].X);
    }

    private static ImageLandmark[] Joints(float x, float visibility) => [.. Enumerable.Repeat(new ImageLandmark(x, 0.5f, visibility), PoseFrame.LandmarkCount)];
}
