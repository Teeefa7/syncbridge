using System.Text.Json;
using Hangfire;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SyncBridge.Web.Data;
using SyncBridge.Web.Shopify;
using SyncBridge.Web.Sync;

namespace SyncBridge.Web.Endpoints;

public static class WebhookEndpoints
{
    public static void MapWebhookEndpoints(this WebApplication app)
    {
        // Shopify expects a fast 200. Verify, dedupe, store, then hand the invoice work to the outbox.
        app.MapPost("/webhooks/shopify/orders-create", async (HttpRequest req, AppDbContext db, OrderSyncService sync,
            IBackgroundJobClient jobs, IOptions<ShopifyOptions> opt, ILogger<OrderSyncService> log) =>
        {
            using var reader = new StreamReader(req.Body);
            var body = await reader.ReadToEndAsync();
            if (!WebhookVerifier.IsValid(body, req.Headers["X-Shopify-Hmac-Sha256"], opt.Value.WebhookSecret))
            {
                log.LogWarning("Rejected webhook with an invalid HMAC");
                return Results.Unauthorized();
            }

            var deliveryId = req.Headers["X-Shopify-Webhook-Id"].ToString();
            if (deliveryId.Length > 0 && await db.WebhookReceipts.AnyAsync(w => w.Id == deliveryId))
                return Results.Ok(new { status = "duplicate" });

            var order = JsonSerializer.Deserialize<ShopifyOrder>(body);
            if (order is null) return Results.BadRequest();
            if (deliveryId.Length > 0) db.WebhookReceipts.Add(new WebhookReceipt { Id = deliveryId, Topic = req.Headers["X-Shopify-Topic"].ToString() });
            var r = await sync.UpsertAsync(order, "webhook");
            db.SyncRuns.Add(new SyncRun { Trigger = "webhook", Status = RunStatus.Succeeded, Fetched = 1, Created = r.Created ? 1 : 0, Updated = r.Updated ? 1 : 0, FinishedAt = DateTime.UtcNow });
            await db.SaveChangesAsync();
            jobs.Enqueue<Jobs>(j => j.DispatchOutbox());
            return Results.Ok(new { status = r.Created ? "created" : r.Updated ? "updated" : "unchanged" });
        }).DisableAntiforgery();
    }
}
