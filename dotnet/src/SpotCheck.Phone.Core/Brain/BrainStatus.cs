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

    // During a workout only the live connection counts.
    public static readonly BrainStatus Connected = new(BrainLight.Good, "Brain connected", "Sets are saved there as you finish them.");
    public static readonly BrainStatus Connecting = new(BrainLight.Waiting, "Connecting to the Brain…", "Reps aren't counted until it connects.");
    public static readonly BrainStatus Lost = new(BrainLight.Bad, "Brain connection lost", "Reps aren't being counted. Reconnecting by itself.");
    public static readonly BrainStatus NotConnected = new(BrainLight.Bad, "Brain not connected", "Reps aren't being counted. End the workout and start it again.");
}
