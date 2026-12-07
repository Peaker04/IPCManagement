using IPCManagement.Api.Data;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace IPCManagement.Api.Tests.Infrastructure;

public sealed class SqliteIpcManagementContext(
    DbContextOptions<IpcManagementContext> options,
    IDisposable? owner = null) : IpcManagementContext(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.UseCollation("BINARY");
        foreach (var entity in modelBuilder.Model.GetEntityTypes())
        {
            foreach (var index in entity.GetIndexes())
            {
                index.SetDatabaseName($"{entity.GetTableName()}_{index.GetDatabaseName()}");
            }
        }

        foreach (var property in modelBuilder.Model.GetEntityTypes().SelectMany(entity => entity.GetProperties()))
        {
            if (property.GetColumnType()?.StartsWith("enum(", StringComparison.OrdinalIgnoreCase) == true)
            {
                property.SetColumnType("TEXT");
            }

            if (property.GetCollation()?.Contains("utf8mb4", StringComparison.OrdinalIgnoreCase) == true)
            {
                property.SetCollation("BINARY");
            }

            if (property.GetDefaultValueSql()?.Contains("CURRENT_TIMESTAMP(6)", StringComparison.OrdinalIgnoreCase) == true)
            {
                property.SetDefaultValueSql("CURRENT_TIMESTAMP");
            }
        }
    }

    public override void Dispose()
    {
        base.Dispose();
        owner?.Dispose();
    }

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        if (owner is IAsyncDisposable asyncOwner)
        {
            await asyncOwner.DisposeAsync();
        }
        else
        {
            owner?.Dispose();
        }
    }
}

public sealed class SqliteRelationalTestDatabase : IAsyncDisposable, IDisposable
{
    public SqliteConnection Connection { get; }
    public DbContextOptions<IpcManagementContext> Options { get; }

    private SqliteRelationalTestDatabase(SqliteConnection connection, DbContextOptions<IpcManagementContext> options)
    {
        Connection = connection;
        Options = options;
    }

    public static SqliteRelationalTestDatabase Create()
    {
        var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        using (var pragma = connection.CreateCommand())
        {
            pragma.CommandText = "PRAGMA foreign_keys = ON;";
            pragma.ExecuteNonQuery();
        }

        var options = new DbContextOptionsBuilder<IpcManagementContext>()
            .UseSqlite(connection)
            .Options;
        using (var setup = new SqliteIpcManagementContext(options))
        {
            setup.Database.EnsureCreated();
        }

        return new SqliteRelationalTestDatabase(connection, options);
    }

    public IpcManagementContext CreateContext() => new SqliteIpcManagementContext(Options);

    public static IpcManagementContext CreateSingleContext()
    {
        var db = Create();
        return new SqliteIpcManagementContext(db.Options, db);
    }

    public void Dispose() => Connection.Dispose();

    public ValueTask DisposeAsync() => Connection.DisposeAsync();
}
