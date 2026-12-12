using Microsoft.Extensions.Configuration;
using PaymentWebhooks.Payments;
using PaymentWebhooks.Tests.Infrastructure;
using Stripe;

namespace PaymentWebhooks.Tests;

/// <summary>
/// Talks to Stripe's real test mode. Skipped unless a sk_test_ key is configured (see <see cref="StripeTestKey"/>).
/// Each run leaves one succeeded PaymentIntent behind in the test account; test-mode objects cost nothing and cannot be deleted.
/// </summary>
public sealed class StripePaymentProviderIntegrationTests
{
    private static StripePaymentProvider ProviderFor(string key) =>
        new(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Stripe:ApiKey"] = key }).Build());

    [StripeIntegrationFact]
    public async Task A_real_succeeded_payment_intent_is_fetched_and_mapped_to_Succeeded()
    {
        var key = StripeTestKey.Require();
        var created = await new PaymentIntentService(new StripeClient(key)).CreateAsync(new PaymentIntentCreateOptions
        {
            Amount = 10000,   // ₹100.00. 1000 (₹10.00) is below Stripe's minimum charge of about $0.50 and is rejected
            Currency = "inr",
            PaymentMethod = "pm_card_visa",
            Confirm = true,
            AutomaticPaymentMethods = new PaymentIntentAutomaticPaymentMethodsOptions { Enabled = true, AllowRedirects = "never" }
        });
        Assert.Equal("succeeded", created.Status);   // the setup worked, so a failure below is the provider's, not Stripe's

        var payment = await ProviderFor(key).GetPaymentAsync(created.Id);

        Assert.NotNull(payment);
        Assert.Equal(created.Id, payment.PaymentIntentId);
        Assert.Equal(PaymentStatus.Succeeded, payment.Status);
    }

    [StripeIntegrationFact]
    public async Task A_payment_intent_that_does_not_exist_comes_back_as_null()
    {
        // Documented behaviour (IPaymentProvider.GetPaymentAsync): "Null when the provider has never heard of it."
        // The inbox worker turns that null into a retry and eventually a parked event, rather than a crash.
        var key = StripeTestKey.Require();

        var payment = await ProviderFor(key).GetPaymentAsync($"pi_does_not_exist_{Guid.NewGuid():N}");

        Assert.Null(payment);
    }
}
