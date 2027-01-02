using FinCore.Api.Application;
using FinCore.Api.Common;
using FinCore.Api.Contracts;

namespace FinCore.Api.Endpoints;

public static class AdminEndpoints
{
    /// <summary>Matches the role claim the token carries (see JwtAuthenticationExtensions).</summary>
    private const string AdminRole = "Admin";

    public static IEndpointRouteBuilder MapAdminEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/v1/admin/accounts", async (
            string? email,
            string? currency,
            int? page,
            int? pageSize,
            AdminService admin,
            CancellationToken ct) =>
            Results.Ok(await admin.ListAccountsAsync(email, currency, page ?? 1, pageSize ?? 20, ct)))
        .WithTags("Admin")
        .WithName("AdminListAccounts")
        .WithSummary("List every wallet, with its owner")
        .RequireAuthorization(policy => policy.RequireRole(AdminRole))
        .RequireRateLimiting(RateLimitingExtensions.ReadPolicy)
        .Produces<PageResponse<AdminAccountResponse>>()
        .ProducesProblem(StatusCodes.Status403Forbidden);

        app.MapPost("/api/v1/admin/accounts/{accountId:guid}/freeze", async (
            Guid accountId,
            HttpContext http,
            AdminService admin,
            CancellationToken ct) =>
        {
            var (account, error) = await admin.FreezeAsync(accountId, http.User.UserId(), ct);
            return error is not null
                ? ProblemMapping.ToResult(http, error)
                : Results.Ok(account);
        })
        .WithTags("Admin")
        .WithName("AdminFreezeAccount")
        .WithSummary("Stop an account from sending or receiving money")
        .RequireAuthorization(policy => policy.RequireRole(AdminRole))
        .RequireRateLimiting(RateLimitingExtensions.WritePolicy)
        .Produces<AdminAccountResponse>()
        .ProducesProblem(StatusCodes.Status403Forbidden)
        .ProducesProblem(StatusCodes.Status404NotFound);

        app.MapPost("/api/v1/admin/accounts/{accountId:guid}/unfreeze", async (
            Guid accountId,
            HttpContext http,
            AdminService admin,
            CancellationToken ct) =>
        {
            var (account, error) = await admin.UnfreezeAsync(accountId, http.User.UserId(), ct);
            return error is not null
                ? ProblemMapping.ToResult(http, error)
                : Results.Ok(account);
        })
        .WithTags("Admin")
        .WithName("AdminUnfreezeAccount")
        .WithSummary("Let a frozen account move money again")
        .RequireAuthorization(policy => policy.RequireRole(AdminRole))
        .RequireRateLimiting(RateLimitingExtensions.WritePolicy)
        .Produces<AdminAccountResponse>()
        .ProducesProblem(StatusCodes.Status403Forbidden)
        .ProducesProblem(StatusCodes.Status404NotFound);

        app.MapGet("/api/v1/admin/audit-log", async (
            string? action,
            Guid? actorUserId,
            string? targetId,
            DateTimeOffset? from,
            DateTimeOffset? to,
            int? page,
            int? pageSize,
            AuditService audit,
            CancellationToken ct) =>
            Results.Ok(await audit.ListAsync(
                action,
                actorUserId,
                targetId,
                from,
                to,
                page ?? 1,
                pageSize ?? 20,
                ct)))
        .WithTags("Admin")
        .WithName("AdminAuditLog")
        .WithSummary("Who did what: operator actions, newest first")
        .RequireAuthorization(policy => policy.RequireRole(AdminRole))
        .RequireRateLimiting(RateLimitingExtensions.ReadPolicy)
        .Produces<PageResponse<AuditEntryResponse>>()
        .ProducesProblem(StatusCodes.Status403Forbidden);

        app.MapGet("/api/v1/admin/ledger/integrity", async (
            AdminService admin,
            CancellationToken ct) =>
            Results.Ok(await admin.CheckIntegrityAsync(ct)))
        .WithTags("Admin")
        .WithName("AdminLedgerIntegrity")
        .WithSummary("Recompute every balance from the ledger and report any drift")
        .RequireAuthorization(policy => policy.RequireRole(AdminRole))
        .RequireRateLimiting(RateLimitingExtensions.ReadPolicy)
        .Produces<IntegrityResponse>()
        .ProducesProblem(StatusCodes.Status403Forbidden);

        return app;
    }
}
