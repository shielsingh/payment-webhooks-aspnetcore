using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using PaymentWebhooks.Payments;
using PaymentWebhooks.Reconciliation;
using PaymentWebhooks.Tests.Infrastructure;

namespace PaymentWebhooks.Tests;

/// <summary>What the operator sees: one useful line for a retry, one summary line for payments that are not ours.</summary>
public sealed class LoggingTests(SqlServerFixture sql) : AppTestBase(sql)
{
    [Fact]
    public async Task A_failed_attempt_that_will_be_retried_logs_one_warning_with_the_reason_and_no_stack()
    {
        await App.SeedOrderAsync("pi_123");
        App.Provider.Set("pi_123", PaymentStatus.Succeeded);
        App.Provider.FailNext(1);
        WebhookApp.AssertOk(await App.PostSignedAsync(StripeEvents.PaymentSucceeded("evt_retry", "pi_123")));

        await App.DrainInboxAsync();

        var warning = Assert.Single(App.Logs.Entries, e => e.Level == LogLevel.Warning && e.Category.EndsWith("InboxProcessor"));
        Assert.Contains("evt_retry", warning.Message);
        Assert.Contains("attempt 1", warning.Message);
        Assert.Contains("will retry", warning.Message);
        Assert.Contains("Simulated Stripe API timeout", warning.Message);
        Assert.Null(warning.Exception);   // a line, not a stack trace
    }

    [Fact]
    public async Task A_duplicate_delivery_is_absorbed_without_logging_an_error()
    {
        await App.SeedOrderAsync("pi_123");
        App.Provider.Set("pi_123", PaymentStatus.Succeeded);
        var body = StripeEvents.PaymentSucceeded("evt_dup", "pi_123");

        WebhookApp.AssertOk(await App.PostSignedAsync(body));
        WebhookApp.AssertOk(await App.PostSignedAsync(body));   // the duplicate hits the unique index inside SaveChanges
        await App.DrainInboxAsync();

        // Duplicates are normal, so nobody should be paged for one: no error-level entries, and in particular no
        // "Cannot insert duplicate key row" stack trace from EF Core.
        Assert.DoesNotContain(App.Logs.Entries, e => e.Level >= LogLevel.Error);
        Assert.DoesNotContain(App.Logs.Entries, e => e.Exception?.ToString().Contains("duplicate key", StringComparison.OrdinalIgnoreCase) == true);
        Assert.Equal(1, await App.InboxCountAsync());
    }

    [Fact]
    public async Task Reconciliation_reports_payments_without_an_order_as_one_summary_warning_with_a_count()
    {
        var ours = await App.SeedOrderAsync("pi_ours");
        App.Provider.Set("pi_ours", PaymentStatus.Succeeded);
        foreach (var stranger in new[] { "pi_other_1", "pi_other_2", "pi_other_3" })
            App.Provider.Set(stranger, PaymentStatus.Succeeded);   // in the account, but no order here
        var job = App.Services.GetRequiredService<ReconciliationJob>();

        var repaired = await job.RunAsync();

        Assert.Equal(1, repaired);   // the one that does have an order is still repaired
        Assert.Equal(PaymentWebhooks.Data.OrderStatus.Paid, await App.StatusOfAsync(ours));
        var warning = Assert.Single(App.Logs.Entries, e => e.Category.EndsWith("ReconciliationJob") && e.Level == LogLevel.Warning && e.Message.Contains("no order"));
        Assert.Contains("3 payment(s)", warning.Message);
        Assert.Null(warning.Exception);
        Assert.DoesNotContain(App.Logs.Entries, e => e.Category.EndsWith("ReconciliationJob") && e.Level >= LogLevel.Error);
    }
}
