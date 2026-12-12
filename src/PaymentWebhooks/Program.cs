using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Options;
using PaymentWebhooks.Data;
using PaymentWebhooks.Inbox;
using PaymentWebhooks.Orders;
using PaymentWebhooks.Payments;
using PaymentWebhooks.Reconciliation;
using PaymentWebhooks.Webhooks;

var builder = WebApplication.CreateBuilder(args);

// Everything reads configuration lazily so the integration tests can override it.
// A duplicate delivery makes SaveChanges fail on the unique index, which the code expects and handles (and answers 200).
// EF Core would still log each one as an error with a stack trace, so that one log event is switched off. Real failures
// are not hidden: unhandled ones are logged by ASP.NET Core and the worker logs its own retry/park lines.
builder.Services.AddDbContext<AppDbContext>((sp, o) => o
    .UseSqlServer(sp.GetRequiredService<IConfiguration>().GetConnectionString("Default"))
    .ConfigureWarnings(w => w.Ignore(CoreEventId.SaveChangesFailed)));

builder.Services.Configure<StripeWebhookOptions>(builder.Configuration.GetSection(StripeWebhookOptions.Section));
builder.Services.Configure<InboxOptions>(builder.Configuration.GetSection(InboxOptions.Section));
builder.Services.Configure<ReconciliationOptions>(builder.Configuration.GetSection(ReconciliationOptions.Section));

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton(sp =>
{
    var o = sp.GetRequiredService<IOptions<StripeWebhookOptions>>().Value;
    return new WebhookSignatureVerifier(o.WebhookSecrets, TimeSpan.FromSeconds(o.ToleranceSeconds), sp.GetRequiredService<TimeProvider>());
});

builder.Services.AddScoped<IEmailSender, LoggingEmailSender>();
builder.Services.AddScoped<IShippingService, LoggingShippingService>();
builder.Services.AddSingleton<IPaymentProvider, StripePaymentProvider>();
builder.Services.AddScoped<PaymentSettlement>();

builder.Services.AddSingleton<InboxProcessor>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<InboxProcessor>());
builder.Services.AddSingleton<ReconciliationJob>();
builder.Services.AddHostedService<ReconciliationHostedService>();

builder.Services.AddControllers();

var app = builder.Build();

// A sample, so no migrations: create the schema on first start.
using (var scope = app.Services.CreateScope())
    await scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.EnsureCreatedAsync();

app.MapControllers();   // /webhooks/naive: the deliberately broken S1
app.MapStripeWebhook(); // /webhooks/stripe: the fixed endpoint
app.MapOrders();        // /orders: creates an order and its payment, the way checkout would

app.Run();

public partial class Program;
