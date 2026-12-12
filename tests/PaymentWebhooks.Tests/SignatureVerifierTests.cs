using System.Security.Cryptography;
using System.Text;
using PaymentWebhooks.Tests.Infrastructure;
using PaymentWebhooks.Webhooks;
using Stripe;

namespace PaymentWebhooks.Tests;

/// <summary>Fix 1: the three details that make or break signature verification.</summary>
public sealed class SignatureVerifierTests
{
    private const string Secret = "whsec_unit_test";
    private static readonly DateTimeOffset Now = new(2026, 10, 25, 12, 0, 0, TimeSpan.Zero);
    private static readonly string Body = StripeEvents.PaymentSucceeded("evt_1", "pi_123");

    private static WebhookSignatureVerifier Verifier(params string[] secrets) =>
        new(secrets.Length == 0 ? [Secret] : secrets, TimeSpan.FromMinutes(5), new FixedTimeProvider(Now));

    private static string Header(string body, string secret, DateTimeOffset at) => StripeSigning.Header(body, secret, at);

    [Fact]
    public void A_correctly_signed_body_is_valid() =>
        Assert.Equal(SignatureResult.Valid, Verifier().Verify(Body, Header(Body, Secret, Now)));

    [Fact]
    public void A_different_secret_is_a_mismatch() =>
        Assert.Equal(SignatureResult.Mismatch, Verifier().Verify(Body, Header(Body, "whsec_other", Now)));

    [Fact]
    public void One_changed_byte_in_the_body_is_a_mismatch() =>
        Assert.Equal(SignatureResult.Mismatch, Verifier().Verify(Body + " ", Header(Body, Secret, Now)));

    [Fact]
    public void Re_serialised_json_no_longer_matches_so_the_raw_body_is_required()
    {
        // Stripe sends indented JSON. Model binding followed by re-serialising gives compact JSON: same content, other bytes.
        var indented = System.Text.Json.JsonSerializer.Serialize(
            System.Text.Json.JsonDocument.Parse(Body).RootElement, new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
        var reserialised = System.Text.Json.JsonSerializer.Serialize(System.Text.Json.JsonDocument.Parse(indented).RootElement);
        Assert.NotEqual(indented, reserialised);

        var header = Header(indented, Secret, Now);
        Assert.Equal(SignatureResult.Valid, Verifier().Verify(indented, header));
        Assert.Equal(SignatureResult.Mismatch, Verifier().Verify(reserialised, header));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void A_missing_header_is_reported(string? header) =>
        Assert.Equal(SignatureResult.MissingHeader, Verifier().Verify(Body, header));

    [Theory]
    [InlineData("garbage")]
    [InlineData("t=notanumber,v1=abcd")]
    [InlineData("t=1761390000")]                  // no v1 at all
    [InlineData("v1=abcd")]                       // no timestamp
    public void A_malformed_header_is_reported(string header) =>
        Assert.Equal(SignatureResult.Malformed, Verifier().Verify(Body, header));

    [Fact]
    public void Other_signature_schemes_are_ignored()
    {
        var good = Header(Body, Secret, Now);
        Assert.Equal(SignatureResult.Valid, Verifier().Verify(Body, $"{good},v0=deadbeef"));
    }

    [Fact]
    public void A_match_on_any_v1_is_enough()
    {
        var signature = StripeSigning.Signature(Body, Secret, Now);
        var header = $"t={Now.ToUnixTimeSeconds()},v1={new string('0', 64)},v1={signature}";
        Assert.Equal(SignatureResult.Valid, Verifier().Verify(Body, header));
    }

    [Fact]
    public void During_rotation_a_signature_from_either_secret_is_valid()
    {
        var verifier = Verifier("whsec_new", "whsec_old");
        Assert.Equal(SignatureResult.Valid, verifier.Verify(Body, Header(Body, "whsec_old", Now)));
        Assert.Equal(SignatureResult.Valid, verifier.Verify(Body, Header(Body, "whsec_new", Now)));
        Assert.Equal(SignatureResult.Mismatch, verifier.Verify(Body, Header(Body, "whsec_retired", Now)));
    }

    [Fact]
    public void The_replay_window_is_five_minutes()
    {
        Assert.Equal(SignatureResult.Valid, Verifier().Verify(Body, Header(Body, Secret, Now.AddMinutes(-4).AddSeconds(-59))));
        Assert.Equal(SignatureResult.Expired, Verifier().Verify(Body, Header(Body, Secret, Now.AddMinutes(-5).AddSeconds(-1))));
        Assert.Equal(SignatureResult.Expired, Verifier().Verify(Body, Header(Body, Secret, Now.AddMinutes(5).AddSeconds(1))));
    }

    [Fact]
    public void An_attacker_cannot_refresh_the_timestamp_of_a_captured_request()
    {
        var captured = Header(Body, Secret, Now.AddDays(-7));
        var signature = captured[(captured.IndexOf("v1=", StringComparison.Ordinal))..];

        var forged = $"t={Now.ToUnixTimeSeconds()},{signature}";   // new timestamp, old signature

        Assert.Equal(SignatureResult.Mismatch, Verifier().Verify(Body, forged));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void A_tolerance_of_zero_or_less_is_rejected(int seconds) =>
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new WebhookSignatureVerifier([Secret], TimeSpan.FromSeconds(seconds), new FixedTimeProvider(Now)));

    [Fact]
    public void At_least_one_secret_is_required() =>
        Assert.Throws<ArgumentException>(() =>
            new WebhookSignatureVerifier([" "], TimeSpan.FromMinutes(5), new FixedTimeProvider(Now)));

    // ---- the hand-written verifier and Stripe.net must agree ----------------------------------------------

    [Fact]
    public void Stripe_net_accepts_the_same_signed_payload_the_hand_verifier_accepts()
    {
        var header = Header(Body, Secret, DateTimeOffset.UtcNow);
        var verifier = new WebhookSignatureVerifier([Secret], TimeSpan.FromMinutes(5), TimeProvider.System);

        var stripeEvent = EventUtility.ConstructEvent(Body, header, Secret, throwOnApiVersionMismatch: false);

        Assert.Equal(SignatureResult.Valid, verifier.Verify(Body, header));
        Assert.Equal("evt_1", stripeEvent.Id);
        Assert.Equal("payment_intent.succeeded", stripeEvent.Type);
    }

    [Fact]
    public void Both_reject_a_tampered_body_and_a_wrong_secret_and_an_old_timestamp()
    {
        var verifier = new WebhookSignatureVerifier([Secret], TimeSpan.FromMinutes(5), TimeProvider.System);
        var now = DateTimeOffset.UtcNow;

        (string body, string header, SignatureResult expected)[] cases =
        [
            (Body + " ", Header(Body, Secret, now), SignatureResult.Mismatch),
            (Body, Header(Body, "whsec_other", now), SignatureResult.Mismatch),
            (Body, Header(Body, Secret, now.AddMinutes(-10)), SignatureResult.Expired)
        ];

        foreach (var (body, header, expected) in cases)
        {
            Assert.Equal(expected, verifier.Verify(body, header));
            Assert.Throws<StripeException>(() => EventUtility.ConstructEvent(body, header, Secret, throwOnApiVersionMismatch: false));
        }
    }

    [Fact]
    public void In_stripe_net_a_tolerance_of_zero_rejects_deliveries_instead_of_switching_the_check_off()
    {
        // The narration says "Never set it to zero, because that switches the check off." Stripe.net 53 does the
        // opposite: a zero tolerance rejects everything that is not stamped in the current second. See NARRATION-DIFFS.md.
        foreach (var age in new[] { TimeSpan.FromDays(7), TimeSpan.FromSeconds(30) })
        {
            var header = Header(Body, Secret, DateTimeOffset.UtcNow - age);

            var outcome = Assert.Throws<StripeException>(() =>
                EventUtility.ConstructEvent(Body, header, Secret, tolerance: 0, throwOnApiVersionMismatch: false));

            Assert.Contains("outside of the allowed tolerance", outcome.Message);
        }
    }

    // ---- Razorpay aside ---------------------------------------------------------------------------------------

    [Fact]
    public void Razorpay_signs_the_raw_body_alone_with_no_timestamp()
    {
        const string body = """{"event":"payment.captured","payload":{}}""";
        var signature = Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes("rzp_secret"), Encoding.UTF8.GetBytes(body)));

        Assert.True(RazorpaySignatureVerifier.Verify(body, signature, "rzp_secret"));
        Assert.False(RazorpaySignatureVerifier.Verify(body + " ", signature, "rzp_secret"));
        Assert.False(RazorpaySignatureVerifier.Verify(body, signature, "other_secret"));
        Assert.False(RazorpaySignatureVerifier.Verify(body, "not-hex", "rzp_secret"));
        Assert.False(RazorpaySignatureVerifier.Verify(body, null, "rzp_secret"));
    }
}
