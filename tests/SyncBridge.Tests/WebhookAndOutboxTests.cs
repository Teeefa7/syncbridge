using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SyncBridge.Web.Data;
using SyncBridge.Web.Mocks;
using SyncBridge.Web.Shopify;
using SyncBridge.Web.Sync;

namespace SyncBridge.Tests;

public class WebhookAndOutboxTests : IDisposable
{
    private readonly TestApp _app = new();
    public void Dispose() => _app.Dispose();

    private async Task<HttpResponseMessage> Deliver(string json, string signature, string deliveryId)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, "/webhooks/shopify/orders-create") { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        req.Headers.Add("X-Shopify-Hmac-Sha256", signature);
        req.Headers.Add("X-Shopify-Webhook-Id", deliveryId);
        req.Headers.Add("X-Shopify-Topic", "orders/create");
        return await _app.CreateClient().SendAsync(req);
    }

    [Fact]
    public async Task Webhook_with_a_bad_signature_is_rejected_and_nothing_is_stored()
    {
        var json = JsonSerializer.Serialize(SyncTests.Order(7001, DateTimeOffset.UtcNow, "paid", "49.00"));
        var res = await Deliver(json, WebhookVerifier.Sign(json, "wrong_secret"), "d-1");
        Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
        Assert.Equal(0, await _app.ScopeAsync((_, db) => db.Orders.CountAsync()));
    }

    [Fact]
    public async Task Signed_webhook_stores_the_order_once_even_when_Shopify_redelivers()
    {
        var json = JsonSerializer.Serialize(SyncTests.Order(7002, DateTimeOffset.UtcNow, "paid", "49.00"));
        var sig = WebhookVerifier.Sign(json, TestApp.Secret);

        Assert.Contains("created", await (await Deliver(json, sig, "d-2")).Content.ReadAsStringAsync());
        Assert.Contains("duplicate", await (await Deliver(json, sig, "d-2")).Content.ReadAsStringAsync());

        Assert.Equal(1, await _app.ScopeAsync((_, db) => db.Orders.CountAsync(o => o.ExternalId == 7002 && o.Source == "webhook")));
        Assert.Equal(1, await _app.ScopeAsync((_, db) => db.Outbox.CountAsync()));
    }

    [Fact]
    public async Task Outbox_sends_invoices_and_dead_letters_validation_errors_right_away()
    {
        var store = _app.Services.GetRequiredService<MockStore>();
        store.AccountingFailEvery = 0;
        await _app.ScopeAsync(async (sp, db) =>
        {
            var sync = sp.GetRequiredService<OrderSyncService>();
            await sync.UpsertAsync(SyncTests.Order(8001, DateTimeOffset.UtcNow, "paid", "120.00"), "test");
            await sync.UpsertAsync(SyncTests.Order(8002, DateTimeOffset.UtcNow, "paid", "80.00") with { Email = "no-email-on-file" }, "test");
            await sync.UpsertAsync(SyncTests.Order(8003, DateTimeOffset.UtcNow, "pending", "30.00"), "test"); // not paid: no invoice
            await db.SaveChangesAsync();
            return await sp.GetRequiredService<OutboxDispatcher>().DispatchAsync();
        });

        var messages = await _app.ScopeAsync((_, db) => db.Outbox.Include(m => m.Order).ToListAsync());
        Assert.Equal(2, messages.Count);
        var ok = messages.Single(m => m.Order!.ExternalId == 8001);
        Assert.Equal(OutboxStatus.Sent, ok.Status);
        Assert.StartsWith("INV-", ok.Order!.InvoiceId);
        var bad = messages.Single(m => m.Order!.ExternalId == 8002);
        Assert.Equal(OutboxStatus.DeadLetter, bad.Status);
        Assert.Equal(1, bad.Attempts); // 400 is not retried
        Assert.Contains("ValidationFault", bad.LastError);

        Assert.True(await _app.ScopeAsync((sp, _) => sp.GetRequiredService<OutboxDispatcher>().RetryAsync(bad.Id)));
        Assert.Equal(OutboxStatus.Pending, (await _app.ScopeAsync((_, db) => db.Outbox.SingleAsync(m => m.Id == bad.Id))).Status);
    }

    [Fact]
    public async Task Temporary_accounting_outage_is_retried_later_with_backoff()
    {
        var store = _app.Services.GetRequiredService<MockStore>();
        store.AccountingFailEvery = 1; // every call fails with 503, including the client's own quick retries
        await _app.ScopeAsync(async (sp, db) =>
        {
            await sp.GetRequiredService<OrderSyncService>().UpsertAsync(SyncTests.Order(9001, DateTimeOffset.UtcNow, "paid", "60.00"), "test");
            await db.SaveChangesAsync();
            return await sp.GetRequiredService<OutboxDispatcher>().DispatchAsync();
        });

        var m = await _app.ScopeAsync((_, db) => db.Outbox.SingleAsync());
        Assert.Equal(OutboxStatus.Pending, m.Status);
        Assert.Equal(1, m.Attempts);
        Assert.True(m.NextAttemptAt > DateTime.UtcNow.AddSeconds(20));
        Assert.Contains("503", m.LastError);
        Assert.Equal(TimeSpan.FromMinutes(4), OutboxDispatcher.Backoff(4));
    }

    [Fact]
    public async Task Test_webhook_button_delivers_a_signed_order_end_to_end()
    {
        var res = await _app.CreateClient(new() { AllowAutoRedirect = false }).PostAsync("/mock/shopify/send-webhook", null);
        Assert.Contains("webhook=200", res.Headers.Location?.OriginalString);
        Assert.Equal(1, await _app.ScopeAsync((_, db) => db.Orders.CountAsync(o => o.Source == "webhook")));
    }

    [Fact]
    public async Task Health_check_and_pages_respond()
    {
        var c = _app.CreateClient();
        Assert.Equal("Healthy", await c.GetStringAsync("/health"));
        foreach (var page in new[] { "/", "/Orders", "/Failures" })
            Assert.Equal(HttpStatusCode.OK, (await c.GetAsync(page)).StatusCode);
    }
}
