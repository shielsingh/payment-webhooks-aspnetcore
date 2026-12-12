using Microsoft.Data.SqlClient;
using Testcontainers.MsSql;

namespace PaymentWebhooks.Tests.Infrastructure;

[CollectionDefinition(Name)]
public sealed class SqlCollection : ICollectionFixture<SqlServerFixture>
{
    public const string Name = "sql";
}

/// <summary>
/// One SQL Server for the whole test run. Uses a Testcontainers SQL Server when Docker is available and falls back to
/// LocalDB otherwise. Force a choice with TEST_SQL=docker or TEST_SQL=localdb.
/// </summary>
public sealed class SqlServerFixture : IAsyncLifetime
{
    private const string LocalDbMaster = @"Server=(localdb)\MSSQLLocalDB;Integrated Security=true;Encrypt=False;Initial Catalog=master";

    private MsSqlContainer? _container;

    public string MasterConnectionString { get; private set; } = LocalDbMaster;

    /// <summary>"Testcontainers" or "LocalDB": which one this run used.</summary>
    public string Provider { get; private set; } = "LocalDB";

    public async Task InitializeAsync()
    {
        var choice = (Environment.GetEnvironmentVariable("TEST_SQL") ?? "auto").ToLowerInvariant();
        if (choice == "localdb") return;

        try
        {
            _container = new MsSqlBuilder("mcr.microsoft.com/mssql/server:2022-latest").Build();
            // Covers a first-time image pull (~1.5 GB); once the image is cached, startup takes seconds.
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(10));
            await _container.StartAsync(timeout.Token);
            MasterConnectionString = _container.GetConnectionString();
            Provider = "Testcontainers";
        }
        catch (Exception) when (choice == "auto")
        {
            // No Docker (or it would not start): LocalDB is the documented fallback.
            _container = null;
        }
    }

    public async Task DisposeAsync()
    {
        if (_container is not null) await _container.DisposeAsync();
    }
}

/// <summary>A throwaway database so tests never see each other's rows.</summary>
public sealed class TestDatabase : IAsyncDisposable
{
    private readonly string _masterConnectionString;
    private readonly string _name;

    private TestDatabase(string masterConnectionString, string name)
    {
        _masterConnectionString = masterConnectionString;
        _name = name;
        ConnectionString = new SqlConnectionStringBuilder(masterConnectionString)
        {
            InitialCatalog = name,
            TrustServerCertificate = true
        }.ConnectionString;
    }

    public string ConnectionString { get; }

    public static async Task<TestDatabase> CreateAsync(SqlServerFixture sql)
    {
        var db = new TestDatabase(sql.MasterConnectionString, $"pw_{Guid.NewGuid():N}");
        await db.ExecuteAsync($"CREATE DATABASE [{db._name}]");
        return db;
    }

    public async ValueTask DisposeAsync() =>
        await ExecuteAsync(
            $"ALTER DATABASE [{_name}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{_name}];");

    private async Task ExecuteAsync(string sql)
    {
        await using var conn = new SqlConnection(_masterConnectionString);
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        await cmd.ExecuteNonQueryAsync();
    }
}
