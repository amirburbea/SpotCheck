using System.Text.Json;
using SpotCheck.Brain.Auth;
using SpotCheck.Core.Abstractions;

namespace SpotCheck.Brain;

public static class AccountEndpoints
{
    public sealed record UpdateAccountProfileBody(
        string? PreferredName,
        JsonElement Preferences);

    public sealed record AccountProfileResponse(
        Guid AccountId,
        string OidcIdentity,
        string? PreferredName,
        AccountRole Role,
        JsonElement Preferences);

    public static async Task<(AccountRecord? Account, IResult? Error)> ResolveEnrolledAccountAsync(
        HttpContext ctx,
        IRequestAccountResolver auth,
        IAccountRepository accounts,
        CancellationToken ct)
    {
        AuthenticatedCaller? caller = await auth.ResolveAsync(ctx, ct);
        if (caller is null)
        {
            return (null, Results.Unauthorized());
        }

        AccountRecord? existing = await accounts.FindByAccountIdAsync(caller.AccountId, ct);
        if (existing is not null)
        {
            return (existing, null);
        }

        // First user ever on a fresh hub automatically bootstraps as owner.
        AccountRecord? bootstrapped = await accounts.TryBootstrapOwnerAsync(
            caller.AccountId, caller.Subject, caller.DisplayName, ct);
        if (bootstrapped is not null)
        {
            return (bootstrapped, null);
        }

        return (null, Results.Json(
            new { code = "ACCESS_DENIED", message = "An invite code is required to join this SpotCheck hub." },
            statusCode: StatusCodes.Status403Forbidden));
    }

    public static IEndpointRouteBuilder MapAccountEndpoints(this IEndpointRouteBuilder app)
    {
        RouteGroupBuilder group = app.MapGroup("/api/account");

        group.MapGet("/me", async (
            HttpContext ctx,
            IRequestAccountResolver auth,
            IAccountRepository accounts,
            CancellationToken ct) =>
        {
            AuthenticatedCaller? caller = await auth.ResolveAsync(ctx, ct);
            if (caller is null)
            {
                return Results.Unauthorized();
            }

            (AccountRecord? record, IResult? error) = await ResolveEnrolledAccountAsync(ctx, auth, accounts, ct);
            if (error is not null || record is null)
            {
                return error!;
            }

            return Results.Ok(ToResponse(record, caller.DisplayName ?? caller.Subject));
        });

        group.MapPut("/me", async (
            HttpContext ctx,
            UpdateAccountProfileBody body,
            IRequestAccountResolver auth,
            IAccountRepository accounts,
            CancellationToken ct) =>
        {
            AuthenticatedCaller? caller = await auth.ResolveAsync(ctx, ct);
            if (caller is null)
            {
                return Results.Unauthorized();
            }

            (AccountRecord? record, IResult? error) = await ResolveEnrolledAccountAsync(ctx, auth, accounts, ct);
            if (error is not null || record is null)
            {
                return error!;
            }

            string? preferredName = string.IsNullOrWhiteSpace(body.PreferredName)
                ? null
                : body.PreferredName.Trim();

            string prefsJson = body.Preferences.ValueKind == JsonValueKind.Object
                ? body.Preferences.GetRawText()
                : "{}";

            AccountRecord? updated = await accounts.UpdatePreferencesAsync(
                record.AccountId, preferredName, prefsJson, ct);

            return updated is null
                ? Results.NotFound()
                : Results.Ok(ToResponse(updated, caller.DisplayName ?? caller.Subject));
        });

        return app;
    }

    public static AccountProfileResponse ToResponse(AccountRecord record, string oidcIdentity)
    {
        using JsonDocument doc = JsonDocument.Parse(
            string.IsNullOrWhiteSpace(record.PreferencesJson) ? "{}" : record.PreferencesJson);
        JsonElement prefsClone = doc.RootElement.Clone();

        string? preferredName =
            !string.IsNullOrWhiteSpace(record.DisplayName) &&
            !string.Equals(record.DisplayName, oidcIdentity, StringComparison.OrdinalIgnoreCase)
                ? record.DisplayName
                : null;

        return new AccountProfileResponse(
            record.AccountId,
            oidcIdentity,
            preferredName,
            record.Role,
            prefsClone);
    }
}
