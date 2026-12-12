namespace PaymentWebhooks.Payments;

public enum PaymentStatus { Succeeded, Refunded, Other }

/// <summary>The provider's current view of one payment: the truth that events only announce.</summary>
public sealed record ProviderPayment(string PaymentIntentId, PaymentStatus Status);

public interface IPaymentProvider
{
    /// <summary>Creates an unconfirmed payment for a new order and returns its ID. The customer's payment method confirms it later.</summary>
    Task<string> CreatePaymentAsync(long amountMinor, string currency, CancellationToken ct = default);

    /// <summary>Fetches the payment as it is now. Null when the provider has never heard of it.</summary>
    Task<ProviderPayment?> GetPaymentAsync(string paymentIntentId, CancellationToken ct = default);

    /// <summary>Payments created since <paramref name="since"/>, for reconciliation.</summary>
    Task<IReadOnlyList<ProviderPayment>> ListRecentPaymentsAsync(DateTimeOffset since, CancellationToken ct = default);
}
