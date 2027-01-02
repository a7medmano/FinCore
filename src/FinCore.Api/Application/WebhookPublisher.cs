using System.Text.Json;
using FinCore.Domain;
using FinCore.Infrastructure.Persistence;

namespace FinCore.Api.Application;

/// <summary>
/// Writes an event into the outbox, in the caller's transaction.
///
/// It is called from inside the money paths and it only ever adds a row to the change tracker, so
/// the event and the posting commit or roll back together. Nothing is sent from here: sending
/// inside a database transaction is how a slow receiver turns into a locked ledger.
/// </summary>
public static class WebhookPublisher
{
    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web);

    /// <summary>The payload a receiver gets: a stable id, the type, the time, and the data.</summary>
    public sealed record Envelope(Guid Id, string Type, DateTimeOffset CreatedAt, object Data);

    public static void PublishJournal(
        AppDbContext dbContext,
        TimeProvider timeProvider,
        JournalEntry entry,
        Guid userId,
        long feeMinor,
        string? reversalOf = null)
    {
        string? type = entry.Kind switch
        {
            JournalKind.Transfer => WebhookEventTypes.TransferPosted,
            JournalKind.Deposit => WebhookEventTypes.DepositPosted,
            JournalKind.Withdrawal => WebhookEventTypes.WithdrawalPosted,
            JournalKind.Reversal => WebhookEventTypes.TransferReversed,
            _ => null,
        };

        if (type is null)
        {
            return;
        }

        Publish(dbContext, timeProvider, userId, type, new
        {
            reference = entry.Reference,
            kind = entry.Kind.ToString(),
            status = entry.Status.ToString(),
            currency = entry.Lines.Count == 0 ? string.Empty : entry.Lines[0].Currency,
            amountMinor = entry.Lines
                .Where(line => line.Direction == EntryDirection.Debit)
                .Sum(line => line.AmountMinor),
            feeMinor,
            reversalOf,
            description = entry.Description,
            lines = entry.Lines.Select(line => new
            {
                accountId = line.AccountId,
                direction = line.Direction.ToString(),
                amountMinor = line.AmountMinor,
            }),
        });
    }

    public static void PublishAccountStatus(AppDbContext dbContext, TimeProvider timeProvider, Account account, string type) =>
        Publish(dbContext, timeProvider, account.UserId ?? Guid.Empty, type, new
        {
            accountId = account.Id,
            code = account.Code,
            currency = account.Currency,
            status = account.Status.ToString(),
        });

    public static void Publish(
        AppDbContext dbContext,
        TimeProvider timeProvider,
        Guid userId,
        string type,
        object data)
    {
        if (userId == Guid.Empty)
        {
            return;
        }

        var now = timeProvider.GetUtcNow();
        Guid id = Guid.CreateVersion7();
        string payload = JsonSerializer.Serialize(new Envelope(id, type, now, data), SerializerOptions);

        dbContext.WebhookEvents.Add(WebhookEvent.Enqueue(id, userId, type, payload, now));
    }
}
