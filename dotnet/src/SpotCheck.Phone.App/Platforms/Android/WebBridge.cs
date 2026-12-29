using System.Text.Json;
using Android.Webkit;
using AndroidX.WebKit;
using Microsoft.Maui.Handlers;
using SpotCheck.Phone.App.Screens;
using SpotCheck.Phone.Core.Brain;
using AWebView = Android.Webkit.WebView;
using WebView = Microsoft.Maui.Controls.WebView;

namespace SpotCheck.Phone.App;

/// <summary>Lets the Brain's own web pages ask the app who is signed in. Android checks the page's address, not us.</summary>
internal static class WebBridge
{
    private const string Name = "spotcheckHost";

    public static void Attach(WebView web, BrainAddress brain, Func<Task<WebSignIn>> getSignIn)
    {
        if (PlatformView(web) is not { } view)
        {
            return;
        }
        view.Settings.JavaScriptEnabled = true;
        view.Settings.DomStorageEnabled = true;
        if (WebViewFeature.IsFeatureSupported(WebViewFeature.WebMessageListener))
        {
            WebViewCompat.AddWebMessageListener(view, Name, [brain.Origin], new Host(getSignIn));
        }
    }

    public static void Reload(WebView web)
    {
        PlatformView(web)?.ClearCache(true);
        web.Reload();
    }

    private static AWebView? PlatformView(WebView web) => (web.Handler as IWebViewHandler)?.PlatformView;

    private sealed class Host(Func<Task<WebSignIn>> getSignIn) : Java.Lang.Object, WebViewCompat.IWebMessageListener
    {
        public async void OnPostMessage(AWebView? view, WebMessageCompat? message, Android.Net.Uri? sourceOrigin, bool isMainFrame, JavaScriptReplyProxy? reply)
        {
            if (!isMainFrame || reply is null || !IsTokenRequest(message?.Data))
            {
                return;
            }
            Dictionary<string, string> answer = new() { ["type"] = "token" };
            try
            {
                WebSignIn signIn = await getSignIn();
                answer["accessToken"] = signIn.AccessToken;
                answer["oidcIdentity"] = signIn.Identity;
                answer["colorScheme"] = signIn.ColorScheme;
            }
            catch (Exception e)
            {
                answer["error"] = e.Message;
            }
            reply.PostMessage(JsonSerializer.Serialize(answer));
        }

        private static bool IsTokenRequest(string? data)
        {
            try
            {
                using JsonDocument json = JsonDocument.Parse(data ?? "null");
                return json.RootElement.ValueKind == JsonValueKind.Object && json.RootElement.TryGetProperty("type", out JsonElement type) && type.ValueKind == JsonValueKind.String && type.GetString() == "getToken";
            }
            catch (JsonException)
            {
                return false;
            }
        }
    }
}
