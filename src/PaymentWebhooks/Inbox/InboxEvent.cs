using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace PaymentWebhooks.Inbox;

public enum InboxStatus { Pending, Processing, Done, Parked }

/// <summary>One verified webhook delivery, stored raw before we answer 200. The unique EventId absorbs duplicates.</summary>
[Index(nameof(EventId), IsUnique = true)]
[Index(nameof(Status), nameof(AvailableAt))]
public sealed class InboxEvent
{
    public int Id { get; set; }

    [MaxLength(100)]
    public required string EventId { get; set; }

    [MaxLength(100)]
    public required string Type { get; set; }

    /// <summary>The payment this event is about, when it is about one.</summary>
    [MaxLength(100)]
    public string? PaymentIntentId { get; set; }

    public required string Payload { get; set; }

    public InboxStatus Status { get; set; } = InboxStatus.Pending;
    public int Attempts { get; set; }
    public string? LastError { get; set; }
    public DateTimeOffset ReceivedAt { get; set; }
    public DateTimeOffset AvailableAt { get; set; }
    public DateTimeOffset? ClaimedAt { get; set; }

    /// <summary>Reads id, type and the PaymentIntent from an already-verified body. Null when it is not a Stripe event.</summary>
    public static InboxEvent? TryCreate(string rawBody, DateTimeOffset now)
    {
        try
        {
            using var doc = JsonDocument.Parse(rawBody);
            var root = doc.RootElement;
            var id = root.GetProperty("id").GetString();
            var type = root.GetProperty("type").GetString();
            if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(type)) return null;

            return new InboxEvent
            {
                EventId = id,
                Type = type,
                PaymentIntentId = PaymentIntentOf(root),
                Payload = rawBody,
                ReceivedAt = now,
                AvailableAt = now
            };
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return null;
        }
    }

    // payment_intent.* events carry the intent itself; charge.* events point at it.
    private static string? PaymentIntentOf(JsonElement evt)
    {
        if (!evt.TryGetProperty("data", out var data) || !data.TryGetProperty("object", out var obj)) return null;

        var objectType = obj.TryGetProperty("object", out var o) ? o.GetString() : null;
        if (objectType == "payment_intent") return obj.GetProperty("id").GetString();

        return obj.TryGetProperty("payment_intent", out var pi) && pi.ValueKind == JsonValueKind.String ? pi.GetString() : null;
    }
}
