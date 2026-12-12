namespace PaymentWebhooks.Tests.Infrastructure;

/// <summary>Gives every test its own app and its own database.</summary>
[Collection(SqlCollection.Name)]
public abstract class AppTestBase(SqlServerFixture sql) : IAsyncLifetime
{
    protected WebhookApp App { get; private set; } = null!;

    public async Task InitializeAsync() => App = await WebhookApp.CreateAsync(sql);

    public async Task DisposeAsync() => await App.DisposeAsync();
}
