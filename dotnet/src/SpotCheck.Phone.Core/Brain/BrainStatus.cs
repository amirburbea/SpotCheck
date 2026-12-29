namespace SpotCheck.Phone.Core.Brain;

public enum BrainLight
{
    Good,
    Waiting,
    Bad,
}

/// <summary>What the lifter should know about the Brain right now, in words they can act on.</summary>
public sealed record BrainStatus(BrainLight Light, string Title, string Detail)
{
    public static readonly BrainStatus Checking = new(BrainLight.Waiting, "Checking Brain…", "Looking for it on the network.");
    public static readonly BrainStatus Ready = new(BrainLight.Good, "Brain ready", "It connects when you start a workout.");
    public static readonly BrainStatus Unreachable = new(BrainLight.Bad, "Can't reach Brain", "Check that it's running and that this phone is on the right network.");
}
