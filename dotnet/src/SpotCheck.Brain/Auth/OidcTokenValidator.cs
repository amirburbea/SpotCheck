using System.Collections.Concurrent;
using System.Security.Claims;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;

namespace SpotCheck.Brain.Auth;

public sealed class AuthenticationOptions
{
    public const string SectionName = "Authentication";

    /// <summary>
    /// Optional hub enrollment allowlist (emails / preferred_usernames). When non-empty, only
    /// matching users are authorized (essential if enabling a public IdP like Google OIDC).
    /// </summary>
    public List<string> AllowedEmails { get; set; } = [];

    /// <summary>
    /// Optional hub enrollment allowlist by subject ("sub" or "issuer|sub").
    /// </summary>
    public List<string> AllowedSubjects { get; set; } = [];

    public List<OidcProviderOptions> Providers { get; set; } = [];
}

public sealed class OidcProviderOptions
{
    public string Scheme { get; set; } = string.Empty;

    /// <summary>What people see on the sign-in button, for example "Google". Without one they see the scheme.</summary>
    public string? DisplayName { get; set; }
    public string Authority { get; set; } = string.Empty;
    public string Issuer { get; set; } = string.Empty;
    public string Audience { get; set; } = string.Empty;
    public string? ClientId { get; set; }
    public string? Scope { get; set; }
    public string? MobileRedirectUri { get; set; }
    public string? WebRedirectUri { get; set; }
    public OidcPermissionOptions Permissions { get; set; } = new();
}

public sealed class OidcPermissionOptions
{
    public string? DelegatedScope { get; set; }
    public string? AppRole { get; set; }
}

public sealed record PublicOidcProviderConfig(
    string Scheme,
    string DisplayName,
    string Authority,
    string Issuer,
    string ClientId,
    string Scope,
    string MobileRedirectUri,
    string WebRedirectUri);

public sealed record AuthenticatedCaller(
    Guid AccountId,
    string Subject,
    string DisplayName,
    string Scheme);

public interface IOidcTokenValidator
{
    Task<AuthenticatedCaller?> ValidateBearerTokenAsync(string token, CancellationToken ct = default);
}

/// <summary>
/// Provider-neutral multi-issuer OIDC/JWT validator.
/// Peeks unvalidated `iss` strictly for routing (no fallback on unknown issuer), validates signature/JWKS,
/// issuer, audience, lifetime, and `scp`/`scope`/`roles`, then maps `sub` to a deterministic UUID.
/// </summary>
public sealed class OidcTokenValidator : IOidcTokenValidator
{
    private readonly AuthenticationOptions _options;
    private readonly Dictionary<string, OidcProviderOptions> _providersByIssuer;
    private readonly ConcurrentDictionary<string, IConfigurationManager<OpenIdConnectConfiguration>> _configManagers = new(StringComparer.Ordinal);
    private readonly JsonWebTokenHandler _handler = new() { MapInboundClaims = false };
    private readonly Func<OidcProviderOptions, IConfigurationManager<OpenIdConnectConfiguration>> _configManagerFactory;

    public OidcTokenValidator(
        AuthenticationOptions options,
        Func<OidcProviderOptions, IConfigurationManager<OpenIdConnectConfiguration>>? configManagerFactory = null)
    {
        this._options = options;
        this._providersByIssuer = [with(StringComparer.Ordinal)];
        foreach (OidcProviderOptions p in options.Providers)
        {
            if (!string.IsNullOrWhiteSpace(p.Issuer))
            {
                this._providersByIssuer[p.Issuer] = p;
            }
        }
        this._configManagerFactory = configManagerFactory ?? CreateDefaultConfigManager;
    }

    public async Task<AuthenticatedCaller?> ValidateBearerTokenAsync(string token, CancellationToken ct = default)
    {
        if (this._providersByIssuer.Count == 0 || string.IsNullOrWhiteSpace(token) || !this._handler.CanReadToken(token))
        {
            return null;
        }
        // Unvalidated issuer peek strictly for provider routing (never grants trust).
        JsonWebToken unvalidated = this._handler.ReadJsonWebToken(token);
        if (string.IsNullOrWhiteSpace(unvalidated.Issuer) ||
            !this._providersByIssuer.TryGetValue(unvalidated.Issuer, out OidcProviderOptions? provider))
        {
            return null;
        }
        IConfigurationManager<OpenIdConnectConfiguration> mgr =
            this._configManagers.GetOrAdd(provider.Issuer, _ => this._configManagerFactory(provider));
        OpenIdConnectConfiguration oidcConfig = await mgr.GetConfigurationAsync(ct).ConfigureAwait(false);
        TokenValidationParameters validationParams = new()
        {
            ValidateIssuer = true,
            ValidIssuer = provider.Issuer,
            ValidateAudience = !string.IsNullOrWhiteSpace(provider.Audience),
            ValidAudience = provider.Audience,
            ValidateIssuerSigningKey = true,
            IssuerSigningKeys = oidcConfig.SigningKeys,
            ValidateLifetime = true,
            ClockSkew = TimeSpan.FromMinutes(2),
        };
        TokenValidationResult result = await this._handler.ValidateTokenAsync(token, validationParams).ConfigureAwait(false);
        if (!result.IsValid || result.ClaimsIdentity is null)
        {
            return null;
        }
        ClaimsIdentity identity = result.ClaimsIdentity;
        if (!HasRequiredPermission(identity, provider.Permissions))
        {
            return null;
        }
        string? subject = identity.FindFirst("sub")?.Value;
        if (string.IsNullOrWhiteSpace(subject))
        {
            return null;
        }
        if (!this.IsEnrolledOnHub(identity, provider.Issuer, subject))
        {
            return null;
        }
        string displayName =
            identity.FindFirst("name")?.Value ??
            identity.FindFirst("preferred_username")?.Value ??
            identity.FindFirst("email")?.Value ??
            identity.FindFirst("upn")?.Value ??
            subject;
        Guid accountId = DeterministicGuidFromSubject($"{provider.Issuer}|{subject}");
        return new AuthenticatedCaller(accountId, subject, displayName, provider.Scheme);
    }

    private static bool HasRequiredPermission(ClaimsIdentity identity, OidcPermissionOptions perms)
    {
        bool requireScope = !string.IsNullOrWhiteSpace(perms.DelegatedScope);
        bool requireRole = !string.IsNullOrWhiteSpace(perms.AppRole);
        if (!requireScope && !requireRole)
        {
            return true;
        }
        if (requireScope)
        {
            IEnumerable<string> scopes = identity.FindAll("scp").Concat(identity.FindAll("scope"))
                .SelectMany(c => c.Value.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
            if (scopes.Contains(perms.DelegatedScope!, StringComparer.Ordinal))
            {
                return true;
            }
        }
        if (requireRole)
        {
            IEnumerable<string> roles = identity.FindAll("roles")
                .SelectMany(c => c.Value.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
            if (roles.Contains(perms.AppRole!, StringComparer.Ordinal))
            {
                return true;
            }
        }
        return false;
    }

    private bool IsEnrolledOnHub(ClaimsIdentity identity, string issuer, string subject)
    {
        bool hasEmailList = this._options.AllowedEmails.Count > 0;
        bool hasSubjectList = this._options.AllowedSubjects.Count > 0;
        if (!hasEmailList && !hasSubjectList)
        {
            return true;
        }
        if (hasSubjectList)
        {
            string composite = $"{issuer}|{subject}";
            if (this._options.AllowedSubjects.Any(s =>
                string.Equals(s, subject, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(s, composite, StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }
        }
        if (hasEmailList)
        {
            string?[] candidates =
            [
                identity.FindFirst("email")?.Value,
                identity.FindFirst("preferred_username")?.Value,
                identity.FindFirst("upn")?.Value,
            ];
            foreach (string? candidate in candidates)
            {
                if (!string.IsNullOrWhiteSpace(candidate) &&
                    this._options.AllowedEmails.Any(e => string.Equals(e, candidate, StringComparison.OrdinalIgnoreCase)))
                {
                    return true;
                }
            }
        }
        return false;
    }

    private static IConfigurationManager<OpenIdConnectConfiguration> CreateDefaultConfigManager(OidcProviderOptions provider)
    {
        string metadataAddress = $"{provider.Authority.TrimEnd('/')}/.well-known/openid-configuration";
        return new ConfigurationManager<OpenIdConnectConfiguration>(
            metadataAddress,
            new OpenIdConnectConfigurationRetriever(),
            new HttpDocumentRetriever { RequireHttps = metadataAddress.StartsWith("https://", StringComparison.OrdinalIgnoreCase) });
    }

    public static Guid DeterministicGuidFromSubject(string key)
    {
        byte[] hash = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(key));
        return new Guid(hash.AsSpan(0, 16));
    }
}
