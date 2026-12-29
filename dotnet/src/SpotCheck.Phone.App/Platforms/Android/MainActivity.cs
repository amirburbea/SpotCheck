using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using Android.Runtime;
using Android.Views;
using AndroidX.Activity;
using SpotCheck.Phone.Core.Companion;
using SpotCheck.Phone.Core.Screens;

namespace SpotCheck.Phone.App;

[Activity(Theme = "@style/Maui.SplashTheme", MainLauncher = true, Exported = true, LaunchMode = LaunchMode.SingleTop,
    ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.ScreenLayout
        | ConfigChanges.SmallestScreenSize | ConfigChanges.Density | ConfigChanges.UiMode | ConfigChanges.Keyboard | ConfigChanges.KeyboardHidden)]
public class MainActivity : MauiAppCompatActivity
{
    protected override void OnCreate(Bundle? savedInstanceState)
    {
        // Android 15 and later always draw behind the status bar. This makes 13 and 14 do the same, so there is one layout to get right.
        EdgeToEdge.Enable(this);
        base.OnCreate(savedInstanceState);
    }

    /// <summary>A Bluetooth camera remote presses the volume button.</summary>
    public override bool OnKeyDown(Keycode keyCode, KeyEvent? e)
    {
        bool isRemote = keyCode is Keycode.VolumeUp or Keycode.VolumeDown or Keycode.Camera;
        return (isRemote && IPlatformApplication.Current?.Services.GetService<AppViewModel>()?.PressRemote() == true) || base.OnKeyDown(keyCode, e);
    }

    protected override void OnDestroy()
    {
        // Android also destroys the screen just to rebuild it, and that must not drop the Bluetooth link.
        if (this.IsFinishing)
        {
            IPlatformApplication.Current?.Services.GetService<CompanionSession>()?.Stop();
            IPlatformApplication.Current?.Services.GetService<AppViewModel>()?.Close();
        }
        base.OnDestroy();
    }
}

/// <summary>Where the browser returns after signing in. The address comes from the project file, because it isn't in git.</summary>
[Activity(NoHistory = true, LaunchMode = LaunchMode.SingleTop, Exported = true)]
[IntentFilter([Intent.ActionView], Categories = [Intent.CategoryDefault, Intent.CategoryBrowsable], DataScheme = "${signInScheme}")]
public class SignInReturnActivity : WebAuthenticatorCallbackActivity;

[Application]
public class MainApplication(IntPtr handle, JniHandleOwnership ownership) : MauiApplication(handle, ownership)
{
    protected override MauiApp CreateMauiApp() => MauiProgram.CreateMauiApp();
}
