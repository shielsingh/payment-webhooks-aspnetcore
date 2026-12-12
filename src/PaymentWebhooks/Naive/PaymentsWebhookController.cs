using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using PaymentWebhooks.Data;
using PaymentWebhooks.Orders;

namespace PaymentWebhooks.Naive;

public sealed record StripeEventDto(string Id, string Type, StripeEventData Data);
public sealed record StripeEventData(StripeEventObject Object);
public sealed record StripeEventObject(string Id);

/// <summary>
/// The endpoint most of us write first. Deliberately broken: no signature check, no idempotency,
/// slow work before the response, and a crash window between saving and sending.
/// </summary>
[ApiController]
public sealed class PaymentsWebhookController : ControllerBase
{
    private readonly AppDbContext _db;
    private readonly IEmailSender _email;
    private readonly IShippingService _shipping;

    public PaymentsWebhookController(AppDbContext db, IEmailSender email, IShippingService shipping)
    {
        _db = db;
        _email = email;
        _shipping = shipping;
    }

    // [S1 on-screen start]
    [HttpPost("/webhooks/naive")]
    public async Task<IActionResult> Handle([FromBody] StripeEventDto evt)
    {
        if (evt.Type == "payment_intent.succeeded")
        {
            var order = await _db.Orders.SingleAsync(o => o.PaymentIntentId == evt.Data.Object.Id);
            order.Status = OrderStatus.Paid;
            await _db.SaveChangesAsync();

            await _shipping.ShipAsync(order.Id);
            await _email.SendAsync(order.CustomerEmail, "Payment received", $"Order {order.Id} is paid.");
        }

        return Ok();
    }
    // [S1 on-screen end]
}
