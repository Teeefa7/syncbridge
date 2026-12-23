namespace SyncBridge.Web.Data;

public class Order
{
    public int Id { get; set; }
    /// <summary>The store's own order id. Unique: the same order is never stored twice.</summary>
    public long ExternalId { get; set; }
    public required string OrderNumber { get; set; }
    public required string CustomerName { get; set; }
    public required string CustomerEmail { get; set; }
    public string Currency { get; set; } = "USD";
    public decimal Total { get; set; }
    public string FinancialStatus { get; set; } = "paid";
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
    public DateTime SyncedAt { get; set; } = DateTime.UtcNow;
    public string Source { get; set; } = "pull"; // pull | webhook
    public string? InvoiceId { get; set; }
    public List<OrderLine> Lines { get; set; } = [];
}

public class OrderLine
{
    public int Id { get; set; }
    public int OrderId { get; set; }
    public required string Sku { get; set; }
    public required string Title { get; set; }
    public int Quantity { get; set; }
    public decimal UnitPrice { get; set; }
}

public enum RunStatus { Running, Succeeded, Failed }

public class SyncRun
{
    public int Id { get; set; }
    public required string Trigger { get; set; } // schedule | manual | webhook
    public DateTime StartedAt { get; set; } = DateTime.UtcNow;
    public DateTime? FinishedAt { get; set; }
    public RunStatus Status { get; set; } = RunStatus.Running;
    public int Pages { get; set; }
    public int Fetched { get; set; }
    public int Created { get; set; }
    public int Updated { get; set; }
    public string? Error { get; set; }
}

public class SyncCursor
{
    public required string Name { get; set; }
    public DateTime Value { get; set; }
}

public enum OutboxStatus { Pending, Sent, DeadLetter }

/// <summary>
/// Work to push to the accounting system, saved in the same transaction as the order (transactional outbox).
/// A dispatcher sends it with retries; nothing is lost if the accounting API is down.
/// </summary>
public class OutboxMessage
{
    public int Id { get; set; }
    public required string Type { get; set; }
    public int OrderId { get; set; }
    public Order? Order { get; set; }
    public OutboxStatus Status { get; set; } = OutboxStatus.Pending;
    public int Attempts { get; set; }
    public DateTime NextAttemptAt { get; set; } = DateTime.UtcNow;
    public string? LastError { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? SentAt { get; set; }
}

/// <summary>Webhook delivery ids already handled, so the store's retries are processed once.</summary>
public class WebhookReceipt
{
    public required string Id { get; set; }
    public required string Topic { get; set; }
    public DateTime ReceivedAt { get; set; } = DateTime.UtcNow;
}
