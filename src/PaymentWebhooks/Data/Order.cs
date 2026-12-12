using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;

namespace PaymentWebhooks.Data;

public enum OrderStatus { Pending, Paid, Refunded }

[Index(nameof(PaymentIntentId), IsUnique = true)]
public sealed class Order
{
    public int Id { get; set; }

    /// <summary>The Stripe PaymentIntent this order is paid by.</summary>
    [MaxLength(100)]
    public required string PaymentIntentId { get; set; }

    public OrderStatus Status { get; set; } = OrderStatus.Pending;

    [MaxLength(320)]
    public required string CustomerEmail { get; set; }

    public long AmountMinor { get; set; }
}
