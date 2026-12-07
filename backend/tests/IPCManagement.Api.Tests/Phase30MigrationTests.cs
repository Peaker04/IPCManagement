using System.Reflection;
using IPCManagement.Api.Migrations;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;

namespace IPCManagement.Api.Tests;

public sealed class Phase30MigrationTests
{
    [Fact]
    public void Closed_loop_lineage_migration_is_additive_discoverable_and_has_source_family_fences()
    {
        var migration = new ClosedLoopReconciliationIssueLineage();
        var builder = new MigrationBuilder("Pomelo.EntityFrameworkCore.MySql");
        typeof(ClosedLoopReconciliationIssueLineage)
            .GetMethod("Up", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(migration, [builder]);
        var ops = builder.Operations;

        Assert.Contains(ops.OfType<AddColumnOperation>(), col => col.Table == "inventoryissues" && col.Name == "reconciliationBatchId");
        Assert.Contains(ops.OfType<AddColumnOperation>(), col => col.Table == "inventoryissuelines" && col.Name == "reconciliationBatchLineId");
        Assert.Contains(ops.OfType<AddCheckConstraintOperation>(), ck => ck.Name == "ckInventoryIssuesSourceFamily");
        Assert.Contains(ops.OfType<AddCheckConstraintOperation>(), ck => ck.Name == "ckInventoryIssueLinesSourceFamily");
        Assert.Contains(ops.OfType<CreateIndexOperation>(), idx => idx.Name == "ixInventoryIssuesReconciliationBatch");
        Assert.Contains(ops.OfType<CreateIndexOperation>(), idx => idx.Name == "uxInventoryIssueLinesReconciliationBatchLine" && idx.IsUnique);
        Assert.Contains(ops.OfType<AddForeignKeyOperation>(), fk => fk.Name == "inventoryissues_ibfk_5");
        Assert.Contains(ops.OfType<AddForeignKeyOperation>(), fk => fk.Name == "inventoryissuelines_ibfk_5");
        Assert.Contains(ops.OfType<SqlOperation>(), sql =>
            sql.Sql.Contains("information_schema.KEY_COLUMN_USAGE", StringComparison.Ordinal) &&
            sql.Sql.Contains("COLUMN_NAME = 'materialRequestId'", StringComparison.Ordinal) &&
            sql.Sql.Contains("REFERENCED_TABLE_NAME = 'materialrequests'", StringComparison.Ordinal));
        Assert.DoesNotContain(ops.OfType<DropForeignKeyOperation>(), fk => fk.Name == "inventoryissues_ibfk_2");
        Assert.DoesNotContain(ops, op => op is UpdateDataOperation or DeleteDataOperation);
    }
}
