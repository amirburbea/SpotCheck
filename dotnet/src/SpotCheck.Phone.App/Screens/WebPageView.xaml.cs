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

    public WebPageView(AppViewModel app, DeviceSettings settings, SignInSession session)
    {
        this.InitializeComponent();
        this.BindingContext = app;
        this.Rows.Add(this._web, 0, 1);
        if (settings.Brain is not { } brain || app.Page is not { } page)
        {
            return;
        }
        // MAUI opens an empty page first, and blocking that one stops the real page too.
        this._web.Navigating += (_, e) => e.Cancel = e.Url != EmptyPage && !brain.Serves(e.Url);
        this._web.HandlerChanged += (_, _) =>
        {
            if (this._web.Handler is not null)
            {
                // Before the page loads, because it asks for the token as it starts.
                WebBridge.Attach(this._web, brain, () => GetSignInAsync(app, session));
                this._web.Source = brain.UrlOf(page.Path);
            }
        };
    }

    private static async Task<WebSignIn> GetSignInAsync(AppViewModel app, SignInSession session) =>
        new(await session.GetAccessTokenAsync(), app.UserName, app.Theme.ToString().ToLowerInvariant());

    private void OnReloadClicked(object? sender, EventArgs e) => WebBridge.Reload(this._web);
}

/// <summary>What a web page gets when it asks who is signed in.</summary>
internal sealed record WebSignIn(string AccessToken, string Identity, string ColorScheme);
