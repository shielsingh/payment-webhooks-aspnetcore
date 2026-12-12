using Microsoft.EntityFrameworkCore;
using PaymentWebhooks.Data;

namespace PaymentWebhooks.Orders;

public static class OrderTransitions
{
    // [S3 on-screen start]
    /// <summary>
    /// Pending → Paid, only if it is still Pending. Returns the rows changed: 1 means this call made the
    /// transition (go ahead and ship), 0 means someone already did (do nothing).
    /// </summary>
    public static Task<int> MarkPaidAsync(this AppDbContext db, int orderId, CancellationToken ct = default) =>
        db.Orders
            .Where(o => o.Id == orderId && o.Status == OrderStatus.Pending)
            .ExecuteUpdateAsync(s => s.SetProperty(o => o.Status, OrderStatus.Paid), ct);
    // [S3 on-screen end]

    /// <summary>Pending or Paid → Refunded. A Refunded order is never moved back.</summary>
    public static Task<int> MarkRefundedAsync(this AppDbContext db, int orderId, CancellationToken ct = default) =>
        db.Orders
            .Where(o => o.Id == orderId && (o.Status == OrderStatus.Pending || o.Status == OrderStatus.Paid))
            .ExecuteUpdateAsync(s => s.SetProperty(o => o.Status, OrderStatus.Refunded), ct);
}
