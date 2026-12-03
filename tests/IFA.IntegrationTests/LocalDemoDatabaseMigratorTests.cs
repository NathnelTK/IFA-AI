using IFA.Infrastructure.Data;
using Microsoft.Data.Sqlite;
using Npgsql;

namespace IFA.IntegrationTests;

public sealed class LocalDemoDatabaseMigratorTests
{
    [Theory]
    [InlineData("localhost", true)]
    [InlineData("127.0.0.1", true)]
    [InlineData("::1", true)]
    [InlineData("production.example.test", false)]
    [InlineData("localhost,remote.example.test", false)]
    [InlineData("10.1.2.3", false)]
    public void PostgreSqlMustBeExplicitlyLoopback(string host, bool allowed)
    {
        using var connection = new NpgsqlConnection(new NpgsqlConnectionStringBuilder { Host = host }.ConnectionString);
        Assert.Equal(allowed, DatabaseMigrator.IsLocalSeedTarget(connection));
    }

    [Theory]
    [InlineData(":memory:", true)]
    [InlineData("dev.db", true)]
    [InlineData(@"\\server\share\demo.db", false)]
    [InlineData("file://server/share/demo.db", false)]
    public void SqliteMustNotUseANetworkShare(string file, bool allowed)
    {
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = file }.ConnectionString);
        Assert.Equal(allowed, DatabaseMigrator.IsLocalSeedTarget(connection));
    }
}
