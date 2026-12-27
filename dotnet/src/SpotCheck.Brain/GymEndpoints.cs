using SpotCheck.Brain.Auth;
using SpotCheck.Core.Abstractions;

namespace SpotCheck.Brain;

public interface IRequestAccountResolver
{
    Task<AuthenticatedCaller?> ResolveAsync(HttpContext context, CancellationToken ct = default);
}

/// <summary>
/// Resolves caller identity by attempting real OIDC/JWT validation first, then optionally
/// falling back to the Development-only dummy bearer token when AllowDevToken == true.
/// </summary>
public sealed class CompositeRequestAccountResolver(
    AuthenticationOptions options,
    IOidcTokenValidator oidcValidator) : IRequestAccountResolver
{
    public async Task<AuthenticatedCaller?> ResolveAsync(HttpContext context, CancellationToken ct = default)
    {
        string? authHeader = context.Request.Headers.Authorization;
        if (string.IsNullOrEmpty(authHeader) ||
            !authHeader.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        string token = authHeader["Bearer ".Length..].Trim();
        if (string.IsNullOrEmpty(token))
        {
            return null;
        }

        // 1. Try configured OIDC/JWT providers first
        AuthenticatedCaller? oidcCaller = await oidcValidator.ValidateBearerTokenAsync(token, ct);
        if (oidcCaller is not null)
        {
            return oidcCaller;
        }

        // 2. Development-only dummy bearer token fallback
        if (options.AllowDevToken &&
            !string.IsNullOrEmpty(options.DevToken) &&
            string.Equals(token, options.DevToken, StringComparison.Ordinal))
        {
            Guid accountId = Guid.TryParse(context.Request.Headers["X-Dev-Account-Id"], out Guid overrideId)
                ? overrideId
                : (Guid.TryParse(options.DevAccountId, out Guid defaultId)
                    ? defaultId
                    : Guid.Parse("00000000-0000-0000-0000-000000000001"));

            return new AuthenticatedCaller(accountId, $"dev:{accountId:D}", "Dev User", "DevToken");
        }

        return null;
    }
}

public static class GymEndpoints
{
    public sealed record CreateGymBody(
        string Name,
        string Visibility = "hub",
        string? WifiSsid = null,
        double? Latitude = null,
        double? Longitude = null,
        int GeofenceRadiusMeters = 150,
        string? Notes = null);

    public sealed record PinLocationBody(double Latitude, double Longitude, int? GeofenceRadiusMeters = null);

    public sealed record AddEquipmentBody(string EquipmentType, string Label, int Quantity = 1, string? Notes = null);

    public sealed record UpdateEquipmentStatusBody(string Status, string? Notes = null);

    public static IEndpointRouteBuilder MapGymEndpoints(this IEndpointRouteBuilder app)
    {
        RouteGroupBuilder group = app.MapGroup("/api/gyms");

        group.MapGet("/", async (HttpContext ctx, IRequestAccountResolver auth, IGymRepository gyms, CancellationToken ct) =>
        {
            AuthenticatedCaller? caller = await auth.ResolveAsync(ctx, ct);
            if (caller is null)
            {
                return Results.Unauthorized();
            }

            return Results.Ok(await gyms.ListVisibleGymsAsync(caller.AccountId, ct));
        });

        group.MapGet("/match", async (
            HttpContext ctx,
            IRequestAccountResolver auth,
            IGymRepository gyms,
            string? wifiSsid,
            double? lat,
            double? lon,
            CancellationToken ct) =>
        {
            AuthenticatedCaller? caller = await auth.ResolveAsync(ctx, ct);
            if (caller is null)
            {
                return Results.Unauthorized();
            }

            GymRecord? match = await gyms.FindBestMatchAsync(caller.AccountId, wifiSsid, lat, lon, ct);
            return match is null ? Results.NotFound() : Results.Ok(match);
        });

        group.MapPost("/", async (
            HttpContext ctx,
            CreateGymBody body,
            IRequestAccountResolver auth,
            IAccountRepository accounts,
            IGymRepository gyms,
            CancellationToken ct) =>
        {
            AuthenticatedCaller? caller = await auth.ResolveAsync(ctx, ct);
            if (caller is null)
            {
                return Results.Unauthorized();
            }

            await accounts.EnsureAccountAsync(caller.AccountId, caller.Subject, caller.DisplayName, ct);
            GymRecord created = await gyms.CreateGymAsync(
                caller.AccountId, body.Name, body.Visibility, body.WifiSsid,
                body.Latitude, body.Longitude, body.GeofenceRadiusMeters, body.Notes, ct);

            return Results.Created($"/api/gyms/{created.GymId}", created);
        });

        group.MapPatch("/{gymId:guid}/location", async (
            Guid gymId,
            PinLocationBody body,
            HttpContext ctx,
            IRequestAccountResolver auth,
            IGymRepository gyms,
            CancellationToken ct) =>
        {
            if (await auth.ResolveAsync(ctx, ct) is null)
            {
                return Results.Unauthorized();
            }

            bool updated = await gyms.PinGymLocationAsync(gymId, body.Latitude, body.Longitude, body.GeofenceRadiusMeters, ct);
            return updated ? Results.NoContent() : Results.NotFound();
        });

        group.MapDelete("/{gymId:guid}", async (
            Guid gymId,
            HttpContext ctx,
            IRequestAccountResolver auth,
            IGymRepository gyms,
            CancellationToken ct) =>
        {
            if (await auth.ResolveAsync(ctx, ct) is null)
            {
                return Results.Unauthorized();
            }

            bool archived = await gyms.ArchiveGymAsync(gymId, ct);
            return archived ? Results.NoContent() : Results.NotFound();
        });

        group.MapGet("/{gymId:guid}/equipment", async (
            Guid gymId,
            HttpContext ctx,
            IRequestAccountResolver auth,
            IGymRepository gyms,
            CancellationToken ct) =>
        {
            if (await auth.ResolveAsync(ctx, ct) is null)
            {
                return Results.Unauthorized();
            }

            return Results.Ok(await gyms.ListEquipmentAsync(gymId, ct));
        });

        group.MapPost("/{gymId:guid}/equipment", async (
            Guid gymId,
            AddEquipmentBody body,
            HttpContext ctx,
            IRequestAccountResolver auth,
            IAccountRepository accounts,
            IGymRepository gyms,
            CancellationToken ct) =>
        {
            AuthenticatedCaller? caller = await auth.ResolveAsync(ctx, ct);
            if (caller is null)
            {
                return Results.Unauthorized();
            }

            await accounts.EnsureAccountAsync(caller.AccountId, caller.Subject, caller.DisplayName, ct);
            GymEquipmentRecord item = await gyms.AddEquipmentAsync(
                gymId, body.EquipmentType, body.Label, body.Quantity, caller.AccountId, body.Notes, ct);
            return Results.Created($"/api/gyms/{gymId}/equipment/{item.EquipmentId}", item);
        });

        group.MapPut("/{gymId:guid}/equipment/{equipmentId:guid}", async (
            Guid equipmentId,
            AddEquipmentBody body,
            HttpContext ctx,
            IRequestAccountResolver auth,
            IAccountRepository accounts,
            IGymRepository gyms,
            CancellationToken ct) =>
        {
            AuthenticatedCaller? caller = await auth.ResolveAsync(ctx, ct);
            if (caller is null)
            {
                return Results.Unauthorized();
            }

            await accounts.EnsureAccountAsync(caller.AccountId, caller.Subject, caller.DisplayName, ct);
            GymEquipmentRecord? updated = await gyms.UpdateEquipmentAsync(
                equipmentId, body.EquipmentType, body.Label, body.Quantity, caller.AccountId, body.Notes, ct);
            return updated is null ? Results.NotFound() : Results.Ok(updated);
        });

        group.MapPatch("/{gymId:guid}/equipment/{equipmentId:guid}/status", async (
            Guid equipmentId,
            UpdateEquipmentStatusBody body,
            HttpContext ctx,
            IRequestAccountResolver auth,
            IGymRepository gyms,
            CancellationToken ct) =>
        {
            AuthenticatedCaller? caller = await auth.ResolveAsync(ctx, ct);
            if (caller is null)
            {
                return Results.Unauthorized();
            }

            bool updated = await gyms.UpdateEquipmentStatusAsync(equipmentId, body.Status, caller.AccountId, body.Notes, ct);
            return updated ? Results.NoContent() : Results.NotFound();
        });

        group.MapDelete("/{gymId:guid}/equipment/{equipmentId:guid}", async (
            Guid equipmentId,
            HttpContext ctx,
            IRequestAccountResolver auth,
            IGymRepository gyms,
            CancellationToken ct) =>
        {
            if (await auth.ResolveAsync(ctx, ct) is null)
            {
                return Results.Unauthorized();
            }

            bool deleted = await gyms.DeleteEquipmentAsync(equipmentId, ct);
            return deleted ? Results.NoContent() : Results.NotFound();
        });

        return app;
    }
}
