using System.Net;
using System.Text;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using PaymentWebhooks.Data;
using PaymentWebhooks.Inbox;
using PaymentWebhooks.Orders;
using PaymentWebhooks.Payments;

namespace PaymentWebhooks.Tests.Infrastructure;

/// <summary>The real app on an in-memory server, a throwaway SQL Server database, and fake email/shipping/Stripe.</summary>
public sealed class WebhookApp : WebApplicationFactory<Program>
{
    public const string Secret = "whsec_test_secret";

    private TestDatabase _database = null!;

    public FakeEmailSender Email { get; } = new();
    public FakeShippingService Shipping { get; } = new();
    public FakePaymentProvider Provider { get; } = new();
    public CapturingLoggerProvider Logs { get; } = new();

    public static async Task<WebhookApp> CreateAsync(SqlServerFixture sql) =>
        new() { _database = await TestDatabase.CreateAsync(sql) };

    public string ConnectionString => _database.ConnectionString;

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Default"] = _database.ConnectionString,
            ["Stripe:WebhookSecrets:0"] = Secret,
            ["Inbox:Enabled"] = "false",             // tests drive the worker by hand, so they can assert between steps
            ["Inbox:RetryDelaySeconds"] = "0",
            ["Reconciliation:Enabled"] = "false"
        }));

        builder.ConfigureLogging(logging => logging.AddProvider(Logs));

        builder.ConfigureServices(services =>
        {
            services.RemoveAll<IEmailSender>();
            services.RemoveAll<IShippingService>();
            services.RemoveAll<IPaymentProvider>();
            services.AddSingleton<IEmailSender>(Email);
            services.AddSingleton<IShippingService>(Shipping);
            services.AddSingleton<IPaymentProvider>(Provider);
        });
    }

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        await _database.DisposeAsync();
    }

    // ---- requests -------------------------------------------------------------------------------------------

    public Task<HttpResponseMessage> PostAsync(string path, string body, string? signatureHeader = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        };
        if (signatureHeader is not null) request.Headers.Add("Stripe-Signature", signatureHeader);
        return CreateClient().SendAsync(request);
    }

    /// <summary>Posts to /webhooks/stripe, signed with the test secret (or another, or at another time).</summary>
    public Task<HttpResponseMessage> PostSignedAsync(string body, DateTimeOffset? signedAt = null, string secret = Secret) =>
        PostAsync("/webhooks/stripe", body, StripeSigning.Header(body, secret, signedAt ?? DateTimeOffset.UtcNow));

    // ---- database and worker --------------------------------------------------------------------------------

    public async Task<int> SeedOrderAsync(string paymentIntentId, OrderStatus status = OrderStatus.Pending)
    {
        await using var scope = Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var order = new Order { PaymentIntentId = paymentIntentId, CustomerEmail = "buyer@example.com", Status = status, AmountMinor = 4999 };
        db.Orders.Add(order);
        await db.SaveChangesAsync();
        return order.Id;
    }

    public async Task<T> QueryAsync<T>(Func<AppDbContext, Task<T>> query)
    {
        await using var scope = Services.CreateAsyncScope();
        return await query(scope.ServiceProvider.GetRequiredService<AppDbContext>());
    }

    public Task<OrderStatus> StatusOfAsync(int orderId) =>
        QueryAsync(db => db.Orders.Where(o => o.Id == orderId).Select(o => o.Status).SingleAsync());

    public Task<int> InboxCountAsync() => QueryAsync(db => db.InboxEvents.CountAsync());

    /// <summary>Runs the worker until nothing is left to claim (bounded, so a bug cannot loop forever).</summary>
    public async Task DrainInboxAsync()
    {
        var processor = Services.GetRequiredService<InboxProcessor>();
        for (var i = 0; i < 50 && await processor.ProcessBatchAsync(CancellationToken.None) > 0; i++) { }
    }

    public static void AssertOk(HttpResponseMessage response) => Assert.Equal(HttpStatusCode.OK, response.StatusCode);
}
