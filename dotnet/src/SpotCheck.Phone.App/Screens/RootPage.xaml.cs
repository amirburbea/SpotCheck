using System.ComponentModel;
using SpotCheck.Phone.App.Companion;
using SpotCheck.Phone.Core.Screens;
using SpotCheck.Phone.Core.Settings;

namespace SpotCheck.Phone.App.Screens;

public partial class RootPage : ContentPage
{
    private readonly AppViewModel _app;
    private readonly IServiceProvider _services;
    private (Screen Screen, WebRoute? Page, ThemeChoice? Theme)? _shown;

    public RootPage(AppViewModel app, IServiceProvider services)
    {
        this.InitializeComponent();
        this.BindingContext = this._app = app;
        this._services = services;
        this.Loaded += this.OnLoaded;
        this.Menu.Closed += this.ShowScreen;
        this.Unloaded += (_, _) => app.PropertyChanged -= this.OnAppChanged;
    }

    protected override bool OnBackButtonPressed() => this._app.GoBack() || base.OnBackButtonPressed();

    private async void OnLoaded(object? sender, EventArgs e)
    {
        this._app.PropertyChanged += this.OnAppChanged;
        DeviceDisplay.Current.KeepScreenOn = true;
        this.ShowScreen();
        this.MatchSystemBars();
        await this._app.OnShownAsync();
    }

    private void OnAppChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(AppViewModel.Screen) or nameof(AppViewModel.Page) or nameof(AppViewModel.Theme))
        {
            this.ShowScreen();
            // After the app has switched to the new theme.
            this.Dispatcher.Dispatch(this.MatchSystemBars);
        }
    }

    private void ShowScreen()
    {
        // A web page is loaded again for another address or theme.
        bool isWebPage = this._app.Screen == Screen.WebPage;
        (Screen, WebRoute?, ThemeChoice?) next = (this._app.Screen, isWebPage ? this._app.Page : null, isWebPage ? this._app.Theme : null);
        if (next == this._shown || (isWebPage && this._app.Page is null))
        {
            return;
        }
        // Building a screen would freeze the menu halfway, so it waits until the menu is gone.
        if (this.Menu.IsVisible && (next.Item1, next.Item2) != (this._shown?.Screen, this._shown?.Page))
        {
            return;
        }
        this._shown = next;
        View? previous = this.Host.Content;
        this.Host.Content = this._app.Screen switch
        {
            Screen.ModePicker => this._services.GetRequiredService<ModePickerView>(),
            Screen.BrainSetup => this._services.GetRequiredService<BrainSetupView>(),
            Screen.SignIn => this._services.GetRequiredService<SignInView>(),
            Screen.Lobby => this._services.GetRequiredService<LobbyView>(),
            Screen.WebPage => this._services.GetRequiredService<WebPageView>(),
            _ => this._services.GetRequiredService<CompanionView>(),
        };
        previous?.DisconnectHandlers();
        if (this._app.Screen == Screen.Companion)
        {
            this.BackgroundColor = Colors.Black;
        }
        else
        {
            this.ClearValue(BackgroundColorProperty);
        }
    }

    private void MatchSystemBars() => SystemBars.Match(this._app.Screen == Screen.Companion);
}
