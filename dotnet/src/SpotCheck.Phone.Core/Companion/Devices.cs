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

public readonly record struct BatteryReading(int Percent, double Celsius);

public interface IBatteryReader
{
    public BatteryReading Read();
}
