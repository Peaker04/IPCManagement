using IPCManagement.Api.Data;
using IPCManagement.DatabaseTool;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using MySqlConnector;

namespace IPCManagement.Api.Tests.Infrastructure;

public static class LocalMySqlTestEnvironment
{
    public static bool IsRequired()
    {
        var requireEnv = Environment.GetEnvironmentVariable("IPC_REQUIRE_MYSQL_TESTS");
        if (string.Equals(requireEnv, "1", StringComparison.Ordinal) ||
            string.Equals(requireEnv, "true", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var ci = Environment.GetEnvironmentVariable("CI");
        return !string.IsNullOrWhiteSpace(ci) &&
               !string.Equals(ci, "false", StringComparison.OrdinalIgnoreCase) &&
               !string.Equals(ci, "0", StringComparison.Ordinal);
    }

    public static string? TryResolveBaseConnectionString()
    {
        var explicitAdmin = Environment.GetEnvironmentVariable("IPC_MYSQL_ADMIN_CONNECTION_STRING")
            ?? Environment.GetEnvironmentVariable("IPC_TEST_CONNECTION_STRING");
        if (!string.IsNullOrWhiteSpace(explicitAdmin))
        {
            return explicitAdmin;
        }

        var repoRoot = TryFindRepoRoot();
        if (repoRoot is null) return null;

        var settingsPath = Path.Combine(repoRoot, "backend", "src", "IPCManagement.Api", "appsettings.json");
        if (!File.Exists(settingsPath)) return null;

        var config = new ConfigurationBuilder()
            .AddJsonFile(settingsPath, optional: true)
            .AddEnvironmentVariables()
            .Build();
        return config.GetConnectionString("DefaultConnection");
    }

    public static bool CanConnectLocalServer(out string? reason)
    {
        var raw = TryResolveBaseConnectionString();
        if (string.IsNullOrWhiteSpace(raw))
        {
            reason = "No local MySQL base connection string found (IPC_MYSQL_ADMIN_CONNECTION_STRING / appsettings.json).";
            return false;
        }

        try
        {
            var builder = new MySqlConnectionStringBuilder(raw);
            if (!IsLocalHost(builder.Server))
            {
                reason = $"Refusing non-local MySQL host '{builder.Server}' for disposable tests.";
                return false;
            }

            builder.Database = "";
            builder.ConnectionTimeout = 3;
            using var conn = new MySqlConnection(builder.ConnectionString);
            conn.Open();
            reason = null;
            return true;
        }
        catch (Exception ex)
        {
            reason = $"Local MySQL server unreachable: {ex.Message}";
            return false;
        }
    }

    internal static bool IsLocalHost(string? server)
    {
        if (string.IsNullOrWhiteSpace(server)) return false;
        return string.Equals(server, "localhost", StringComparison.OrdinalIgnoreCase)
            || string.Equals(server, "127.0.0.1", StringComparison.Ordinal)
            || string.Equals(server, "::1", StringComparison.Ordinal)
            || string.Equals(server, Environment.MachineName, StringComparison.OrdinalIgnoreCase);
    }

    private static string? TryFindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "package.json"))) return dir.FullName;
            dir = dir.Parent;
        }

        return null;
    }
}

[AttributeUsage(AttributeTargets.Method, AllowMultiple = false)]
public sealed class MySqlDisposableFactAttribute : FactAttribute
{
    public MySqlDisposableFactAttribute()
    {
        if (LocalMySqlTestEnvironment.IsRequired())
        {
            // Fail closed inside test execution if local MySQL cannot connect.
            return;
        }

        if (!LocalMySqlTestEnvironment.CanConnectLocalServer(out var reason))
        {
            Skip = reason;
        }
    }
}

[AttributeUsage(AttributeTargets.Method, AllowMultiple = false)]
public sealed class MySqlDisposableTheoryAttribute : TheoryAttribute
{
    public MySqlDisposableTheoryAttribute()
    {
        if (LocalMySqlTestEnvironment.IsRequired())
        {
            return;
        }

        if (!LocalMySqlTestEnvironment.CanConnectLocalServer(out var reason))
        {
            Skip = reason;
        }
    }
}

public sealed class MySqlDisposableTestFixture : IAsyncDisposable
{
    private readonly string _adminConnectionString;
    private readonly ServerVersion _serverVersion;

    public string DatabaseName { get; }
    public string ConnectionString { get; }

    private MySqlDisposableTestFixture(
        string adminConnectionString,
        string databaseName,
        string connectionString,
        ServerVersion serverVersion)
    {
        _adminConnectionString = adminConnectionString;
        DatabaseName = databaseName;
        ConnectionString = connectionString;
        _serverVersion = serverVersion;
    }

    public static async Task<MySqlDisposableTestFixture> CreateAsync(CancellationToken cancellationToken = default)
    {
        var raw = LocalMySqlTestEnvironment.TryResolveBaseConnectionString()
            ?? throw new InvalidOperationException("Local MySQL connection string is unavailable for MySqlDisposableTestFixture.");

        var baseBuilder = new MySqlConnectionStringBuilder(raw);
        if (!LocalMySqlTestEnvironment.IsLocalHost(baseBuilder.Server))
        {
            throw new InvalidOperationException($"Refusing non-local MySQL host '{baseBuilder.Server}' for disposable tests.");
        }

        var dbName = $"ipc_mrx_test_{Guid.NewGuid():N}"[..29];
        DatabaseClonePolicy.ValidateDisposableTestTarget(dbName);

        var adminBuilder = new MySqlConnectionStringBuilder(baseBuilder.ConnectionString) { Database = "" };
        await using (var adminConn = new MySqlConnection(adminBuilder.ConnectionString))
        {
            await adminConn.OpenAsync(cancellationToken);
            await using var cmd = adminConn.CreateCommand();
            cmd.CommandText = $"CREATE DATABASE `{dbName}` CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci;";
            await cmd.ExecuteNonQueryAsync(cancellationToken);
        }

        var targetBuilder = new MySqlConnectionStringBuilder(baseBuilder.ConnectionString)
        {
            Database = dbName,
        };
        var serverVersion = ServerVersion.AutoDetect(targetBuilder.ConnectionString);
        var fixture = new MySqlDisposableTestFixture(
            adminBuilder.ConnectionString,
            dbName,
            targetBuilder.ConnectionString,
            serverVersion);

        await using var ctx = fixture.CreateContext();
        await ctx.Database.EnsureCreatedAsync(cancellationToken);
        return fixture;
    }

    public IpcManagementContext CreateContext(params IInterceptor[] interceptors)
    {
        var builder = new DbContextOptionsBuilder<IpcManagementContext>()
            .UseMySql(
                ConnectionString,
                _serverVersion,
                mySql => mySql
                    .EnableRetryOnFailure()
                    .UseQuerySplittingBehavior(QuerySplittingBehavior.SplitQuery));
        if (interceptors.Length > 0)
        {
            builder.AddInterceptors(interceptors);
        }

        return new IpcManagementContext(builder.Options);
    }

    public async ValueTask DisposeAsync()
    {
        DatabaseClonePolicy.ValidateDisposableTestTarget(DatabaseName);
        await using var adminConn = new MySqlConnection(_adminConnectionString);
        await adminConn.OpenAsync();
        await using var cmd = adminConn.CreateCommand();
        cmd.CommandText = $"DROP DATABASE IF EXISTS `{DatabaseName}`;";
        await cmd.ExecuteNonQueryAsync();
    }
}
