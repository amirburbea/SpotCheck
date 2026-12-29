using SpotCheck.Phone.App.Companion;
using SpotCheck.Phone.Core.Companion;

namespace SpotCheck.Phone.App;

public static class MauiProgram
{
    public static MauiApp CreateMauiApp()
    {
        MauiAppBuilder builder = MauiApp.CreateBuilder();
        builder.UseMauiApp<App>().ConfigureFonts(fonts => fonts.AddFont("montserrat.ttf", "Montserrat"));

        // One of each for the whole app, so nothing restarts when Android rebuilds the screen.
        builder.Services
            .AddSingleton(TimeProvider.System)
            .AddSingleton<ICompanionLink, AndroidCompanionLink>()
            .AddSingleton<IPoseCamera, AndroidPoseCamera>()
            .AddSingleton<IBatteryReader, AndroidBatteryReader>()
            .AddSingleton<CompanionSession>()
            .AddSingleton<CompanionViewModel>()
            .AddTransient<CompanionPage>();
        return builder.Build();
    }
}
