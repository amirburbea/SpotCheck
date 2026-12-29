using SpotCheck.Protocol;

namespace SpotCheck.Phone.Core.Companion;

public enum LinkState
{
    Starting,
    BluetoothOff,
    ReadyToPair,
    Connected,
}

/// <summary>The companion's end of the Bluetooth link. Events arrive on any thread.</summary>
public interface ICompanionLink
{
    public LinkState State { get; }
    public int BytesPerSecond { get; }

    /// <summary>The link state or the upload rate changed.</summary>
    public event Action? Changed;
    public event Action<SensorControl>? ControlReceived;

    /// <summary>Stays available, across Bluetooth being turned off and on, until <see cref="Stop"/>.</summary>
    public void Start();
    public void Stop();

    /// <summary>False if nobody is listening.</summary>
    public bool Send(PoseFrame frame);
}

/// <summary>A camera that turns pictures into poses. Pictures never leave it.</summary>
public interface IPoseCamera
{
    /// <summary>Asked for every camera picture, with its time in milliseconds. False skips it.</summary>
    public Func<long, bool>? WantsFrame { get; set; }

    /// <summary>Raised for each picture that was looked at, with null if nobody was in it. Arrives on any thread.</summary>
    public event Action<PoseFrame?>? Looked;

    /// <summary>Loads the pose model, which takes longer than starting the camera, so it stays loaded while the camera is off.</summary>
    public void Load();
    public void Unload();
    public void TurnOn();
    public void TurnOff();
}

public readonly record struct BatteryReading(int Percent, double Celsius);

public interface IBatteryReader
{
    public BatteryReading Read();
}
