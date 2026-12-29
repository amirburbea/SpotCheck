using Android.App;
using Android.Content.PM;
using Android.Runtime;
using SpotCheck.Phone.Core.Companion;

namespace SpotCheck.Phone.App;

[Activity(Theme = "@style/Maui.SplashTheme", MainLauncher = true, Exported = true, LaunchMode = LaunchMode.SingleTop,
    ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.ScreenLayout
        | ConfigChanges.SmallestScreenSize | ConfigChanges.Density | ConfigChanges.UiMode | ConfigChanges.Keyboard | ConfigChanges.KeyboardHidden)]
public class MainActivity : MauiAppCompatActivity
{
    protected override void OnDestroy()
    {
        // Android also destroys the screen just to rebuild it, and that must not drop the Bluetooth link.
        if (this.IsFinishing)
        {
            IPlatformApplication.Current?.Services.GetService<CompanionSession>()?.Stop();
        }

        base.OnDestroy();
    }
}

[Application]
public class MainApplication(IntPtr handle, JniHandleOwnership ownership) : MauiApplication(handle, ownership)
{
    protected override MauiApp CreateMauiApp() => MauiProgram.CreateMauiApp();
}
