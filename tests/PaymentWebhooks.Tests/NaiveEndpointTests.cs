using System.Diagnostics;
using System.Net;
using PaymentWebhooks.Data;
using PaymentWebhooks.Payments;
using PaymentWebhooks.Tests.Infrastructure;

namespace PaymentWebhooks.Tests;

/// <summary>The naive endpoint (S1) is broken on purpose. These tests prove each failure the narration lists is real.</summary>
public sealed class NaiveEndpointTests(SqlServerFixture sql) : AppTestBase(sql)
{
    [Fact]
    public async Task Failure_1_a_spoofed_unsigned_event_marks_the_order_paid()
    {
        var orderId = await App.SeedOrderAsync("pi_victim");

        var response = await App.PostAsync("/webhooks/naive", StripeEvents.PaymentSucceeded("evt_fake", "pi_victim"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(OrderStatus.Paid, await App.StatusOfAsync(orderId));
        Assert.Single(App.Shipping.Shipped);
    }

    [Fact]
    public async Task Failure_2_the_same_event_twice_ships_twice()
    {
        await App.SeedOrderAsync("pi_123");
        var body = StripeEvents.PaymentSucceeded("evt_1", "pi_123");

        WebhookApp.AssertOk(await App.PostAsync("/webhooks/naive", body));
        WebhookApp.AssertOk(await App.PostAsync("/webhooks/naive", body));

        Assert.Equal(2, App.Shipping.Shipped.Count);
        Assert.Equal(2, App.Email.Sent.Count);
    }

    [Fact]
    public async Task Failure_3_a_slow_email_provider_delays_the_response_but_not_the_fixed_endpoint()
    {
        await App.SeedOrderAsync("pi_slow");
        App.Provider.Set("pi_slow", PaymentStatus.Succeeded);
        await App.PostAsync("/webhooks/stripe", "{}");   // warm-up, so JIT and EF start-up are not in the timings
        App.Email.Delay = TimeSpan.FromSeconds(2);

        var naive = Stopwatch.StartNew();
        WebhookApp.AssertOk(await App.PostAsync("/webhooks/naive", StripeEvents.PaymentSucceeded("evt_naive", "pi_slow")));
        naive.Stop();

        var fixedEndpoint = Stopwatch.StartNew();
        WebhookApp.AssertOk(await App.PostSignedAsync(StripeEvents.PaymentSucceeded("evt_fixed", "pi_slow")));
        fixedEndpoint.Stop();

        Assert.True(naive.Elapsed >= TimeSpan.FromSeconds(1.9), $"naive answered in {naive.Elapsed}");
        Assert.True(fixedEndpoint.Elapsed < TimeSpan.FromSeconds(1), $"fixed endpoint answered in {fixedEndpoint.Elapsed}");
    }
}
