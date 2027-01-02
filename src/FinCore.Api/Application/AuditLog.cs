using FinCore.Api.Common;
using FinCore.Api.Contracts;
using FinCore.Domain;
using FinCore.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace FinCore.Api.Application;

/// <summary>
/// Writing an audit entry. It is a static helper rather than a service on purpose: every caller
/// already holds the <see cref="AppDbContext"/> it is about to save, and the entry has to travel in
/// that same save. A service injected beside it would make it possible to forget.
/// </summary>
public static class AuditLog
{
    public static void Record(
        AppDbContext dbContext,
        Guid? actorUserId,
        string action,
        string targetType,
        string? targetId,
        string summary,
        string? correlationId = null) =>
        dbContext.AuditEntries.Add(
            AuditEntry.Record(actorUserId, action, targetType, targetId, summary, correlationId));
}

/// <summary>Reading it back: an admin-only, paginated, filterable view of what operators did.</summary>
public sealed class AuditService(AppDbContext dbContext)
{
    public async Task<PageResponse<AuditEntryResponse>> ListAsync(
        string? action,
        Guid? actorUserId,
        string? targetId,
        DateTimeOffset? from,
        DateTimeOffset? to,
        int page,
        int pageSize,
        CancellationToken cancellationToken)
    {
        var (normalisedPage, normalisedSize) = Paging.Normalise(page, pageSize);

        var query = dbContext.AuditEntries.AsNoTracking();

        if (!string.IsNullOrWhiteSpace(action))
        {
            string needle = action.Trim();
            query = query.Where(entry => entry.Action == needle);
        }

        if (actorUserId is not null)
        {
            query = query.Where(entry => entry.ActorUserId == actorUserId.Value);
        }

        if (!string.IsNullOrWhiteSpace(targetId))
        {
            string needle = targetId.Trim();
            query = query.Where(entry => entry.TargetId == needle);
        }

        if (from is not null)
        {
            query = query.Where(entry => entry.CreatedAt >= from.Value);
        }

        if (to is not null)
        {
            query = query.Where(entry => entry.CreatedAt <= to.Value);
        }

        int total = await query.CountAsync(cancellationToken);

        var rows = await query
            .OrderByDescending(entry => entry.CreatedAt)
            .ThenByDescending(entry => entry.Id)
            .Skip((normalisedPage - 1) * normalisedSize)
            .Take(normalisedSize)
            .Select(entry => new
            {
                entry,
                ActorEmail = dbContext.Users
                    .Where(user => user.Id == entry.ActorUserId)
                    .Select(user => user.Email)
                    .FirstOrDefault(),
            })
            .ToListAsync(cancellationToken);

        var items = rows
            .Select(row => new AuditEntryResponse(
                row.entry.Id,
                row.entry.ActorUserId,
                row.ActorEmail,
                row.entry.Action,
                row.entry.TargetType,
                row.entry.TargetId,
                row.entry.Summary,
                row.entry.CorrelationId,
                row.entry.CreatedAt))
            .ToList();

        return Paging.ToResponse(items, normalisedPage, normalisedSize, total);
    }
}
