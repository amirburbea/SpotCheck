using SpotCheck.Phone.Core.Camera;
using SpotCheck.Protocol;

namespace SpotCheck.Phone.Core.Workout;

public interface ICameraAccess
{
    public bool IsAllowed { get; }

    /// <summary>Asks if it has to. True if the camera can be used.</summary>
    public Task<bool> RequestAsync();

    /// <summary>Android stops asking after two refusals, so the settings page is the only way left.</summary>
    public void OpenSettings();
}

/// <summary>The main phone's camera during a workout. Call it from the UI thread.</summary>
public sealed class WorkoutCamera
{
    /// <summary>After this long without a new pose, the lifter has left the picture.</summary>
    public static readonly TimeSpan StaleAfter = TimeSpan.FromSeconds(1);

    private readonly IPoseCamera _camera;
    private readonly FrameRate _rate;
    private readonly ITimer _staleTimer;
    private readonly Lock _gate = new();
    private volatile bool _isOn;

    public WorkoutCamera(IPoseCamera camera, TimeProvider time)
    {
        this._camera = camera;
        this._rate = new(time);
        this._staleTimer = time.CreateTimer(_ => this.OnStale(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        camera.WantsFrame = _ => this._isOn;
        camera.Looked += this.OnLooked;
    }

    /// <summary>Something below changed. Arrives on any thread.</summary>
    public event Action? Changed;

    /// <summary>Each new pose. Arrives on any thread.</summary>
    public event Action<PoseFrame>? Saw;

    /// <summary>The lifter, or null if nobody is in view.</summary>
    public PoseFrame? Lifter { get; private set; }

    /// <summary>The camera and the pose model are both working. Starting them takes a moment.</summary>
    public bool IsReady { get; private set; }
    public int Fps { get; private set; }

    public void Load() => this._camera.Load();

    public void Unload()
    {
        this.TurnOff();
        this._camera.Unload();
    }

    public void TurnOn()
    {
        if (!this._isOn)
        {
            this._isOn = true;
            this._camera.TurnOn();
        }
    }

    public void TurnOff()
    {
        if (!this._isOn)
        {
            return;
        }
        lock (this._gate)
        {
            this._isOn = false;
            this.IsReady = false;
            this.Lifter = null;
            this._rate.Reset();
            this.Fps = 0;
            this._staleTimer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        }
        this._camera.TurnOff();
        this.Changed?.Invoke();
    }

    private void OnLooked(PoseFrame? frame)
    {
        lock (this._gate)
        {
            // A last result can arrive just after turning off.
            if (!this._isOn)
            {
                return;
            }
            this.IsReady = true;
            this._rate.Count();
            this.Fps = this._rate.Fps;
            if (frame is not null)
            {
                this.Lifter = frame;
                this._staleTimer.Change(StaleAfter, Timeout.InfiniteTimeSpan);
            }
        }
        if (frame is not null)
        {
            this.Saw?.Invoke(frame);
        }
        this.Changed?.Invoke();
    }

    private void OnStale()
    {
        lock (this._gate)
        {
            this.Lifter = null;
        }
        this.Changed?.Invoke();
    }
}
