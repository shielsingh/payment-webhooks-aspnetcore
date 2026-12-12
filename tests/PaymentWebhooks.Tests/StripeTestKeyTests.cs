using Microsoft.Extensions.Configuration;
using PaymentWebhooks.Tests.Infrastructure;

namespace PaymentWebhooks.Tests;

/// <summary>The rules that keep the Stripe integration tests safe: skip when there is no key, refuse anything but sk_test_.</summary>
public sealed class StripeTestKeyTests
{
    private static IConfiguration Secrets(string? key) => new ConfigurationBuilder()
        .AddInMemoryCollection(key is null ? [] : new Dictionary<string, string?> { [StripeTestKey.SecretName] = key })
        .Build();

    private static Func<string, string?> Env(string? key) => name => name == StripeTestKey.EnvironmentVariable ? key : null;

    [Fact]
    public void No_key_anywhere_means_the_integration_tests_skip() =>
        Assert.Null(StripeTestKey.Find(Secrets(null), Env(null)));

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void A_blank_key_counts_as_missing(string blank) =>
        Assert.Null(StripeTestKey.Find(Secrets(blank), Env(blank)));

    [Fact]
    public void The_environment_variable_is_used_when_there_is_no_user_secret() =>
        Assert.Equal("sk_test_env", StripeTestKey.Find(Secrets(null), Env("sk_test_env")));

    [Fact]
    public void The_user_secret_wins_over_the_environment_variable() =>
        Assert.Equal("sk_test_secret", StripeTestKey.Find(Secrets("sk_test_secret"), Env("sk_test_env")));

    [Theory]
    [InlineData("sk_live_abc123")]       // a live key must never reach Stripe from a test
    [InlineData("rk_test_abc123")]       // restricted keys are not what these tests are written for
    [InlineData("pk_test_abc123")]       // a publishable key
    [InlineData("whsec_abc123")]         // not a key at all
    public void Anything_but_a_test_mode_secret_key_is_refused_without_echoing_it(string key)
    {
        var error = Assert.Throws<InvalidOperationException>(() => StripeTestKey.Require(key));

        Assert.Contains("sk_test_", error.Message);
        Assert.DoesNotContain(key, error.Message);
    }

    [Fact]
    public void A_test_mode_secret_key_is_accepted() =>
        Assert.Equal("sk_test_abc123", StripeTestKey.Require("sk_test_abc123"));
}
