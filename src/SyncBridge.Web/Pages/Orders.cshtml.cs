using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using SyncBridge.Web.Data;

namespace SyncBridge.Web.Pages;

public class OrdersModel(AppDbContext db) : PageModel
{
    public const int PageSize = 25;
    public List<Order> Orders = [];
    public int Total;
    [FromQuery] public string? Q { get; set; }
    [FromQuery(Name = "p")] public int PageNo { get; set; } = 1;

    public async Task OnGetAsync()
    {
        var q = db.Orders.AsNoTracking().Include(o => o.Lines).AsQueryable();
        if (!string.IsNullOrWhiteSpace(Q)) q = q.Where(o => o.OrderNumber.Contains(Q) || o.CustomerName.Contains(Q) || o.CustomerEmail.Contains(Q));
        Total = await q.CountAsync();
        PageNo = Math.Max(1, PageNo);
        Orders = await q.OrderByDescending(o => o.CreatedAt).Skip((PageNo - 1) * PageSize).Take(PageSize).ToListAsync();
    }
}
