using Microsoft.EntityFrameworkCore;
using PaymentWebhooks.Data;
using PaymentWebhooks.Inbox;

namespace PaymentWebhooks.Webhooks;

public static class StripeWebhookEndpoint
{
    public static IEndpointRouteBuilder MapStripeWebhook(this IEndpointRouteBuilder app)
    {
        // [S4 on-screen start]
        app.MapPost("/webhooks/stripe", async (
            HttpRequest request, WebhookSignatureVerifier verifier, AppDbContext db, TimeProvider clock) =>
        {
            using var reader = new StreamReader(request.Body);
            var rawBody = await reader.ReadToEndAsync();                 // raw bytes, no model binding

            if (verifier.Verify(rawBody, request.Headers["Stripe-Signature"]) != SignatureResult.Valid)
                return Results.BadRequest();

            var inboxEvent = InboxEvent.TryCreate(rawBody, clock.GetUtcNow());
            if (inboxEvent is null) return Results.BadRequest();

            db.InboxEvents.Add(inboxEvent);
            try { await db.SaveChangesAsync(); }
            catch (DbUpdateException ex) when (ex.IsDuplicateKey()) { }  // already in the inbox

            return Results.Ok();
        });
        // [S4 on-screen end]

        return app;
    }
}
