using System.ComponentModel;
using SpotCheck.Phone.Core.Account;
using SpotCheck.Phone.Core.Brain;
using SpotCheck.Phone.Core.Screens;
using SpotCheck.Phone.Core.Settings;

namespace SpotCheck.Phone.App.Screens;

/// <summary>One of the Brain's web pages. It can't leave the Brain's address, and only pages from there get the sign-in token.</summary>
public partial class WebPageView : ContentView
{
    private const string EmptyPage = "about:blank";
    private readonly WebView _web = new();
    private readonly AppViewModel _app;
    private Action<string>? _sendTheme;

    public WebPageView(AppViewModel app, DeviceSettings settings, SignInSession session)
    {
        this.InitializeComponent();
        this.BindingContext = this._app = app;
        this.Rows.Add(this._web, 0, 1);
        if (settings.Brain is not { } brain || app.Page is not { } page)
        {
            return;
        }
        // MAUI opens an empty page first, and blocking that one stops the real page too.
        this._web.Navigating += (_, e) => e.Cancel = e.Url != EmptyPage && !brain.Serves(e.Url);
        this._web.HandlerChanged += (_, _) =>
        {
            app.PropertyChanged -= this.OnAppChanged;
            if (this._web.Handler is not null)
            {
                app.PropertyChanged += this.OnAppChanged;
                // Before the page loads, because it asks for the token as it starts.
                this._sendTheme = WebBridge.Attach(this._web, brain, () => GetSignInAsync(app, session));
                this._web.Source = brain.UrlOf(page.Path);
            }
        };
    }

    private static async Task<WebSignIn> GetSignInAsync(AppViewModel app, SignInSession session) =>
        new(await session.GetAccessTokenAsync(), app.UserName, ColorScheme(app));

    private static string ColorScheme(AppViewModel app) => app.Theme.ToString().ToLowerInvariant();

    /// <summary>Restyles the open page. Loading it again would lose what was typed into it.</summary>
    private void OnAppChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AppViewModel.Theme))
        {
            this._sendTheme?.Invoke(ColorScheme(this._app));
        }
    }

    private void OnReloadClicked(object? sender, EventArgs e) => WebBridge.Reload(this._web);
}

/// <summary>What a web page gets when it asks who is signed in.</summary>
internal sealed record WebSignIn(string AccessToken, string Identity, string ColorScheme);
