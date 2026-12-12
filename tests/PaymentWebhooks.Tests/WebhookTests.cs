using System.Net;
using PaymentWebhooks.Payments;
using PaymentWebhooks.Tests.Infrastructure;

namespace PaymentWebhooks.Tests;

/// <summary>"Three tests, and every failure from the start of this video is covered."</summary>
public sealed class WebhookTests(SqlServerFixture sql) : AppTestBase(sql)
{
    private static readonly string Body = StripeEvents.PaymentSucceeded("evt_1", "pi_123");

    // [S6 on-screen start]
    [Fact]
    public async Task Same_event_posted_twice_ships_and_emails_once()
    {
        await App.SeedOrderAsync("pi_123");
        App.Provider.Set("pi_123", PaymentStatus.Succeeded);

        Assert.Equal(HttpStatusCode.OK, (await App.PostSignedAsync(Body)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await App.PostSignedAsync(Body)).StatusCode);
        await App.DrainInboxAsync();

        Assert.Single(App.Shipping.Shipped);
        Assert.Single(App.Email.Sent);
    }

    [Fact]
    public async Task Bad_signature_is_rejected() =>
        Assert.Equal(HttpStatusCode.BadRequest, (await App.PostSignedAsync(Body, secret: "whsec_not_ours")).StatusCode);

    [Fact]
    public async Task Timestamp_ten_minutes_old_is_rejected() =>
        Assert.Equal(HttpStatusCode.BadRequest, (await App.PostSignedAsync(Body, DateTimeOffset.UtcNow.AddMinutes(-10))).StatusCode);
    // [S6 on-screen end]
}
