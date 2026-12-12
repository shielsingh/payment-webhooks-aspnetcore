namespace PaymentWebhooks.Inbox;

public sealed class InboxOptions
{
    public const string Section = "Inbox";

    /// <summary>When false the background loop does nothing; tests drive <see cref="InboxProcessor.ProcessBatchAsync"/> directly.</summary>
    public bool Enabled { get; set; } = true;

    public int BatchSize { get; set; } = 10;
    public int MaxAttempts { get; set; } = 5;
    public int RetryDelaySeconds { get; set; } = 30;
    public int PollIntervalSeconds { get; set; } = 2;

    /// <summary>A row stuck in Processing longer than this (the worker died) becomes claimable again.</summary>
    public int ClaimLeaseSeconds { get; set; } = 300;
}
