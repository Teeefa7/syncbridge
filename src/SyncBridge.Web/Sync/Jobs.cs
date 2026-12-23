using Hangfire;

namespace SyncBridge.Web.Sync;

/// <summary>Entry points that Hangfire runs on a schedule or on demand.</summary>
public class Jobs(OrderSyncService sync, OutboxDispatcher outbox)
{
    [AutomaticRetry(Attempts = 0)] // the sync records its own failures; the next scheduled run catches up
    [DisableConcurrentExecution(timeoutInSeconds: 300)]
    public async Task PullOrders(string trigger)
    {
        await sync.PullAsync(trigger);
        await outbox.DispatchAsync();
    }

    [AutomaticRetry(Attempts = 0)]
    [DisableConcurrentExecution(timeoutInSeconds: 120)]
    public Task DispatchOutbox() => outbox.DispatchAsync();
}
