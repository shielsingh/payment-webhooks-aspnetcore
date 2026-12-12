using System.Security.Cryptography;
using System.Text;

namespace PaymentWebhooks.Webhooks;

public enum SignatureResult { Valid, MissingHeader, Malformed, Mismatch, Expired }

/// <summary>Verifies the Stripe-Signature header: HMAC-SHA256 over "{t}.{rawBody}", any v1 against any active secret.</summary>
public sealed class WebhookSignatureVerifier
{
    private readonly byte[][] _secrets;
    private readonly TimeSpan _tolerance;
    private readonly TimeProvider _clock;

    public WebhookSignatureVerifier(IEnumerable<string> secrets, TimeSpan tolerance, TimeProvider clock)
    {
        if (tolerance <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(tolerance), "A zero tolerance would switch the replay check off.");

        _secrets = secrets.Where(s => !string.IsNullOrWhiteSpace(s)).Select(Encoding.UTF8.GetBytes).ToArray();
        if (_secrets.Length == 0)
            throw new ArgumentException("At least one signing secret is required.", nameof(secrets));

        _tolerance = tolerance;
        _clock = clock;
    }

    // [S2 on-screen start]
    public SignatureResult Verify(string rawBody, string? header)
    {
        if (string.IsNullOrEmpty(header)) return SignatureResult.MissingHeader;
        if (!TryParse(header, out var timestamp, out var signatures)) return SignatureResult.Malformed;

        var signedPayload = Encoding.UTF8.GetBytes($"{timestamp}.{rawBody}");
        var match = _secrets.Any(secret =>
        {
            var expected = HMACSHA256.HashData(secret, signedPayload);
            return signatures.Any(sig => CryptographicOperations.FixedTimeEquals(expected, sig));
        });
        if (!match) return SignatureResult.Mismatch;

        var age = _clock.GetUtcNow() - DateTimeOffset.FromUnixTimeSeconds(timestamp);
        return age.Duration() > _tolerance ? SignatureResult.Expired : SignatureResult.Valid;
    }
    // [S2 on-screen end]

    /// <summary>"t=1761390000,v1=ab12…,v1=cd34…,v0=ignored" → timestamp and every decodable v1; other schemes are ignored.</summary>
    private static bool TryParse(string header, out long timestamp, out List<byte[]> signatures)
    {
        timestamp = 0;
        signatures = [];
        var haveTimestamp = false;

        foreach (var part in header.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            var pair = part.Split('=', 2);
            if (pair.Length != 2) continue;

            if (pair[0] == "t" && !haveTimestamp && long.TryParse(pair[1], out var t) && t is > 0 and < 253402300799)
            {
                timestamp = t;
                haveTimestamp = true;
            }
            else if (pair[0] == "v1")
            {
                try { signatures.Add(Convert.FromHexString(pair[1])); }
                catch (FormatException) { /* not hex, so it can never match; keep looking at the other v1 values */ }
            }
        }

        return haveTimestamp && signatures.Count > 0;
    }
}
