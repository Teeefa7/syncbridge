using System.Net;
using System.Net.Http.Json;
using SyncBridge.Web.Data;

namespace SyncBridge.Web.Accounting;

public class AccountingOptions
{
    public string BaseUrl { get; set; } = "";
    public string CompanyId { get; set; } = "123";
    public string AccessToken { get; set; } = "";
}

public record InvoiceResult(bool Success, string? InvoiceId, bool Retryable, string? Error);

/// <summary>Creates invoices in a QuickBooks-style accounting API.</summary>
public class AccountingClient(HttpClient http)
{
    public async Task<InvoiceResult> CreateInvoiceAsync(Order order, string companyId, CancellationToken ct = default)
    {
        var payload = new
        {
            CustomerRef = new { name = order.CustomerName, email = order.CustomerEmail },
            DocNumber = order.OrderNumber,
            TxnDate = order.CreatedAt.ToString("yyyy-MM-dd"),
            CurrencyRef = order.Currency,
            Line = order.Lines.Select(l => new { Description = l.Title, Sku = l.Sku, Qty = l.Quantity, UnitPrice = l.UnitPrice, Amount = l.UnitPrice * l.Quantity }),
            PrivateNote = $"Shopify order {order.ExternalId}",
        };
        try
        {
            using var res = await http.PostAsJsonAsync($"v3/company/{companyId}/invoice", payload, PascalCase, ct);
            if (res.IsSuccessStatusCode)
            {
                var body = await res.Content.ReadFromJsonAsync<InvoiceResponse>(ct);
                return new InvoiceResult(true, body?.Invoice.Id, false, null);
            }
            var detail = await res.Content.ReadAsStringAsync(ct);
            var retryable = res.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.RequestTimeout || (int)res.StatusCode >= 500;
            return new InvoiceResult(false, null, retryable, $"{(int)res.StatusCode} {res.ReasonPhrase}: {Trim(detail)}");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or Polly.CircuitBreaker.BrokenCircuitException or Polly.Timeout.TimeoutRejectedException)
        {
            return new InvoiceResult(false, null, true, ex.Message);
        }
    }

    // QuickBooks uses PascalCase property names.
    private static readonly System.Text.Json.JsonSerializerOptions PascalCase = new();
    private static string Trim(string s) => s.Length > 300 ? s[..300] : s;
    private record InvoiceResponse(InvoiceBody Invoice);
    private record InvoiceBody(string Id, string DocNumber);
}
