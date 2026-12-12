using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using PaymentWebhooks.Data;
using PaymentWebhooks.Inbox;
using PaymentWebhooks.Orders;
using PaymentWebhooks.Payments;
using PaymentWebhooks.Reconciliation;
using PaymentWebhooks.Tests.Infrastructure;

namespace PaymentWebhooks.Tests;

/// <summary>The claims behind Fix 2, Fix 3 and Fix 4 that are not on screen but that the narration relies on.</summary>
public sealed class ReliabilityTests(SqlServerFixture sql) : AppTestBase(sql)
{
    // ---- Fix 2: idempotency ---------------------------------------------------------------------------------

    [Fact]
    public async Task Concurrent_posts_of_the_same_event_leave_one_inbox_row()
    {
        var body = StripeEvents.PaymentSucceeded("evt_race", "pi_123");
        await App.PostAsync("/webhooks/stripe", "{}");   // warm-up so all eight really overlap

        var responses = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => App.PostSignedAsync(body)));

        Assert.All(responses, WebhookApp.AssertOk);
        Assert.Equal(1, await App.InboxCountAsync());
    }

    [Fact]
    public async Task Two_different_event_ids_for_one_payment_ship_once()
    {
        await App.SeedOrderAsync("pi_123");
        App.Provider.Set("pi_123", PaymentStatus.Succeeded);

        WebhookApp.AssertOk(await App.PostSignedAsync(StripeEvents.PaymentSucceeded("evt_a", "pi_123")));
        WebhookApp.AssertOk(await App.PostSignedAsync(StripeEvents.PaymentSucceeded("evt_b", "pi_123")));
        await App.DrainInboxAsync();

        Assert.Equal(2, await App.InboxCountAsync());   // different IDs: the inbox cannot tell them apart
        Assert.Single(App.Shipping.Shipped);            // the conditional update can
        Assert.Single(App.Email.Sent);
    }

    [Fact]
    public async Task Conditional_update_changes_a_row_once()
    {
        var orderId = await App.SeedOrderAsync("pi_123");

        var first = await App.QueryAsync(db => db.MarkPaidAsync(orderId));
        var second = await App.QueryAsync(db => db.MarkPaidAsync(orderId));

        Assert.Equal(1, first);
        Assert.Equal(0, second);
    }

    [Fact]
    public async Task Refunded_orders_are_never_moved_back_to_paid()
    {
        var orderId = await App.SeedOrderAsync("pi_123", OrderStatus.Refunded);

        var changed = await App.QueryAsync(db => db.MarkPaidAsync(orderId));

        Assert.Equal(0, changed);
        Assert.Equal(OrderStatus.Refunded, await App.StatusOfAsync(orderId));
    }

    [Fact]
    public async Task The_conditional_update_is_the_sql_the_narration_shows()
    {
        var orderId = await App.SeedOrderAsync("pi_123");
        var commands = new List<string>();
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlServer(App.ConnectionString)
            .EnableSensitiveDataLogging()   // so parameter values appear in the logged command
            .LogTo(commands.Add, [DbLoggerCategory.Database.Command.Name], LogLevel.Information)
            .Options;

        await using (var db = new AppDbContext(options))
            await db.MarkPaidAsync(orderId);

        var update = Assert.Single(commands, c => c.Contains("UPDATE"));
        Assert.Contains("@p='Paid'", update);                                                       // SET Status = 'Paid' (as a parameter)
        Assert.Contains("WHERE [o].[Id] = @orderId AND [o].[Status] = N'Pending'", update);          // …only where it is still Pending
    }

    [Fact]
    public async Task Processing_an_event_id_twice_acts_once()
    {
        var orderId = await App.SeedOrderAsync("pi_123");
        var payment = new ProviderPayment("pi_123", PaymentStatus.Succeeded);

        var results = new List<bool>();
        for (var i = 0; i < 2; i++)
        {
            await using var scope = App.Services.CreateAsyncScope();
            results.Add(await scope.ServiceProvider.GetRequiredService<PaymentSettlement>().SettleAsync(payment, "evt_same"));
        }

        Assert.Equal([true, false], results);
        Assert.Single(App.Shipping.Shipped);
        Assert.Equal(OrderStatus.Paid, await App.StatusOfAsync(orderId));
    }

    // ---- Fix 3: respond fast, process later -----------------------------------------------------------------

    [Fact]
    public async Task Two_workers_claiming_at_once_never_get_the_same_row()
    {
        await App.QueryAsync(async db =>
        {
            for (var i = 0; i < 40; i++)
                db.InboxEvents.Add(InboxEvent.TryCreate(StripeEvents.PaymentSucceeded($"evt_{i}", $"pi_{i}"), DateTimeOffset.UtcNow)!);
            await db.SaveChangesAsync();
            return 0;
        });

        Task<List<ClaimedEvent>> Claim() => Task.Run(() => App.QueryAsync(
            db => db.ClaimAsync(40, DateTimeOffset.UtcNow, TimeSpan.FromMinutes(5), CancellationToken.None)));
        var claims = await Task.WhenAll(Claim(), Claim(), Claim());

        var ids = claims.SelectMany(c => c).Select(c => c.Id).ToList();
        Assert.Equal(40, ids.Count);                 // every row was claimed…
        Assert.Equal(40, ids.Distinct().Count());    // …by exactly one worker
    }

    [Fact]
    public async Task A_worker_that_throws_once_leaves_the_row_to_be_retried_and_the_order_ships_once()
    {
        await App.SeedOrderAsync("pi_123");
        App.Provider.Set("pi_123", PaymentStatus.Succeeded);
        App.Provider.FailNext(1);   // Stripe's API times out on the first attempt
        WebhookApp.AssertOk(await App.PostSignedAsync(StripeEvents.PaymentSucceeded("evt_1", "pi_123")));

        await App.DrainInboxAsync();

        var row = await App.QueryAsync(db => db.InboxEvents.SingleAsync());
        Assert.Equal(InboxStatus.Done, row.Status);
        Assert.Equal(2, row.Attempts);
        Assert.Single(App.Shipping.Shipped);
    }

    [Fact]
    public async Task A_poison_event_is_parked_after_five_attempts()
    {
        var orderId = await App.SeedOrderAsync("pi_123");
        App.Provider.FailAlways();
        WebhookApp.AssertOk(await App.PostSignedAsync(StripeEvents.PaymentSucceeded("evt_bad", "pi_123")));
        WebhookApp.AssertOk(await App.PostSignedAsync(StripeEvents.PaymentSucceeded("evt_good", "pi_456")));

        await App.DrainInboxAsync();

        var rows = await App.QueryAsync(db => db.InboxEvents.OrderBy(e => e.EventId).ToListAsync());
        Assert.All(rows, r => Assert.Equal(InboxStatus.Parked, r.Status));
        Assert.All(rows, r => Assert.Equal(5, r.Attempts));
        Assert.All(rows, r => Assert.Contains("Simulated Stripe API timeout", r.LastError));
        Assert.Equal(OrderStatus.Pending, await App.StatusOfAsync(orderId));
    }

    [Fact]
    public async Task One_poison_event_does_not_block_the_events_behind_it()
    {
        var orderId = await App.SeedOrderAsync("pi_good");
        App.Provider.Set("pi_good", PaymentStatus.Succeeded);   // pi_bad is unknown to the provider, so it never succeeds
        WebhookApp.AssertOk(await App.PostSignedAsync(StripeEvents.PaymentSucceeded("evt_bad", "pi_bad")));
        WebhookApp.AssertOk(await App.PostSignedAsync(StripeEvents.PaymentSucceeded("evt_good", "pi_good")));

        await App.DrainInboxAsync();

        var rows = await App.QueryAsync(db => db.InboxEvents.ToDictionaryAsync(e => e.EventId));
        Assert.Equal(InboxStatus.Parked, rows["evt_bad"].Status);
        Assert.Equal(InboxStatus.Done, rows["evt_good"].Status);
        Assert.Equal(OrderStatus.Paid, await App.StatusOfAsync(orderId));
    }

    [Fact]
    public async Task Known_gap_a_crash_between_the_commit_and_the_side_effects_loses_them()
    {
        // The narration says so itself ("The last gap is the email itself") and defers it to the outbox video.
        // This test documents today's behaviour so nobody mistakes it for a guarantee.
        var orderId = await App.SeedOrderAsync("pi_123");
        App.Provider.Set("pi_123", PaymentStatus.Succeeded);
        App.Shipping.FailNext(1);   // the process dies after the order is marked Paid, before it ships
        WebhookApp.AssertOk(await App.PostSignedAsync(StripeEvents.PaymentSucceeded("evt_1", "pi_123")));

        await App.DrainInboxAsync();

        Assert.Equal(OrderStatus.Paid, await App.StatusOfAsync(orderId));
        Assert.Empty(App.Shipping.Shipped);   // lost: the retry sees the order already Paid
        Assert.Empty(App.Email.Sent);
    }

    // ---- Fix 4: out-of-order and missing events -------------------------------------------------------------

    [Fact]
    public async Task A_refund_that_arrives_first_beats_the_late_payment_succeeded_event()
    {
        var orderId = await App.SeedOrderAsync("pi_123");
        App.Provider.Set("pi_123", PaymentStatus.Refunded);   // the provider already knows the payment was refunded

        WebhookApp.AssertOk(await App.PostSignedAsync(StripeEvents.ChargeRefunded("evt_refund", "pi_123")));
        WebhookApp.AssertOk(await App.PostSignedAsync(StripeEvents.PaymentSucceeded("evt_late", "pi_123")));
        await App.DrainInboxAsync();

        Assert.Equal(OrderStatus.Refunded, await App.StatusOfAsync(orderId));
        Assert.Empty(App.Shipping.Shipped);
        Assert.Empty(App.Email.Sent);
    }

    [Fact]
    public async Task Even_a_stale_provider_answer_cannot_move_a_refunded_order_back_to_paid()
    {
        var orderId = await App.SeedOrderAsync("pi_123");
        App.Provider.Set("pi_123", PaymentStatus.Succeeded);
        WebhookApp.AssertOk(await App.PostSignedAsync(StripeEvents.PaymentSucceeded("evt_1", "pi_123")));
        await App.DrainInboxAsync();

        App.Provider.Set("pi_123", PaymentStatus.Refunded);
        WebhookApp.AssertOk(await App.PostSignedAsync(StripeEvents.ChargeRefunded("evt_2", "pi_123")));
        await App.DrainInboxAsync();
        Assert.Equal(OrderStatus.Refunded, await App.StatusOfAsync(orderId));

        App.Provider.Set("pi_123", PaymentStatus.Succeeded);   // a lagging read says "succeeded" again
        WebhookApp.AssertOk(await App.PostSignedAsync(StripeEvents.PaymentSucceeded("evt_3", "pi_123")));
        await App.DrainInboxAsync();

        Assert.Equal(OrderStatus.Refunded, await App.StatusOfAsync(orderId));
        Assert.Single(App.Shipping.Shipped);   // the original shipment only
    }

    [Fact]
    public async Task Reconciliation_repairs_a_missed_event_through_the_same_transition()
    {
        var orderId = await App.SeedOrderAsync("pi_missed");        // its webhook never arrived
        await App.SeedOrderAsync("pi_fine", OrderStatus.Paid);
        App.Provider.Set("pi_missed", PaymentStatus.Succeeded);
        App.Provider.Set("pi_fine", PaymentStatus.Succeeded);
        var job = App.Services.GetRequiredService<ReconciliationJob>();

        var firstRun = await job.RunAsync();
        var secondRun = await job.RunAsync();

        Assert.Equal(1, firstRun);
        Assert.Equal(0, secondRun);
        Assert.Equal(OrderStatus.Paid, await App.StatusOfAsync(orderId));
        Assert.Equal([orderId], App.Shipping.Shipped);
    }
}
