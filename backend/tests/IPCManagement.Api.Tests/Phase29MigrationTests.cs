using System.Reflection;
using IPCManagement.Api.Migrations;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using Xunit;

namespace IPCManagement.Api.Tests;

public sealed class Phase29MigrationTests
{
    [Fact]
    public void Migration_is_schema_only_and_has_no_database_lane_commands()
    {
        var upOps = BuildOperations<AddSystemOperationModeAndReconciliation>("Up");
        var tables = upOps.OfType<CreateTableOperation>().Select(op => op.Name).ToArray();
        var sqlOps = upOps.OfType<SqlOperation>().Select(op => op.Sql).ToArray();

        Assert.Contains("systemoperationmodes", tables);
        Assert.Contains("reconciliationbatches", tables);
        Assert.DoesNotContain(upOps, op => op is UpdateDataOperation or DeleteDataOperation);
        Assert.All(sqlOps, sql =>
        {
            Assert.DoesNotContain("USE ", sql, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("CREATE DATABASE", sql, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("DROP DATABASE", sql, StringComparison.OrdinalIgnoreCase);
        });
    }

    [Fact]
    public void Quantity_import_authority_migration_is_additive_fail_closed_and_discoverable()
    {
        var upOps = BuildOperations<AddQuantityImportCommitAuthority>("Up");
        var downOps = BuildOperations<AddQuantityImportCommitAuthority>("Down");
        var columns = upOps.OfType<AddColumnOperation>().Select(col => col.Name).ToHashSet(StringComparer.Ordinal);
        var uniqueIdx = upOps.OfType<CreateIndexOperation>().Single(idx => idx.Name == "ux_quantityimportbatches_contentFingerprint");
        var fks = upOps.OfType<AddForeignKeyOperation>().Select(fk => fk.Name).ToArray();
        var rollbackSql = Assert.Single(downOps.OfType<SqlOperation>(), sql => sql.Sql.Contains("quantity_import_authority_rollback_guard", StringComparison.Ordinal)).Sql;

        Assert.Superset(new HashSet<string>(["contentFingerprint", "fingerprintFormatVersion", "menuVersionId", "sourceLabel"]), columns);
        Assert.True(uniqueIdx.IsUnique);
        Assert.Contains("quantityimportbatches_ibfk_2", fks);
        Assert.All(new[] { "menuVersionId", "contentFingerprint", "fingerprintFormatVersion", "sourceLabel" }, col =>
            Assert.Contains($"q.{col} IS NOT NULL", rollbackSql));
        Assert.DoesNotContain(upOps, op => op is UpdateDataOperation or DeleteDataOperation);
    }

    [Fact]
    public void Reconciliation_batch_import_uniqueness_migration_orders_replacement_indexes_and_uses_deterministic_guards()
    {
        var upOps = BuildOperations<EnforceReconciliationBatchImportUniqueness>("Up").ToList();
        var downOps = BuildOperations<EnforceReconciliationBatchImportUniqueness>("Down").ToList();

        var guardIndex = upOps.FindIndex(op => op is SqlOperation sql && sql.Sql.Contains("reconciliation_batch_import_uniqueness_guard", StringComparison.Ordinal));
        var createIdx = upOps.FindIndex(op => op is CreateIndexOperation idx && idx.Name == "ux_reconciliationbatches_quantityImportBatchId" && idx.IsUnique);
        var dropIdx = upOps.FindIndex(op => op is DropIndexOperation idx && idx.Name == "IX_reconciliationbatches_QuantityImportBatchId");

        Assert.True(guardIndex >= 0 && createIdx > guardIndex && dropIdx > createIdx);
        var downCreateIdx = downOps.FindIndex(op => op is CreateIndexOperation idx && idx.Name == "IX_reconciliationbatches_QuantityImportBatchId");
        var downDropIdx = downOps.FindIndex(op => op is DropIndexOperation idx && idx.Name == "ux_reconciliationbatches_quantityImportBatchId");
        Assert.True(downCreateIdx >= 0 && downDropIdx > downCreateIdx);
        Assert.DoesNotContain(upOps, op => op is UpdateDataOperation or DeleteDataOperation);
    }

    private static IReadOnlyList<MigrationOperation> BuildOperations<TMigration>(string methodName)
        where TMigration : Migration, new()
    {
        var migration = new TMigration();
        var builder = new MigrationBuilder("Pomelo.EntityFrameworkCore.MySql");
        typeof(TMigration)
            .GetMethod(methodName, BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(migration, [builder]);
        return builder.Operations;
    }
}
