using SpotCheck.Phone.App.Screens;
using SpotCheck.Phone.Core.Screens;
using SpotCheck.Phone.Core.Settings;

namespace SpotCheck.Phone.App;

public partial class App : Application
{
    private readonly IServiceProvider _services;

    public App(IServiceProvider services)
    {
        this.InitializeComponent();
        this._services = services;
    }

    protected override Window CreateWindow(IActivationState? activationState)
    {
        AppViewModel app = this._services.GetRequiredService<AppViewModel>();
        app.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(AppViewModel.Theme))
            {
                this.Apply(app.Theme);
            }
        };
        this.Apply(app.Theme);
        Window window = new(this._services.GetRequiredService<RootPage>());
        window.Resumed += async (_, _) => await app.OnShownAsync();
        window.Stopped += (_, _) => app.OnHidden();
        return window;
    }

    private void Apply(ThemeChoice theme) => this.UserAppTheme = theme switch
    {
        ThemeChoice.Light => AppTheme.Light,
        ThemeChoice.Dark => AppTheme.Dark,
        _ => AppTheme.Unspecified,
    };
}
