using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SyncBridge.Web.Data;
using SyncBridge.Web.Mocks;
using SyncBridge.Web.Shopify;
using SyncBridge.Web.Sync;

namespace SyncBridge.Tests;

public class SyncTests : IDisposable
{
    private readonly TestApp _app = new();
    public void Dispose() => _app.Dispose();

    [Fact]
    public async Task Pull_follows_every_page_through_rate_limits_and_the_next_pull_fetches_nothing_new()
    {
        _app.Services.GetRequiredService<MockStore>().RateLimitEvery = 3; // a 429 with Retry-After on every 3rd call

        var first = await _app.ScopeAsync((sp, _) => sp.GetRequiredService<OrderSyncService>().PullAsync("test"));
        Assert.Equal(RunStatus.Succeeded, first.Status);
        Assert.Equal(240, first.Created);
        Assert.Equal(5, first.Pages); // 240 orders at 50 per page

        var second = await _app.ScopeAsync((sp, _) => sp.GetRequiredService<OrderSyncService>().PullAsync("test"));
        Assert.Equal(0, second.Created);
        Assert.Equal(240, await _app.ScopeAsync((_, db) => db.Orders.CountAsync()));
    }

    [Fact]
    public async Task Upsert_is_idempotent_and_never_overwrites_with_an_older_version()
    {
        var order = Order(5000, DateTimeOffset.UtcNow.AddMinutes(-10), "paid", "100.00");
        var newer = order with { UpdatedAt = order.UpdatedAt.AddMinutes(5), FinancialStatus = "refunded" };

        await _app.ScopeAsync(async (sp, db) =>
        {
            var sync = sp.GetRequiredService<OrderSyncService>();
            Assert.True((await sync.UpsertAsync(order, "test")).Created);
            await db.SaveChangesAsync();
            Assert.True((await sync.UpsertAsync(newer, "test")).Updated);
            await db.SaveChangesAsync();
            Assert.False((await sync.UpsertAsync(order, "test")).Updated); // stale copy arrives late
            await db.SaveChangesAsync();
            return 0;
        });

        var stored = await _app.ScopeAsync((_, db) => db.Orders.Include(o => o.Lines).SingleAsync(o => o.ExternalId == 5000));
        Assert.Equal("refunded", stored.FinancialStatus);
        Assert.Single(stored.Lines);
        Assert.Equal(1, await _app.ScopeAsync((_, db) => db.Outbox.CountAsync(m => m.OrderId == stored.Id)));
    }

    [Fact]
    public void Link_header_parsing_finds_the_next_cursor()
    {
        const string link = "<https://shop.myshopify.com/admin/api/2025-01/orders.json?limit=50&page_info=abc%3D%3D>; rel=\"next\", <https://x/orders.json?page_info=prev>; rel=\"previous\"";
        Assert.Equal("abc==", ShopifyClient.NextPageInfo(link));
        Assert.Null(ShopifyClient.NextPageInfo("<https://x/orders.json?page_info=prev>; rel=\"previous\""));
        Assert.Null(ShopifyClient.NextPageInfo(null));
    }

    internal static ShopifyOrder Order(long id, DateTimeOffset at, string status, string total) =>
        new(id, $"#T{id}", $"buyer{id}@example.com", "USD", total, status, at, at, new ShopifyCustomer("Test", "Buyer"),
            [new ShopifyLineItem("SKU-1", "Test item", 1, decimal.Parse(total, CultureInfo.InvariantCulture).ToString("0.00", CultureInfo.InvariantCulture))]);
}
