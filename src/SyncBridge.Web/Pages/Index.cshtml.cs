using Hangfire;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using SyncBridge.Web.Data;
using SyncBridge.Web.Sync;

namespace SyncBridge.Web.Pages;

public class IndexModel(AppDbContext db, IBackgroundJobClient jobs) : PageModel
{
    public int OrdersTotal, OrdersToday, Invoiced, Pending, DeadLetters;
    public decimal RevenueToday;
    public SyncRun? LastPull;
    public List<SyncRun> Runs = [];
    public List<(string Day, int Orders)> Daily = [];
    [FromQuery] public int? Webhook { get; set; }
    [FromQuery(Name = "order")] public string? WebhookOrder { get; set; }
    [TempData] public string? Flash { get; set; }

    public async Task OnGetAsync()
    {
        var today = DateTime.UtcNow.Date;
        OrdersTotal = await db.Orders.CountAsync();
        OrdersToday = await db.Orders.CountAsync(o => o.CreatedAt >= today);
        RevenueToday = (await db.Orders.Where(o => o.CreatedAt >= today && o.FinancialStatus == "paid").Select(o => o.Total).ToListAsync()).Sum();
        Invoiced = await db.Orders.CountAsync(o => o.InvoiceId != null);
        Pending = await db.Outbox.CountAsync(m => m.Status == OutboxStatus.Pending);
        DeadLetters = await db.Outbox.CountAsync(m => m.Status == OutboxStatus.DeadLetter);
        LastPull = await db.SyncRuns.Where(r => r.Trigger != "webhook").OrderByDescending(r => r.Id).FirstOrDefaultAsync();
        Runs = await db.SyncRuns.OrderByDescending(r => r.Id).Take(10).ToListAsync();
        var since = today.AddDays(-13);
        var dates = await db.Orders.Where(o => o.CreatedAt >= since).Select(o => o.CreatedAt).ToListAsync();
        Daily = Enumerable.Range(0, 14).Select(i => since.AddDays(i)).Select(d => (d.ToString("MMM d"), dates.Count(x => x.Date == d))).ToList();
    }

    public IActionResult OnPostSync()
    {
        jobs.Enqueue<Jobs>(j => j.PullOrders("manual"));
        Flash = "Sync started. Refresh in a few seconds to see the run.";
        return RedirectToPage();
    }

    public IActionResult OnPostDispatch()
    {
        jobs.Enqueue<Jobs>(j => j.DispatchOutbox());
        Flash = "Sending pending invoices to accounting.";
        return RedirectToPage();
    }
}
