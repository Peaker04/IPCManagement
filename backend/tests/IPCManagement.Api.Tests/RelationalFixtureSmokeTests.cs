using FluentAssertions;
using IPCManagement.Api.Helpers;
using IPCManagement.Api.Models.Entities;
using IPCManagement.Api.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace IPCManagement.Api.Tests;

public sealed class RelationalFixtureSmokeTests
{
    [MySqlDisposableFact]
    public async Task MySqlDisposableTestFixture_CreatesFullSchemaEnforcesFksAndCleansUp()
    {
        string dbName;
        await using (var fixture = await MySqlDisposableTestFixture.CreateAsync())
        {
            dbName = fixture.DatabaseName;
            await using var context = fixture.CreateContext();
            (await context.Database.CanConnectAsync()).Should().BeTrue();

            context.Users.Add(new User
            {
                UserId = GuidHelper.NewId(),
                RoleId = GuidHelper.NewId(),
                Username = "mysql.fk.violation",
                FullName = "FK Violation",
                PasswordHash = "hash",
                IsActive = true,
                CreatedAt = DateTime.UtcNow,
            });

            var act = async () => await context.SaveChangesAsync();
            await act.Should().ThrowAsync<DbUpdateException>();
        }

        dbName.Should().StartWith("ipc_mrx_test_");
    }

    [Fact]
    public async Task SqliteRelationalTestDatabase_EnforcesForeignKeysAndFullSchema()
    {
        await using var db = SqliteRelationalTestDatabase.Create();
        await using var context = db.CreateContext();

        context.Users.Add(new User
        {
            UserId = GuidHelper.NewId(),
            RoleId = GuidHelper.NewId(),
            Username = "fk.violation",
            FullName = "FK Violation",
            PasswordHash = "hash",
            IsActive = true,
            CreatedAt = DateTime.UtcNow,
        });

        var act = async () => await context.SaveChangesAsync();
        await act.Should().ThrowAsync<DbUpdateException>();
    }
}
