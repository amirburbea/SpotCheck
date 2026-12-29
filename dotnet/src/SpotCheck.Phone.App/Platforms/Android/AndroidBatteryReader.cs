using Android.Content;
using Android.OS;
using SpotCheck.Phone.Core.Companion;

namespace SpotCheck.Phone.App;

/// <summary>MAUI's own battery API doesn't report the temperature.</summary>
internal sealed class AndroidBatteryReader : IBatteryReader
{
    public BatteryReading Read()
    {
        using IntentFilter filter = new(Intent.ActionBatteryChanged);
        using Intent? battery = Platform.AppContext.RegisterReceiver(null, filter);
        int level = battery?.GetIntExtra(BatteryManager.ExtraLevel, 0) ?? 0;
        int scale = Math.Max(1, battery?.GetIntExtra(BatteryManager.ExtraScale, 100) ?? 100);
        return new(level * 100 / scale, (battery?.GetIntExtra(BatteryManager.ExtraTemperature, 0) ?? 0) / 10.0);
    }
}
