using System.Data;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PaymentWebhooks.Data;
using PaymentWebhooks.Orders;
using PaymentWebhooks.Payments;

namespace PaymentWebhooks.Inbox;

public sealed record ClaimedEvent(int Id, string EventId, string Type, string? PaymentIntentId, int Attempts);

public sealed class InboxProcessor(
    IServiceScopeFactory scopes, IOptions<InboxOptions> options, TimeProvider clock, ILogger<InboxProcessor> log)
    : BackgroundService
{
    private static readonly HashSet<string> Handled = ["payment_intent.succeeded", "charge.refunded"];

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        if (!options.Value.Enabled) return;

        while (!ct.IsCancellationRequested)
        {
            try
            {
                if (await ProcessBatchAsync(ct) == 0)
                    await Task.Delay(TimeSpan.FromSeconds(options.Value.PollIntervalSeconds), ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                log.LogError(ex, "Inbox batch failed; will poll again");
                await Task.Delay(TimeSpan.FromSeconds(options.Value.PollIntervalSeconds), ct);
            }
        }
    }

    /// <summary>Claims up to a batch of rows, handles each, and returns how many were claimed.</summary>
    public async Task<int> ProcessBatchAsync(CancellationToken ct)
    {
        var o = options.Value;
        List<ClaimedEvent> claimed;
        await using (var scope = scopes.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            claimed = await db.ClaimAsync(o.BatchSize, clock.GetUtcNow(), TimeSpan.FromSeconds(o.ClaimLeaseSeconds), ct);
        }

        foreach (var e in claimed) await HandleAsync(e, ct);
        return claimed.Count;
    }

    // [S5 on-screen start]
    private async Task HandleAsync(ClaimedEvent e, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var sp = scope.ServiceProvider;
        try
        {
            if (e.PaymentIntentId is not null && Handled.Contains(e.Type))
            {
                // The event is a notification, not the truth: act on the payment as it is now.
                var payment = await sp.GetRequiredService<IPaymentProvider>().GetPaymentAsync(e.PaymentIntentId, ct)
                    ?? throw new InvalidOperationException($"Provider has no payment {e.PaymentIntentId}.");
                await sp.GetRequiredService<PaymentSettlement>().SettleAsync(payment, e.EventId, ct);
            }
            await SetStatusAsync(sp, e.Id, InboxStatus.Done, ct: ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            var park = e.Attempts >= options.Value.MaxAttempts;   // Attempts was counted when the row was claimed
            if (park) log.LogError(ex, "Parking {EventId} after {Attempts} attempts", e.EventId, e.Attempts);
            else log.LogWarning("Inbox event {EventId} failed on attempt {Attempts}, will retry: {Error}", e.EventId, e.Attempts, ex.Message);
            await SetStatusAsync(sp, e.Id, park ? InboxStatus.Parked : InboxStatus.Pending, ex.Message, ct);
        }
    }
    // [S5 on-screen end]

    /// <summary>Done keeps any earlier LastError for the record; a failure stores its message and schedules the retry.</summary>
    private Task SetStatusAsync(IServiceProvider sp, int id, InboxStatus status, string? error = null, CancellationToken ct = default)
    {
        DateTimeOffset? retryAt = error is null ? null : clock.GetUtcNow().AddSeconds(options.Value.RetryDelaySeconds);
        return sp.GetRequiredService<AppDbContext>().InboxEvents.Where(x => x.Id == id).ExecuteUpdateAsync(s => s
            .SetProperty(x => x.Status, status)
            .SetProperty(x => x.LastError, x => error ?? x.LastError)
            .SetProperty(x => x.AvailableAt, x => retryAt ?? x.AvailableAt), ct);
    }
}

public static class InboxClaim
{
    /// <summary>
    /// Atomically takes up to <paramref name="batch"/> rows. UPDATE … OUTPUT returns only the rows this statement
    /// changed, and READPAST skips rows another worker has locked, so two workers never get the same row.
    /// </summary>
    public static async Task<List<ClaimedEvent>> ClaimAsync(
        this AppDbContext db, int batch, DateTimeOffset now, TimeSpan lease, CancellationToken ct)
    {
        await db.Database.OpenConnectionAsync(ct);
        await using var cmd = db.Database.GetDbConnection().CreateCommand();
        cmd.CommandText = """
            WITH next AS (
                SELECT TOP (@batch) *
                FROM dbo.InboxEvents WITH (UPDLOCK, READPAST, ROWLOCK)
                WHERE (Status = 'Pending' AND AvailableAt <= @now)
                   OR (Status = 'Processing' AND ClaimedAt <= @leaseExpired)
                ORDER BY ReceivedAt
            )
            UPDATE next
            SET Status = 'Processing', ClaimedAt = @now, Attempts = Attempts + 1
            OUTPUT inserted.Id, inserted.EventId, inserted.Type, inserted.PaymentIntentId, inserted.Attempts;
            """;
        cmd.Parameters.Add(new SqlParameter("@batch", SqlDbType.Int) { Value = batch });
        cmd.Parameters.Add(new SqlParameter("@now", SqlDbType.DateTimeOffset) { Value = now });
        cmd.Parameters.Add(new SqlParameter("@leaseExpired", SqlDbType.DateTimeOffset) { Value = now - lease });

        var claimed = new List<ClaimedEvent>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
            claimed.Add(new ClaimedEvent(
                reader.GetInt32(0), reader.GetString(1), reader.GetString(2),
                reader.IsDBNull(3) ? null : reader.GetString(3), reader.GetInt32(4)));
        return claimed;
    }
}
