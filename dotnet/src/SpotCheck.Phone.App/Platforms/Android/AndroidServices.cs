using Android;
using Android.Content.PM;
using Android.Webkit;
using AndroidX.Core.Content;
using AndroidX.Core.View;
using SpotCheck.Phone.Core.Account;
using SpotCheck.Phone.Core.Screens;
using SpotCheck.Phone.Core.Settings;
using SpotCheck.Phone.Core.Workout;

namespace SpotCheck.Phone.App;

internal sealed class AndroidKeyValueStore : IKeyValueStore
{
    public string? Read(string key) => Preferences.Default.Get<string?>(key, null);

    public void Write(string key, string? value)
    {
        if (value is null)
        {
            Preferences.Default.Remove(key);
        }
        else
        {
            Preferences.Default.Set(key, value);
        }
    }
}

internal sealed class AndroidSignInBrowser : ISignInBrowser
{
    public Task<IReadOnlyDictionary<string, string>?> SignInAsync(Uri start, Uri returnTo) => MainThread.InvokeOnMainThreadAsync(async () =>
    {
        try
        {
            WebAuthenticatorResult result = await WebAuthenticator.Default.AuthenticateAsync(new WebAuthenticatorOptions { Url = start, CallbackUrl = returnTo });
            return (IReadOnlyDictionary<string, string>?)result.Properties;
        }
        catch (TaskCanceledException)
        {
            return null;
        }
    });
}

internal sealed class AndroidLocalNetworkAccess : ILocalNetworkAccess
{
    private const int FirstVersionThatAsks = 37;

    public async Task<bool> RequestAsync() =>
        !OperatingSystem.IsAndroidVersionAtLeast(FirstVersionThatAsks) || await Permissions.RequestAsync<LocalNetwork>().ConfigureAwait(false) == PermissionStatus.Granted;

    private sealed class LocalNetwork : Permissions.BasePlatformPermission
    {
        public override (string androidPermission, bool isRuntime)[] RequiredPermissions => [("android.permission.ACCESS_LOCAL_NETWORK", true)];
    }
}

internal sealed class AndroidCameraAccess : ICameraAccess
{
    public bool IsAllowed => ContextCompat.CheckSelfPermission(Platform.AppContext, Manifest.Permission.Camera) == Permission.Granted;
    public async Task<bool> RequestAsync() => await Permissions.RequestAsync<Permissions.Camera>().ConfigureAwait(false) == PermissionStatus.Granted;
    public void OpenSettings() => AppInfo.Current.ShowSettingsUI();
}

internal sealed class AndroidWebData : IWebData
{
    public void Clear()
    {
        WebStorage.Instance?.DeleteAllData();
        CookieManager.Instance?.RemoveAllCookies(null);
    }
}

internal static class SystemBars
{
    /// <summary>Keeps the clock and battery readable: dark icons on a light screen, light ones on a dark screen.</summary>
    public static void Match(bool isBlackScreen)
    {
        if (Platform.CurrentActivity?.Window is not { } window || WindowCompat.GetInsetsController(window, window.DecorView) is not { } bars)
        {
            return;
        }
        bool isLight = !isBlackScreen && Application.Current?.RequestedTheme == AppTheme.Light;
        bars.AppearanceLightStatusBars = isLight;
        bars.AppearanceLightNavigationBars = isLight;
    }
}
