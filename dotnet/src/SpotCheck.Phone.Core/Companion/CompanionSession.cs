using SpotCheck.Protocol;

namespace SpotCheck.Phone.Core.Companion;

/// <summary>What the companion screen shows.</summary>
public sealed record CompanionStatus(LinkState Link, SensorMode Mode, bool IsCameraOn, int Fps, BodyView Body, int BytesPerSecond);

/// <summary>
/// Runs a companion: does what the main phone asks, sends it poses, and keeps the camera off the rest of the time.
/// Everything it is told can arrive on any thread.
/// </summary>
public sealed class CompanionSession : IDisposable
{
    /// <summary>The Kotlin main phone says "rest" during the countdown and "active" again on Go, so don't switch off at once.</summary>
    public static readonly TimeSpan CameraLinger = TimeSpan.FromSeconds(10);

    /// <summary>After a lost connection during a set, time for the main phone to notice and reconnect.</summary>
    public static readonly TimeSpan LostLinkGrace = TimeSpan.FromSeconds(30);

    private const int MaxFps = 24;
    private readonly ICompanionLink _link;
    private readonly IPoseCamera _camera;
    private readonly TimeProvider _time;
    private readonly ITimer _cameraOffTimer;
    private readonly Lock _gate = new();
    private bool _isRunning;
    private bool _isCameraOn;
    private bool _wasConnected;
    private SensorControl _control = SensorControl.Resting;
    private BodyView _body;
    private long _lastFrameMs;
    private long _fpsWindowStart;
    private int _fpsWindowFrames;
    private int _fps;

    public CompanionSession(ICompanionLink link, IPoseCamera camera, TimeProvider time)
    {
        this._link = link;
        this._camera = camera;
        this._time = time;
        this._cameraOffTimer = time.CreateTimer(_ => this.OnCameraNoLongerNeeded(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        link.ControlReceived += this.OnControl;
        link.Changed += this.OnLinkChanged;
        camera.WantsFrame = this.WantsFrame;
        camera.Looked += this.OnLooked;
    }

    /// <summary>Something in <see cref="Status"/> changed. Arrives on any thread.</summary>
    public event Action? Changed;

    public CompanionStatus Status
    {
        get
        {
            lock (this._gate)
            {
                // The link only measures while sending, so its last rate would stay on screen between sets.
                int bytesPerSecond = this._control.Mode == SensorMode.Idle ? 0 : this._link.BytesPerSecond;
                return new(this._link.State, this._control.Mode, this._isCameraOn, this._fps, this._body, bytesPerSecond);
            }
        }
    }

    public void Start()
    {
        lock (this._gate)
        {
            if (this._isRunning)
            {
                return;
            }

            this._isRunning = true;
        }

        this._camera.Load();
        this._link.Start();
    }

    public void Stop()
    {
        lock (this._gate)
        {
            if (!this._isRunning)
            {
                return;
            }

            this._isRunning = false;
            this._wasConnected = false;
            this.Rest();
            this.TurnCameraOff();
        }

        this._link.Stop();
        this._camera.Unload();
        this.Changed?.Invoke();
    }

    public void Dispose()
    {
        this.Stop();
        this._cameraOffTimer.Dispose();
    }

    private void OnControl(SensorControl control)
    {
        lock (this._gate)
        {
            if (!this._isRunning)
            {
                return;
            }

            if (control.Mode == SensorMode.Idle)
            {
                this.Rest();
                this.TurnCameraOffAfter(CameraLinger);
            }
            else
            {
                this._control = control;
                this._cameraOffTimer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
                if (!this._isCameraOn)
                {
                    this._isCameraOn = true;
                    this._camera.TurnOn();
                }
            }
        }

        this.Changed?.Invoke();
    }

    private void OnLinkChanged()
    {
        lock (this._gate)
        {
            bool isConnected = this._link.State == LinkState.Connected;
            if (this._wasConnected && !isConnected && this._control.Mode != SensorMode.Idle)
            {
                this.Rest();
                this.TurnCameraOffAfter(LostLinkGrace);
            }

            this._wasConnected = isConnected;
        }

        this.Changed?.Invoke();
    }

    private bool WantsFrame(long nowMs)
    {
        lock (this._gate)
        {
            if (this._control.Mode == SensorMode.Idle || nowMs - this._lastFrameMs < 1000 / Math.Clamp(this._control.TargetFps, 1, MaxFps))
            {
                return false;
            }

            this._lastFrameMs = nowMs;
            return true;
        }
    }

    private void OnLooked(PoseFrame? frame)
    {
        bool hasNews;
        lock (this._gate)
        {
            // A last result can arrive just after being told to rest.
            if (this._control.Mode == SensorMode.Idle)
            {
                return;
            }

            BodyView body = BodyViews.Of(frame);
            hasNews = this.CountFrame() | body != this._body;
            this._body = body;
        }

        if (frame is not null)
        {
            this._link.Send(frame);
        }

        if (hasNews)
        {
            this.Changed?.Invoke();
        }
    }

    /// <summary>True when a new rate is ready, about once a second.</summary>
    private bool CountFrame()
    {
        if (this._fpsWindowFrames++ == 0)
        {
            this._fpsWindowStart = this._time.GetTimestamp();
            return false;
        }

        TimeSpan elapsed = this._time.GetElapsedTime(this._fpsWindowStart);
        if (elapsed < TimeSpan.FromSeconds(1))
        {
            return false;
        }

        // The first frame only starts the clock.
        this._fps = (int)Math.Round((this._fpsWindowFrames - 1) / elapsed.TotalSeconds);
        this._fpsWindowFrames = 1;
        this._fpsWindowStart = this._time.GetTimestamp();
        return true;
    }

    private void Rest()
    {
        this._control = SensorControl.Resting;
        this._body = BodyView.None;
        this._fps = 0;
        this._fpsWindowFrames = 0;
    }

    private void TurnCameraOffAfter(TimeSpan delay)
    {
        if (this._isCameraOn)
        {
            this._cameraOffTimer.Change(delay, Timeout.InfiniteTimeSpan);
        }
    }

    private void OnCameraNoLongerNeeded()
    {
        lock (this._gate)
        {
            // The main phone may have asked for it again just as the time ran out.
            if (this._control.Mode != SensorMode.Idle)
            {
                return;
            }

            this.TurnCameraOff();
        }

        this.Changed?.Invoke();
    }

    private void TurnCameraOff()
    {
        this._cameraOffTimer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        if (this._isCameraOn)
        {
            this._isCameraOn = false;
            this._camera.TurnOff();
        }
    }
}
