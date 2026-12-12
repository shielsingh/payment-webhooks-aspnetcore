using PaymentWebhooks.Data;
using PaymentWebhooks.Payments;

namespace PaymentWebhooks.Orders;

public sealed record CreateOrderRequest(string Email, long AmountMinor, string Currency = "inr");

/// <summary>
/// A stand-in for checkout: creating an order creates its payment at the provider and stores the payment's ID, so that when
/// the provider's webhook arrives the order already exists, as it does in production.
/// </summary>
public static class OrdersEndpoint
{
    public static IEndpointRouteBuilder MapOrders(this IEndpointRouteBuilder app)
    {
        app.MapPost("/orders", async (CreateOrderRequest request, IPaymentProvider payments, AppDbContext db, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(request.Email) || request.AmountMinor <= 0 || request.Currency?.Length != 3)
                return Results.BadRequest("An email, a positive AmountMinor and a three-letter currency are required.");

            // The payment is created first because Order.PaymentIntentId is required. If saving then fails, an unconfirmed
            // payment is left at the provider; it never completes, so nothing is charged and nothing is shipped.
            var paymentIntentId = await payments.CreatePaymentAsync(request.AmountMinor, request.Currency.ToLowerInvariant(), ct);
            var order = new Order { PaymentIntentId = paymentIntentId, CustomerEmail = request.Email, AmountMinor = request.AmountMinor };
            db.Orders.Add(order);
            await db.SaveChangesAsync(ct);

            return Results.Created($"/orders/{order.Id}", new { order.Id, order.PaymentIntentId, Status = order.Status.ToString() });
        });

        app.MapGet("/orders/{id:int}", async (int id, AppDbContext db, CancellationToken ct) =>
            await db.Orders.FindAsync([id], ct) is { } order
                ? Results.Ok(new { order.Id, order.PaymentIntentId, Status = order.Status.ToString() })
                : Results.NotFound());

        return app;
    }
}
