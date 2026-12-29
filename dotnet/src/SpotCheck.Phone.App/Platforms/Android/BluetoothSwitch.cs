using Android.Bluetooth;
using Android.Content;

namespace SpotCheck.Phone.App;

/// <summary>Reports when the user (or airplane mode) turns Bluetooth on or off. Calls back on the main thread.</summary>
internal sealed class BluetoothSwitch(Action<bool> onChange) : BroadcastReceiver
{
    /// <summary>These messages come from another app, so this must be exported. Only the system can send them.</summary>
    public void Listen(Context context) =>
        context.RegisterReceiver(this, new IntentFilter(BluetoothAdapter.ActionStateChanged), ReceiverFlags.Exported);

    public override void OnReceive(Context? context, Intent? intent)
    {
        switch ((State)(intent?.GetIntExtra(BluetoothAdapter.ExtraState, 0) ?? 0))
        {
            case State.On:
                onChange(true);
                break;
            case State.TurningOff or State.Off:
                onChange(false);
                break;
        }
    }
}
