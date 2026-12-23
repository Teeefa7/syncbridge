using System.Globalization;
using System.Net.Http.Json;
using System.Text.RegularExpressions;

namespace SyncBridge.Web.Shopify;

public class ShopifyOptions
{
    public string BaseUrl { get; set; } = "";
    public string AccessToken { get; set; } = "";
    public string WebhookSecret { get; set; } = "";
    public string ApiVersion { get; set; } = "2025-01";
}

/// <summary>Typed client for the Shopify Admin REST API. Retries, timeouts and the circuit breaker come from the resilience handler.</summary>
public partial class ShopifyClient(HttpClient http)
{
    public async Task<OrdersPage> GetOrdersPageAsync(DateTimeOffset updatedSince, string? pageInfo, int limit = 50, CancellationToken ct = default)
    {
        // Shopify cursor pagination: the first call filters; later calls pass only page_info from the Link header.
        var url = pageInfo is null
            ? $"orders.json?status=any&limit={limit}&order=updated_at+asc&updated_at_min={Uri.EscapeDataString(updatedSince.ToString("O", CultureInfo.InvariantCulture))}"
            : $"orders.json?limit={limit}&page_info={Uri.EscapeDataString(pageInfo)}";
        using var res = await http.GetAsync(url, ct);
        res.EnsureSuccessStatusCode();
        var body = await res.Content.ReadFromJsonAsync<ShopifyOrdersResponse>(ct) ?? new([]);
        var link = res.Headers.TryGetValues("Link", out var values) ? string.Join(',', values) : null;
        return new OrdersPage(body.Orders, NextPageInfo(link));
    }

    public static string? NextPageInfo(string? linkHeader)
    {
        if (string.IsNullOrEmpty(linkHeader)) return null;
        var m = NextLink().Match(linkHeader);
        return m.Success ? Uri.UnescapeDataString(m.Groups[1].Value) : null;
    }

    [GeneratedRegex(@"<[^>]*[?&]page_info=([^&>]+)[^>]*>;\s*rel=""next""")]
    private static partial Regex NextLink();
}
