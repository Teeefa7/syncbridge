using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using SyncBridge.Web.Data;
using SyncBridge.Web.Sync;

namespace SyncBridge.Web.Pages;

public class FailuresModel(AppDbContext db, OutboxDispatcher outbox) : PageModel
{
    public List<OutboxMessage> DeadLetters = [];
    public List<OutboxMessage> Retrying = [];
    public List<SyncRun> FailedRuns = [];
    [TempData] public string? Flash { get; set; }

    public async Task OnGetAsync()
    {
        DeadLetters = await db.Outbox.AsNoTracking().Include(m => m.Order).Where(m => m.Status == OutboxStatus.DeadLetter).OrderByDescending(m => m.Id).ToListAsync();
        Retrying = await db.Outbox.AsNoTracking().Include(m => m.Order).Where(m => m.Status == OutboxStatus.Pending && m.Attempts > 0).OrderBy(m => m.NextAttemptAt).ToListAsync();
        FailedRuns = await db.SyncRuns.AsNoTracking().Where(r => r.Status == RunStatus.Failed).OrderByDescending(r => r.Id).Take(10).ToListAsync();
    }

    public async Task<IActionResult> OnPostRetryAsync(int id)
    {
        Flash = await outbox.RetryAsync(id) ? "Queued again. It will be sent on the next dispatch." : "That message can't be retried.";
        return RedirectToPage();
    }
}
