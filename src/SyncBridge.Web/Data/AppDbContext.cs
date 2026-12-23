using Microsoft.EntityFrameworkCore;

namespace SyncBridge.Web.Data;

public class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
{
    public DbSet<Order> Orders => Set<Order>();
    public DbSet<OrderLine> OrderLines => Set<OrderLine>();
    public DbSet<SyncRun> SyncRuns => Set<SyncRun>();
    public DbSet<SyncCursor> SyncCursors => Set<SyncCursor>();
    public DbSet<OutboxMessage> Outbox => Set<OutboxMessage>();
    public DbSet<WebhookReceipt> WebhookReceipts => Set<WebhookReceipt>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<Order>().HasIndex(o => o.ExternalId).IsUnique();
        b.Entity<Order>().Property(o => o.Total).HasPrecision(12, 2);
        b.Entity<OrderLine>().Property(l => l.UnitPrice).HasPrecision(12, 2);
        b.Entity<SyncCursor>().HasKey(c => c.Name);
        b.Entity<OutboxMessage>().HasIndex(m => new { m.Status, m.NextAttemptAt });
        b.Entity<WebhookReceipt>().HasKey(w => w.Id);
    }
}
