using System.Text.Json.Serialization;

namespace SyncBridge.Web.Shopify;

// Subset of the Shopify Admin REST order payload that the sync needs.
public record ShopifyOrder(
    [property: JsonPropertyName("id")] long Id,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("email")] string Email,
    [property: JsonPropertyName("currency")] string Currency,
    [property: JsonPropertyName("total_price")] string TotalPrice,
    [property: JsonPropertyName("financial_status")] string FinancialStatus,
    [property: JsonPropertyName("created_at")] DateTimeOffset CreatedAt,
    [property: JsonPropertyName("updated_at")] DateTimeOffset UpdatedAt,
    [property: JsonPropertyName("customer")] ShopifyCustomer? Customer,
    [property: JsonPropertyName("line_items")] List<ShopifyLineItem> LineItems);

public record ShopifyCustomer(
    [property: JsonPropertyName("first_name")] string FirstName,
    [property: JsonPropertyName("last_name")] string LastName);

public record ShopifyLineItem(
    [property: JsonPropertyName("sku")] string Sku,
    [property: JsonPropertyName("title")] string Title,
    [property: JsonPropertyName("quantity")] int Quantity,
    [property: JsonPropertyName("price")] string Price);

public record ShopifyOrdersResponse([property: JsonPropertyName("orders")] List<ShopifyOrder> Orders);

public record OrdersPage(List<ShopifyOrder> Orders, string? NextPageInfo);
