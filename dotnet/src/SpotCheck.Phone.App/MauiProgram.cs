using Android.Views;
using Microsoft.Maui.Handlers;
using SpotCheck.Phone.App.Companion;
using SpotCheck.Phone.App.Screens;
using SpotCheck.Phone.Core.Account;
using SpotCheck.Phone.Core.Brain;
using SpotCheck.Phone.Core.Companion;
using SpotCheck.Phone.Core.Screens;
using SpotCheck.Phone.Core.Settings;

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
            .AddSingleton<IPoseCamera, AndroidPoseCamera>()
            .AddSingleton<IBatteryReader, AndroidBatteryReader>()
            .AddSingleton<DeviceSettings>()
            .AddSingleton<BrainApi>()
            .AddSingleton<SignInSession>()
            .AddSingleton<CompanionSession>()
            .AddSingleton<CompanionViewModel>()
            .AddSingleton<BrainSetupViewModel>()
            .AddSingleton<SignInViewModel>()
            .AddSingleton<LobbyViewModel>()
            .AddSingleton<AppViewModel>()
            .AddTransient<RootPage>()
            .AddTransient<ModePickerView>()
            .AddTransient<BrainSetupView>()
            .AddTransient<SignInView>()
            .AddTransient<LobbyView>()
            .AddTransient<WebPageView>()
            .AddTransient<CompanionView>();
        return builder.Build();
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
