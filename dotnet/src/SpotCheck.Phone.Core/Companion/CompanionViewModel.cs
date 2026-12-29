using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using SpotCheck.Phone.Core.Camera;

namespace SpotCheck.Phone.Core.Companion;

/// <summary>The companion screen's text. Create it on the UI thread, because updates are sent back there.</summary>
public sealed partial class CompanionViewModel : ObservableObject
{
    private readonly CompanionSession _session;
    private readonly IBatteryReader _battery;
    private readonly SynchronizationContext? _ui = SynchronizationContext.Current;

    public CompanionViewModel(CompanionSession session, IBatteryReader battery)
    {
        this._session = session;
        this._battery = battery;
        session.Changed += () =>
        {
            if (this._ui is null)
            {
                this.Refresh();
            }
            else
            {
                this._ui.Post(_ => this.Refresh(), null);
            }
        };
        this.Refresh();
        this.ReadBattery();
    }

    [ObservableProperty]
    public partial string LinkText { get; private set; } = "";

    [ObservableProperty]
    public partial bool IsConnected { get; private set; }

    [ObservableProperty]
    public partial string CameraText { get; private set; } = "";

    [ObservableProperty]
    public partial string TrackingText { get; private set; } = "";

    [ObservableProperty]
    public partial string UploadText { get; private set; } = "";

    [ObservableProperty]
    public partial string BatteryText { get; private set; } = "";

    /// <summary>The camera or Bluetooth permission was refused, so nothing can work yet.</summary>
    [ObservableProperty]
    public partial bool NeedsPermission { get; private set; }

    public void OnPermissionsAnswered(bool areGranted)
    {
        this.NeedsPermission = !areGranted;
        if (areGranted)
        {
            this._session.Start();
        }
    }

    public void ReadBattery()
    {
        BatteryReading battery = this._battery.Read();
        this.BatteryText = string.Create(CultureInfo.InvariantCulture, $"Battery: {battery.Percent}% · {battery.Celsius:F1}°C");
    }

    private void Refresh()
    {
        CompanionStatus now = this._session.Status;
        this.IsConnected = now.Link == LinkState.Connected;
        this.LinkText = now.Link switch
        {
            LinkState.Connected => "Bluetooth: Connected",
            LinkState.ReadyToPair => "Bluetooth: Ready to pair",
            LinkState.BluetoothOff => "Bluetooth is off. Turn it on to connect.",
            _ => "Bluetooth: Starting…",
        };
        this.CameraText = now switch
        {
            { Mode: SensorMode.Active } => $"Camera: On · {now.Fps} fps",
            { Mode: SensorMode.Aligning } => $"Camera: Aligning · {now.Fps} fps",
            { IsCameraOn: true } => "Camera: Turning off soon",
            _ => "Camera: Off until the next set",
        };
        this.TrackingText = now switch
        {
            { Mode: SensorMode.Idle } => "Tracking: Standby",
            { Body: BodyView.Full } => "Tracking: Full body in view",
            { Body: BodyView.Partial } => "Tracking: Step back, need shoulders to ankles",
            _ => "Tracking: No one in view",
        };
        this.UploadText = string.Create(CultureInfo.InvariantCulture, $"Upload: {now.BytesPerSecond / 1024.0:F1} KB/s");
    }
}
