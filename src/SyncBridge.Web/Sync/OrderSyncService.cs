using System.Globalization;
using Microsoft.EntityFrameworkCore;
using SyncBridge.Web.Data;
using SyncBridge.Web.Shopify;

namespace SyncBridge.Web.Sync;

public record UpsertResult(bool Created, bool Updated);

/// <summary>
/// Pulls orders changed since the last cursor, page by page, and upserts them by the store's order id.
/// New paid orders get an outbox message (create invoice) saved in the same transaction.
/// </summary>
public class OrderSyncService(AppDbContext db, ShopifyClient shopify, ILogger<OrderSyncService> log)
{
    public const string CursorName = "shopify.orders.updated_at";

    public async Task<SyncRun> PullAsync(string trigger, CancellationToken ct = default)
    {
        var run = new SyncRun { Trigger = trigger };
        db.SyncRuns.Add(run);
        await db.SaveChangesAsync(ct);

        var cursor = await db.SyncCursors.FindAsync([CursorName], ct) ?? db.SyncCursors.Add(new SyncCursor { Name = CursorName, Value = DateTime.UtcNow.AddDays(-30) }).Entity;
        var since = new DateTimeOffset(DateTime.SpecifyKind(cursor.Value, DateTimeKind.Utc));
        var maxSeen = cursor.Value;
        try
        {
            string? page = null;
            do
            {
                var result = await shopify.GetOrdersPageAsync(since, page, ct: ct);
                run.Pages++;
                foreach (var o in result.Orders)
                {
                    var r = await UpsertAsync(o, "pull", ct);
                    run.Fetched++;
                    if (r.Created) run.Created++;
                    if (r.Updated) run.Updated++;
                    if (o.UpdatedAt.UtcDateTime > maxSeen) maxSeen = o.UpdatedAt.UtcDateTime;
                }
                await db.SaveChangesAsync(ct); // one transaction per page: orders + their outbox messages
                page = result.NextPageInfo;
            } while (page is not null);

            cursor.Value = maxSeen;
            run.Status = RunStatus.Succeeded;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The cursor only moves after a complete run, so the next run picks up anything missed.
            log.LogError(ex, "Order sync failed after {Pages} page(s)", run.Pages);
            db.ChangeTracker.Clear();
            db.Attach(run);
            run.Status = RunStatus.Failed;
            run.Error = ex.Message;
        }
        run.FinishedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        log.LogInformation("Sync {Trigger}: {Fetched} fetched, {Created} new, {Updated} updated, {Pages} page(s), {Status}",
            trigger, run.Fetched, run.Created, run.Updated, run.Pages, run.Status);
        return run;
    }

    /// <summary>Insert or update one order. Older versions never overwrite newer ones (updated_at check).</summary>
    public async Task<UpsertResult> UpsertAsync(ShopifyOrder o, string source, CancellationToken ct = default)
    {
        var existing = db.Orders.Local.FirstOrDefault(x => x.ExternalId == o.Id)
                       ?? await db.Orders.Include(x => x.Lines).FirstOrDefaultAsync(x => x.ExternalId == o.Id, ct);
        if (existing is not null && existing.UpdatedAt >= o.UpdatedAt.UtcDateTime) return new(false, false);

        var order = existing ?? new Order { ExternalId = o.Id, OrderNumber = o.Name, CustomerName = "", CustomerEmail = "" };
        order.OrderNumber = o.Name;
        order.CustomerName = o.Customer is null ? o.Email : $"{o.Customer.FirstName} {o.Customer.LastName}".Trim();
        order.CustomerEmail = o.Email;
        order.Currency = o.Currency;
        order.Total = decimal.Parse(o.TotalPrice, CultureInfo.InvariantCulture);
        order.FinancialStatus = o.FinancialStatus;
        order.CreatedAt = o.CreatedAt.UtcDateTime;
        order.UpdatedAt = o.UpdatedAt.UtcDateTime;
        order.SyncedAt = DateTime.UtcNow;
        order.Lines.Clear();
        order.Lines.AddRange(o.LineItems.Select(l => new OrderLine { Sku = l.Sku, Title = l.Title, Quantity = l.Quantity, UnitPrice = decimal.Parse(l.Price, CultureInfo.InvariantCulture) }));

        if (existing is null)
        {
            order.Source = source;
            db.Orders.Add(order);
        }
        if (order.FinancialStatus == "paid" && order.InvoiceId is null && !await HasInvoiceMessageAsync(order, ct))
            db.Outbox.Add(new OutboxMessage { Type = "CreateInvoice", Order = order });
        return new(existing is null, existing is not null);
    }

    private async Task<bool> HasInvoiceMessageAsync(Order order, CancellationToken ct) =>
        db.Outbox.Local.Any(m => m.Order == order) || (order.Id != 0 && await db.Outbox.AnyAsync(m => m.OrderId == order.Id, ct));
}
