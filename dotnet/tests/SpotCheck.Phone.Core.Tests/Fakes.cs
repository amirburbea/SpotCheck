using System.Net;
using System.Text;
using System.Text.Json;
using System.Web;
using SpotCheck.Phone.Core.Account;
using SpotCheck.Phone.Core.Camera;
using SpotCheck.Phone.Core.Companion;
using SpotCheck.Phone.Core.Screens;
using SpotCheck.Phone.Core.Settings;
using SpotCheck.Phone.Core.Workout;
using SpotCheck.Protocol;

namespace SpotCheck.Phone.Core.Tests;

internal sealed class FakeStore : IKeyValueStore
{
    private readonly Dictionary<string, string> _values = [];
    public string? Read(string key) => this._values.GetValueOrDefault(key);

    public void Write(string key, string? value)
    {
        if (value is null)
        {
            this._values.Remove(key);
        }
        else
        {
            this._values[key] = value;
        }
    }
}

internal sealed class FakeVault : ITokenVault
{
    public string? Saved { get; set; }
    public bool HasToken => this.Saved is not null;
    public bool CanAsk { get; set; } = true;
    public bool BacksOut { get; set; }
    public bool IsUnreadable { get; set; }
    public void Replace(string refreshToken) => this.Saved = refreshToken;
    public void Clear() => this.Saved = null;

    public Task<bool> SaveAsync(string refreshToken)
    {
        this.Saved = this.BacksOut ? this.Saved : refreshToken;
        return Task.FromResult(!this.BacksOut);
    }

    public Task<string?> UnlockAsync() =>
        this.IsUnreadable ? throw new SavedSignInLostException() : Task.FromResult(this.BacksOut ? null : this.Saved);
}

/// <summary>Signs in as <see cref="Person"/>, or closes the browser if that is null.</summary>
internal sealed class FakeBrowser : ISignInBrowser
{
    public string? Person { get; set; } = "ann";
    public string? StateOverride { get; set; }
    public Uri? Start { get; private set; }

    public Task<IReadOnlyDictionary<string, string>?> SignInAsync(Uri start, Uri returnTo)
    {
        this.Start = start;
        string state = this.StateOverride ?? HttpUtility.ParseQueryString(start.Query)["state"]!;
        return Task.FromResult<IReadOnlyDictionary<string, string>?>(this.Person is null ? null : new Dictionary<string, string> { ["state"] = state, ["code"] = this.Person });
    }
}

internal sealed class FakeDialogs : IDialogs
{
    public bool Answer { get; set; }
    public List<string> Asked { get; } = [];

    public Task<bool> AskAsync(string title, string text, string yes, string? no = null)
    {
        this.Asked.Add(title);
        return Task.FromResult(this.Answer);
    }
}

internal sealed class FakeNetworkAccess : ILocalNetworkAccess
{
    public bool IsAllowed { get; set; } = true;
    public int Asked { get; private set; }

    public Task<bool> RequestAsync()
    {
        this.Asked++;
        return Task.FromResult(this.IsAllowed);
    }
}

internal sealed class FakeWebData : IWebData
{
    public int Cleared { get; private set; }
    public void Clear() => this.Cleared++;
}

/// <summary>A Brain and a sign-in provider. Refresh tokens work once, like the real provider's.</summary>
internal sealed class FakeServers : HttpMessageHandler
{
    private int _issued;

    public bool IsBrainUp { get; set; } = true;
    public bool IsProviderUp { get; set; } = true;
    public string Service { get; set; } = "SpotCheck.Brain";
    public string ClientId { get; set; } = "phone";
    public string? ProviderName { get; set; } = "Example ID";
    public HashSet<string> ValidRefreshTokens { get; } = [];
    public HashSet<string> NotMembers { get; } = [];
    public List<string> Requests { get; } = [];
    public Dictionary<string, string[]> Gyms { get; } = new() { ["ann"] = ["Zeta Gym", "Alpha Gym"], ["bob"] = [] };

    /// <summary>Holds back the Brain's account answers until it completes.</summary>
    public Task AccountDelay { get; set; } = Task.CompletedTask;

    /// <summary>Holds back the provider's token answers until it completes.</summary>
    public Task TokenDelay { get; set; } = Task.CompletedTask;

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
    {
        string path = request.RequestUri!.AbsolutePath;
        bool isProvider = request.RequestUri.Host == "id.example.com";
        this.Requests.Add(path);
        if (isProvider ? !this.IsProviderUp : !this.IsBrainUp)
        {
            throw new HttpRequestException("No route to host");
        }
        string person = request.Headers.Authorization?.Parameter?.Split('-')[0] ?? "";
        switch (path)
        {
            case "/health":
                return Json(new { service = this.Service });
            case "/api/auth/config":
                return Json(new
                {
                    service = this.Service,
                    providers = new[] { new { authority = "https://id.example.com/", clientId = this.ClientId, scope = "openid offline_access", mobileRedirectUri = "app.test://auth", displayName = this.ProviderName } },
                });
            case "/.well-known/openid-configuration":
                return Json(new { authorization_endpoint = "https://id.example.com/authorize", token_endpoint = "https://id.example.com/token" });
            case "/token":
                return await this.AnswerTokenAsync(await request.Content!.ReadAsStringAsync(cancel));
            case "/api/account/me":
                await this.AccountDelay;
                return this.NotMembers.Contains(person)
                    ? Json(new { code = "ACCESS_DENIED" }, HttpStatusCode.Forbidden)
                    : Json(new { oidcIdentity = person, preferredName = (string?)null, role = person == "ann" ? "owner" : "user", preferences = person == "ann" ? new { defaultDurationMin = 90 } : (object)new { } });
            case "/api/gyms":
                return Json(this.Gyms[person].Select((name, i) => new { gymId = new Guid(i + 1, 0, 0, new byte[8]), name }));
            default:
                return new(HttpStatusCode.NotFound);
        }
    }

    private async Task<HttpResponseMessage> AnswerTokenAsync(string body)
    {
        System.Collections.Specialized.NameValueCollection form = HttpUtility.ParseQueryString(body);
        string person = form["code"] ?? form["refresh_token"]!.Split('-')[0];
        if (form["grant_type"] == "refresh_token" && !this.ValidRefreshTokens.Remove(form["refresh_token"]!))
        {
            return Json(new { error = "invalid_grant" }, HttpStatusCode.BadRequest);
        }
        string refreshToken = $"{person}-refresh-{++this._issued}";
        this.ValidRefreshTokens.Add(refreshToken);
        await this.TokenDelay;
        string payload = Convert.ToBase64String(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { name = $"{person} name" }))).TrimEnd('=');
        return Json(new { access_token = $"{person}-access-{this._issued}", refresh_token = refreshToken, id_token = $"x.{payload}.x", expires_in = 3600 });
    }

    private static HttpResponseMessage Json(object body, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json") };
}

internal sealed class FakeLink : ICompanionLink
{
    public LinkState State { get; private set; } = LinkState.Starting;
    public int BytesPerSecond => 4_608;
    public List<PoseFrame> Sent { get; } = [];
    public event Action? Changed;
    public event Action<SensorControl>? ControlReceived;

    public void Start() => this.Become(LinkState.ReadyToPair);
    public void Stop() => this.Become(LinkState.Starting);

    public bool Send(PoseFrame frame)
    {
        this.Sent.Add(frame);
        return true;
    }

    public void Ask(SensorControl control) => this.ControlReceived?.Invoke(control);

    public void Become(LinkState state)
    {
        this.State = state;
        this.Changed?.Invoke();
    }
}

internal sealed class FakeCamera : IPoseCamera
{
    public Func<long, bool>? WantsFrame { get; set; }
    public bool IsLoaded { get; private set; }
    public bool IsOn { get; private set; }
    public int TimesTurnedOn { get; private set; }
    public event Action<PoseFrame?>? Looked;

    public void Load() => this.IsLoaded = true;
    public void Unload() => this.IsLoaded = false;
    public void TurnOff() => this.IsOn = false;
    public void See(PoseFrame? frame) => this.Looked?.Invoke(frame);

    public void TurnOn()
    {
        this.IsOn = true;
        this.TimesTurnedOn++;
    }
}

internal sealed class FakeCameraAccess : ICameraAccess
{
    public bool IsAllowed { get; set; } = true;

    /// <summary>What the person answers when asked.</summary>
    public bool Answer { get; set; }
    public int Asked { get; private set; }
    public int TimesSettingsOpened { get; private set; }
    public void OpenSettings() => this.TimesSettingsOpened++;

    public Task<bool> RequestAsync()
    {
        this.Asked++;
        this.IsAllowed = this.Answer;
        return Task.FromResult(this.Answer);
    }
}

/// <summary>The test runner has its own context, which would run screen updates after the check.</summary>
internal sealed class ImmediateUiThread : SynchronizationContext
{
    public override void Post(SendOrPostCallback d, object? state) => d(state);
}

internal sealed class FakeBattery : IBatteryReader
{
    public BatteryReading Read() => new(82, 31.5);
}
