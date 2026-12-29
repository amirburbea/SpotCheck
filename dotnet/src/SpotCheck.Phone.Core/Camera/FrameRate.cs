namespace SpotCheck.Phone.Core.Camera;

/// <summary>Counts looked-at pictures per second. Not thread-safe.</summary>
public sealed class FrameRate(TimeProvider time)
{
    private long _windowStart;
    private int _frames;

    public int Fps { get; private set; }

    /// <summary>True when a new rate is ready, about once a second.</summary>
    public bool Count()
    {
        if (this._frames++ == 0)
        {
            this._windowStart = time.GetTimestamp();
            return false;
        }
        TimeSpan elapsed = time.GetElapsedTime(this._windowStart);
        if (elapsed < TimeSpan.FromSeconds(1))
        {
            return false;
        }
        // The first frame only starts the clock.
        this.Fps = (int)Math.Round((this._frames - 1) / elapsed.TotalSeconds);
        this._frames = 1;
        this._windowStart = time.GetTimestamp();
        return true;
    }

    public void Reset()
    {
        this.Fps = 0;
        this._frames = 0;
    }
}
