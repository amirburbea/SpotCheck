using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using SpotCheck.Phone.Core.Settings;

namespace SpotCheck.Phone.Core.Account;

/// <summary>
/// Who is signed in, and a fresh access token whenever one is needed. Uses Authorization Code with PKCE.
/// A saved sign-in is only thrown away when the user signs out or the provider says it is no longer valid. Being offline never does it.
/// </summary>
public sealed class SignInSession(HttpClient http, ISignInBrowser browser, ITokenVault vault, DeviceSettings settings, TimeProvider time)
{
    private static readonly TimeSpan RenewEarly = TimeSpan.FromMinutes(2);
    private readonly Lock _gate = new();
    private readonly SemaphoreSlim _oneRenewal = new(1, 1);
    private Endpoints? _endpoints;
    private string? _accessToken;
    private string? _refreshToken;
    private DateTimeOffset _expiresAt;

    /// <summary>Goes up at each sign-out, so an answer that was still on its way is recognised as the previous person's.</summary>
    private int _visit;

    /// <summary>The provider ended the sign-in, with a reason to show. Arrives on any thread.</summary>
    public event Action<string>? Ended;

    public bool IsSignedIn => this._accessToken is not null;
    public bool HasSavedSignIn => vault.HasToken && settings.Provider is not null;
    public bool CanSave => vault.CanAsk && !vault.HasToken && this._refreshToken is not null;

    /// <summary>For display only. The Brain is what checks the token.</summary>
    public string Name { get; private set; } = "";

    /// <summary>A sign-in from another provider is useless with this one, so it is forgotten.</summary>
    public void UseProvider(SignInProvider provider)
    {
        SignInProvider? previous = settings.Provider;
        settings.Provider = provider;
        this._endpoints = null;
        if (previous is not null && !provider.IsSameAs(previous))
        {
            this.Forget();
        }
    }

    /// <summary>False if the user closed the browser.</summary>
    public async Task<bool> SignInAsync()
    {
        int visit = this._visit;
        SignInProvider provider = settings.Provider ?? throw new InvalidOperationException("Connect to a Brain first.");
        Endpoints endpoints = await this.FindEndpointsAsync(provider).ConfigureAwait(false);
        string verifier = RandomText(), state = RandomText();
        Dictionary<string, string> query = new()
        {
            ["response_type"] = "code",
            ["client_id"] = provider.ClientId,
            ["redirect_uri"] = provider.MobileRedirectUri,
            ["scope"] = provider.ScopeOrUsual,
            ["state"] = state,
            ["code_challenge"] = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier))),
            ["code_challenge_method"] = "S256",
        };
        if (settings.AskWhoIsSigningIn)
        {
            query["prompt"] = "login";
        }
        string separator = endpoints.Authorize.Contains('?') ? "&" : "?";
        Uri start = new(endpoints.Authorize + separator + string.Join('&', query.Select(p => $"{p.Key}={Uri.EscapeDataString(p.Value)}")));
        if (await browser.SignInAsync(start, new Uri(provider.MobileRedirectUri)).ConfigureAwait(false) is not { } answer)
        {
            return false;
        }
        if (answer.GetValueOrDefault("state") != state)
        {
            throw new SignInRefusedException("The sign-in reply didn't match this request. Try again.", false);
        }
        if (answer.GetValueOrDefault("code") is not { Length: > 0 } code)
        {
            throw new SignInRefusedException(answer.GetValueOrDefault("error_description") ?? answer.GetValueOrDefault("error") ?? "The sign-in didn't finish.", false);
        }
        TokenReply reply = await this.RequestTokenAsync(provider, new()
        {
            ["grant_type"] = "authorization_code",
            ["code"] = code,
            ["redirect_uri"] = provider.MobileRedirectUri,
            ["code_verifier"] = verifier,
        }).ConfigureAwait(false);
        lock (this._gate)
        {
            this.Keep(reply, visit);
            // Someone else's, or an older one of this person's.
            vault.Clear();
        }
        settings.AskWhoIsSigningIn = false;
        return true;
    }

    /// <summary>False if the user backed out of the fingerprint question.</summary>
    public async Task<bool> UnlockAsync()
    {
        int visit = this._visit;
        try
        {
            if (await vault.UnlockAsync().ConfigureAwait(false) is not { } saved)
            {
                return false;
            }
            await this.RenewAsync(saved, visit).ConfigureAwait(false);
            return true;
        }
        catch (Exception e) when (e is SavedSignInLostException or SignInRefusedException { IsFinal: true })
        {
            vault.Clear();
            throw;
        }
    }

    /// <summary>Saves the sign-in behind the fingerprint. False if the user backed out.</summary>
    public async Task<bool> SaveAsync()
    {
        int visit = this._visit;
        if (this._refreshToken is not { } token || !await vault.SaveAsync(token).ConfigureAwait(false))
        {
            return false;
        }
        lock (this._gate)
        {
            if (visit != this._visit)
            {
                vault.Clear();
                return false;
            }
            // Renewed while the fingerprint question was open.
            if (this._refreshToken is { } newest && newest != token)
            {
                this.ReplaceSaved(newest);
            }
        }
        return true;
    }

    public async Task<string> GetAccessTokenAsync()
    {
        await this._oneRenewal.WaitAsync().ConfigureAwait(false);
        try
        {
            int visit;
            string? refreshToken;
            lock (this._gate)
            {
                if (this._accessToken is { } current && time.GetUtcNow() + RenewEarly < this._expiresAt)
                {
                    return current;
                }
                visit = this._visit;
                refreshToken = this._refreshToken;
                if (this._accessToken is null)
                {
                    throw new InvalidOperationException("Not signed in.");
                }
            }
            try
            {
                return refreshToken is null
                    ? throw new SignInRefusedException("Your sign-in has expired. Sign in again.", true)
                    : await this.RenewAsync(refreshToken, visit).ConfigureAwait(false);
            }
            catch (SignInRefusedException e) when (e.IsFinal && this.ForgetIfStill(visit))
            {
                this.Ended?.Invoke("Your sign-in has expired. Sign in again.");
                throw;
            }
        }
        finally
        {
            this._oneRenewal.Release();
        }
    }

    public void SignOut()
    {
        this.Forget();
        settings.AskWhoIsSigningIn = true;
    }

    private bool ForgetIfStill(int visit)
    {
        lock (this._gate)
        {
            if (visit != this._visit)
            {
                return false;
            }
            this.Forget();
            return true;
        }
    }

    private void Forget()
    {
        lock (this._gate)
        {
            this._visit++;
            this._accessToken = null;
            this._refreshToken = null;
            this._expiresAt = default;
            this.Name = "";
            vault.Clear();
        }
    }

    private async Task<string> RenewAsync(string refreshToken, int visit)
    {
        SignInProvider provider = settings.Provider ?? throw new InvalidOperationException("Connect to a Brain first.");
        TokenReply reply = await this.RequestTokenAsync(provider, new()
        {
            ["grant_type"] = "refresh_token",
            ["refresh_token"] = refreshToken,
            ["scope"] = provider.ScopeOrUsual,
        }).ConfigureAwait(false);
        lock (this._gate)
        {
            this.Keep(reply with { RefreshToken = reply.RefreshToken ?? refreshToken }, visit);
            if (vault.HasToken && this._refreshToken != refreshToken)
            {
                this.ReplaceSaved(this._refreshToken!);
            }
            return this._accessToken!;
        }
    }

    private void Keep(TokenReply reply, int visit)
    {
        if (visit != this._visit)
        {
            throw new OperationCanceledException("Signed out in the meantime.");
        }
        this._accessToken = reply.AccessToken;
        this._refreshToken = reply.RefreshToken;
        this._expiresAt = time.GetUtcNow().AddSeconds(reply.ExpiresIn ?? 3000);
        this.Name = NameIn(reply.IdToken) ?? NameIn(reply.AccessToken) ?? "Signed in";
    }

    private void ReplaceSaved(string refreshToken)
    {
        try
        {
            vault.Replace(refreshToken);
        }
        catch (Exception)
        {
            // The one it still has no longer works.
            vault.Clear();
        }
    }

    private async Task<Endpoints> FindEndpointsAsync(SignInProvider provider)
    {
        if (this._endpoints is { } known)
        {
            return known;
        }
        Endpoints? found = await http.GetFromJsonAsync<Endpoints>($"{provider.Authority.TrimEnd('/')}/.well-known/openid-configuration").ConfigureAwait(false);
        return this._endpoints = found is { Authorize: not null, Token: not null } ? found : throw new HttpRequestException("The sign-in provider's description is incomplete.");
    }

    private async Task<TokenReply> RequestTokenAsync(SignInProvider provider, Dictionary<string, string> form)
    {
        Endpoints endpoints = await this.FindEndpointsAsync(provider).ConfigureAwait(false);
        form["client_id"] = provider.ClientId;
        using FormUrlEncodedContent content = new(form);
        using HttpResponseMessage response = await http.PostAsync(endpoints.Token, content).ConfigureAwait(false);
        if ((int)response.StatusCode >= 500)
        {
            throw new HttpRequestException($"The sign-in provider answered with error {(int)response.StatusCode}.");
        }
        TokenReply? reply = await response.Content.ReadFromJsonAsync<TokenReply>().ConfigureAwait(false);
        return reply?.AccessToken is not null
            ? reply
            : throw new SignInRefusedException(reply?.ErrorDescription ?? reply?.Error ?? $"The sign-in provider refused ({(int)response.StatusCode}).", reply?.Error == "invalid_grant");
    }

    private static string? NameIn(string? token)
    {
        if (token?.Split('.') is not [_, string payload, ..])
        {
            return null;
        }
        try
        {
            string padded = payload.Replace('-', '+').Replace('_', '/').PadRight((payload.Length + 3) / 4 * 4, '=');
            using JsonDocument json = JsonDocument.Parse(Convert.FromBase64String(padded));
            return new[] { "name", "preferred_username", "email", "sub" }
                .Select(k => json.RootElement.TryGetProperty(k, out JsonElement v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null)
                .FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));
        }
        catch (Exception e) when (e is FormatException or JsonException or InvalidOperationException)
        {
            return null;
        }
    }

    private static string RandomText() => Base64Url(RandomNumberGenerator.GetBytes(32));

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private sealed record Endpoints(
        [property: JsonPropertyName("authorization_endpoint")] string Authorize,
        [property: JsonPropertyName("token_endpoint")] string Token);

    private sealed record TokenReply(
        [property: JsonPropertyName("access_token")] string? AccessToken,
        [property: JsonPropertyName("refresh_token")] string? RefreshToken,
        [property: JsonPropertyName("id_token")] string? IdToken,
        [property: JsonPropertyName("expires_in")] int? ExpiresIn,
        [property: JsonPropertyName("error")] string? Error,
        [property: JsonPropertyName("error_description")] string? ErrorDescription);
}
