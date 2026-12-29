using Microsoft.Extensions.Time.Testing;
using SpotCheck.Phone.Core.Account;
using SpotCheck.Phone.Core.Settings;
using Xunit;

namespace SpotCheck.Phone.Core.Tests;

public sealed class SignInTests
{
    private static readonly SignInProvider Provider = new("https://id.example.com/", "phone", "openid offline_access", "app.test://auth");
    private readonly FakeServers _servers = new();
    private readonly FakeBrowser _browser = new();
    private readonly FakeVault _vault = new();
    private readonly FakeTimeProvider _time = new();
    private readonly DeviceSettings _settings = new(new FakeStore());
    private readonly SignInSession _session;
    private readonly List<string> _ended = [];

    public SignInTests()
    {
        this._settings.Provider = Provider;
        this._session = this.NewSession();
    }

    [Fact]
    public async Task Signing_in_gives_a_name_and_a_token()
    {
        Assert.True(await this._session.SignInAsync());
        Assert.Equal("ann name", this._session.Name);
        Assert.StartsWith("ann-access", await this._session.GetAccessTokenAsync());
        Assert.Contains("code_challenge_method=S256", this._browser.Start!.Query);
        Assert.DoesNotContain("prompt", this._browser.Start.Query);
    }

    [Fact]
    public async Task Closing_the_browser_is_not_an_error()
    {
        this._browser.Person = null;
        Assert.False(await this._session.SignInAsync());
        Assert.False(this._session.IsSignedIn);
    }

    [Fact]
    public async Task A_reply_to_another_request_is_refused()
    {
        this._browser.StateOverride = "someone else's";
        await Assert.ThrowsAsync<SignInRefusedException>(this._session.SignInAsync);
        Assert.False(this._session.IsSignedIn);
    }

    [Fact]
    public async Task A_saved_sign_in_is_kept_up_to_date_and_works_after_a_restart()
    {
        await this._session.SignInAsync();
        await this._session.SaveAsync();
        string first = this._vault.Saved!;
        this._time.Advance(TimeSpan.FromMinutes(59));
        await this._session.GetAccessTokenAsync();
        Assert.NotEqual(first, this._vault.Saved);
        SignInSession restarted = this.NewSession();
        Assert.True(await restarted.UnlockAsync());
        Assert.Equal("ann name", restarted.Name);
        Assert.Contains(this._vault.Saved!, this._servers.ValidRefreshTokens);
    }

    [Fact]
    public async Task Many_requests_at_once_renew_only_once()
    {
        await this._session.SignInAsync();
        this._time.Advance(TimeSpan.FromHours(2));
        int before = this._servers.Requests.Count(r => r == "/token");
        string[] tokens = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => this._session.GetAccessTokenAsync()));
        Assert.Single(tokens.Distinct());
        Assert.Equal(before + 1, this._servers.Requests.Count(r => r == "/token"));
    }

    [Fact]
    public async Task Being_offline_never_deletes_the_saved_sign_in()
    {
        await this._session.SignInAsync();
        await this._session.SaveAsync();
        this._servers.IsProviderUp = false;
        SignInSession restarted = this.NewSession();
        await Assert.ThrowsAsync<HttpRequestException>(restarted.UnlockAsync);
        this._time.Advance(TimeSpan.FromHours(2));
        await Assert.ThrowsAsync<HttpRequestException>(this._session.GetAccessTokenAsync);
        Assert.True(this._session.IsSignedIn);
        Assert.Empty(this._ended);
        this._servers.IsProviderUp = true;
        Assert.True(await restarted.UnlockAsync());
    }

    [Fact]
    public async Task A_sign_in_the_provider_ended_is_forgotten()
    {
        await this._session.SignInAsync();
        await this._session.SaveAsync();
        this._servers.ValidRefreshTokens.Clear();
        this._time.Advance(TimeSpan.FromHours(2));
        await Assert.ThrowsAsync<SignInRefusedException>(this._session.GetAccessTokenAsync);
        Assert.False(this._session.IsSignedIn);
        Assert.False(this._vault.HasToken);
        Assert.Single(this._ended);
    }

    [Fact]
    public async Task A_saved_sign_in_that_cannot_be_read_is_forgotten()
    {
        this._vault.Saved = "ann-refresh-0";
        this._vault.IsUnreadable = true;
        await Assert.ThrowsAsync<SavedSignInLostException>(this._session.UnlockAsync);
        Assert.False(this._session.HasSavedSignIn);
    }

    [Fact]
    public async Task Backing_out_of_the_fingerprint_keeps_the_saved_sign_in()
    {
        this._vault.Saved = "ann-refresh-0";
        this._vault.BacksOut = true;
        Assert.False(await this._session.UnlockAsync());
        Assert.True(this._session.HasSavedSignIn);
    }

    [Fact]
    public async Task After_signing_out_the_next_sign_in_asks_who_it_is_even_after_a_restart()
    {
        await this._session.SignInAsync();
        await this._session.SaveAsync();
        this._session.SignOut();
        Assert.False(this._vault.HasToken);
        await Assert.ThrowsAsync<InvalidOperationException>(this._session.GetAccessTokenAsync);
        SignInSession restarted = this.NewSession();
        await restarted.SignInAsync();
        Assert.Contains("prompt=login", this._browser.Start!.Query);
        await restarted.SignInAsync();
        Assert.DoesNotContain("prompt=login", this._browser.Start.Query);
    }

    [Fact]
    public async Task Signing_out_during_a_renewal_leaves_nothing_behind()
    {
        await this._session.SignInAsync();
        await this._session.SaveAsync();
        this._time.Advance(TimeSpan.FromHours(2));
        TaskCompletionSource slow = new();
        this._servers.TokenDelay = slow.Task;
        Task<string> renewal = this._session.GetAccessTokenAsync();
        this._session.SignOut();
        slow.SetResult();
        await Assert.ThrowsAsync<OperationCanceledException>(() => renewal);
        Assert.False(this._session.IsSignedIn);
        Assert.False(this._vault.HasToken);
    }

    [Fact]
    public async Task Someone_elses_saved_sign_in_does_not_survive_a_new_one()
    {
        await this._session.SignInAsync();
        await this._session.SaveAsync();
        SignInSession restarted = this.NewSession();
        this._browser.Person = "bob";
        await restarted.SignInAsync();
        Assert.False(this._vault.HasToken);
        Assert.True(restarted.CanSave);
    }

    [Fact]
    public async Task Another_provider_ends_the_sign_in_but_the_same_one_does_not()
    {
        await this._session.SignInAsync();
        this._session.UseProvider(Provider with { Authority = "https://id.example.com", Scope = "openid" });
        Assert.True(this._session.IsSignedIn);
        this._session.UseProvider(Provider with { Authority = "https://other.example.com" });
        Assert.False(this._session.IsSignedIn);
    }

    private SignInSession NewSession()
    {
        SignInSession session = new(new HttpClient(this._servers), this._browser, this._vault, this._settings, this._time);
        session.Ended += this._ended.Add;
        return session;
    }
}
