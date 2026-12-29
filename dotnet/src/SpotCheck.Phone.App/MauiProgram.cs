using Android.Views;
using Microsoft.Maui.Handlers;
using SpotCheck.Phone.App.Companion;
using SpotCheck.Phone.App.Screens;
using SpotCheck.Phone.App.Workout;
using SpotCheck.Phone.Core.Account;
using SpotCheck.Phone.Core.Brain;
using SpotCheck.Phone.Core.Companion;
using SpotCheck.Phone.Core.Screens;
using SpotCheck.Phone.Core.Settings;
using SpotCheck.Phone.Core.Workout;

namespace SpotCheck.Phone.App;

public static class MauiProgram
{
    private const string HeadingFont = "Montserrat";

    public static MauiApp CreateMauiApp()
    {
        MauiAppBuilder builder = MauiApp.CreateBuilder();
        builder.UseMauiApp<App>().ConfigureFonts(fonts => fonts.AddFont("montserrat.ttf", HeadingFont));
        ThickenHeadings();
        AlignMenuItems();
        // One of each for the whole app, so nothing restarts when Android rebuilds the screen.
        builder.Services
            .AddSingleton(TimeProvider.System)
            .AddSingleton(new HttpClient { Timeout = TimeSpan.FromSeconds(10) })
            .AddSingleton<IKeyValueStore, AndroidKeyValueStore>()
            .AddSingleton<ISignInBrowser, AndroidSignInBrowser>()
            .AddSingleton<ITokenVault, AndroidTokenVault>()
            .AddSingleton<ILocalNetworkAccess, AndroidLocalNetworkAccess>()
            .AddSingleton<DialogViewModel>()
            .AddSingleton<IDialogs>(s => s.GetRequiredService<DialogViewModel>())
            .AddSingleton<IWebData, AndroidWebData>()
            .AddSingleton<ICompanionLink, AndroidCompanionLink>()
            .AddSingleton<ICameraAccess, AndroidCameraAccess>()
            .AddSingleton<ICueSpeaker, AndroidCueSpeaker>()
            .AddSingleton<IBatteryReader, AndroidBatteryReader>()
            .AddSingleton<DeviceSettings>()
            .AddSingleton<BrainApi>()
            .AddSingleton<SignInSession>()
            .AddSingleton<IBrainConnection>(s => new BrainConnection(DeviceInfo.Current.Model, s.GetRequiredService<SignInSession>().GetAccessTokenAsync))
            .AddSingleton(s => new CompanionSession(s.GetRequiredService<ICompanionLink>(), new AndroidPoseCamera(PoseCameraSetup.Companion), s.GetRequiredService<TimeProvider>()))
            .AddSingleton(s => new WorkoutCamera(new AndroidPoseCamera(PoseCameraSetup.MainPhone), s.GetRequiredService<TimeProvider>()))
            .AddSingleton<CompanionViewModel>()
            .AddSingleton<BrainSetupViewModel>()
            .AddSingleton<SignInViewModel>()
            .AddSingleton<LobbyViewModel>()
            .AddSingleton<WorkoutViewModel>()
            .AddSingleton<AppViewModel>()
            .AddTransient<RootPage>()
            .AddTransient<ModePickerView>()
            .AddTransient<BrainSetupView>()
            .AddTransient<SignInView>()
            .AddTransient<LobbyView>()
            .AddTransient<UpNextView>()
            .AddTransient<AlignmentView>()
            .AddTransient<LiveSetView>()
            .AddTransient<RestView>()
            .AddTransient<WebPageView>()
            .AddTransient<CompanionView>();
        MauiApp app = builder.Build();
        IBrainConnection brain = app.Services.GetRequiredService<IBrainConnection>();
        Connectivity.Current.ConnectivityChanged += (_, e) =>
        {
            if (e.NetworkAccess != NetworkAccess.None)
            {
                brain.RetryNow();
            }
        };
        return app;
    }

    /// <summary>Montserrat's file holds every weight and starts at the thinnest, and MAUI can't pick another.</summary>
    private static void ThickenHeadings() => LabelHandler.Mapper.AppendToMapping(nameof(ITextStyle.Font), (handler, label) =>
    {
        if (label.Font.Family == HeadingFont)
        {
            handler.PlatformView.SetFontVariationSettings("'wght' 600");
        }
    });

    private static void AlignMenuItems() => ButtonHandler.Mapper.AppendToMapping(nameof(MenuItemButton), (handler, button) =>
    {
        if (button is MenuItemButton)
        {
            handler.PlatformView.Gravity = GravityFlags.Start | GravityFlags.CenterVertical;
        }
    });
}
