using SpotCheck.Phone.Core.Brain;
using SpotCheck.Protocol.V1;

namespace SpotCheck.Phone.Core.Tests;

internal sealed class FakeConnection : IBrainConnection
{
    public ConnectionState State { get; private set; }
    public SaveStatus? SaveStatus { get; private set; }
    public bool IsSetRefused { get; private set; }
    public List<string> Log { get; } = [];
    public event Action? Changed;
    public event Action<CoachCue>? CueReceived;

    public void Connect(BrainAddress brain, int? durationMin) => this.Become(ConnectionState.Connecting);
    public void MoveTo(BrainAddress brain) => this.Log.Add("move");
    public void RetryNow() => this.Log.Add("retry");
    public void EndWorkout() => this.Log.Add("end workout");
    public void Say(string text, int reps) => this.CueReceived?.Invoke(new() { Text = text, RepCount = reps });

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
