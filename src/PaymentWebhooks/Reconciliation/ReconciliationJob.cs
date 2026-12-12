using Microsoft.Extensions.Options;
using PaymentWebhooks.Orders;
using PaymentWebhooks.Payments;

namespace PaymentWebhooks.Reconciliation;

public sealed class ReconciliationOptions
{
    public const string Section = "Reconciliation";

    /// <summary>The nightly loop is off in tests; they call <see cref="ReconciliationJob.RunAsync"/> directly.</summary>
    public bool Enabled { get; set; } = true;

    public int LookbackHours { get; set; } = 72;
    public int IntervalHours { get; set; } = 24;
}

/// <summary>
/// The safety net for events that never arrived: compare the provider's recent payments with our orders and repair
/// any difference through the same <see cref="PaymentSettlement"/> the inbox worker uses.
/// </summary>
public sealed class ReconciliationJob(
    IServiceScopeFactory scopes, IOptions<ReconciliationOptions> options, TimeProvider clock, ILogger<ReconciliationJob> log)
{
    /// <returns>How many orders were repaired.</returns>
    public async Task<int> RunAsync(CancellationToken ct = default)
    {
        await using var scope = scopes.CreateAsyncScope();
        var provider = scope.ServiceProvider.GetRequiredService<IPaymentProvider>();
        var since = clock.GetUtcNow().AddHours(-options.Value.LookbackHours);

        var repaired = 0;
        var withoutOrder = 0;
        foreach (var payment in await provider.ListRecentPaymentsAsync(since, ct))
        {
            // A fresh scope per payment keeps one bad row from poisoning the DbContext for the rest.
            await using var item = scopes.CreateAsyncScope();
            try
            {
                if (await item.ServiceProvider.GetRequiredService<PaymentSettlement>().SettleAsync(payment, null, ct))
                {
                    repaired++;
                    log.LogWarning("Reconciliation repaired {PaymentIntentId} ({Status})", payment.PaymentIntentId, payment.Status);
                }
            }
            catch (OrderNotFoundException)
            {
                withoutOrder++;   // not ours, or its order is not saved yet: summarised below, not logged one by one
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                log.LogError(ex, "Reconciliation could not settle {PaymentIntentId}", payment.PaymentIntentId);
            }
        }

        if (withoutOrder > 0)
            log.LogWarning("Reconciliation: {Count} payment(s) from the provider have no order here and were skipped", withoutOrder);

        return repaired;
    }
}

public sealed class ReconciliationHostedService(
    ReconciliationJob job, IOptions<ReconciliationOptions> options, ILogger<ReconciliationHostedService> log)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        if (!options.Value.Enabled) return;

        using var timer = new PeriodicTimer(TimeSpan.FromHours(options.Value.IntervalHours));
        do
        {
            try { await job.RunAsync(ct); }
            catch (Exception ex) when (ex is not OperationCanceledException) { log.LogError(ex, "Reconciliation run failed"); }
        }
        while (await timer.WaitForNextTickAsync(ct));
    }
}
