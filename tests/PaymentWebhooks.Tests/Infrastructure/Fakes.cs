using System.Collections.Concurrent;
using PaymentWebhooks.Orders;
using PaymentWebhooks.Payments;

namespace PaymentWebhooks.Tests.Infrastructure;

/// <summary>Records every email so tests can count them. <see cref="Delay"/> reproduces a slow provider.</summary>
public sealed class FakeEmailSender : IEmailSender
{
    private readonly ConcurrentQueue<(string To, string Subject)> _sent = new();

    public TimeSpan Delay { get; set; }
    public IReadOnlyCollection<(string To, string Subject)> Sent => _sent;

    public async Task SendAsync(string to, string subject, string body, CancellationToken ct = default)
    {
        if (Delay > TimeSpan.Zero) await Task.Delay(Delay, ct);
        _sent.Enqueue((to, subject));
    }
}

public sealed class FakeShippingService : IShippingService
{
    private readonly ConcurrentQueue<int> _shipped = new();
    private int _failuresLeft;

    public IReadOnlyCollection<int> Shipped => _shipped;

    /// <summary>The next <paramref name="times"/> calls throw, as if the process died while shipping.</summary>
    public void FailNext(int times) => _failuresLeft = times;

    public Task ShipAsync(int orderId, CancellationToken ct = default)
    {
        if (_failuresLeft > 0 && Interlocked.Decrement(ref _failuresLeft) >= 0)
            throw new InvalidOperationException("Simulated crash while shipping.");
        _shipped.Enqueue(orderId);
        return Task.CompletedTask;
    }
}

/// <summary>Stands in for Stripe's API: tests decide what the "current" state of each payment is.</summary>
public sealed class FakePaymentProvider : IPaymentProvider
{
    private readonly ConcurrentDictionary<string, ProviderPayment> _payments = new();
    private int _failuresLeft;
    private bool _alwaysFail;

    public void Set(string paymentIntentId, PaymentStatus status) =>
        _payments[paymentIntentId] = new ProviderPayment(paymentIntentId, status);

    /// <summary>The next <paramref name="times"/> lookups throw, as if Stripe's API timed out.</summary>
    public void FailNext(int times) => _failuresLeft = times;

    public void FailAlways() => _alwaysFail = true;

    private int _created;

    /// <summary>Like the real provider: a new payment exists but is not paid until the test calls <see cref="Set"/>.</summary>
    public Task<string> CreatePaymentAsync(long amountMinor, string currency, CancellationToken ct = default)
    {
        var id = $"pi_created_{Interlocked.Increment(ref _created)}";
        Set(id, PaymentStatus.Other);
        return Task.FromResult(id);
    }

    public Task<ProviderPayment?> GetPaymentAsync(string paymentIntentId, CancellationToken ct = default)
    {
        if (_alwaysFail || (_failuresLeft > 0 && Interlocked.Decrement(ref _failuresLeft) >= 0))
            throw new TimeoutException("Simulated Stripe API timeout.");

        return Task.FromResult(_payments.GetValueOrDefault(paymentIntentId));
    }

    public Task<IReadOnlyList<ProviderPayment>> ListRecentPaymentsAsync(DateTimeOffset since, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<ProviderPayment>>(_payments.Values.ToList());
}

/// <summary>A clock the test moves by hand.</summary>
public sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => now;
}
