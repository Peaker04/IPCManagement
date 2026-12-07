using FluentAssertions;
using IPCManagement.Api.Data;
using IPCManagement.Api.Features.Reconciliation.Services;
using IPCManagement.Api.Features.SystemOperation.Services;
using IPCManagement.Api.Helpers;
using IPCManagement.Api.Models.Entities;
using IPCManagement.Api.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace IPCManagement.Api.Tests;

public sealed class MrxAuditScopeQueryTests
{
    [Fact]
    public async Task Batch_scope_includes_related_daily_issue_amendment_revision_and_disposition_ids()
    {
        await using var context = CreateContext();
        var graph = SeedGraph(context);
        AddAudit(context, nameof(InventoryIssueLine), context.Reconciliationbatchdailylines.Local.Single().DailyLineId, "Inventory");
        var legacyNote = context.Auditlogs.Local.Single(audit => audit.EntityName == nameof(InventoryIssueLine)
            && audit.EntityId!.SequenceEqual(context.Reconciliationbatchdailylines.Local.Single().DailyLineId));
        legacyNote.FieldName = nameof(InventoryIssueLine.IssuedQty);
        legacyNote.Reason = "Retained daily-keyed note";
        var revision = context.Reconciliationsourcerevisions.Local.Single();
        AddAudit(context, nameof(MenuVersion), revision.PreviousMenuVersionId, "Planning");
        await context.SaveChangesAsync();

        var rows = await new MrxAuditScopeQuery(context).Apply(context.Auditlogs.AsNoTracking(), graph.BatchId)
            .Select(audit => audit.EntityName)
            .ToListAsync();

        rows.Should().BeEquivalentTo([
            nameof(ReconciliationBatch), nameof(ReconciliationBatchDailyLine), nameof(InventoryIssueLine), nameof(InventoryIssueLine),
            nameof(MenuVersion),
            nameof(MenuAmendment), nameof(ReconciliationSourceRevision), nameof(ReconciliationDailyDisposition),
            nameof(MealQuantityPlanLine)
        ]);
    }

    [Fact]
    public async Task Batch_scope_excludes_unrelated_mrx_batch_and_default_inventory_ids()
    {
        await using var context = CreateContext();
        var graph = SeedGraph(context);
        var other = SeedGraph(context);
        AddAudit(context, nameof(ReconciliationBatch), other.BatchId, "Reconciliation");
        var defaultIssueId = GuidHelper.NewId();
        var defaultWhId = context.EnsureWarehouse().WarehouseId;
        var defaultActorId = context.EnsureUser().UserId;
        var defaultRequest = context.EnsureMaterialRequest(createdBy: defaultActorId);
        context.Inventoryissues.Add(new InventoryIssue
        {
            IssueId = defaultIssueId, IssueCode = "DEFAULT-ISSUE", IssueDate = new DateOnly(2026, 7, 20),
            WarehouseId = defaultWhId, MaterialRequestId = defaultRequest.RequestId, IssuedBy = defaultActorId, CreatedAt = DateTime.UtcNow
        });
        AddAudit(context, nameof(InventoryIssue), defaultIssueId, "Inventory", defaultActorId);
        var otherDailyId = context.Reconciliationbatchdailylines.Local.Single(line => line.BatchId.SequenceEqual(other.BatchId)).DailyLineId;
        AddAudit(context, nameof(InventoryIssueLine), otherDailyId, "Inventory", defaultActorId);
        context.Auditlogs.Local.Single(audit => audit.EntityName == nameof(InventoryIssueLine)
            && audit.EntityId!.SequenceEqual(otherDailyId)).FieldName = nameof(InventoryIssueLine.IssuedQty);
        var otherVersionId = context.Reconciliationsourcerevisions.Local.Single(revision => revision.BatchId.SequenceEqual(other.BatchId)).PreviousMenuVersionId;
        AddAudit(context, nameof(MenuVersion), otherVersionId, "Planning", defaultActorId);
        await context.SaveChangesAsync();

        var ids = await new MrxAuditScopeQuery(context).Apply(context.Auditlogs.AsNoTracking(), graph.BatchId)
            .Select(audit => audit.EntityId)
            .ToListAsync();

        ids.Should().OnlyContain(id => id != null
            && !id.SequenceEqual(other.BatchId));
        ids.Should().NotContain(id => id != null && id.SequenceEqual(defaultIssueId));
        ids.Should().NotContain(id => id != null && (id.SequenceEqual(otherDailyId) || id.SequenceEqual(otherVersionId)));
    }

    [Fact]
    public async Task Global_scope_excludes_default_inventory_audit_with_same_business_area()
    {
        await using var context = CreateContext();
        var graph = SeedGraph(context);
        var defaultIssueId = GuidHelper.NewId();
        var defaultWhId = context.EnsureWarehouse().WarehouseId;
        var defaultActorId = context.EnsureUser().UserId;
        var defaultRequest = context.EnsureMaterialRequest(createdBy: defaultActorId);
        context.Inventoryissues.Add(new InventoryIssue
        {
            IssueId = defaultIssueId, IssueCode = "DEFAULT-ISSUE", IssueDate = new DateOnly(2026, 7, 20),
            WarehouseId = defaultWhId, MaterialRequestId = defaultRequest.RequestId, IssuedBy = defaultActorId, CreatedAt = DateTime.UtcNow
        });
        AddAudit(context, nameof(InventoryIssue), defaultIssueId, "Inventory", defaultActorId);
        await context.SaveChangesAsync();

        var ids = await new MrxAuditScopeQuery(context).Apply(context.Auditlogs.AsNoTracking(), null)
            .Select(audit => audit.EntityId)
            .ToListAsync();

        ids.Should().Contain(id => id != null && id.SequenceEqual(graph.IssueLineId));
        ids.Should().NotContain(id => id != null && id.SequenceEqual(defaultIssueId));
    }

    private static IpcManagementContext CreateContext() => SqliteRelationalTestDatabase.CreateSingleContext();

    private static Graph SeedGraph(IpcManagementContext context)
    {
        var batchId = GuidHelper.NewId();
        var lineId = GuidHelper.NewId();
        var dailyId = GuidHelper.NewId();
        var issueId = GuidHelper.NewId();
        var issueLineId = GuidHelper.NewId();
        var amendmentId = GuidHelper.NewId();
        var revisionId = GuidHelper.NewId();
        var planLineId = GuidHelper.NewId();
        var actorId = context.EnsureUser().UserId;
        var customer = context.EnsureCustomer();
        var ingredient = context.EnsureIngredient();
        var previousMenuVersion = context.EnsureMenuVersion(customerId: customer.CustomerId, createdBy: actorId);
        var menuVersion = context.EnsureMenuVersion(customerId: customer.CustomerId, createdBy: actorId);
        var importBatch = context.EnsureQuantityImportBatch(menuVersionId: menuVersion.MenuVersionId, importedBy: actorId);
        var schedule = context.EnsureMenuSchedule(customerId: customer.CustomerId, menuVersionId: menuVersion.MenuVersionId, serviceDate: new DateOnly(2026, 7, 20));
        var planLine = context.EnsureMealQuantityPlanLine(planLineId, customer.CustomerId, schedule.MenuScheduleId, menuVersion.MenuVersionId);
        var bom = context.EnsureDishBom(ingredientId: ingredient.IngredientId, unitId: ingredient.UnitId);
        var batch = new ReconciliationBatch
        {
            BatchId = batchId, MenuVersionId = menuVersion.MenuVersionId, QuantityImportBatchId = importBatch.ImportBatchId,
            Status = "IN_PROGRESS", Version = 1, CreatedBy = actorId, CreatedAt = DateTime.UtcNow
        };
        var line = new ReconciliationBatchLine
        {
            BatchLineId = lineId, BatchId = batchId, Batch = batch, IngredientId = ingredient.IngredientId,
            CanonicalUnitId = ingredient.UnitId, RequiredQuantity = 10m, FrozenTolerance = 0m,
            ToleranceSourceKind = "SYSTEM_DEFAULT", ToleranceSourceVersion = "1", Version = 1
        };
        var daily = new ReconciliationBatchDailyLine
        {
            DailyLineId = dailyId, BatchLineId = lineId, BatchId = batchId,
            IngredientId = line.IngredientId, CanonicalUnitId = line.CanonicalUnitId,
            ServiceDate = new DateOnly(2026, 7, 20), RequiredQuantity = 10m, Version = 1, BatchLine = line
        };
        batch.Lines.Add(line);
        line.DailyLines.Add(daily);
        var contributor = new ReconciliationBatchContributor
        {
            ContributorId = GuidHelper.NewId(), BatchLineId = lineId, DailyLineId = dailyId,
            MenuScheduleId = schedule.MenuScheduleId, MealQuantityPlanLineId = planLine.QuantityPlanLineId, DishBomId = bom.BomId, DishId = bom.DishId,
            SourceQuantity = 10m, BatchLine = line, DailyLine = daily
        };
        line.Contributors.Add(contributor);
        var amendment = new MenuAmendment
        {
            MenuAmendmentId = amendmentId, CustomerId = customer.CustomerId, WeekStartDate = new DateOnly(2026, 7, 20),
            OriginMode = SystemOperationEligibility.MaterialReconciliation,
            Status = "EXECUTED", Reason = "MRX", ImpactSnapshotJson = "{}", CreatedBy = actorId, CreatedAt = DateTime.UtcNow
        };
        var revision = new ReconciliationSourceRevision
        {
            SourceRevisionId = revisionId, MenuAmendmentId = amendmentId, BatchId = batchId,
            PreviousMenuVersionId = previousMenuVersion.MenuVersionId, AppliedMenuVersionId = batch.MenuVersionId,
            RevisionNumber = 1, Status = "APPLIED", Reason = "MRX", AppliedBy = actorId,
            AppliedAt = DateTime.UtcNow, AppliedByRole = "ADMIN", ApplyMode = "DIRECT"
        };
        var issue = new InventoryIssue
        {
            IssueId = issueId, IssueCode = $"MRX-{Guid.NewGuid():N}", IssueDate = daily.ServiceDate,
            WarehouseId = ingredient.WarehouseId, ReconciliationBatchId = batchId, IssuedBy = actorId, CreatedAt = DateTime.UtcNow
        };
        var issueLine = new InventoryIssueLine
        {
            IssueLineId = issueLineId, IssueId = issueId, Issue = issue, IngredientId = line.IngredientId,
            UnitId = line.CanonicalUnitId, RequestedQty = 10m, IssuedQty = 10m,
            ReconciliationBatchLineId = lineId, ReconciliationBatchDailyLineId = dailyId,
            ReconciliationServiceDate = daily.ServiceDate
        };
        issue.Inventoryissuelines.Add(issueLine);
        var disposition = new ReconciliationDailyDisposition
        {
            DispositionId = GuidHelper.NewId(), DailyLineId = dailyId, Category = "ACCEPTED_VARIANCE",
            Reason = "MRX", Version = 1, DisposedBy = actorId, DisposedAt = DateTime.UtcNow, DailyLine = daily
        };
        context.AddRange(batch, line, daily, contributor, amendment, revision, issue, issueLine, disposition);
        AddAudit(context, nameof(ReconciliationBatch), batchId, "Reconciliation", actorId);
        AddAudit(context, nameof(ReconciliationBatchDailyLine), dailyId, "Reconciliation", actorId);
        AddAudit(context, nameof(InventoryIssueLine), issueLineId, "Inventory", actorId);
        AddAudit(context, nameof(MenuAmendment), amendmentId, "Reconciliation", actorId);
        AddAudit(context, nameof(ReconciliationSourceRevision), revisionId, "Reconciliation", actorId);
        AddAudit(context, nameof(ReconciliationDailyDisposition), disposition.DispositionId, "RECONCILIATION", actorId);
        AddAudit(context, nameof(MealQuantityPlanLine), planLineId, "Reconciliation", actorId);
        return new Graph(batchId, issueLineId);
    }

    private static void AddAudit(IpcManagementContext context, string entityName, byte[] entityId, string area, byte[]? changedBy = null) =>
        context.Auditlogs.Add(new AuditLog
        {
            AuditId = GuidHelper.NewId(), ChangedAt = DateTime.UtcNow, ChangedBy = changedBy ?? context.EnsureUser().UserId,
            BusinessArea = area, EntityName = entityName, EntityId = entityId, FieldName = "Test"
        });

    private sealed record Graph(byte[] BatchId, byte[] IssueLineId);
}
