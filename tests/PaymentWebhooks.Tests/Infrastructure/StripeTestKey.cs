using Microsoft.Extensions.Configuration;

namespace PaymentWebhooks.Tests.Infrastructure;

/// <summary>
/// Finds the Stripe test-mode secret key for the integration tests: the user-secret Stripe:TestSecretKey, else the
/// environment variable STRIPE_TEST_KEY. The key itself is never printed or put in an exception message.
/// </summary>
public static class StripeTestKey
{
    public const string SecretName = "Stripe:TestSecretKey";
    public const string EnvironmentVariable = "STRIPE_TEST_KEY";

    public const string SkipReason =
        "Stripe integration test skipped: no test key. Set the user-secret Stripe:TestSecretKey " +
        "(dotnet user-secrets set \"Stripe:TestSecretKey\" \"sk_test_…\" --project tests/PaymentWebhooks.Tests) " +
        "or the environment variable STRIPE_TEST_KEY.";

    /// <summary>The configured key, or null when none is set.</summary>
    public static string? Find() => Find(
        new ConfigurationBuilder().AddUserSecrets(typeof(StripeTestKey).Assembly, optional: true).Build(),
        Environment.GetEnvironmentVariable);

    /// <summary>The user-secret first, then the environment variable; blank counts as missing.</summary>
    public static string? Find(IConfiguration secrets, Func<string, string?> environment)
    {
        var key = secrets[SecretName];
        if (string.IsNullOrWhiteSpace(key)) key = environment(EnvironmentVariable);
        return string.IsNullOrWhiteSpace(key) ? null : key.Trim();
    }

    /// <summary>The key, after refusing anything that is not a test-mode secret key (so a live key can never reach Stripe from a test).</summary>
    public static string Require() => Require(Find());

    public static string Require(string? key)
    {
        if (key is null) throw new InvalidOperationException(SkipReason);
        if (!key.StartsWith("sk_test_", StringComparison.Ordinal))
            throw new InvalidOperationException(
                "Refusing to run: the configured Stripe key does not start with sk_test_. " +
                "These tests create real objects in Stripe, so they only accept a test-mode secret key.");
        return key;
    }
}

/// <summary>A [Fact] that skips (not fails) when no Stripe test key is configured, so CI and other machines stay green.</summary>
public sealed class StripeIntegrationFactAttribute : FactAttribute
{
    public StripeIntegrationFactAttribute()
    {
        if (StripeTestKey.Find() is null) Skip = StripeTestKey.SkipReason;
    }
}
