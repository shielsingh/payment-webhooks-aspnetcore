namespace PaymentWebhooks.Webhooks;

public sealed class StripeWebhookOptions
{
    public const string Section = "Stripe";

    /// <summary>
    /// Every signing secret that is currently valid. During a rotation Stripe keeps the old one alive for up to
    /// 24 hours and sends one v1 signature per secret, so list both until the old one expires.
    /// </summary>
    public string[] WebhookSecrets { get; set; } = [];

    /// <summary>Replay window. Stripe's libraries default to 5 minutes. Zero is rejected.</summary>
    public int ToleranceSeconds { get; set; } = 300;
}
