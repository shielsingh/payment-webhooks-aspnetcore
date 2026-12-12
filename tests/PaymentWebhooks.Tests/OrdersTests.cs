using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PaymentWebhooks.Data;
using PaymentWebhooks.Payments;
using PaymentWebhooks.Tests.Infrastructure;

namespace PaymentWebhooks.Tests;

/// <summary>The checkout stand-in: the order, with its payment's ID, exists before the provider's webhook arrives.</summary>
public sealed class OrdersTests(SqlServerFixture sql) : AppTestBase(sql)
{
    private async Task<(int OrderId, string PaymentIntentId)> CreateOrderAsync()
    {
        var response = await App.CreateClient().PostAsJsonAsync("/orders", new { email = "buyer@example.com", amountMinor = 10000, currency = "inr" });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Pending", body.GetProperty("status").GetString());
        return (body.GetProperty("id").GetInt32(), body.GetProperty("paymentIntentId").GetString()!);
    }

    [Fact]
    public async Task Creating_an_order_stores_the_id_of_the_payment_the_provider_created()
    {
        var (orderId, paymentIntentId) = await CreateOrderAsync();

        Assert.StartsWith("pi_created_", paymentIntentId);   // the fake provider's ID, not something the caller chose
        var stored = await App.QueryAsync(db => db.Orders.SingleAsync(o => o.Id == orderId));
        Assert.Equal(paymentIntentId, stored.PaymentIntentId);
        Assert.Equal(OrderStatus.Pending, stored.Status);
    }

    [Theory]
    [InlineData("", 10000, "inr")]
    [InlineData("buyer@example.com", 0, "inr")]
    [InlineData("buyer@example.com", 10000, "rupees")]
    public async Task An_invalid_order_is_rejected_and_creates_no_payment(string email, long amount, string currency)
    {
        var response = await App.CreateClient().PostAsJsonAsync("/orders", new { email, amountMinor = amount, currency });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Empty(await App.QueryAsync(db => db.Orders.ToListAsync()));
    }

    [Fact]
    public async Task An_order_that_exists_before_the_webhook_ships_once_even_when_the_event_is_resent()
    {
        var (orderId, paymentIntentId) = await CreateOrderAsync();
        App.Provider.Set(paymentIntentId, PaymentStatus.Succeeded);   // the customer's payment method was confirmed
        var body = StripeEvents.PaymentSucceeded("evt_real_flow", paymentIntentId);

        WebhookApp.AssertOk(await App.PostSignedAsync(body));          // the webhook
        await App.DrainInboxAsync();
        WebhookApp.AssertOk(await App.PostSignedAsync(body));          // stripe events resend
        await App.DrainInboxAsync();

        Assert.Equal(OrderStatus.Paid, await App.StatusOfAsync(orderId));
        Assert.Equal([orderId], App.Shipping.Shipped);
        Assert.Single(App.Email.Sent);
        Assert.Equal(1, await App.InboxCountAsync());
        var row = await App.QueryAsync(db => db.InboxEvents.SingleAsync());
        Assert.Equal(1, row.Attempts);   // no "order not found" retries: the order was there from the start
    }
}
