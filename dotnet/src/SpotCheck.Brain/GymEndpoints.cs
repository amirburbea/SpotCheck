using SpotCheck.Brain.Auth;
using SpotCheck.Core.Abstractions;

namespace SpotCheck.Brain;

public interface IRequestAccountResolver
{
    Task<AuthenticatedCaller?> ResolveAsync(HttpContext context, CancellationToken ct = default);
}

/// <summary>
/// Resolves caller identity strictly via configured OIDC/JWT providers.
/// </summary>
public sealed class OidcRequestAccountResolver(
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

        return await oidcValidator.ValidateBearerTokenAsync(token, ct);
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

        group.MapGet("/", async (HttpContext ctx, IRequestAccountResolver auth, IAccountRepository accounts, IGymRepository gyms, CancellationToken ct) =>
        {
            (AccountRecord? caller, IResult? error) = await AccountEndpoints.ResolveEnrolledAccountAsync(ctx, auth, accounts, ct);
            if (error is not null || caller is null)
            {
                return error!;
            }

            return Results.Ok(await gyms.ListVisibleGymsAsync(caller.AccountId, ct));
        });

        group.MapGet("/match", async (
            HttpContext ctx,
            IRequestAccountResolver auth,
            IAccountRepository accounts,
            IGymRepository gyms,
            string? wifiSsid,
            double? lat,
            double? lon,
            CancellationToken ct) =>
        {
            (AccountRecord? caller, IResult? error) = await AccountEndpoints.ResolveEnrolledAccountAsync(ctx, auth, accounts, ct);
            if (error is not null || caller is null)
            {
                return error!;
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
            (AccountRecord? caller, IResult? error) = await AccountEndpoints.ResolveEnrolledAccountAsync(ctx, auth, accounts, ct);
            if (error is not null || caller is null)
            {
                return error!;
            }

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
            IAccountRepository accounts,
            IGymRepository gyms,
            CancellationToken ct) =>
        {
            (AccountRecord? caller, IResult? error) = await AccountEndpoints.ResolveEnrolledAccountAsync(ctx, auth, accounts, ct);
            if (error is not null || caller is null)
            {
                return error!;
            }

            bool updated = await gyms.PinGymLocationAsync(gymId, caller.AccountId, body.Latitude, body.Longitude, body.GeofenceRadiusMeters, ct);
            return updated ? Results.NoContent() : Results.NotFound();
        });

        group.MapDelete("/{gymId:guid}", async (
            Guid gymId,
            HttpContext ctx,
            IRequestAccountResolver auth,
            IAccountRepository accounts,
            IGymRepository gyms,
            CancellationToken ct) =>
        {
            (AccountRecord? caller, IResult? error) = await AccountEndpoints.ResolveEnrolledAccountAsync(ctx, auth, accounts, ct);
            if (error is not null || caller is null)
            {
                return error!;
            }

            bool archived = await gyms.ArchiveGymAsync(gymId, caller.AccountId, ct);
            return archived ? Results.NoContent() : Results.NotFound();
        });

        group.MapGet("/{gymId:guid}/equipment", async (
            Guid gymId,
            HttpContext ctx,
            IRequestAccountResolver auth,
            IAccountRepository accounts,
            IGymRepository gyms,
            CancellationToken ct) =>
        {
            (AccountRecord? caller, IResult? error) = await AccountEndpoints.ResolveEnrolledAccountAsync(ctx, auth, accounts, ct);
            if (error is not null || caller is null)
            {
                return error!;
            }

            return Results.Ok(await gyms.ListEquipmentAsync(gymId, caller.AccountId, ct));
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
            (AccountRecord? caller, IResult? error) = await AccountEndpoints.ResolveEnrolledAccountAsync(ctx, auth, accounts, ct);
            if (error is not null || caller is null)
            {
                return error!;
            }

            GymEquipmentRecord? item = await gyms.AddEquipmentAsync(
                gymId, body.EquipmentType, body.Label, body.Quantity, caller.AccountId, body.Notes, ct);
            return item is null ? Results.NotFound() : Results.Created($"/api/gyms/{gymId}/equipment/{item.EquipmentId}", item);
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
            (AccountRecord? caller, IResult? error) = await AccountEndpoints.ResolveEnrolledAccountAsync(ctx, auth, accounts, ct);
            if (error is not null || caller is null)
            {
                return error!;
            }

            GymEquipmentRecord? updated = await gyms.UpdateEquipmentAsync(
                equipmentId, body.EquipmentType, body.Label, body.Quantity, caller.AccountId, body.Notes, ct);
            return updated is null ? Results.NotFound() : Results.Ok(updated);
        });

        group.MapPatch("/{gymId:guid}/equipment/{equipmentId:guid}/status", async (
            Guid equipmentId,
            UpdateEquipmentStatusBody body,
            HttpContext ctx,
            IRequestAccountResolver auth,
            IAccountRepository accounts,
            IGymRepository gyms,
            CancellationToken ct) =>
        {
            (AccountRecord? caller, IResult? error) = await AccountEndpoints.ResolveEnrolledAccountAsync(ctx, auth, accounts, ct);
            if (error is not null || caller is null)
            {
                return error!;
            }

            bool updated = await gyms.UpdateEquipmentStatusAsync(equipmentId, body.Status, caller.AccountId, body.Notes, ct);
            return updated ? Results.NoContent() : Results.NotFound();
        });

        group.MapDelete("/{gymId:guid}/equipment/{equipmentId:guid}", async (
            Guid equipmentId,
            HttpContext ctx,
            IRequestAccountResolver auth,
            IAccountRepository accounts,
            IGymRepository gyms,
            CancellationToken ct) =>
        {
            (AccountRecord? caller, IResult? error) = await AccountEndpoints.ResolveEnrolledAccountAsync(ctx, auth, accounts, ct);
            if (error is not null || caller is null)
            {
                return error!;
            }

            bool deleted = await gyms.DeleteEquipmentAsync(equipmentId, caller.AccountId, ct);
            return deleted ? Results.NoContent() : Results.NotFound();
        });

        return app;
    }
}
