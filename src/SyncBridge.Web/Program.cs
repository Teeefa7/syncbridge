using Hangfire;
using Hangfire.Dashboard;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Http.Resilience;
using Microsoft.Extensions.Options;
using SyncBridge.Web.Accounting;
using SyncBridge.Web.Data;
using SyncBridge.Web.Endpoints;
using SyncBridge.Web.Mocks;
using SyncBridge.Web.Shopify;
using SyncBridge.Web.Sync;

// Money and dates are shown in US format whatever the server's locale is.
System.Globalization.CultureInfo.DefaultThreadCurrentCulture = System.Globalization.CultureInfo.DefaultThreadCurrentUICulture = System.Globalization.CultureInfo.GetCultureInfo("en-US");

var builder = WebApplication.CreateBuilder(args);
var config = builder.Configuration;

var useSqlServer = config["Database:Provider"]?.Equals("SqlServer", StringComparison.OrdinalIgnoreCase) == true;
builder.Services.AddDbContext<AppDbContext>(o =>
{
    if (useSqlServer) o.UseSqlServer(config.GetConnectionString("SqlServer"));
    else o.UseSqlite(config.GetConnectionString("Sqlite") ?? "Data Source=syncbridge.db");
});

builder.Services.Configure<ShopifyOptions>(config.GetSection("Shopify"));
builder.Services.Configure<AccountingOptions>(config.GetSection("Accounting"));

// Retries with exponential backoff and jitter (honoring Retry-After on 429), per-attempt timeout and a circuit breaker.
void Resilience(HttpStandardResilienceOptions o)
{
    o.Retry.MaxRetryAttempts = 4;
    o.Retry.Delay = TimeSpan.FromMilliseconds(config.GetValue("Resilience:BaseDelayMs", 500));
    o.Retry.UseJitter = true;
    o.AttemptTimeout.Timeout = TimeSpan.FromSeconds(10);
    o.CircuitBreaker.SamplingDuration = TimeSpan.FromSeconds(30);
}

builder.Services.AddHttpClient<ShopifyClient>((sp, c) =>
{
    var o = sp.GetRequiredService<IOptions<ShopifyOptions>>().Value;
    c.BaseAddress = new Uri(o.BaseUrl.TrimEnd('/') + $"/admin/api/{o.ApiVersion}/");
    c.DefaultRequestHeaders.Add("X-Shopify-Access-Token", o.AccessToken);
}).AddStandardResilienceHandler(Resilience);

builder.Services.AddHttpClient<AccountingClient>((sp, c) =>
{
    var o = sp.GetRequiredService<IOptions<AccountingOptions>>().Value;
    c.BaseAddress = new Uri(o.BaseUrl.TrimEnd('/') + "/");
    c.DefaultRequestHeaders.Authorization = new("Bearer", o.AccessToken);
}).AddStandardResilienceHandler(o =>
{
    Resilience(o);
    // Creating an invoice is not idempotent on the far side, so only retry when the request never got there.
    o.Retry.ShouldHandle = args => ValueTask.FromResult(args.Outcome.Exception is HttpRequestException
        || args.Outcome.Result?.StatusCode is System.Net.HttpStatusCode.TooManyRequests or System.Net.HttpStatusCode.ServiceUnavailable);
});
builder.Services.AddHttpClient("self");

builder.Services.AddScoped<OrderSyncService>();
builder.Services.AddScoped<OutboxDispatcher>();
builder.Services.AddScoped<Jobs>();
builder.Services.AddSingleton<MockStore>();

builder.Services.AddHangfire(h =>
{
    h.UseSimpleAssemblyNameTypeSerializer().UseRecommendedSerializerSettings();
    if (useSqlServer) h.UseSqlServerStorage(config.GetConnectionString("SqlServer"));
    else h.UseInMemoryStorage();
});
if (config.GetValue("Hangfire:Server", true)) builder.Services.AddHangfireServer(o => o.WorkerCount = 2);

builder.Services.AddHealthChecks().AddDbContextCheck<AppDbContext>("database");
builder.Services.AddRazorPages();

var app = builder.Build();

using (var scope = app.Services.CreateScope())
    await scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.EnsureCreatedAsync();

if (!app.Environment.IsDevelopment()) app.UseExceptionHandler("/Error");
app.UseStaticFiles();
app.UseRouting();

app.UseHangfireDashboard("/hangfire", new DashboardOptions
{
    DashboardTitle = "SyncBridge jobs",
    // Demo setting. In production put the dashboard behind your sign-in (an IDashboardAuthorizationFilter).
    Authorization = [new OpenInDevelopment(app.Environment)],
    AppPath = "/",
});
if (config.GetValue("Hangfire:Server", true))
{
    var jobs = app.Services.GetRequiredService<IRecurringJobManager>();
    jobs.AddOrUpdate<Jobs>("pull-orders", j => j.PullOrders("schedule"), config["Sync:Cron"] ?? "*/5 * * * *");
    jobs.AddOrUpdate<Jobs>("dispatch-outbox", j => j.DispatchOutbox(), "* * * * *");
}

if (config.GetValue("MockApis:Enabled", true)) app.MapMockApis();
app.MapWebhookEndpoints();
app.MapHealthChecks("/health");
app.MapRazorPages();

app.Run();

public partial class Program;

file class OpenInDevelopment(IWebHostEnvironment env) : IDashboardAuthorizationFilter
{
    public bool Authorize(DashboardContext context) => env.IsDevelopment() || context.GetHttpContext().Request.Host.Host == "localhost";
}
