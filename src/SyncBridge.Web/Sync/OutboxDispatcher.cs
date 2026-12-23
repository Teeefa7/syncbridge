using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SyncBridge.Web.Accounting;
using SyncBridge.Web.Data;

namespace SyncBridge.Web.Sync;

/// <summary>
/// Sends pending outbox messages to the accounting API. Temporary failures are retried with exponential backoff;
/// validation errors and messages that fail 5 times go to the dead-letter list for a person to look at.
/// </summary>
public class OutboxDispatcher(AppDbContext db, AccountingClient accounting, IOptions<AccountingOptions> options, ILogger<OutboxDispatcher> log)
{
    public const int MaxAttempts = 5;
    public static TimeSpan Backoff(int attempts) => TimeSpan.FromSeconds(30 * Math.Pow(2, attempts - 1)); // 30s, 1m, 2m, 4m

    public async Task<int> DispatchAsync(int batchSize = 50, CancellationToken ct = default)
    {
        var now = DateTime.UtcNow;
        var due = await db.Outbox.Include(m => m.Order!).ThenInclude(o => o.Lines)
            .Where(m => m.Status == OutboxStatus.Pending && m.NextAttemptAt <= now)
            .OrderBy(m => m.Id).Take(batchSize).ToListAsync(ct);

        var sent = 0;
        foreach (var m in due)
        {
            m.Attempts++;
            var r = await accounting.CreateInvoiceAsync(m.Order!, options.Value.CompanyId, ct);
            if (r.Success)
            {
                m.Status = OutboxStatus.Sent;
                m.SentAt = DateTime.UtcNow;
                m.LastError = null;
                m.Order!.InvoiceId = r.InvoiceId;
                sent++;
            }
            else if (!r.Retryable || m.Attempts >= MaxAttempts)
            {
                m.Status = OutboxStatus.DeadLetter;
                m.LastError = r.Error;
                log.LogWarning("Outbox {Id} for order {Order} moved to dead letters: {Error}", m.Id, m.Order!.OrderNumber, r.Error);
            }
            else
            {
                m.NextAttemptAt = DateTime.UtcNow + Backoff(m.Attempts);
                m.LastError = r.Error;
            }
            await db.SaveChangesAsync(ct);
        }
        if (due.Count > 0) log.LogInformation("Outbox: {Sent} of {Due} sent", sent, due.Count);
        return sent;
    }

    public async Task<bool> RetryAsync(int id, CancellationToken ct = default)
    {
        var m = await db.Outbox.FindAsync([id], ct);
        if (m is null || m.Status != OutboxStatus.DeadLetter) return false;
        m.Status = OutboxStatus.Pending;
        m.Attempts = 0;
        m.NextAttemptAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        return true;
    }
}
