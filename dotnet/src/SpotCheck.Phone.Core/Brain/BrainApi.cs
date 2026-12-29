using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using SpotCheck.Phone.Core.Account;
using SpotCheck.Phone.Core.Workout;

namespace SpotCheck.Phone.Core.Brain;

public sealed record Gym(Guid GymId, string Name);

/// <param name="DefaultDurationMin">Null means no target.</param>
public sealed record AccountProfile(string OidcIdentity, string? PreferredName, string Role, int? DefaultDurationMin, WeightUnit DefaultWeightUnit)
{
    public string DisplayName => string.IsNullOrWhiteSpace(this.PreferredName) ? this.OidcIdentity : this.PreferredName;
    public bool CanManageHub => this.Role.ToLowerInvariant() is "owner" or "admin";
}

public enum AccountAnswer
{
    Enrolled,

    /// <summary>Signed in, but not a member of this Brain yet.</summary>
    NeedsInvite,

    /// <summary>The Brain doesn't accept this sign-in.</summary>
    Refused,
    Unreachable,
}

/// <summary>The Brain at the other end can't be used, with a reason to show.</summary>
public sealed class BrainException(string message) : Exception(message);

/// <summary>The Brain's web calls. None of them opens a workout.</summary>
public sealed class BrainApi(HttpClient http)
{
    private const string ServiceName = "SpotCheck.Brain";
    private const int UsualDurationMin = 60;

    /// <summary>Checks that a Brain answers there, and returns how to sign in to it.</summary>
    public async Task<SignInProvider> DiscoverAsync(BrainAddress brain, CancellationToken cancel = default)
    {
        AuthConfig? config;
        try
        {
            using HttpResponseMessage response = await http.GetAsync(brain.UrlOf("api/auth/config"), cancel).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                throw new BrainException($"The server at {brain} answered with error {(int)response.StatusCode}.");
            }
            config = await response.Content.ReadFromJsonAsync<AuthConfig>(cancel).ConfigureAwait(false);
        }
        catch (JsonException)
        {
            config = null;
        }
        catch (Exception e) when (e is not BrainException && !cancel.IsCancellationRequested)
        {
            throw new BrainException($"Nothing answered at {brain}. Check the address, and that the Brain is running.");
        }
        if (config?.Service != ServiceName)
        {
            throw new BrainException($"The server at {brain} is not a SpotCheck Brain.");
        }
        return config.Providers?.FirstOrDefault() is { IsComplete: true } provider ? provider : throw new BrainException("This Brain has no sign-in set up for phones.");
    }

    public async Task<bool> IsReachableAsync(BrainAddress brain, CancellationToken cancel = default)
    {
        try
        {
            Health? health = await http.GetFromJsonAsync<Health>(brain.UrlOf("health"), cancel).ConfigureAwait(false);
            return health?.Service == ServiceName;
        }
        catch (Exception) when (!cancel.IsCancellationRequested)
        {
            return false;
        }
    }

    /// <summary>The profile comes only with <see cref="AccountAnswer.Enrolled"/>.</summary>
    public async Task<(AccountAnswer Answer, AccountProfile? Profile)> GetAccountAsync(BrainAddress brain, string accessToken)
    {
        try
        {
            using HttpResponseMessage response = await this.GetAsync(brain, "api/account/me", accessToken).ConfigureAwait(false);
            switch (response.StatusCode)
            {
                case HttpStatusCode.Forbidden:
                    return (AccountAnswer.NeedsInvite, null);
                case HttpStatusCode.Unauthorized:
                    return (AccountAnswer.Refused, null);
            }
            response.EnsureSuccessStatusCode();
            AccountReply reply = (await response.Content.ReadFromJsonAsync<AccountReply>().ConfigureAwait(false))!;
            return (AccountAnswer.Enrolled, new(reply.OidcIdentity ?? "Athlete", reply.PreferredName, reply.Role ?? "user", DurationIn(reply.Preferences), UnitIn(reply.Preferences)));
        }
        catch (Exception)
        {
            return (AccountAnswer.Unreachable, null);
        }
    }

    /// <summary>Sorted by name. Null if they couldn't be loaded, which is not the same as having none.</summary>
    public async Task<IReadOnlyList<Gym>?> GetGymsAsync(BrainAddress brain, string accessToken)
    {
        try
        {
            using HttpResponseMessage response = await this.GetAsync(brain, "api/gyms", accessToken).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            List<Gym> gyms = await response.Content.ReadFromJsonAsync<List<Gym>>().ConfigureAwait(false) ?? [];
            return [.. gyms.Where(g => !string.IsNullOrWhiteSpace(g.Name)).OrderBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase)];
        }
        catch (Exception)
        {
            return null;
        }
    }

    private async Task<HttpResponseMessage> GetAsync(BrainAddress brain, string path, string accessToken)
    {
        using HttpRequestMessage request = new(HttpMethod.Get, brain.UrlOf(path));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        return await http.SendAsync(request).ConfigureAwait(false);
    }

    private static int? DurationIn(JsonElement preferences)
    {
        if (preferences.ValueKind != JsonValueKind.Object || !preferences.TryGetProperty("defaultDurationMin", out JsonElement minutes))
        {
            return UsualDurationMin;
        }
        return minutes.ValueKind == JsonValueKind.Number && minutes.TryGetInt32(out int value) ? value : null;
    }

    private static WeightUnit UnitIn(JsonElement preferences)
    {
        bool isKnown = preferences.ValueKind == JsonValueKind.Object && preferences.TryGetProperty("defaultWeightUnit", out JsonElement unit) && unit.ValueKind == JsonValueKind.String;
        return isKnown && string.Equals(preferences.GetProperty("defaultWeightUnit").GetString(), "kg", StringComparison.OrdinalIgnoreCase) ? WeightUnit.Kg : WeightUnit.Lb;
    }

    private sealed record Health(string? Service);
    private sealed record AuthConfig(string? Service, List<SignInProvider>? Providers);
    private sealed record AccountReply(string? OidcIdentity, string? PreferredName, string? Role, JsonElement Preferences);
}
