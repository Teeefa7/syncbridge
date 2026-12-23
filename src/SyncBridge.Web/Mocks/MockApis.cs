using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;
using SyncBridge.Web.Shopify;

namespace SyncBridge.Web.Mocks;

/// <summary>
/// Stand-ins for the Shopify Admin API and a QuickBooks-style accounting API, so the whole sync runs
/// with no accounts. They behave like the real ones where it matters: cursor pagination with Link headers,
/// 429 rate limits with Retry-After, HMAC-signed webhooks, occasional 503s and validation errors.
/// Point Shopify:BaseUrl and Accounting:BaseUrl at the real services to use them instead.
/// </summary>
public class MockStore
{
    private readonly object _lock = new();
    private readonly List<ShopifyOrder> _orders = [];
    private long _nextId = 5_810_000_100;
    private int _shopifyCalls, _accountingCalls, _invoiceNo = 1040;
    public int RateLimitEvery { get; set; } = 7;
    public int AccountingFailEvery { get; set; } = 9;

    private static readonly (string Sku, string Title, decimal Price)[] Catalog =
    [
        ("TNT-2P", "Ridgeline 2P Tent", 349m), ("BPK-30", "Trailhead 30L Pack", 129m), ("BT-GRN", "Granite Hiking Boot", 189m),
        ("JKT-STM", "Storm Shell Jacket", 249m), ("HL-400", "Headlamp 400", 49m), ("TP-PR", "Trekking Poles", 119m),
        ("SB-5C", "Down Sleeping Bag", 299m), ("WF-PRO", "Water Filter Pro", 69m), ("ML-BL", "Merino Base Layer", 89m),
    ];
    private static readonly string[] First = ["Emma", "Liam", "Sofia", "Noah", "Mia", "Lucas", "Amira", "Yusuf", "Chloe", "Daniel", "Hana", "Omar", "Ava", "Leo"];
    private static readonly string[] Last = ["Johnson", "Martin", "Rossi", "Khan", "Schmidt", "Nguyen", "Lopez", "Haddad", "Brown", "Kowalski"];

    public MockStore()
    {
        // 240 orders over the last 30 days, busier at weekends and with day-to-day noise, so the charts look like a real shop.
        var rnd = new Random(11);
        var now = DateTimeOffset.UtcNow;
        var today = new DateTimeOffset(now.UtcDateTime.Date, TimeSpan.Zero);
        var weights = Enumerable.Range(0, 30).Select(d =>
        {
            var day = today.AddDays(d - 29);
            var w = day.DayOfWeek switch { DayOfWeek.Saturday => 1.45, DayOfWeek.Sunday => 1.3, DayOfWeek.Monday => 0.8, DayOfWeek.Friday => 1.15, _ => 1.0 };
            w *= 0.65 + rnd.NextDouble() * 0.7;
            return d == 29 ? w * Math.Max(0.15, (now - today).TotalHours / 24) : w;
        }).ToArray();
        var counts = weights.Select(w => (int)Math.Floor(w / weights.Sum() * 240)).ToArray();
        for (var k = 0; counts.Sum() < 240; k++) counts[k % 30 == 29 ? 0 : k % 30]++;
        var times = new List<DateTimeOffset>();
        for (var d = 0; d < 30; d++)
        {
            var dayStart = today.AddDays(d - 29);
            var span = (d == 29 ? now - dayStart : TimeSpan.FromDays(1)).TotalMinutes;
            for (var j = 0; j < counts[d]; j++) times.Add(dayStart.AddMinutes(rnd.NextDouble() * Math.Max(span - 1, 1)));
        }
        times.Sort();
        for (var i = 0; i < times.Count; i++) Add(rnd, times[i], i is 37 or 141 ? "no-email-on-file" : null);
    }

    public ShopifyOrder AddNew() { lock (_lock) return Add(new Random(), DateTimeOffset.UtcNow, null); }

    private ShopifyOrder Add(Random rnd, DateTimeOffset created, string? email)
    {
        var f = First[rnd.Next(First.Length)]; var l = Last[rnd.Next(Last.Length)];
        var lines = Enumerable.Range(0, rnd.Next(1, 4)).Select(_ => Catalog[rnd.Next(Catalog.Length)])
            .Select(c => new ShopifyLineItem(c.Sku, c.Title, rnd.Next(10) < 8 ? 1 : 2, c.Price.ToString("0.00", CultureInfo.InvariantCulture))).ToList();
        var total = lines.Sum(x => decimal.Parse(x.Price, CultureInfo.InvariantCulture) * x.Quantity);
        var status = rnd.Next(20) == 0 ? "pending" : rnd.Next(25) == 0 ? "refunded" : "paid";
        var updated = status == "refunded" ? created.AddHours(rnd.Next(2, 48)) : created;
        var id = _nextId++;
        var o = new ShopifyOrder(id, $"#{1000 + (id - 5_810_000_100)}", email ?? $"{f.ToLowerInvariant()}.{l.ToLowerInvariant()}@example.com", "USD",
            total.ToString("0.00", CultureInfo.InvariantCulture), status, created, updated, new ShopifyCustomer(f, l), lines);
        _orders.Add(o);
        return o;
    }

    public (List<ShopifyOrder> Page, int? Next, bool RateLimited) Query(DateTimeOffset? since, int offset, int limit)
    {
        lock (_lock)
        {
            if (RateLimitEvery > 0 && ++_shopifyCalls % RateLimitEvery == 0) return ([], null, true);
            var now = DateTimeOffset.UtcNow;
            var all = _orders.Where(o => o.CreatedAt <= now && (since is null || o.UpdatedAt >= since)).OrderBy(o => o.UpdatedAt).ThenBy(o => o.Id).ToList();
            var page = all.Skip(offset).Take(limit).ToList();
            return (page, offset + limit < all.Count ? offset + limit : null, false);
        }
    }

    public (int Status, string? InvoiceId, string? Error) CreateInvoice(JsonElement body)
    {
        lock (_lock)
        {
            if (AccountingFailEvery > 0 && ++_accountingCalls % AccountingFailEvery == 0) return (503, null, "Service temporarily unavailable");
            var email = body.GetProperty("CustomerRef").GetProperty("email").GetString() ?? "";
            if (!email.Contains('@')) return (400, null, "ValidationFault: Customer email is not a valid address");
            return (201, $"INV-{++_invoiceNo}", null);
        }
    }
}

public static class MockApis
{
    public static void MapMockApis(this WebApplication app)
    {
        var shop = app.MapGroup("/mock/shopify/admin/api/{version}").ExcludeFromDescription();

        shop.MapGet("/orders.json", (HttpContext http, MockStore store, string? updated_at_min, string? page_info, int limit = 50) =>
        {
            // page_info is an opaque cursor that carries the original filter, like Shopify's.
            DateTimeOffset? since = null; var offset = 0;
            if (page_info is not null)
            {
                var parts = Encoding.UTF8.GetString(Convert.FromBase64String(page_info)).Split('|');
                offset = int.Parse(parts[0]);
                since = parts[1].Length > 0 ? DateTimeOffset.Parse(parts[1], CultureInfo.InvariantCulture) : null;
            }
            else if (updated_at_min is not null) since = DateTimeOffset.Parse(updated_at_min, CultureInfo.InvariantCulture);

            var (page, next, limited) = store.Query(since, offset, Math.Clamp(limit, 1, 250));
            if (limited)
            {
                http.Response.Headers.RetryAfter = "1";
                return Results.Json(new { errors = "Exceeded 2 calls per second for api client. Reduce request rates to resume uninterrupted service." }, statusCode: 429);
            }
            if (next is not null)
            {
                var cursor = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{next}|{since?.ToString("O", CultureInfo.InvariantCulture)}"));
                http.Response.Headers.Append("Link", $"<{http.Request.Scheme}://{http.Request.Host}{http.Request.Path}?limit={limit}&page_info={Uri.EscapeDataString(cursor)}>; rel=\"next\"");
            }
            return Results.Json(new { orders = page });
        });

        // Demo helper: creates a new order in the mock store and delivers it to our webhook, signed like Shopify does.
        app.MapPost("/mock/shopify/send-webhook", async (HttpContext http, MockStore store, IHttpClientFactory factory, IOptions<ShopifyOptions> opt) =>
        {
            var order = store.AddNew();
            var json = JsonSerializer.Serialize(order);
            var req = new HttpRequestMessage(HttpMethod.Post, $"{http.Request.Scheme}://{http.Request.Host}/webhooks/shopify/orders-create")
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json"),
            };
            req.Headers.Add("X-Shopify-Topic", "orders/create");
            req.Headers.Add("X-Shopify-Webhook-Id", Guid.NewGuid().ToString());
            req.Headers.Add("X-Shopify-Shop-Domain", "northwind-outfitters.myshopify.com");
            req.Headers.Add("X-Shopify-Hmac-Sha256", WebhookVerifier.Sign(json, opt.Value.WebhookSecret));
            var res = await factory.CreateClient("self").SendAsync(req);
            return Results.Redirect($"/?webhook={(int)res.StatusCode}&order={Uri.EscapeDataString(order.Name)}");
        }).DisableAntiforgery().ExcludeFromDescription();

        app.MapPost("/mock/accounting/v3/company/{companyId}/invoice", (string companyId, JsonElement body, MockStore store) =>
        {
            var (status, id, error) = store.CreateInvoice(body);
            return status == 201
                ? Results.Json(new { Invoice = new { Id = id, DocNumber = body.GetProperty("DocNumber").GetString() } }, statusCode: 201)
                : Results.Json(new { Fault = new { Error = new[] { new { Message = error } } } }, statusCode: status);
        }).ExcludeFromDescription();
    }
}
