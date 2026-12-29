using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SpotCheck.Phone.Core.Brain;
using SpotCheck.Phone.Core.Camera;
using SpotCheck.Phone.Core.Screens;
using SpotCheck.Protocol;
using SpotCheck.Protocol.V1;

namespace SpotCheck.Phone.Core.Workout;

public enum WorkoutStep
{
    /// <summary>No workout is going on.</summary>
    None,
    UpNext,

    /// <summary>Lining up the camera.</summary>
    Alignment,
    LiveSet,
    Rest,
}

/// <summary>One workout, from Start Workout to End Workout. Create it on the UI thread.</summary>
public sealed partial class WorkoutViewModel : ObservableObject
{
    private const int CountdownSeconds = 3;
    private const string RefusedText = "The Brain didn't accept this set. It won't be counted or saved.";
    private const string BlockedText = "SpotCheck isn't allowed to use the camera. Reps aren't being counted.";
    private static readonly TimeSpan Second = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan GoStaysFor = TimeSpan.FromSeconds(1.5);
    private static readonly TimeSpan CueStaysFor = TimeSpan.FromSeconds(3.5);
    private static readonly TimeSpan RedStaysFor = TimeSpan.FromSeconds(2.5);

    private readonly IBrainConnection _connection;
    private readonly IDialogs _dialogs;
    private readonly WorkoutCamera _camera;
    private readonly ICameraAccess _cameraAccess;
    private readonly ICueSpeaker _speaker;
    private readonly TimeProvider _time;
    private readonly SynchronizationContext? _ui = SynchronizationContext.Current;
    private List<Exercise> _plan = [.. Exercise.Plan];
    private int _index;
    private int? _durationMin;
    private long _workoutStarted;
    private long _phaseStarted;
    private long _lastPress;
    private int _countdown;
    private CancellationTokenSource? _clock;
    private bool _isShown = true;
    private Task<bool>? _askingForCamera;

    /// <summary>Go up when their text changes, so clearing an old one leaves a newer one alone.</summary>
    private int _bannerId;
    private int _cueId;
    private int _redId;

    public WorkoutViewModel(IBrainConnection connection, IDialogs dialogs, WorkoutCamera camera, ICameraAccess cameraAccess, ICueSpeaker speaker, TimeProvider time)
    {
        this._connection = connection;
        this._dialogs = dialogs;
        this._camera = camera;
        this._cameraAccess = cameraAccess;
        this._speaker = speaker;
        this._time = time;
        connection.Changed += () => this.OnUi(this.ShowConnection);
        connection.CueReceived += cue => this.OnUi(() => this.ShowCue(cue));
        camera.Changed += () => this.OnUi(this.ShowCamera);
        camera.Saw += frame =>
        {
            if (this.IsSetActive)
            {
                connection.SendPose(frame);
            }
        };
        this.Exercises = this.ListExercises();
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsOn))]
    public partial WorkoutStep Step { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LiveProblem))]
    [NotifyPropertyChangedFor(nameof(HasLiveProblem))]
    public partial BrainStatus Status { get; private set; } = BrainStatus.NotConnected;

    /// <summary>The Brain turned the latest set down, for example because it has no rules for the exercise.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LiveProblem))]
    [NotifyPropertyChangedFor(nameof(HasLiveProblem))]
    public partial bool IsSetRefused { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SetText))]
    [NotifyPropertyChangedFor(nameof(RepsText))]
    [NotifyPropertyChangedFor(nameof(TargetText))]
    [NotifyPropertyChangedFor(nameof(PlaceText))]
    [NotifyPropertyChangedFor(nameof(LighterText))]
    [NotifyPropertyChangedFor(nameof(HeavierText))]
    [NotifyPropertyChangedFor(nameof(CuesText))]
    [NotifyPropertyChangedFor(nameof(AlignmentText))]
    [NotifyPropertyChangedFor(nameof(HasMoreSets))]
    [NotifyPropertyChangedFor(nameof(NextSetText))]
    [NotifyPropertyChangedFor(nameof(NextExerciseText))]
    public partial Exercise Exercise { get; private set; } = Exercise.Plan[0];

    [ObservableProperty]
    public partial IReadOnlyList<Choice> Exercises { get; private set; }

    [ObservableProperty]
    public partial bool IsPicking { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SetText))]
    [NotifyPropertyChangedFor(nameof(HasMoreSets))]
    [NotifyPropertyChangedFor(nameof(NextSetText))]
    [NotifyPropertyChangedFor(nameof(NextExerciseText))]
    public partial int SetNumber { get; private set; } = 1;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SetButtonText))]
    [NotifyPropertyChangedFor(nameof(CanGoBack))]
    public partial bool IsSetActive { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RepsText))]
    public partial int Reps { get; private set; }

    [ObservableProperty]
    public partial string WorkoutClock { get; private set; } = "";

    [ObservableProperty]
    public partial string SetClock { get; private set; } = "0:00";

    /// <summary>The countdown, or "Go".</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SetButtonText))]
    public partial string? Banner { get; private set; }

    [ObservableProperty]
    public partial string? Cue { get; private set; }

    /// <summary>Joints the latest cue was about.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<int> RedJoints { get; private set; } = [];

    /// <summary>Null if nobody is in view.</summary>
    [ObservableProperty]
    public partial PoseFrame? Lifter { get; private set; }

    [ObservableProperty]
    public partial string CameraText { get; private set; } = "";

    /// <summary>One side of the lifter is in view from shoulder to ankle.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AlignmentText))]
    public partial bool IsLinedUp { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LiveProblem))]
    [NotifyPropertyChangedFor(nameof(HasLiveProblem))]
    public partial bool IsCameraBlocked { get; private set; }

    [ObservableProperty]
    public partial string RestClock { get; private set; } = "0:00";

    [ObservableProperty]
    public partial string RestText { get; private set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RestTitle))]
    public partial bool IsRestOver { get; private set; }

    [ObservableProperty]
    public partial string LastSetTitle { get; private set; } = "";

    [ObservableProperty]
    public partial string LastSetText { get; private set; } = "";

    [ObservableProperty]
    public partial string Debrief { get; private set; } = "";

    [ObservableProperty]
    public partial string SaveText { get; private set; } = "";

    [ObservableProperty]
    public partial BrainLight SaveLight { get; private set; }

    public bool IsOn => this.Step != WorkoutStep.None;
    public bool CanGoBack => !this.IsSetActive;
    public bool HasMoreSets => this.SetNumber < this.Exercise.Sets;
    public bool HasLiveProblem => this.IsSetRefused || this.IsCameraBlocked || this.Status.Light != BrainLight.Good;
    public string LiveProblem => this.IsSetRefused ? RefusedText : this.IsCameraBlocked ? BlockedText : $"{this.Status.Title.TrimEnd('…')}. Reps aren't being counted.";
    public string PlaceText => $"Exercise {this._index + 1} of {this._plan.Count} · {this.Exercise.Equipment}";
    public string TargetText => $"{this.Exercise.Sets} sets × {this.Exercise.Reps} reps · Rest {Clock(this.Exercise.RestSeconds)}";
    public string SetText => $"Set {this.SetNumber} of {this.Exercise.Sets} · {this.Exercise.WeightText}";
    public string RepsText => $"{this.Reps} / {this.Exercise.Reps}";
    public string LighterText => $"−{this.Exercise.WeightStep:0.#}";
    public string HeavierText => $"+{this.Exercise.WeightStep:0.#}";
    public string CuesText => string.Join('\n', this.Exercise.Cues.Select(c => $"• {c}"));
    public string AlignmentText => this.IsLinedUp ? "Full body in view ✓" : this.Exercise.CameraHint;
    public string SetButtonText => this.IsSetActive ? "End Set" : this._countdown > 0 ? "Start Now" : "Start Set";
    public string RestTitle => this.IsRestOver ? "Rest complete · Ready when you are" : "Rest timer";
    public string NextSetText => $"Start Set {this.SetNumber + 1} of {this.Exercise.Sets}";
    public string NextExerciseText => this.HasMoreSets ? "Finish Exercise" : "Next Exercise";

    /// <summary>Opening a web page turns the camera off, because the privacy banner isn't there. A set in progress keeps it.</summary>
    private bool NeedsCamera => this.IsSetActive || (this._isShown && this.Step is WorkoutStep.Alignment or WorkoutStep.LiveSet);

    /// <param name="durationMin">Null for no time limit.</param>
    public void Start(BrainAddress brain, int? durationMin, WeightUnit unit)
    {
        this._plan = [.. Exercise.Plan.Select(e => e with { Unit = unit })];
        this._durationMin = durationMin;
        this._workoutStarted = this._time.GetTimestamp();
        this.Choose(0);
        this._connection.Connect(brain, durationMin);
        this._camera.Load();
        this.Go(WorkoutStep.UpNext);
    }

    /// <summary>Carries on after the Brain's address was changed.</summary>
    public void MoveTo(BrainAddress brain) => this._connection.MoveTo(brain);

    public void RetryNow() => this._connection.RetryNow();

    /// <summary>Closes the workout on this phone. A set in progress is ended first, so its reps are saved.</summary>
    /// <param name="isFinished">False lets the Brain carry on with the same workout if this phone comes back soon.</param>
    public void Leave(bool isFinished)
    {
        if (!this.IsOn)
        {
            return;
        }
        if (this.IsSetActive)
        {
            this._connection.EndSet();
        }
        if (isFinished)
        {
            this._connection.EndWorkout();
        }
        this._connection.Disconnect();
        this.ResetSet();
        this.IsPicking = false;
        this.Go(WorkoutStep.None);
        this._camera.Unload();
    }

    /// <summary>The workout's screens came to the front, or something else now covers them.</summary>
    public void OnShown(bool isShown)
    {
        this._isShown = isShown;
        this.IsCameraBlocked &= !this._cameraAccess.IsAllowed;
        // Asking again here would bring the question back each time it was refused.
        if (!this.IsCameraBlocked)
        {
            _ = this.SwitchCameraAsync();
        }
    }

    /// <summary>The phone's Back button during a workout.</summary>
    public void GoBack()
    {
        if (this.IsPicking)
        {
            this.IsPicking = false;
        }
        else if (this.Step is WorkoutStep.Alignment or WorkoutStep.LiveSet)
        {
            this.BackToSetup();
        }
        else
        {
            _ = this.AskToEndAsync();
        }
    }

    /// <summary>A volume button, or a remote that acts as one. False if it should change the volume.</summary>
    public bool PressRemote()
    {
        if (this.Step != WorkoutStep.LiveSet && (this.Step != WorkoutStep.Rest || !this.HasMoreSets))
        {
            return false;
        }
        long now = this._time.GetTimestamp();
        // One press can arrive more than once.
        if (this._lastPress != 0 && this._time.GetElapsedTime(this._lastPress, now) < Second)
        {
            return true;
        }
        this._lastPress = now;
        if (this.Step == WorkoutStep.Rest)
        {
            this.SetNumber++;
            this.StartSet();
        }
        else
        {
            this.ToggleSet();
        }
        return true;
    }

    [RelayCommand]
    private void EndWorkout() => this.Leave(isFinished: true);

    [RelayCommand]
    private void Lighter() => this.Change(this.Exercise.Heavier(-1));

    [RelayCommand]
    private void Heavier() => this.Change(this.Exercise.Heavier(1));

    [RelayCommand]
    private void ToggleUnit() => this.Change(this.Exercise with { Unit = this.Exercise.Unit == WeightUnit.Kg ? WeightUnit.Lb : WeightUnit.Kg });

    /// <summary>Its equipment is in use or broken.</summary>
    [RelayCommand]
    private void SkipExercise() => this.Choose((this._index + 1) % this._plan.Count);

    [RelayCommand]
    private void PickExercise() => this.IsPicking = true;

    [RelayCommand]
    private void ClosePicker() => this.IsPicking = false;

    [RelayCommand]
    private void AlignCamera() => this.Go(WorkoutStep.Alignment);

    [RelayCommand]
    private async Task AllowCameraAsync()
    {
        await this.SwitchCameraAsync().ConfigureAwait(true);
        if (this.IsCameraBlocked)
        {
            this._cameraAccess.OpenSettings();
        }
    }

    [RelayCommand]
    private void BeginSet()
    {
        this.ResetSet();
        this._countdown = CountdownSeconds;
        this.ShowBanner(CountdownText(CountdownSeconds));
        this.Go(WorkoutStep.LiveSet);
    }

    [RelayCommand]
    private void BeginNextSet()
    {
        this.SetNumber++;
        this.BeginSet();
    }

    [RelayCommand]
    private void ToggleSet()
    {
        if (this.IsSetActive)
        {
            this.EndSet();
        }
        else
        {
            this.StartSet();
        }
    }

    [RelayCommand]
    private void BackToSetup()
    {
        if (this.CanGoBack)
        {
            this.ResetSet();
            this.Go(WorkoutStep.UpNext);
        }
    }

    [RelayCommand]
    private void NextExercise()
    {
        this.SkipExercise();
        this.Go(WorkoutStep.UpNext);
    }

    private static string Clock(int seconds) => $"{seconds / 60}:{seconds % 60:00}";

    private static string CountdownText(int seconds) => $"Starting in 0:0{seconds}";

    private static string Sets(int count) => count == 1 ? "1 set" : $"{count} sets";

    private void StartSet()
    {
        this.ResetSet();
        this.IsSetActive = true;
        this._connection.StartSet(this.Exercise.Id, this.Exercise.WeightKg, this.Exercise.Reps);
        this.Go(WorkoutStep.LiveSet);
        int id = this.ShowBanner("Go");
        this._speaker.Speak("Go", AudioFocusMode.Duck);
        _ = this.LaterAsync(GoStaysFor, () => this.ClearBanner(id));
    }

    private void EndSet()
    {
        this._connection.EndSet();
        this._speaker.Speak("Set ended", AudioFocusMode.Duck);
        this.LastSetTitle = $"{this.Exercise.Name} · Set {this.SetNumber} complete";
        this.LastSetText = $"{this.Reps} {(this.Reps == 1 ? "rep" : "reps")} · {this.SetClock} · {this.Exercise.WeightText}";
        this.Debrief = this.Cue ?? (this.Reps > 0 ? "Clean reps! Keep the same groove on the next set." : "No reps were counted.");
        this.IsSetActive = false;
        this.ShowBanner(null);
        this.Go(WorkoutStep.Rest);
    }

    private void ResetSet()
    {
        this._countdown = 0;
        this._cueId++;
        this.IsSetRefused = false;
        this.IsSetActive = false;
        this.Reps = 0;
        this.SetClock = Clock(0);
        this.Cue = null;
        this.ShowRed([]);
        this.ShowBanner(null);
    }

    private void Go(WorkoutStep step)
    {
        this._phaseStarted = this._time.GetTimestamp();
        this._clock?.Cancel();
        this._clock = null;
        this.Step = step;
        if (this.IsOn)
        {
            this._clock = new();
            this.ShowClocks();
            _ = this.RunClockAsync(this._clock.Token);
        }
        _ = this.SwitchCameraAsync();
    }

    private async Task RunClockAsync(CancellationToken cancel)
    {
        try
        {
            while (true)
            {
                await Task.Delay(Second, this._time, cancel).ConfigureAwait(true);
                cancel.ThrowIfCancellationRequested();
                if (this._countdown == 1)
                {
                    // Starts its own clock.
                    this.StartSet();
                    return;
                }
                if (this._countdown > 0)
                {
                    this.ShowBanner(CountdownText(--this._countdown));
                }
                this.ShowClocks();
            }
        }
        catch (OperationCanceledException)
        {
            // Another step has begun.
        }
    }

    /// <summary>Read from the clock rather than counted, so they stay right while the app is in the background.</summary>
    private void ShowClocks()
    {
        int minutes = (int)this._time.GetElapsedTime(this._workoutStarted).TotalMinutes;
        this.WorkoutClock = this._durationMin is { } planned ? $"{minutes}m / {planned}m" : $"{minutes}m";
        int seconds = (int)this._time.GetElapsedTime(this._phaseStarted).TotalSeconds;
        if (this.IsSetActive)
        {
            this.SetClock = Clock(seconds);
        }
        if (this.Step == WorkoutStep.Rest)
        {
            int target = this.Exercise.RestSeconds;
            this.IsRestOver = seconds > target;
            this.RestClock = Clock(seconds);
            this.RestText = this.IsRestOver ? $"Target {Clock(target)} (+{Clock(seconds - target)} over)" : $"{Clock(target - seconds)} remaining of {Clock(target)}";
        }
    }

    private int ShowBanner(string? text)
    {
        this.Banner = text;
        return ++this._bannerId;
    }

    private void ClearBanner(int id)
    {
        if (id == this._bannerId)
        {
            this.Banner = null;
        }
    }

    private async Task LaterAsync(TimeSpan delay, Action action)
    {
        await Task.Delay(delay, this._time).ConfigureAwait(true);
        action();
    }

    private void ShowCue(CoachCue cue)
    {
        bool hasText = !string.IsNullOrWhiteSpace(cue.Text);
        if (hasText && (this.IsSetActive || this.Step == WorkoutStep.Rest))
        {
            this._speaker.Speak(cue.Text, cue.AudioFocus);
        }
        if (hasText && this.Step == WorkoutStep.Rest)
        {
            this.Debrief = cue.Text;
        }
        if (!this.IsSetActive)
        {
            return;
        }
        this.Reps = cue.RepCount;
        if (hasText || cue.RuleId == "rep_completed")
        {
            this.ShowRed([.. cue.HighlightJointIndices]);
        }
        if (hasText)
        {
            this.Cue = cue.Text;
            int id = ++this._cueId;
            _ = this.LaterAsync(CueStaysFor, () => this.Cue = id == this._cueId ? null : this.Cue);
        }
    }

    private void ShowRed(IReadOnlyList<int> joints)
    {
        this.RedJoints = joints;
        int id = ++this._redId;
        if (joints.Count > 0)
        {
            _ = this.LaterAsync(RedStaysFor, () => this.RedJoints = id == this._redId ? [] : this.RedJoints);
        }
    }

    private void ShowCamera()
    {
        PoseFrame? lifter = this._camera.Lifter;
        this.Lifter = lifter;
        this.IsLinedUp = BodyViews.Of(lifter) == BodyView.Full;
        this.CameraText = lifter is not null ? $"{CameraAngle.Describe(lifter)} · {this._camera.Fps} fps" : this._camera.IsReady ? "Looking for you…" : "Starting the camera…";
    }

    private async Task SwitchCameraAsync()
    {
        if (this.NeedsCamera)
        {
            bool isAllowed;
            try
            {
                // Two steps may need it while Android is still asking.
                isAllowed = this._cameraAccess.IsAllowed || await (this._askingForCamera ??= this._cameraAccess.RequestAsync()).ConfigureAwait(true);
            }
            finally
            {
                this._askingForCamera = null;
            }
            this.IsCameraBlocked = !isAllowed;
        }
        if (this.NeedsCamera && !this.IsCameraBlocked)
        {
            this._camera.TurnOn();
        }
        else
        {
            this._camera.TurnOff();
        }
        this.ShowCamera();
    }

    private void ShowConnection()
    {
        ConnectionState state = this._connection.State;
        this.Status = state switch
        {
            ConnectionState.Connected => BrainStatus.Connected,
            ConnectionState.Connecting => BrainStatus.Connecting,
            ConnectionState.Reconnecting => BrainStatus.Lost,
            _ => BrainStatus.NotConnected,
        };
        // During the countdown the connection still tells of the set before.
        this.IsSetRefused = this._connection.IsSetRefused && (this.IsSetActive || this.Step == WorkoutStep.Rest);
        SaveStatus? save = this._connection.SaveStatus;
        (this.SaveLight, this.SaveText) = save switch
        {
            _ when this.IsSetRefused => (BrainLight.Bad, RefusedText),
            { FailedSets: > 0 } => (BrainLight.Bad, $"{Sets(save.FailedSets)} couldn't be saved. Details are in the Brain's log."),
            null or { PendingSets: > 0 } when state == ConnectionState.Disconnected => (BrainLight.Bad, "Brain disconnected. Can't confirm this set was saved."),
            null or { PendingSets: > 0 } when state != ConnectionState.Connected => (BrainLight.Waiting, "Reconnecting to the Brain. This set isn't saved yet."),
            null => (BrainLight.Waiting, "Saving…"),
            { PendingSets: > 0 } => (BrainLight.Waiting, $"{Sets(save.PendingSets)} not saved yet. The Brain is still trying."),
            _ => (BrainLight.Good, "Saved"),
        };
    }

    private async Task AskToEndAsync()
    {
        if (await this._dialogs.AskAsync("End this workout?", "Sets you've finished are kept.", "End Workout", "Keep going").ConfigureAwait(true))
        {
            this.Leave(isFinished: true);
        }
    }

    private void Choose(int index)
    {
        this._index = index;
        this.IsPicking = false;
        this.SetNumber = 1;
        this.ResetSet();
        this.Exercise = this._plan[index];
        // Two exercises may be alike in everything but their place.
        this.OnPropertyChanged(nameof(this.PlaceText));
        this.Exercises = this.ListExercises();
    }

    private void Change(Exercise exercise) => this.Exercise = this._plan[this._index] = exercise;

    private IReadOnlyList<Choice> ListExercises() =>
        [.. this._plan.Select((e, i) => new Choice($"{e.Name} ({e.Equipment})", i == this._index, new RelayCommand(() => this.Choose(i))))];

    private void OnUi(Action action)
    {
        if (this._ui is null)
        {
            action();
        }
        else
        {
            this._ui.Post(_ => action(), null);
        }
    }
}
