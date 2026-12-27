using SpotCheck.Core.Abstractions;

namespace SpotCheck.Brain;

public interface IRequestAccountResolver
{
    bool TryResolve(HttpContext context, out Guid accountId);
}

public sealed class DevTokenAccountResolver(IConfiguration config) : IRequestAccountResolver
{
    public bool TryResolve(HttpContext context, out Guid accountId)
    {
        accountId = Guid.Empty;
        if (!config.GetValue<bool>("Authentication:AllowDevToken"))
            return false;

        string? expectedToken = config["Authentication:DevToken"];
        string? authHeader = context.Request.Headers.Authorization;

        if (!string.IsNullOrEmpty(expectedToken) &&
            !string.IsNullOrEmpty(authHeader) &&
            authHeader.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            string token = authHeader["Bearer ".Length..].Trim();
            if (string.Equals(token, expectedToken, StringComparison.Ordinal))
            {
                if (Guid.TryParse(context.Request.Headers["X-Dev-Account-Id"], out Guid overrideId))
                {
                    accountId = overrideId;
                    return true;
                }

                accountId = Guid.TryParse(config["Authentication:DevAccountId"], out Guid defaultId)
                    ? defaultId
                    : Guid.Parse("00000000-0000-0000-0000-000000000001");
                return true;
            }
        }

        return false;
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
            if (!auth.TryResolve(ctx, out Guid accountId))
                return Results.Unauthorized();

            return Results.Ok(await gyms.ListVisibleGymsAsync(accountId, ct));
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
            if (!auth.TryResolve(ctx, out Guid accountId))
                return Results.Unauthorized();

            GymRecord? match = await gyms.FindBestMatchAsync(accountId, wifiSsid, lat, lon, ct);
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
            if (!auth.TryResolve(ctx, out Guid accountId))
                return Results.Unauthorized();

            await accounts.EnsureAccountAsync(accountId, $"dev:{accountId:D}", null, ct);
            GymRecord created = await gyms.CreateGymAsync(
                accountId, body.Name, body.Visibility, body.WifiSsid,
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
            if (!auth.TryResolve(ctx, out _))
                return Results.Unauthorized();

            bool updated = await gyms.PinGymLocationAsync(gymId, body.Latitude, body.Longitude, body.GeofenceRadiusMeters, ct);
            return updated ? Results.NoContent() : Results.NotFound();
        });

        group.MapGet("/{gymId:guid}/equipment", async (
            Guid gymId,
            HttpContext ctx,
            IRequestAccountResolver auth,
            IGymRepository gyms,
            CancellationToken ct) =>
        {
            if (!auth.TryResolve(ctx, out _))
                return Results.Unauthorized();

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
            if (!auth.TryResolve(ctx, out Guid accountId))
                return Results.Unauthorized();

            await accounts.EnsureAccountAsync(accountId, $"dev:{accountId:D}", null, ct);
            GymEquipmentRecord item = await gyms.AddEquipmentAsync(
                gymId, body.EquipmentType, body.Label, body.Quantity, accountId, body.Notes, ct);
            return Results.Created($"/api/gyms/{gymId}/equipment/{item.EquipmentId}", item);
        });

        group.MapPatch("/{gymId:guid}/equipment/{equipmentId:guid}/status", async (
            Guid equipmentId,
            UpdateEquipmentStatusBody body,
            HttpContext ctx,
            IRequestAccountResolver auth,
            IGymRepository gyms,
            CancellationToken ct) =>
        {
            if (!auth.TryResolve(ctx, out Guid accountId))
                return Results.Unauthorized();

            bool updated = await gyms.UpdateEquipmentStatusAsync(equipmentId, body.Status, accountId, body.Notes, ct);
            return updated ? Results.NoContent() : Results.NotFound();
        });

        return app;
    }
}
