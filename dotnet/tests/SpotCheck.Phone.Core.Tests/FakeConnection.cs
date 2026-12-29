using SpotCheck.Phone.Core.Brain;
using SpotCheck.Phone.Core.Workout;
using SpotCheck.Protocol;
using SpotCheck.Protocol.V1;

namespace SpotCheck.Phone.Core.Tests;

internal sealed class FakeConnection : IBrainConnection
{
    public ConnectionState State { get; private set; }
    public SaveStatus? SaveStatus { get; private set; }
    public bool IsSetRefused { get; private set; }
    public List<string> Log { get; } = [];
    public List<PoseFrame> Poses { get; } = [];
    public event Action? Changed;
    public event Action<CoachCue>? CueReceived;

    public void Connect(BrainAddress brain, int? durationMin) => this.Become(ConnectionState.Connecting);
    public void MoveTo(BrainAddress brain) => this.Log.Add("move");
    public void RetryNow() => this.Log.Add("retry");
    public void EndWorkout() => this.Log.Add("end workout");
    public void SendPose(PoseFrame frame) => this.Poses.Add(frame);
    public void CountRep(int reps) => this.CueReceived?.Invoke(new() { RuleId = "rep_completed", RepCount = reps });

    public void Say(string text, int reps, params int[] joints)
    {
        CoachCue cue = new() { Text = text, RepCount = reps, AudioFocus = AudioFocusMode.Duck };
        cue.HighlightJointIndices.AddRange(joints);
        this.CueReceived?.Invoke(cue);
    }

    public void StartSet(string exerciseId, double weightKg, int targetReps)
    {
        this.IsSetRefused = false;
        this.Log.Add(FormattableString.Invariant($"start {exerciseId} {weightKg:0.0} kg × {targetReps}"));
    }

    public void Refuse()
    {
        this.IsSetRefused = true;
        this.Changed?.Invoke();
    }

    public void EndSet()
    {
        this.Log.Add("end set");
        this.Report(null);
    }

    public void Disconnect()
    {
        this.Log.Add("disconnect");
        this.Become(ConnectionState.Disconnected);
    }

    public void Become(ConnectionState state)
    {
        this.State = state;
        this.Changed?.Invoke();
    }

    public void Report(SaveStatus? status)
    {
        this.SaveStatus = status;
        this.Changed?.Invoke();
    }
}

internal sealed class FakeSpeaker : ICueSpeaker
{
    public List<string> Said { get; } = [];
    public void Speak(string text, AudioFocusMode focus) => this.Said.Add($"{text} ({focus})");
}
