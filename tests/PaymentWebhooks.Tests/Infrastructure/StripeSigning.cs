using System.Security.Cryptography;
using System.Text;

namespace PaymentWebhooks.Tests.Infrastructure;

/// <summary>Signs a payload exactly the way Stripe does: HMAC-SHA256 over "{t}.{body}", keyed with the endpoint secret.</summary>
public static class StripeSigning
{
    public static string Header(string body, string secret, DateTimeOffset signedAt) =>
        $"t={signedAt.ToUnixTimeSeconds()},v1={Signature(body, secret, signedAt)}";

    public static string Signature(string body, string secret, DateTimeOffset signedAt)
    {
        var payload = Encoding.UTF8.GetBytes($"{signedAt.ToUnixTimeSeconds()}.{body}");
        return Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), payload));
    }
}

/// <summary>Minimal but realistic event payloads (the same JSON Stripe.net's EventUtility accepts).</summary>
public static class StripeEvents
{
    public static string PaymentSucceeded(string eventId, string paymentIntentId, long amount = 4999) =>
        Event(eventId, "payment_intent.succeeded",
            $$"""{"id":"{{paymentIntentId}}","object":"payment_intent","amount":{{amount}},"currency":"usd","status":"succeeded"}""");

    public static string ChargeRefunded(string eventId, string paymentIntentId) =>
        Event(eventId, "charge.refunded",
            $$"""{"id":"ch_{{paymentIntentId}}","object":"charge","payment_intent":"{{paymentIntentId}}","refunded":true}""");

    private static string Event(string eventId, string type, string dataObject) =>
        $$$"""
        {"id":"{{{eventId}}}","object":"event","api_version":"2025-01-27.acacia","created":1761390000,"livemode":false,"pending_webhooks":1,"request":{"id":null,"idempotency_key":null},"type":"{{{type}}}","data":{"object":{{{dataObject}}}}}
        """;
}
