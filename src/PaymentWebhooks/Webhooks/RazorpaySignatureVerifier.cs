using System.Security.Cryptography;
using System.Text;

namespace PaymentWebhooks.Webhooks;

/// <summary>
/// Razorpay signs the raw body alone (no timestamp) with HMAC-SHA256 and sends it hex-encoded in
/// X-Razorpay-Signature. There is no replay window to enforce, so event-ID dedup matters even more.
/// </summary>
public static class RazorpaySignatureVerifier
{
    // [S2 aside on-screen start]
    public static bool Verify(string rawBody, string? signatureHeader, string secret)
    {
        if (string.IsNullOrEmpty(signatureHeader)) return false;

        byte[] provided;
        try { provided = Convert.FromHexString(signatureHeader); }
        catch (FormatException) { return false; }

        var expected = HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(rawBody));
        return CryptographicOperations.FixedTimeEquals(expected, provided);
    }
    // [S2 aside on-screen end]
}
