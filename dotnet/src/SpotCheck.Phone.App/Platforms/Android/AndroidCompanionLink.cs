using System.Security.Cryptography;
using Android.Bluetooth;
using Android.Bluetooth.LE;
using Android.Content;
using Android.OS;
using Android.Util;
using Java.Util;
using SpotCheck.Phone.Core.Companion;
using SpotCheck.Protocol;

namespace SpotCheck.Phone.App;

/// <summary>
/// The companion's Bluetooth server: it advertises, streams poses in single 310-byte notifications and answers clock pings.
/// Between <see cref="Start"/> and <see cref="Stop"/> it comes back by itself whenever Bluetooth does.
/// </summary>
internal sealed class AndroidCompanionLink : ICompanionLink
{
    private const string Tag = "SpotCheckBle";
    private const long RetryDelayMs = 2_000, WatchdogCheckMs = 5_000, MainPhoneSilenceMs = 25_000, IdLifetimeMs = 12 * 60 * 60_000;
    private static readonly UUID ServiceId = UUID.FromString(CompanionService.ServiceId)!;
    private static readonly UUID PoseFrameId = UUID.FromString(CompanionService.PoseFrameId)!;
    private static readonly UUID SensorControlId = UUID.FromString(CompanionService.SensorControlId)!;
    private static readonly UUID ClockSyncId = UUID.FromString(CompanionService.ClockSyncId)!;
    private static readonly UUID NotifySwitchId = UUID.FromString("00002902-0000-1000-8000-00805f9b34fb")!;

    private readonly Context _context = Platform.AppContext;
    private readonly BluetoothManager _bluetooth;
    private readonly Handler _timer = new(Looper.MainLooper!);
    private readonly Lock _gate = new();
    private readonly ServerEvents _serverEvents;
    private readonly AdvertiseEvents _advertiseEvents;
    private readonly Java.Lang.Runnable _retry;
    private readonly Java.Lang.Runnable _watchdog;
    private readonly byte[] _frameBytes = new byte[PoseFrame.FrameSizeWithWorld];
    private BluetoothGattServer? _server;
    private BluetoothLeAdvertiser? _advertiser;
    private BluetoothGattCharacteristic? _poses;
    private BluetoothGattCharacteristic? _clock;
    private BluetoothDevice? _mainPhone;
    private bool _isWanted;
    private bool _wantsPoses;
    private long _lastHeardMs;
    private long _rateStartMs;
    private int _rateBytes;

    public AndroidCompanionLink()
    {
        this._bluetooth = (BluetoothManager)this._context.GetSystemService(Context.BluetoothService)!;
        this._serverEvents = new ServerEvents(this);
        this._advertiseEvents = new AdvertiseEvents(this);
        this._retry = new Java.Lang.Runnable(this.Retry);
        this._watchdog = new Java.Lang.Runnable(this.CheckMainPhoneIsThere);
        new BluetoothSwitch(this.OnBluetoothSwitched).Listen(this._context);
    }

    public event Action? Changed;
    public event Action<SensorControl>? ControlReceived;

    public LinkState State { get; private set; }
    public int BytesPerSecond { get; private set; }

    public void Start()
    {
        lock (this._gate)
        {
            this._isWanted = true;
            this.OpenServer();
        }

        this.Changed?.Invoke();
    }

    public void Stop()
    {
        lock (this._gate)
        {
            this._isWanted = false;
            this.CloseServer();
            this.State = LinkState.Starting;
        }

        this.Changed?.Invoke();
    }

    public bool Send(PoseFrame frame)
    {
        bool hasNewRate = false;
        lock (this._gate)
        {
            if (this._mainPhone is not { } mainPhone || !this._wantsPoses || this._server is not { } server || this._poses is not { } poses)
            {
                return false;
            }

            int size = PoseFrame.EncodeFrame(frame, this._frameBytes);
            if (server.NotifyCharacteristicChanged(mainPhone, poses, false, this._frameBytes[..size]) != (int)CurrentBluetoothStatusCodes.Success)
            {
                return false;
            }

            this._rateBytes += size;
            long now = SystemClock.ElapsedRealtime(), elapsed = now - this._rateStartMs;
            if (elapsed >= 1_000)
            {
                this.BytesPerSecond = (int)(this._rateBytes * 1_000L / elapsed);
                this._rateBytes = 0;
                this._rateStartMs = now;
                hasNewRate = true;
            }
        }

        if (hasNewRate)
        {
            this.Changed?.Invoke();
        }

        return true;
    }

    private void OnBluetoothSwitched(bool isOn)
    {
        lock (this._gate)
        {
            if (!this._isWanted)
            {
                return;
            }

            this.CloseServer();
            this.State = LinkState.BluetoothOff;
            if (isOn)
            {
                this.OpenServer();
            }
        }

        this.Changed?.Invoke();
    }

    private void OpenServer()
    {
        if (this._server is not null)
        {
            return;
        }

        if (this._bluetooth.Adapter?.IsEnabled != true)
        {
            this.State = LinkState.BluetoothOff;
            return;
        }

        this.State = LinkState.Starting;
        this._server = this._bluetooth.OpenGattServer(this._context, this._serverEvents);
        if (this._server is null)
        {
            this.RetryLater();
            return;
        }

        this._poses = new BluetoothGattCharacteristic(PoseFrameId, GattProperty.Notify, 0);
        this._poses.AddDescriptor(NotifySwitch());
        this._clock = new BluetoothGattCharacteristic(ClockSyncId, GattProperty.Write | GattProperty.Notify, GattPermission.Write);
        this._clock.AddDescriptor(NotifySwitch());
        BluetoothGattService service = new(ServiceId, GattServiceType.Primary);
        service.AddCharacteristic(this._poses);
        service.AddCharacteristic(new BluetoothGattCharacteristic(SensorControlId, GattProperty.Write | GattProperty.WriteNoResponse, GattPermission.Write));
        service.AddCharacteristic(this._clock);
        this._server.AddService(service);
        this.Advertise();
    }

    private static BluetoothGattDescriptor NotifySwitch() =>
        new(NotifySwitchId, GattDescriptorPermission.Read | GattDescriptorPermission.Write);

    private void CloseServer()
    {
        this._timer.RemoveCallbacks(this._retry);
        this._timer.RemoveCallbacks(this._watchdog);
        this.StopAdvertising();
        // Ending the link first tells the main phone at once, instead of leaving it to notice.
        if (this._mainPhone is { } mainPhone)
        {
            this._server?.CancelConnection(mainPhone);
        }

        this._server?.Close();
        this._server = null;
        this.ForgetMainPhone();
    }

    private void Advertise()
    {
        this._advertiser = this._bluetooth.Adapter?.BluetoothLeAdvertiser;
        AdvertiseSettings settings = new AdvertiseSettings.Builder()
            .SetAdvertiseMode(AdvertiseMode.LowLatency)!
            .SetConnectable(true)!
            .SetTimeout(0)!
            .SetTxPowerLevel(AdvertiseTx.PowerMedium)!
            .Build()!;
        AdvertiseData data = new AdvertiseData.Builder()
            .SetIncludeDeviceName(false)!
            .AddServiceUuid(new ParcelUuid(ServiceId))!
            .AddManufacturerData(CompanionService.CompanionIdManufacturer, this.CompanionId())!
            .Build()!;
        // The name goes in the second advert, because the first one is full.
        AdvertiseData scanResponse = new AdvertiseData.Builder().SetIncludeDeviceName(true)!.Build()!;
        try
        {
            this._advertiser?.StartAdvertising(settings, data, scanResponse, this._advertiseEvents);
        }
        catch (Java.Lang.Exception e)
        {
            Log.Warn(Tag, $"Could not advertise: {e.Message}");
            this.RetryLater();
        }
    }

    private void StopAdvertising()
    {
        try
        {
            this._advertiser?.StopAdvertising(this._advertiseEvents);
        }
        catch (Java.Lang.Exception)
        {
            // Bluetooth is already off.
        }

        this._advertiser = null;
    }

    /// <summary>Random, and replaced after half a day, so it survives a restart during a workout but can't track the phone.</summary>
    private byte[] CompanionId()
    {
        ISharedPreferences saved = this._context.GetSharedPreferences("spotcheck_ble", FileCreationMode.Private)!;
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), age = now - saved.GetLong("companion_id_at", 0);
        if (saved.GetString("companion_id", null) is { } known && age is >= 0 and < IdLifetimeMs)
        {
            return Convert.FromHexString(known);
        }

        byte[] fresh = RandomNumberGenerator.GetBytes(CompanionService.CompanionIdBytes);
        saved.Edit()!.PutString("companion_id", Convert.ToHexString(fresh))!.PutLong("companion_id_at", now)!.Apply();
        return fresh;
    }

    /// <summary>Bluetooth can refuse for a moment, for example right after it is turned on.</summary>
    private void RetryLater()
    {
        this.State = LinkState.Starting;
        this._timer.RemoveCallbacks(this._retry);
        this._timer.PostDelayed(this._retry, RetryDelayMs);
    }

    private void Retry()
    {
        lock (this._gate)
        {
            if (!this._isWanted || this._mainPhone is not null)
            {
                return;
            }

            this.CloseServer();
            this.OpenServer();
        }

        this.Changed?.Invoke();
    }

    private void OnAdvertising(AdvertiseFailure? failure)
    {
        lock (this._gate)
        {
            if (!this._isWanted || this._server is null || this._mainPhone is not null)
            {
                return;
            }

            if (failure is null or AdvertiseFailure.AlreadyStarted)
            {
                this.State = LinkState.ReadyToPair;
            }
            else
            {
                Log.Warn(Tag, $"Advertising failed: {failure}; retrying");
                this.RetryLater();
            }
        }

        this.Changed?.Invoke();
    }

    private void OnConnection(BluetoothDevice device, bool isConnected)
    {
        lock (this._gate)
        {
            if (this._server is null)
            {
                return;
            }

            if (isConnected)
            {
                Log.Info(Tag, "Main phone connected");
                this._mainPhone = device;
                this._lastHeardMs = SystemClock.ElapsedRealtime();
                this.State = LinkState.Connected;
                this._timer.RemoveCallbacks(this._watchdog);
                this._timer.PostDelayed(this._watchdog, WatchdogCheckMs);
            }
            else if (this._mainPhone?.Address == device.Address)
            {
                Log.Info(Tag, "Main phone disconnected");
                this.BeFoundAgain();
            }
        }

        this.Changed?.Invoke();
    }

    /// <summary>Android doesn't always report a lost link.</summary>
    private void CheckMainPhoneIsThere()
    {
        lock (this._gate)
        {
            if (this._mainPhone is not { } mainPhone)
            {
                return;
            }

            long silenceMs = SystemClock.ElapsedRealtime() - this._lastHeardMs;
            if (silenceMs <= MainPhoneSilenceMs)
            {
                this._timer.PostDelayed(this._watchdog, WatchdogCheckMs);
                return;
            }

            Log.Warn(Tag, $"Main phone silent for {silenceMs} ms; letting go");
            this._server?.CancelConnection(mainPhone);
            this.BeFoundAgain();
        }

        this.Changed?.Invoke();
    }

    private void BeFoundAgain()
    {
        this._timer.RemoveCallbacks(this._watchdog);
        this.ForgetMainPhone();
        // Some phones stop advertising once connected, so start again.
        this.State = LinkState.Starting;
        this.StopAdvertising();
        this.Advertise();
    }

    private void ForgetMainPhone()
    {
        this._mainPhone = null;
        this._wantsPoses = false;
        this.BytesPerSecond = 0;
        this._rateBytes = 0;
    }

    private void OnWrite(BluetoothDevice device, UUID? target, byte[] value)
    {
        SensorControl? control = null;
        lock (this._gate)
        {
            this._lastHeardMs = SystemClock.ElapsedRealtime();
            if (SensorControlId.Equals(target))
            {
                control = SensorControl.Decode(value);
            }
            else if (ClockSyncId.Equals(target) && this._clock is { } clock
                && CompanionService.AnswerClockPing(value, this._lastHeardMs) is { } pong)
            {
                this._server?.NotifyCharacteristicChanged(device, clock, false, pong);
            }
        }

        if (control is { } asked)
        {
            Log.Info(Tag, $"Main phone asks for {asked.Mode} at {asked.TargetFps} fps");
            this.ControlReceived?.Invoke(asked);
        }
    }

    private void OnNotifySwitch(UUID? target, byte[] value)
    {
        lock (this._gate)
        {
            this._lastHeardMs = SystemClock.ElapsedRealtime();
            if (PoseFrameId.Equals(target))
            {
                this._wantsPoses = value is [1, 0];
            }
        }
    }

    private void Reply(BluetoothDevice device, int requestId)
    {
        lock (this._gate)
        {
            this._server?.SendResponse(device, requestId, GattStatus.Success, 0, null!);
        }
    }

    private sealed class AdvertiseEvents(AndroidCompanionLink link) : AdvertiseCallback
    {
        public override void OnStartSuccess(AdvertiseSettings? settingsInEffect) => link.OnAdvertising(null);
        public override void OnStartFailure(AdvertiseFailure errorCode) => link.OnAdvertising(errorCode);
    }

    private sealed class ServerEvents(AndroidCompanionLink link) : BluetoothGattServerCallback
    {
        public override void OnConnectionStateChange(BluetoothDevice? device, ProfileState status, ProfileState newState)
        {
            if (device is not null && newState is ProfileState.Connected or ProfileState.Disconnected)
            {
                link.OnConnection(device, newState == ProfileState.Connected);
            }
        }

        public override void OnDescriptorWriteRequest(BluetoothDevice? device, int requestId, BluetoothGattDescriptor? descriptor, bool preparedWrite, bool responseNeeded, int offset, byte[]? value)
        {
            link.OnNotifySwitch(descriptor?.Characteristic?.Uuid, value ?? []);
            if (responseNeeded && device is not null)
            {
                link.Reply(device, requestId);
            }
        }

        public override void OnCharacteristicWriteRequest(BluetoothDevice? device, int requestId, BluetoothGattCharacteristic? characteristic, bool preparedWrite, bool responseNeeded, int offset, byte[]? value)
        {
            if (device is null)
            {
                return;
            }

            link.OnWrite(device, characteristic?.Uuid, value ?? []);
            if (responseNeeded)
            {
                link.Reply(device, requestId);
            }
        }
    }
}
