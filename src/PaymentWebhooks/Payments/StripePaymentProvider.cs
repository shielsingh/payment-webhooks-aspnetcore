using Stripe;

namespace PaymentWebhooks.Payments;

/// <summary>
/// The real provider, backed by Stripe's API. It needs Stripe:ApiKey and network access, so the tests use a fake
/// <see cref="IPaymentProvider"/> instead and this class is compile-checked only.
/// </summary>
public sealed class StripePaymentProvider(IConfiguration config) : IPaymentProvider
{
    private PaymentIntentService Service()
    {
        var key = config["Stripe:ApiKey"];
        if (string.IsNullOrWhiteSpace(key))
            throw new InvalidOperationException("Stripe:ApiKey is not configured.");
        return new PaymentIntentService(new StripeClient(key));
    }

    public async Task<string> CreatePaymentAsync(long amountMinor, string currency, CancellationToken ct = default)
    {
        var intent = await Service().CreateAsync(new PaymentIntentCreateOptions
        {
            Amount = amountMinor,
            Currency = currency,
            AutomaticPaymentMethods = new PaymentIntentAutomaticPaymentMethodsOptions { Enabled = true, AllowRedirects = "never" }
        }, cancellationToken: ct);
        return intent.Id;
    }

    public async Task<ProviderPayment?> GetPaymentAsync(string paymentIntentId, CancellationToken ct = default)
    {
        try
        {
            var intent = await Service().GetAsync(
                paymentIntentId, new PaymentIntentGetOptions { Expand = ["latest_charge"] }, cancellationToken: ct);
            return Map(intent);
        }
        catch (StripeException ex) when (ex.StripeError?.Code == "resource_missing")
        {
            return null;
        }
    }

    public async Task<IReadOnlyList<ProviderPayment>> ListRecentPaymentsAsync(DateTimeOffset since, CancellationToken ct = default)
    {
        var options = new PaymentIntentListOptions
        {
            Created = new DateRangeOptions { GreaterThanOrEqual = since.UtcDateTime },
            Limit = 100,
            Expand = ["data.latest_charge"]
        };

        var payments = new List<ProviderPayment>();
        await foreach (var intent in Service().ListAutoPagingAsync(options, cancellationToken: ct))
            payments.Add(Map(intent));
        return payments;
    }

    private static ProviderPayment Map(PaymentIntent intent) => new(
        intent.Id,
        intent.Status != "succeeded" ? PaymentStatus.Other
            : intent.LatestCharge?.Refunded == true ? PaymentStatus.Refunded
            : PaymentStatus.Succeeded);
}
