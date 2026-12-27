using System.Security.Claims;
using System.Security.Cryptography;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using SpotCheck.Brain.Auth;
using Xunit;

namespace SpotCheck.Core.Tests;

public sealed class OidcAuthTests
{
    private sealed class StaticOidcConfigManager(SecurityKey key, string issuer) : IConfigurationManager<OpenIdConnectConfiguration>
    {
        private readonly OpenIdConnectConfiguration _config = new()
        {
            Issuer = issuer,
            SigningKeys = { key },
        };

        public async Task<OpenIdConnectConfiguration> GetConfigurationAsync(CancellationToken cancel) =>
            this._config;

        public void RequestRefresh() { }
    }

    private static string SignJwt(RsaSecurityKey key, string issuer, string audience, string sub, string? scope, string? name = null)
    {
        List<Claim> claims = [new("sub", sub)];
        if (scope is not null)
        {
            claims.Add(new("scope", scope));
        }

        if (name is not null)
        {
            claims.Add(new("name", name));
        }

        SecurityTokenDescriptor descriptor = new()
        {
            Issuer = issuer,
            Audience = audience,
            Subject = new ClaimsIdentity(claims),
            Expires = DateTime.UtcNow.AddMinutes(30),
            SigningCredentials = new SigningCredentials(key, SecurityAlgorithms.RsaSha256),
        };
        return new JsonWebTokenHandler().CreateToken(descriptor);
    }

    [Fact]
    public async Task OidcTokenValidator_ValidatesSignedJwt_AndEnforcesIssuerAndScope()
    {
        using RSA rsa = RSA.Create(2048);
        RsaSecurityKey key = new(rsa) { KeyId = "k1" };

        const string issuer = "https://identity.oraclecloud.com/";
        const string audience = "spotcheck-api-dev";

        AuthenticationOptions opts = new()
        {
            Providers =
            [
                new OidcProviderOptions
                {
                    Scheme = "OCI",
                    Authority = "https://example.identity.oraclecloud.com:443",
                    Issuer = issuer,
                    Audience = audience,
                    Permissions = new OidcPermissionOptions { DelegatedScope = "spotcheck.access" },
                }
            ],
        };

        OidcTokenValidator validator = new(opts, _ => new StaticOidcConfigManager(key, issuer));

        // 1. Valid signed token with matching issuer, audience, and scope
        string validJwt = SignJwt(key, issuer, audience, sub: "user-42", scope: "openid spotcheck.access", name: "Amir");
        AuthenticatedCaller? ok = await validator.ValidateBearerTokenAsync(validJwt);
        Assert.NotNull(ok);
        Assert.Equal("user-42", ok!.Subject);
        Assert.Equal("Amir", ok.DisplayName);
        Assert.Equal("OCI", ok.Scheme);

        // 2. Deterministic account UUID mapping
        AuthenticatedCaller? ok2 = await validator.ValidateBearerTokenAsync(validJwt);
        Assert.Equal(ok.AccountId, ok2!.AccountId);

        // 3. Unknown issuer -> strictly rejected (no fallback)
        string badIssuerJwt = SignJwt(key, "https://evil.example.com/", audience, sub: "user-42", scope: "spotcheck.access");
        Assert.Null(await validator.ValidateBearerTokenAsync(badIssuerJwt));

        // 4. Missing required scope -> rejected
        string badScopeJwt = SignJwt(key, issuer, audience, sub: "user-42", scope: "openid profile");
        Assert.Null(await validator.ValidateBearerTokenAsync(badScopeJwt));

        // 5. Hub AuthZ allowlist: valid public-IdP JWT rejected unless email/subject is enrolled
        AuthenticationOptions allowlistOpts = new()
        {
            AllowedEmails = ["enrolled@example.com"],
            Providers = opts.Providers,
        };
        OidcTokenValidator allowlistValidator = new(allowlistOpts, _ => new StaticOidcConfigManager(key, issuer));
        string strangerJwt = SignJwt(key, issuer, audience, sub: "stranger-99", scope: "openid spotcheck.access", name: "Stranger");
        Assert.Null(await allowlistValidator.ValidateBearerTokenAsync(strangerJwt));

        SecurityTokenDescriptor enrolledDesc = new()
        {
            Issuer = issuer,
            Audience = audience,
            Subject = new ClaimsIdentity([new("sub", "user-77"), new("scope", "openid spotcheck.access"), new("email", "enrolled@example.com")]),
            NotBefore = DateTime.UtcNow.AddMinutes(-1),
            Expires = DateTime.UtcNow.AddMinutes(30),
            SigningCredentials = new SigningCredentials(key, SecurityAlgorithms.RsaSha256),
        };
        string enrolledJwt = new JsonWebTokenHandler().CreateToken(enrolledDesc);
        Assert.NotNull(await allowlistValidator.ValidateBearerTokenAsync(enrolledJwt));
    }
}
