namespace PaymentWebhooks.Orders;

public interface IEmailSender
{
    Task SendAsync(string to, string subject, string body, CancellationToken ct = default);
}

public interface IShippingService
{
    Task ShipAsync(int orderId, CancellationToken ct = default);
}

/// <summary>Default implementations just log. Real ones would call your email provider and warehouse system.</summary>
public sealed class LoggingEmailSender(ILogger<LoggingEmailSender> log) : IEmailSender
{
    public Task SendAsync(string to, string subject, string body, CancellationToken ct = default)
    {
        log.LogInformation("Email to {To}: {Subject}", to, subject);
        return Task.CompletedTask;
    }
}

public sealed class LoggingShippingService(ILogger<LoggingShippingService> log) : IShippingService
{
    public Task ShipAsync(int orderId, CancellationToken ct = default)
    {
        log.LogInformation("Shipping order {OrderId}", orderId);
        return Task.CompletedTask;
    }
}
