using SpotCheck.Brain.Auth;
using SpotCheck.Core.Abstractions;

namespace SpotCheck.Brain;

public static class HubAdminEndpoints
{
    public sealed record CreateInviteBody(int ExpiresInHours = 24);
    public sealed record RedeemInviteBody(string Code);
    public sealed record UpdateRoleBody(AccountRole Role);

    public sealed record HubMemberResponse(
        Guid AccountId,
        string OidcSubject,
        string? DisplayName,
        AccountRole Role);

    public static IEndpointRouteBuilder MapHubAdminEndpoints(this IEndpointRouteBuilder app)
    {
        RouteGroupBuilder group = app.MapGroup("/api/hub");

        // Any OIDC-authenticated user can redeem a valid, unexpired invite code to enroll as 'user'.
        group.MapPost("/invites/redeem", async (
            HttpContext ctx,
            RedeemInviteBody body,
            IRequestAccountResolver auth,
            IAccountRepository accounts,
            CancellationToken ct) =>
        {
            AuthenticatedCaller? caller = await auth.ResolveAsync(ctx, ct);
            if (caller is null)
            {
                return Results.Unauthorized();
            }

            if (string.IsNullOrWhiteSpace(body.Code))
            {
                return Results.BadRequest(new { code = "INVALID_CODE", message = "Invite code is required." });
            }

            AccountRecord? enrolled = await accounts.RedeemInviteAsync(
                body.Code, caller.AccountId, caller.Subject, caller.DisplayName, ct);

            if (enrolled is null)
            {
                return Results.Json(
                    new { code = "INVITE_INVALID", message = "Invite code is invalid, expired, or already used." },
                    statusCode: StatusCodes.Status400BadRequest);
            }

            return Results.Ok(AccountEndpoints.ToResponse(enrolled, caller.DisplayName ?? caller.Subject));
        });

        // Owner / Admin: list invites
        group.MapGet("/invites", async (
            HttpContext ctx,
            IRequestAccountResolver auth,
            IAccountRepository accounts,
            CancellationToken ct) =>
        {
            (AccountRecord? caller, IResult? error) = await AccountEndpoints.ResolveEnrolledAccountAsync(ctx, auth, accounts, ct);
            if (error is not null || caller is null)
            {
                return error!;
            }

            if (caller.Role is not (AccountRole.Owner or AccountRole.Admin))
            {
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            }

            return Results.Ok(await accounts.ListInvitesAsync(ct));
        });

        // Owner / Admin: create expiring invite code
        group.MapPost("/invites", async (
            HttpContext ctx,
            CreateInviteBody body,
            IRequestAccountResolver auth,
            IAccountRepository accounts,
            CancellationToken ct) =>
        {
            (AccountRecord? caller, IResult? error) = await AccountEndpoints.ResolveEnrolledAccountAsync(ctx, auth, accounts, ct);
            if (error is not null || caller is null)
            {
                return error!;
            }

            if (caller.Role is not (AccountRole.Owner or AccountRole.Admin))
            {
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            }

            int hours = Math.Clamp(body.ExpiresInHours, 1, 24 * 14);
            HubInviteRecord created = await accounts.CreateInviteAsync(caller.AccountId, TimeSpan.FromHours(hours), ct);
            return Results.Created($"/api/hub/invites/{created.Code}", created);
        });

        // Owner / Admin: list hub members
        group.MapGet("/members", async (
            HttpContext ctx,
            IRequestAccountResolver auth,
            IAccountRepository accounts,
            CancellationToken ct) =>
        {
            (AccountRecord? caller, IResult? error) = await AccountEndpoints.ResolveEnrolledAccountAsync(ctx, auth, accounts, ct);
            if (error is not null || caller is null)
            {
                return error!;
            }

            if (caller.Role is not (AccountRole.Owner or AccountRole.Admin))
            {
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            }

            IReadOnlyList<AccountRecord> list = await accounts.ListAccountsAsync(ct);
            List<HubMemberResponse> resp = list
                .Select(a => new HubMemberResponse(a.AccountId, a.OidcSubject, a.DisplayName, a.Role))
                .ToList();
            return Results.Ok(resp);
        });

        // Owner / Admin: promote user -> admin or demote admin -> user (owner is strictly protected)
        group.MapPatch("/members/{targetAccountId:guid}/role", async (
            Guid targetAccountId,
            UpdateRoleBody body,
            HttpContext ctx,
            IRequestAccountResolver auth,
            IAccountRepository accounts,
            CancellationToken ct) =>
        {
            (AccountRecord? caller, IResult? error) = await AccountEndpoints.ResolveEnrolledAccountAsync(ctx, auth, accounts, ct);
            if (error is not null || caller is null)
            {
                return error!;
            }

            if (caller.Role is not (AccountRole.Owner or AccountRole.Admin))
            {
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            }

            if (body.Role == AccountRole.Owner)
            {
                return Results.Json(
                    new { code = "OWNER_PROTECTED", message = "Owner role cannot be assigned via this endpoint." },
                    statusCode: StatusCodes.Status403Forbidden);
            }

            AccountRecord? target = await accounts.FindByAccountIdAsync(targetAccountId, ct);
            if (target is null)
            {
                return Results.NotFound();
            }

            if (target.Role == AccountRole.Owner)
            {
                return Results.Json(
                    new { code = "OWNER_PROTECTED", message = "An owner's role cannot be degraded." },
                    statusCode: StatusCodes.Status403Forbidden);
            }

            AccountRecord? updated = await accounts.UpdateRoleAsync(targetAccountId, body.Role, ct);
            return updated is null
                ? Results.StatusCode(StatusCodes.Status403Forbidden)
                : Results.Ok(new HubMemberResponse(updated.AccountId, updated.OidcSubject, updated.DisplayName, updated.Role));
        });

        // Owner / Admin: permanently delete another member (owner is strictly protected)
        group.MapDelete("/members/{targetAccountId:guid}", async (
            Guid targetAccountId,
            HttpContext ctx,
            IRequestAccountResolver auth,
            IAccountRepository accounts,
            SessionHub hub,
            CancellationToken ct) =>
        {
            (AccountRecord? caller, IResult? error) = await AccountEndpoints.ResolveEnrolledAccountAsync(ctx, auth, accounts, ct);
            if (error is not null || caller is null)
            {
                return error!;
            }

            if (caller.Role is not (AccountRole.Owner or AccountRole.Admin))
            {
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            }

            if (targetAccountId == caller.AccountId)
            {
                return Results.BadRequest(new { code = "CANNOT_DELETE_SELF", message = "You cannot delete your own account here." });
            }

            AccountRecord? target = await accounts.FindByAccountIdAsync(targetAccountId, ct);
            if (target is null)
            {
                return Results.NotFound();
            }

            if (target.Role == AccountRole.Owner)
            {
                return Results.Json(
                    new { code = "OWNER_PROTECTED", message = "An owner cannot be deleted." },
                    statusCode: StatusCodes.Status403Forbidden);
            }

            if (!await accounts.DeleteAccountAsync(targetAccountId, ct))
            {
                return Results.NotFound();
            }

            hub.RemoveAccount(targetAccountId);
            return Results.NoContent();
        });

        return app;
    }
}
