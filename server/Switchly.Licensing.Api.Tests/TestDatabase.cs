using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Switchly.Licensing.Api.Data;

namespace Switchly.Licensing.Api.Tests;

internal sealed class TestDatabase : IAsyncDisposable
{
    private readonly SqliteConnection _connection;

    private TestDatabase(
        SqliteConnection connection,
        LicensingDbContext context)
    {
        _connection = connection;
        Context = context;
    }

    public LicensingDbContext Context { get; }

    public static async Task<TestDatabase> CreateAsync()
    {
        var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<LicensingDbContext>()
            .UseSqlite(connection)
            .Options;
        var context = new LicensingDbContext(options);
        await context.Database.MigrateAsync();
        return new TestDatabase(connection, context);
    }

    public async ValueTask DisposeAsync()
    {
        await Context.DisposeAsync();
        await _connection.DisposeAsync();
    }
}
