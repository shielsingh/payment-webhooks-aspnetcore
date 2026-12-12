using Microsoft.EntityFrameworkCore;
using PaymentWebhooks.Data;
using PaymentWebhooks.Payments;

namespace PaymentWebhooks.Orders;

/// <summary>
/// No order carries this payment. The inbox worker retries (the order may not be saved yet); reconciliation counts it,
/// since a provider account can hold payments that were never ours.
/// </summary>
public sealed class OrderNotFoundException(string paymentIntentId)
    : InvalidOperationException($"No order for {paymentIntentId}; retrying later.");

/// <summary>
/// Applies the provider's current view of a payment to its order. The inbox worker and the reconciliation job both
/// come through here, so a missed event is repaired by exactly the code that handles a delivered one.
/// </summary>
public sealed class PaymentSettlement(
    AppDbContext db, IEmailSender email, IShippingService shipping, TimeProvider clock)
{
    /// <returns>True when this call changed the order; false when it was already in that state or the event was seen.</returns>
    public async Task<bool> SettleAsync(ProviderPayment payment, string? eventId, CancellationToken ct = default)
    {
        var order = await db.Orders.AsNoTracking().SingleOrDefaultAsync(o => o.PaymentIntentId == payment.PaymentIntentId, ct)
            ?? throw new OrderNotFoundException(payment.PaymentIntentId);

        int changed;
        await using (var tx = await db.Database.BeginTransactionAsync(ct))
        {
            if (eventId is not null)
            {
                // Insert, don't check: the unique index decides which delivery of this event gets to act.
                db.ProcessedEvents.Add(new ProcessedEvent { EventId = eventId, ProcessedAt = clock.GetUtcNow() });
                try { await db.SaveChangesAsync(ct); }
                catch (DbUpdateException ex) when (ex.IsDuplicateKey()) { return false; }
            }

            changed = payment.Status switch
            {
                PaymentStatus.Succeeded => await db.MarkPaidAsync(order.Id, ct),
                PaymentStatus.Refunded => await db.MarkRefundedAsync(order.Id, ct),
                _ => 0
            };

            await tx.CommitAsync(ct);
        }

        // Side effects only for the call that made the Pending → Paid transition.
        if (payment.Status == PaymentStatus.Succeeded && changed == 1)
        {
            await shipping.ShipAsync(order.Id, ct);
            await email.SendAsync(order.CustomerEmail, "Payment received", $"Order {order.Id} is paid.", ct);
        }

        return changed == 1;
    }
}
