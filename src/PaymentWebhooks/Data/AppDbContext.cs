using Microsoft.EntityFrameworkCore;
using PaymentWebhooks.Inbox;

namespace PaymentWebhooks.Data;

public sealed class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
{
    public DbSet<Order> Orders => Set<Order>();
    public DbSet<ProcessedEvent> ProcessedEvents => Set<ProcessedEvent>();
    public DbSet<InboxEvent> InboxEvents => Set<InboxEvent>();

    // Statuses are stored as text so the raw SQL claim in the inbox, and anyone reading the table, sees 'Paid', not 1.
    protected override void ConfigureConventions(ModelConfigurationBuilder configuration)
    {
        configuration.Properties<OrderStatus>().HaveConversion<string>().HaveMaxLength(20);
        configuration.Properties<InboxStatus>().HaveConversion<string>().HaveMaxLength(20);
    }
}
