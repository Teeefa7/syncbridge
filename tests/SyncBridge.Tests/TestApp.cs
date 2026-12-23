using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using SyncBridge.Web.Accounting;
using SyncBridge.Web.Data;
using SyncBridge.Web.Shopify;

namespace SyncBridge.Tests;

/// <summary>
/// The real app with its in-process mock Shopify and accounting APIs. HTTP clients are routed to the test server,
/// so the real resilience pipeline, pagination and webhook signing run end to end. Background job server is off;
/// tests call the services directly.
/// </summary>
public class TestApp : WebApplicationFactory<Program>
{
    private readonly string _db = Path.Combine(Path.GetTempPath(), $"syncbridge-test-{Guid.NewGuid():N}.db");
    public const string Secret = "test_webhook_secret";

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");
        builder.UseSetting("ConnectionStrings:Sqlite", $"Data Source={_db}");
        builder.UseSetting("Shopify:BaseUrl", "http://localhost/mock/shopify");
        builder.UseSetting("Shopify:WebhookSecret", Secret);
        builder.UseSetting("Accounting:BaseUrl", "http://localhost/mock/accounting");
        builder.UseSetting("Hangfire:Server", "false");
        builder.UseSetting("Resilience:BaseDelayMs", "5");
        builder.ConfigureTestServices(s =>
        {
            HttpMessageHandler ToTestServer(IServiceProvider sp) => ((TestServer)sp.GetRequiredService<IServer>()).CreateHandler();
            s.AddHttpClient<ShopifyClient>().ConfigurePrimaryHttpMessageHandler(ToTestServer);
            s.AddHttpClient<AccountingClient>().ConfigurePrimaryHttpMessageHandler(ToTestServer);
            s.AddHttpClient("self").ConfigurePrimaryHttpMessageHandler(ToTestServer);
        });
    }

    public async Task<T> ScopeAsync<T>(Func<IServiceProvider, AppDbContext, Task<T>> work)
    {
        using var scope = Services.CreateScope();
        return await work(scope.ServiceProvider, scope.ServiceProvider.GetRequiredService<AppDbContext>());
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { File.Delete(_db); } catch (IOException) { }
    }
}
