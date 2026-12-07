using IPCManagement.Api.Data;
using IPCManagement.Api.Data.Repositories;
using IPCManagement.Api.Data.Transactions;
using IPCManagement.Api.Features.Inventory.Contracts;
using IPCManagement.Api.Features.Inventory.Services;
using IPCManagement.Api.Features.Inventory.Validators;
using IPCManagement.Api.Features.Reconciliation.Contracts;
using IPCManagement.Api.Features.Reconciliation.Services;
using IPCManagement.Api.Features.SystemOperation.Services;
using IPCManagement.Api.Exceptions;
using IPCManagement.Api.Helpers;
using IPCManagement.Api.Models.Entities;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using NSubstitute;

namespace IPCManagement.Api.Tests;

public sealed partial class ReconciliationWarehouseIssueApplicationPathTests
{
    [Fact]
    public async Task Frozen_batch_transfers_then_logical_issue_projects_exact_quantity_without_stock_mutation()
    {
        await using var context = CreateContext();
        var actorId = Guid.NewGuid().ToString();
        var actor = GuidHelper.ParseGuidString(actorId)!;
        var batchId = GuidHelper.NewId();
        var lineId = GuidHelper.NewId();
        var dailyLineId = GuidHelper.NewId();
        var serviceDate = ServiceCalendar.StartOfWeek(ServiceCalendar.Today());
        var ingredientId = GuidHelper.NewId();
        var unitId = GuidHelper.NewId();
        var warehouseId = GuidHelper.NewId();
        var unit = new Unit { UnitId = unitId, UnitCode = "KG", UnitName = "kg", BaseUnitCode = "KG", ConvertRateToBase = 1 };
        var warehouseEntity = new Warehouse { WarehouseId = warehouseId, WarehouseCode = "WH", WarehouseName = "Kho", WarehouseType = "KHAC", IsOperationalActive = true };
        var ingredient = new Ingredient { IngredientId = ingredientId, IngredientCode = "ING-01", IngredientName = "Nguyên liệu", UnitId = unitId, WarehouseId = warehouseId, Unit = unit, Warehouse = warehouseEntity, IsActive = true };
        context.Units.Add(unit);
        context.Warehouses.Add(warehouseEntity);
        context.Ingredients.Add(ingredient);
        context.Currentstocks.Add(new CurrentStock { WarehouseId = warehouseId, IngredientId = ingredientId, UnitId = unitId, CurrentQty = 20 });
        var sourceLine = new ReconciliationBatchLine
        {
            BatchLineId = lineId, BatchId = batchId, IngredientId = ingredientId, CanonicalUnitId = unitId,
            RequiredQuantity = 7.5m, FrozenTolerance = 0.1m, ToleranceSourceKind = "SYSTEM_DEFAULT",
            ToleranceSourceVersion = "1", Version = 1, Ingredient = ingredient, CanonicalUnit = unit,
            DailyLines =
            [
                new ReconciliationBatchDailyLine
                {
                    DailyLineId = dailyLineId, BatchLineId = lineId, BatchId = batchId,
                    IngredientId = ingredientId, CanonicalUnitId = unitId, ServiceDate = serviceDate,
                    RequiredQuantity = 7.5m, Version = 1
                }
            ]
        };
        var (mv, ib) = Infrastructure.RelationalTestSeedExtensions.EnsureReconciliationBatchParents(context, actor, serviceDate);
        context.Reconciliationbatches.Add(new ReconciliationBatch
        {
            BatchId = batchId,
            MenuVersionId = mv.MenuVersionId,
            QuantityImportBatchId = ib.ImportBatchId,
            Status = "READY",
            Version = 2,
            CreatedBy = actor,
            CreatedAt = DateTime.UtcNow,
            Lines = [sourceLine]
        });
        await context.SaveChangesAsync();
        var requestContext = new SystemOperationRequestContext
        {
            Mode = SystemOperationEligibility.MaterialReconciliation,
            OperationKey = "reconciliationbatches.transfer",
            ExpectedModeVersion = 1
        };
        var batches = new ReconciliationBatchService(context, new ImmediateTransactionRunner(), requestContext);

        var transfer = await batches.TransferToWarehouseAsync(
            GuidHelper.ToGuidString(batchId),
            new TransferReconciliationBatchRequest(2),
            actorId);

        Assert.Equal("TRANSFERRED", transfer.Status);
        Assert.Equal(3, transfer.SourceVersion);
        var transferredLine = Assert.Single(transfer.Lines);
        Assert.Equal(GuidHelper.ToGuidString(lineId), transferredLine.BatchLineId);
        Assert.Equal(7.5m, transferredLine.RequiredQuantity);
        Assert.Empty(context.Inventoryissues);
        Assert.Empty(context.Stockmovements);

        var repository = Substitute.For<IInventoryIssueRepository>();
        repository.When(item => item.Add(Arg.Any<InventoryIssue>()))
            .Do(call => context.Inventoryissues.Add(call.Arg<InventoryIssue>()));
        var unitOfWork = Substitute.For<IUnitOfWork>();
        unitOfWork.SaveChangesAsync().Returns(_ => context.SaveChangesAsync());
        var ledger = Substitute.For<IStockLedgerService>();
        var warehouse = Substitute.For<IOperationalWarehouseResolver>();
        warehouse.ResolveAsync(Arg.Any<CancellationToken>()).Returns(warehouseId);
        var issueRequestContext = new SystemOperationRequestContext
        {
            Mode = SystemOperationEligibility.MaterialReconciliation,
            OperationKey = "inventoryissues.create",
            ExpectedModeVersion = 1,
            Disposition = OperationDisposition.Retained
        };
        var issues = new InventoryIssueService(repository, unitOfWork, ledger, new ImmediateTransactionRunner(), warehouse, new MaterialRequestCompletionTransitionService(context), context, issueRequestContext);
        if (!context.Currentstocks.Local.Any())
            context.Currentstocks.Add(new CurrentStock { WarehouseId = warehouseId, IngredientId = ingredientId, UnitId = unitId, CurrentQty = 20, Ingredient = ingredient, Unit = unit, Warehouse = warehouseEntity });
        Assert.Equal(20m, Assert.Single(context.Currentstocks.Local).CurrentQty);

        var created = await issues.CreateAsync(new CreateInventoryIssueRequest
        {
            CommandId = "phase30-tracer",
            ExpectedVersion = 3,
            IssueDate = serviceDate,
            ReconciliationBatchId = GuidHelper.ToGuidString(batchId),
            Lines =
            [
                new CreateInventoryIssueLineRequest
                {
                    ReconciliationBatchLineId = GuidHelper.ToGuidString(lineId),
                    ReconciliationBatchDailyLineId = GuidHelper.ToGuidString(dailyLineId),
                    IngredientId = GuidHelper.ToGuidString(ingredientId),
                    UnitId = GuidHelper.ToGuidString(unitId),
                    RequestedQty = 7.5m,
                    IssuedQty = 7.5m
                }
            ]
        }, actorId);

        Assert.NotNull(created);
        var issuedBatch = Assert.Single(context.Reconciliationbatches.Local);
        Assert.Equal("IN_PROGRESS", issuedBatch.Status);
        Assert.Equal(4, issuedBatch.Version);
        await ledger.DidNotReceiveWithAnyArgs().RemoveStockWithCheckAsync(
            default!, default!, default!, default, default!, default!, default!, default!, default!, default!);

        var storedIssueLine = Assert.Single(context.Inventoryissuelines.Local);
        Assert.True(storedIssueLine.ReconciliationBatchLineId!.SequenceEqual(lineId));
        var comparison = ReconciliationComparisonService.Map(sourceLine, [], null, storedIssueLine.IssuedQty);
        Assert.Equal(7.5m, comparison.IssuedQuantity);
        Assert.Equal(0m, comparison.IssuedRequiredDifference);
        Assert.Equal("MATCHED", comparison.Status);
    }

    [Fact]
    public async Task Reconciliation_issue_rejects_new_sunday_write_even_with_frozen_lineage_and_zero_effects()
    {
        await using var context = CreateContext();
        var fixture = await CreateReconciliationIssueFixtureAsync(context);
        var sunday = ServiceCalendar.StartOfWeek(fixture.Request.IssueDate).AddDays(6);
        var source = Assert.Single(context.Reconciliationbatchdailylines.Local);
        var history = new ReconciliationBatchDailyLine
        {
            DailyLineId = GuidHelper.NewId(), BatchLineId = source.BatchLineId, BatchId = source.BatchId,
            IngredientId = source.IngredientId, CanonicalUnitId = source.CanonicalUnitId,
            ServiceDate = sunday, RequiredQuantity = source.RequiredQuantity, Version = 1
        };
        context.Reconciliationbatchdailylines.Add(history);
        Assert.Single(context.Reconciliationbatchlines.Local).RequiredQuantity += history.RequiredQuantity;
        fixture.Request.IssueDate = sunday;
        fixture.Request.Lines[0].ReconciliationBatchDailyLineId = GuidHelper.ToGuidString(history.DailyLineId);
        await context.SaveChangesAsync();
        var before = CaptureEffects(context);
        var error = await Assert.ThrowsAsync<BusinessRuleException>(() => fixture.Service.CreateAsync(fixture.Request, fixture.ActorId));
        Assert.Contains("Thứ Hai đến Thứ Bảy", error.Message);
        Assert.Equal(before, CaptureEffects(context));
        Assert.Equal(sunday, Assert.Single(context.Reconciliationbatchdailylines.Local, line => line.ServiceDate == sunday).ServiceDate);
    }

    [Fact]
    public async Task Reconciliation_issue_rejects_stale_batch_version_with_atomic_zero_effects()
    {
        await using var context = CreateContext();
        var fixture = await CreateReconciliationIssueFixtureAsync(context);
        fixture.Request.ExpectedVersion--;
        var before = CaptureEffects(context);

        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => fixture.Service.CreateAsync(fixture.Request, fixture.ActorId));

        Assert.Equal(before, CaptureEffects(context));
    }

    [Fact]
    public async Task Reconciliation_issue_rejects_wrong_operation_mode_with_atomic_zero_effects()
    {
        await using var context = CreateContext();
        var fixture = await CreateReconciliationIssueFixtureAsync(context);
        fixture.RequestContext.Mode = SystemOperationEligibility.Default;
        var before = CaptureEffects(context);

        var error = await Assert.ThrowsAsync<BusinessRuleException>(() => fixture.Service.CreateAsync(fixture.Request, fixture.ActorId));

        Assert.Contains("chế độ đối chiếu", error.Message);
        Assert.Equal(before, CaptureEffects(context));
    }

    [Fact]
    public async Task Independent_initial_issues_for_two_dates_keep_exact_daily_lineage()
    {
        await using var context = CreateContext();
        var fixture = await CreateReconciliationIssueFixtureAsync(context);
        var weekly = Assert.Single(context.Reconciliationbatchlines.Local);
        var tuesday = new ReconciliationBatchDailyLine
        {
            DailyLineId = GuidHelper.NewId(), BatchLineId = weekly.BatchLineId, BatchId = weekly.BatchId,
            IngredientId = weekly.IngredientId, CanonicalUnitId = weekly.CanonicalUnitId,
            ServiceDate = fixture.Request.IssueDate.AddDays(1), RequiredQuantity = 1m, Version = 1, BatchLine = weekly
        };
        weekly.RequiredQuantity = 3m;
        weekly.DailyLines.Add(tuesday);
        await context.SaveChangesAsync();

        await fixture.Service.CreateAsync(fixture.Request, fixture.ActorId);
        var tuesdayRequest = CloneRequest(fixture.Request);
        tuesdayRequest.CommandId = $"tuesday-{Guid.NewGuid():N}";
        tuesdayRequest.ExpectedVersion = 4;
        tuesdayRequest.IssueDate = tuesday.ServiceDate;
        tuesdayRequest.Lines[0].ReconciliationBatchDailyLineId = GuidHelper.ToGuidString(tuesday.DailyLineId);
        tuesdayRequest.Lines[0].RequestedQty = 1m;
        tuesdayRequest.Lines[0].IssuedQty = 1m;

        await fixture.Service.CreateAsync(tuesdayRequest, fixture.ActorId);

        Assert.Equal(2, context.Inventoryissues.Local.Count);
        Assert.Contains(context.Inventoryissuelines.Local, line =>
            line.ReconciliationServiceDate == fixture.Request.IssueDate && line.IssuedQty == 2m);
        Assert.Contains(context.Inventoryissuelines.Local, line =>
            line.ReconciliationServiceDate == tuesday.ServiceDate
            && line.ReconciliationBatchDailyLineId!.SequenceEqual(tuesday.DailyLineId)
            && line.IssuedQty == 1m);
        Assert.Equal(5, Assert.Single(context.Reconciliationbatches.Local).Version);
    }

    [Fact]
    public async Task Reconciliation_issue_rejects_date_outside_frozen_daily_lineage_with_atomic_zero_effects()
    {
        await using var context = CreateContext();
        var fixture = await CreateReconciliationIssueFixtureAsync(context);
        fixture.Request.IssueDate = fixture.Request.IssueDate.AddDays(7);
        var before = CaptureEffects(context);

        var error = await Assert.ThrowsAsync<BusinessRuleException>(() => fixture.Service.CreateAsync(fixture.Request, fixture.ActorId));

        Assert.Contains("không thuộc nguồn định lượng theo ngày", error.Message);
        Assert.Equal(before, CaptureEffects(context));
    }

    [Fact]
    public async Task Reconciliation_issue_rejects_mixed_date_lines_with_atomic_zero_effects()
    {
        await using var context = CreateContext();
        var fixture = await CreateReconciliationIssueFixtureAsync(context);
        var weekly = Assert.Single(context.Reconciliationbatchlines.Local);
        var secondDaily = new ReconciliationBatchDailyLine
        {
            DailyLineId = GuidHelper.NewId(), BatchLineId = weekly.BatchLineId, BatchId = weekly.BatchId,
            IngredientId = weekly.IngredientId, CanonicalUnitId = weekly.CanonicalUnitId,
            ServiceDate = fixture.Request.IssueDate.AddDays(1), RequiredQuantity = 1m, Version = 1, BatchLine = weekly
        };
        weekly.DailyLines.Add(secondDaily);
        await context.SaveChangesAsync();
        fixture.Request.Lines.Add(new CreateInventoryIssueLineRequest
        {
            ReconciliationBatchLineId = GuidHelper.ToGuidString(weekly.BatchLineId),
            ReconciliationBatchDailyLineId = GuidHelper.ToGuidString(secondDaily.DailyLineId),
            IngredientId = GuidHelper.ToGuidString(weekly.IngredientId), UnitId = GuidHelper.ToGuidString(weekly.CanonicalUnitId),
            RequestedQty = 1m, IssuedQty = 1m
        });
        var before = CaptureEffects(context);

        var error = await Assert.ThrowsAsync<BusinessRuleException>(() => fixture.Service.CreateAsync(fixture.Request, fixture.ActorId));

        Assert.Contains("không thuộc ngày đã chọn", error.Message);
        Assert.Equal(before, CaptureEffects(context));
    }

    [Fact]
    public async Task Reconciliation_issue_rejects_duplicate_daily_line_with_atomic_zero_effects()
    {
        await using var context = CreateContext();
        var fixture = await CreateReconciliationIssueFixtureAsync(context);
        var original = fixture.Request.Lines[0];
        fixture.Request.Lines.Add(new CreateInventoryIssueLineRequest
        {
            ReconciliationBatchLineId = original.ReconciliationBatchLineId,
            ReconciliationBatchDailyLineId = original.ReconciliationBatchDailyLineId,
            IngredientId = original.IngredientId, UnitId = original.UnitId,
            RequestedQty = original.RequestedQty, IssuedQty = original.IssuedQty
        });
        var before = CaptureEffects(context);

        var error = await Assert.ThrowsAsync<BusinessRuleException>(() => fixture.Service.CreateAsync(fixture.Request, fixture.ActorId));

        Assert.Contains("không thể xuất lặp", error.Message);
        Assert.Equal(before, CaptureEffects(context));
    }

    [Fact]
    public async Task Legacy_batch_without_daily_lineage_remains_readable_but_issue_is_blocked()
    {
        await using var context = CreateContext();
        var fixture = await CreateReconciliationIssueFixtureAsync(context);
        context.Reconciliationbatchdailylines.RemoveRange(context.Reconciliationbatchdailylines);
        await context.SaveChangesAsync();
        var batch = await context.Reconciliationbatches.AsNoTracking().SingleAsync();
        Assert.Equal("TRANSFERRED", batch.Status);
        var before = CaptureEffects(context);

        var error = await Assert.ThrowsAsync<BusinessRuleException>(() => fixture.Service.CreateAsync(fixture.Request, fixture.ActorId));

        Assert.Contains("LEGACY_DAILY_LINEAGE_MISSING", error.Message);
        Assert.Equal(before, CaptureEffects(context));
    }

    [Fact]
    public async Task Reconciliation_issue_persists_manual_under_issue_and_projects_required_variance()
    {
        await using var context = CreateContext();
        var fixture = await CreateReconciliationIssueFixtureAsync(context);
        fixture.Request.Lines[0].IssuedQty = 1.5m;

        var result = await fixture.Service.CreateAsync(fixture.Request, fixture.ActorId);

        Assert.Empty(result!.Provisions);
        var stored = Assert.Single(context.Inventoryissuelines.Local);
        Assert.Equal(2m, stored.RequestedQty);
        Assert.Equal(1.5m, stored.IssuedQty);
        await fixture.Ledger.DidNotReceiveWithAnyArgs().RemoveStockWithCheckAsync(
            default!, default!, default!, default, default!, default!, default!, default!, default!, default!);
        var source = Assert.Single(context.Reconciliationbatchlines.Local);
        var comparison = ReconciliationComparisonService.Map(source, [], null, stored.IssuedQty);
        Assert.Equal(-0.5m, comparison.IssuedRequiredDifference);
        Assert.Contains("ISSUED_REQUIRED", comparison.Triggers);
        Assert.Equal("NEEDS_REVIEW", comparison.Status);
        await fixture.Ledger.DidNotReceiveWithAnyArgs().AddStockAsync(
            default!, default!, default!, default, default!, default!, default!, default!, default!, default!);
    }

    [Fact]
    public async Task Pending_positive_source_delta_resolves_only_with_exact_supplemental_issue_transaction()
    {
        await using var context = CreateContext();
        var fixture = await CreateReconciliationIssueFixtureAsync(context);
        await fixture.Service.CreateAsync(fixture.Request, fixture.ActorId);
        var batch = await context.Reconciliationbatches.SingleAsync();
        var daily = await context.Reconciliationbatchdailylines.SingleAsync();
        var deltaId = GuidHelper.NewId();
        var appliedMv = Infrastructure.RelationalTestSeedExtensions.EnsureMenuVersion(context, createdBy: fixture.Actor, weekStartDate: daily.ServiceDate);
        var amendment = new MenuAmendment { MenuAmendmentId = GuidHelper.NewId(), CustomerId = appliedMv.CustomerId, WeekStartDate = daily.ServiceDate, OriginMode = "MATERIAL_RECONCILIATION", Reason = "Tăng định lượng", Status = "EXECUTED", ImpactSnapshotJson = "{}", CreatedBy = fixture.Actor, CreatedAt = DateTime.UtcNow };
        context.Menuamendments.Add(amendment);
        context.Reconciliationsourcerevisions.Add(new ReconciliationSourceRevision
        {
            SourceRevisionId = GuidHelper.NewId(), MenuAmendmentId = amendment.MenuAmendmentId, BatchId = batch.BatchId,
            PreviousMenuVersionId = batch.MenuVersionId, AppliedMenuVersionId = appliedMv.MenuVersionId, RevisionNumber = 1,
            Status = "APPLIED", Reason = "Tăng định lượng", AppliedBy = fixture.Actor, AppliedAt = DateTime.UtcNow,
            Deltas = [new ReconciliationSourceDelta
            {
                SourceDeltaId = deltaId, BatchId = batch.BatchId, DailyLineId = daily.DailyLineId, ServiceDate = daily.ServiceDate,
                IngredientId = daily.IngredientId, CanonicalUnitId = daily.CanonicalUnitId,
                PreviousRequiredQuantity = 2m, NewRequiredQuantity = 2.5m, DeltaQuantity = 0.5m,
                WorkKind = "SUPPLEMENTAL_ISSUE", Status = "PENDING", Version = 1, CreatedAt = DateTime.UtcNow
            }]
        });
        await context.SaveChangesAsync();
        fixture.Request.CommandId = "resolve-delta-" + Guid.NewGuid().ToString("N");
        fixture.Request.ExpectedVersion = batch.Version;
        fixture.Request.IsSupplemental = true;
        fixture.Request.ReconciliationSourceDeltaId = GuidHelper.ToGuidString(deltaId);
        fixture.Request.ExpectedSourceDeltaVersion = 1;
        fixture.Request.Lines[0].RequestedQty = 0.5m;
        fixture.Request.Lines[0].IssuedQty = 0.5m;
        fixture.Request.Lines[0].VarianceReason = "Xuất bổ sung theo thay đổi nguồn";

        var result = await fixture.Service.CreateAsync(fixture.Request, fixture.ActorId);

        context.ChangeTracker.Clear();
        var resolved = await context.Reconciliationsourcedeltas.SingleAsync();
        Assert.Equal("RESOLVED", resolved.Status);
        Assert.Equal(2, resolved.Version);
        Assert.Equal(nameof(InventoryIssue), resolved.ResolutionEntity);
        Assert.True(resolved.ResolutionId!.SequenceEqual(GuidHelper.ParseGuidString(result!.IssueId)!));
        Assert.True(resolved.ResolvedBy!.SequenceEqual(fixture.Actor));
        Assert.Equal(fixture.Request.CommandId, resolved.ResolutionCommandId);
    }

    [Fact]
    public async Task Supplemental_issue_adds_a_new_transaction_for_an_existing_frozen_line()
    {
        var commands = new List<string>();
        await using var connection = new SqliteConnection("Data Source=:memory:;Foreign Keys=False");
        await connection.OpenAsync();
        await using var context = new RelationalIssueContext(new DbContextOptionsBuilder<IpcManagementContext>()
            .UseSqlite(connection).LogTo(commands.Add, [Microsoft.EntityFrameworkCore.Diagnostics.RelationalEventId.CommandExecuted]).Options);
        await context.Database.EnsureCreatedAsync();
        var fixture = await CreateReconciliationIssueFixtureAsync(context);
        await fixture.Service.CreateAsync(fixture.Request, fixture.ActorId);
        var frozenLine = Assert.Single(context.Reconciliationbatchlines.Local);
        context.Reconciliationdispositions.Add(new ReconciliationDisposition
        {
            DispositionId = GuidHelper.NewId(), BatchLineId = frozenLine.BatchLineId,
            Category = "ACCEPTED_VARIANCE", Reason = "Kết luận trước khi xuất thêm", Version = 1,
            DisposedBy = GuidHelper.ParseGuidString(fixture.ActorId)!, DisposedAt = DateTime.UtcNow
        });
        context.Reconciliationdailydispositions.Add(new ReconciliationDailyDisposition
        {
            DispositionId = GuidHelper.NewId(), DailyLineId = GuidHelper.ParseGuidString(fixture.Request.Lines[0].ReconciliationBatchDailyLineId!)!,
            Category = "ACCEPTED_VARIANCE", Reason = "Kết luận theo ngày trước khi xuất thêm", Version = 1,
            DisposedBy = GuidHelper.ParseGuidString(fixture.ActorId)!, DisposedAt = DateTime.UtcNow
        });
        await context.SaveChangesAsync();

        fixture.Request.CommandId = "supplemental-" + Guid.NewGuid();
        fixture.Request.ExpectedVersion = 4;
        fixture.Request.IsSupplemental = true;
        fixture.Request.Lines[0].RequestedQty = 0.4m;
        fixture.Request.Lines[0].IssuedQty = 0.4m;
        fixture.Request.Lines[0].VarianceReason = "Bếp đề nghị bổ sung cho ca trưa";
        commands.Clear();
        await fixture.Service.CreateAsync(fixture.Request, fixture.ActorId);

        Assert.Equal(2, context.Inventoryissues.Local.Count);
        Assert.Equal(2, context.Inventoryissuelines.Local.Count);
        var frozenLineId = GuidHelper.ParseGuidString(fixture.Request.Lines[0].ReconciliationBatchLineId!)!;
        Assert.All(context.Inventoryissuelines.Local, line => Assert.True(line.ReconciliationBatchLineId!.SequenceEqual(frozenLineId)));
        Assert.Equal(2.4m, context.Inventoryissuelines.Local.Sum(line => line.IssuedQty));
        Assert.Contains(context.Auditlogs.Local, audit => audit.Reason == "Bếp đề nghị bổ sung cho ca trưa");
        var retainedWeekly = Assert.Single(context.Reconciliationdispositions);
        Assert.NotNull(retainedWeekly.InvalidatedAt);
        Assert.Equal(GuidHelper.ParseGuidString(fixture.ActorId), retainedWeekly.InvalidatedBy);
        Assert.Contains("Supplemental inventory issue", retainedWeekly.InvalidationReason);
        var retainedDaily = Assert.Single(context.Reconciliationdailydispositions);
        Assert.NotNull(retainedDaily.InvalidatedAt);
        Assert.Equal(GuidHelper.ParseGuidString(fixture.ActorId), retainedDaily.InvalidatedBy);
        Assert.Contains("Supplemental inventory issue", retainedDaily.InvalidationReason);
        Assert.Contains(context.Auditlogs.Local, audit => audit.EntityName == nameof(ReconciliationDisposition) && audit.NewValue == "INVALIDATED");
        Assert.Contains(context.Auditlogs.Local, audit => audit.EntityName == nameof(ReconciliationDailyDisposition) && audit.NewValue == "INVALIDATED");
        Assert.Equal(5, Assert.Single(context.Reconciliationbatches.Local).Version);
        var transitions = await context.Lifecycletransitions.AsNoTracking().OrderBy(item => item.AggregateSequence).ToListAsync();
        Assert.Equal(2, transitions.Count);
        Assert.Equal(2, transitions.Select(item => item.AggregateSequence).Distinct().Count());
        Assert.Contains(transitions, item => item.ToState == "SUPPLEMENTAL_ISSUED");
        foreach (var table in new[] { "reconciliationdispositions", "reconciliationdailydispositions" })
        {
            var select = commands.First(command => command.Contains("SELECT") && command.Contains($"FROM \"{table}\""));
            Assert.Contains("WHERE", select);
            Assert.Contains("IS NULL", select);
            Assert.Contains(" IN ", select);
        }
    }

    [Fact]
    public async Task Supplemental_issue_requires_a_reason()
    {
        await using var context = CreateContext();
        var fixture = await CreateReconciliationIssueFixtureAsync(context);
        await fixture.Service.CreateAsync(fixture.Request, fixture.ActorId);
        fixture.Request.CommandId = "supplemental-" + Guid.NewGuid();
        fixture.Request.ExpectedVersion = 4;
        fixture.Request.IsSupplemental = true;
        fixture.Request.Lines[0].RequestedQty = 0.4m;
        fixture.Request.Lines[0].IssuedQty = 0.4m;
        fixture.Request.Lines[0].VarianceReason = null;

        var error = await Assert.ThrowsAsync<BusinessRuleException>(() => fixture.Service.CreateAsync(fixture.Request, fixture.ActorId));
        Assert.Contains("lý do xuất thêm", error.Message);
    }

    [Fact]
    public async Task Reconciliation_issue_rejects_manual_quantity_above_required_without_reason()
    {
        await using var context = CreateContext();
        var fixture = await CreateReconciliationIssueFixtureAsync(context);
        fixture.Request.Lines[0].IssuedQty = 2.1m;
        var before = CaptureEffects(context);

        var error = await Assert.ThrowsAsync<BusinessRuleException>(() => fixture.Service.CreateAsync(fixture.Request, fixture.ActorId));

        Assert.Contains("lý do", error.Message);
        Assert.Equal(before, CaptureEffects(context));
        Assert.Equal("TRANSFERRED", Assert.Single(context.Reconciliationbatches.Local).Status);
        await fixture.Ledger.DidNotReceiveWithAnyArgs().RemoveStockWithCheckAsync(default!, default!, default!, default, default!, default!, default!, default!, default!, default!);
    }

    [Fact]
    public async Task Reconciliation_issue_rejects_tampered_requested_quantity_with_atomic_zero_effects()
    {
        await using var context = CreateContext();
        var fixture = await CreateReconciliationIssueFixtureAsync(context);
        fixture.Request.Lines[0].RequestedQty = 1.9m;
        fixture.Request.Lines[0].IssuedQty = 1.5m;
        var before = CaptureEffects(context);

        await Assert.ThrowsAsync<BusinessRuleException>(() => fixture.Service.CreateAsync(fixture.Request, fixture.ActorId));

        Assert.Equal(before, CaptureEffects(context));
        await fixture.Ledger.DidNotReceiveWithAnyArgs().RemoveStockWithCheckAsync(default!, default!, default!, default, default!, default!, default!, default!, default!, default!);
    }

    [Fact]
    public async Task Reconciliation_issue_records_quantities_without_provision_or_physical_issue()
    {
        await using var context = CreateContext();
        var fixture = await CreateReconciliationIssueFixtureAsync(context);
        Assert.Single(context.Currentstocks.Local).CurrentQty = 1m;
        await context.SaveChangesAsync();
        var batch = Assert.Single(context.Reconciliationbatches.Local);

        var result = await fixture.Service.CreateAsync(fixture.Request, fixture.ActorId);

        Assert.NotNull(result);
        Assert.Single(context.Inventoryissues.Local);
        Assert.Single(context.Inventoryissuelines.Local);
        Assert.Equal("IN_PROGRESS", batch.Status);
        Assert.Equal(4, batch.Version);
        Assert.Empty(result.Provisions);
        Assert.Equal(1m, Assert.Single(context.Currentstocks.Local).CurrentQty);
        await fixture.Ledger.DidNotReceiveWithAnyArgs().AddStockAsync(
            default!, default!, default!, default, default!, default!, default!, default!, default!, default!);
        await fixture.Ledger.DidNotReceiveWithAnyArgs().RemoveStockWithCheckAsync(
            default!, default!, default!, default, default!, default!, default!, default!, default!, default!);
    }

    [Fact]
    public async Task Two_distinct_customer_batches_accept_independent_manual_issues()
    {
        await using var context = CreateContext();
        var fixture = await CreateReconciliationIssueFixtureAsync(context);
        fixture.Request.Lines[0].IssuedQty = 1.5m;
        var secondBatchId = GuidHelper.NewId();
        var secondLineId = GuidHelper.NewId();
        var secondDailyLineId = GuidHelper.NewId();
        var (mv2, ib2) = Infrastructure.RelationalTestSeedExtensions.EnsureReconciliationBatchParents(context, fixture.Actor, fixture.Request.IssueDate);
        context.Reconciliationbatches.Add(new ReconciliationBatch
        {
            BatchId = secondBatchId, MenuVersionId = mv2.MenuVersionId, QuantityImportBatchId = ib2.ImportBatchId,
            Status = "TRANSFERRED", Version = 3, CreatedBy = fixture.Actor, CreatedAt = DateTime.UtcNow,
            Lines =
            [
                new ReconciliationBatchLine
                {
                    BatchLineId = secondLineId, IngredientId = fixture.IngredientId, CanonicalUnitId = fixture.UnitId,
                    RequiredQuantity = 2m, FrozenTolerance = 0.1m, ToleranceSourceKind = "SYSTEM_DEFAULT",
                    ToleranceSourceVersion = "1", Version = 1,
                    DailyLines =
                    [
                        new ReconciliationBatchDailyLine
                        {
                            DailyLineId = secondDailyLineId, BatchLineId = secondLineId, BatchId = secondBatchId,
                            IngredientId = fixture.IngredientId, CanonicalUnitId = fixture.UnitId,
                            ServiceDate = fixture.Request.IssueDate, RequiredQuantity = 2m, Version = 1
                        }
                    ]
                }
            ]
        });
        await context.SaveChangesAsync();

        await fixture.Service.CreateAsync(fixture.Request, fixture.ActorId);
        var secondRequest = CloneRequest(fixture.Request);
        secondRequest.CommandId = $"phase30-second-{Guid.NewGuid():N}";
        secondRequest.ReconciliationBatchId = GuidHelper.ToGuidString(secondBatchId);
        secondRequest.Lines[0].ReconciliationBatchLineId = GuidHelper.ToGuidString(secondLineId);
        secondRequest.Lines[0].ReconciliationBatchDailyLineId = GuidHelper.ToGuidString(secondDailyLineId);
        secondRequest.Lines[0].IssuedQty = 1.25m;
        await fixture.Service.CreateAsync(secondRequest, fixture.ActorId);

        Assert.Equal(2, context.Inventoryissues.Local.Count);
        Assert.Equal(2, context.Inventoryissuelines.Local.Count);
        Assert.Contains(context.Inventoryissuelines.Local, line => line.ReconciliationBatchLineId!.SequenceEqual(GuidHelper.ParseGuidString(fixture.Request.Lines[0].ReconciliationBatchLineId!)!) && line.IssuedQty == 1.5m);
        Assert.Contains(context.Inventoryissuelines.Local, line => line.ReconciliationBatchLineId!.SequenceEqual(secondLineId) && line.IssuedQty == 1.25m);
        Assert.All(context.Reconciliationbatches.Local, item => Assert.Equal("IN_PROGRESS", item.Status));
        await fixture.Ledger.DidNotReceiveWithAnyArgs().RemoveStockWithCheckAsync(
            default!, default!, default!, default, default!, default!, default!, default!, default!, default!);
    }

    [Fact]
    public async Task Multiple_partial_issues_sum_exact_linked_lines_and_subtract_only_received_source_linked_returns()
    {
        await using var context = CreateContext();
        var batchId = GuidHelper.NewId();
        var lineId = GuidHelper.NewId();
        var otherLineId = GuidHelper.NewId();
        var ingredientId = GuidHelper.NewId();
        var unitId = GuidHelper.NewId();
        var warehouseId = GuidHelper.NewId();
        var actor = GuidHelper.NewId();
        var unit = new Unit { UnitId = unitId, UnitCode = "KG", UnitName = "kg", BaseUnitCode = "KG", ConvertRateToBase = 1 };
        Infrastructure.RelationalTestSeedExtensions.EnsureUser(context, actor);
        var warehouse = new Warehouse { WarehouseId = warehouseId, WarehouseCode = "WH", WarehouseName = "Kho", WarehouseType = "KHAC", IsOperationalActive = true };
        var ingredient = new Ingredient { IngredientId = ingredientId, IngredientCode = "ING-01", IngredientName = "Nguyên liệu", UnitId = unitId, WarehouseId = warehouseId, Unit = unit, Warehouse = warehouse, IsActive = true };
        var otherIngredientId = GuidHelper.NewId();
        var otherIngredient = new Ingredient { IngredientId = otherIngredientId, IngredientCode = "ING-02", IngredientName = "Nguyên liệu 2", UnitId = unitId, WarehouseId = warehouseId, Unit = unit, Warehouse = warehouse, IsActive = true };
        var sourceLine = new ReconciliationBatchLine
        {
            BatchLineId = lineId, BatchId = batchId, IngredientId = ingredientId, CanonicalUnitId = unitId,
            RequiredQuantity = 10m, FrozenTolerance = 0.1m, ToleranceSourceKind = "SYSTEM_DEFAULT",
            ToleranceSourceVersion = "1", Version = 1, Ingredient = ingredient, CanonicalUnit = unit
        };
        var otherLine = new ReconciliationBatchLine
        {
            BatchLineId = otherLineId, BatchId = batchId, IngredientId = otherIngredientId, CanonicalUnitId = unitId,
            RequiredQuantity = 99m, FrozenTolerance = 0.1m, ToleranceSourceKind = "SYSTEM_DEFAULT",
            ToleranceSourceVersion = "1", Version = 1
        };
        var (mvP, ibP) = Infrastructure.RelationalTestSeedExtensions.EnsureReconciliationBatchParents(context, actor);
        var batch = new ReconciliationBatch
        {
            BatchId = batchId, MenuVersionId = mvP.MenuVersionId, QuantityImportBatchId = ibP.ImportBatchId,
            Status = "IN_PROGRESS", Version = 4, CreatedBy = actor, CreatedAt = DateTime.UtcNow,
            Lines = [sourceLine, otherLine]
        };
        var firstIssue = new InventoryIssue
        {
            IssueId = GuidHelper.NewId(), IssueCode = "ISS-PART-1", IssueDate = DateOnly.FromDateTime(DateTime.UtcNow),
            WarehouseId = warehouseId, ReconciliationBatchId = batchId, IssuedBy = actor, CreatedAt = DateTime.UtcNow
        };
        var firstLine = new InventoryIssueLine
        {
            IssueLineId = GuidHelper.NewId(), IssueId = firstIssue.IssueId, IngredientId = ingredientId, UnitId = unitId,
            RequestedQty = 10m, IssuedQty = 4m, ReconciliationBatchLineId = lineId, Issue = firstIssue
        };
        firstIssue.Inventoryissuelines.Add(firstLine);
        var secondIssue = new InventoryIssue
        {
            IssueId = GuidHelper.NewId(), IssueCode = "ISS-PART-2", IssueDate = DateOnly.FromDateTime(DateTime.UtcNow),
            WarehouseId = warehouseId, ReconciliationBatchId = batchId, IssuedBy = actor, CreatedAt = DateTime.UtcNow
        };
        secondIssue.Inventoryissuelines.Add(new InventoryIssueLine
        {
            IssueLineId = GuidHelper.NewId(), IssueId = secondIssue.IssueId, IngredientId = ingredientId, UnitId = unitId,
            RequestedQty = 10m, IssuedQty = 5m, ReconciliationBatchLineId = lineId, Issue = secondIssue
        });
        secondIssue.Inventoryissuelines.Add(new InventoryIssueLine
        {
            IssueLineId = GuidHelper.NewId(), IssueId = secondIssue.IssueId, IngredientId = ingredientId, UnitId = unitId,
            RequestedQty = 99m, IssuedQty = 99m, ReconciliationBatchLineId = otherLineId, Issue = secondIssue
        });
        var receivedReturn = new InventoryReturn
        {
            ReturnId = GuidHelper.NewId(), ReturnCode = "RET-RECEIVED", ReturnDate = DateOnly.FromDateTime(DateTime.UtcNow),
            ReturnType = "RETURN", WarehouseId = warehouseId, IssueId = firstIssue.IssueId, CreatedBy = actor,
            CreatedAt = DateTime.UtcNow, ReceivedBy = actor, ReceivedAt = DateTime.UtcNow, Issue = firstIssue, Warehouse = warehouse
        };
        receivedReturn.Inventoryreturnlines.Add(new InventoryReturnLine
        {
            ReturnLineId = GuidHelper.NewId(), ReturnId = receivedReturn.ReturnId, IngredientId = ingredientId, UnitId = unitId,
            SourceIssueLineId = firstLine.IssueLineId, Quantity = 1m, Return = receivedReturn, SourceIssueLine = firstLine,
            Ingredient = ingredient, Unit = unit
        });
        var pendingReturn = new InventoryReturn
        {
            ReturnId = GuidHelper.NewId(), ReturnCode = "RET-PENDING", ReturnDate = DateOnly.FromDateTime(DateTime.UtcNow),
            ReturnType = "RETURN", WarehouseId = warehouseId, IssueId = firstIssue.IssueId, CreatedBy = actor,
            CreatedAt = DateTime.UtcNow, Issue = firstIssue, Warehouse = warehouse
        };
        pendingReturn.Inventoryreturnlines.Add(new InventoryReturnLine
        {
            ReturnLineId = GuidHelper.NewId(), ReturnId = pendingReturn.ReturnId, IngredientId = ingredientId, UnitId = unitId,
            SourceIssueLineId = firstLine.IssueLineId, Quantity = 2m, Return = pendingReturn, SourceIssueLine = firstLine,
            Ingredient = ingredient, Unit = unit
        });
        context.AddRange(unit, warehouse, ingredient, otherIngredient, batch, sourceLine, firstIssue, secondIssue, receivedReturn, pendingReturn);
        await context.SaveChangesAsync();

        var issued = ReconciliationBatchService.ProjectNetIssuedQuantities(
            context.Inventoryissuelines.Local
                .Where(item => item.ReconciliationBatchLineId is not null)
                .Select(item => (item.IssueLineId, item.ReconciliationBatchLineId!, item.IssuedQty)),
            context.Inventoryreturnlines.Local
                .Where(item => item.SourceIssueLineId is not null && item.Return.ReceivedAt is not null)
                .Select(item => (item.SourceIssueLineId!, item.Quantity)));
        var comparison = ReconciliationComparisonService.Map(
            sourceLine, [], null, issued[Convert.ToHexString(lineId)]);

        Assert.Equal(8m, comparison.IssuedQuantity);
        Assert.Equal(-2m, comparison.IssuedRequiredDifference);
        Assert.Equal("NEEDS_REVIEW", comparison.Status);
    }

    [Theory]
    [InlineData("both-header")]
    [InlineData("neither-header")]
    [InlineData("both-line")]
    [InlineData("neither-line")]
    [InlineData("header-line-mismatch")]
    public async Task Public_issue_seam_rejects_structurally_invalid_source_families_with_atomic_zero_effects(string invalidCase)
    {
        await using var context = CreateContext();
        var fixture = await CreateReconciliationIssueFixtureAsync(context);
        var request = CloneRequest(fixture.Request);
        request.CommandId = $"invalid-{invalidCase}";
        var materialRequestId = Guid.NewGuid().ToString();
        var materialRequestLineId = Guid.NewGuid().ToString();

        if (invalidCase == "both-header") request.MaterialRequestId = materialRequestId;
        if (invalidCase == "neither-header") request.ReconciliationBatchId = null;
        if (invalidCase == "both-line") request.Lines[0].MaterialRequestLineId = materialRequestLineId;
        if (invalidCase == "neither-line") request.Lines[0].ReconciliationBatchLineId = null;
        if (invalidCase == "header-line-mismatch")
        {
            request.MaterialRequestId = materialRequestId;
            request.ReconciliationBatchId = null;
        }

        var before = CaptureEffects(context);

        await Assert.ThrowsAnyAsync<ArgumentException>(() => fixture.Service.CreateAsync(request, fixture.ActorId));

        Assert.Equal(before, CaptureEffects(context));
        await fixture.Ledger.DidNotReceiveWithAnyArgs().RemoveStockWithCheckAsync(default!, default!, default!, default, default!, default!, default!, default!, default!, default!);
    }

    [Fact]
    public async Task Default_issue_rejects_material_request_line_from_another_request_with_atomic_zero_effects()
    {
        await using var context = CreateContext();
        var fixture = await CreateDefaultIssueFixtureAsync(context);
        var before = CaptureEffects(context);

        await Assert.ThrowsAsync<BusinessRuleException>(() => fixture.Service.CreateAsync(fixture.Request, fixture.ActorId));

        Assert.Equal(before, CaptureEffects(context));
        await fixture.Ledger.DidNotReceiveWithAnyArgs().RemoveStockWithCheckAsync(default!, default!, default!, default, default!, default!, default!, default!, default!, default!);
    }

    [Fact]
    public void Ef_model_enforces_every_expressible_issue_source_family_boundary()
    {
        using var context = CreateContext();
        var model = context.GetService<IDesignTimeModel>().Model;
        var issue = model.FindEntityType(typeof(InventoryIssue))!;
        var line = model.FindEntityType(typeof(InventoryIssueLine))!;
        var issueCheck = Assert.Single(issue.GetCheckConstraints(), item => item.Name == "ckInventoryIssuesSourceFamily");
        var lineCheck = Assert.Single(line.GetCheckConstraints(), item => item.Name == "ckInventoryIssueLinesSourceFamily");

        Assert.Contains("materialRequestId` IS NOT NULL", issueCheck.Sql, StringComparison.Ordinal);
        Assert.Contains("reconciliationBatchId` IS NOT NULL", issueCheck.Sql, StringComparison.Ordinal);
        Assert.Contains("materialRequestLineId` IS NOT NULL", lineCheck.Sql, StringComparison.Ordinal);
        Assert.Contains("reconciliationBatchLineId` IS NOT NULL", lineCheck.Sql, StringComparison.Ordinal);
        Assert.Contains("materialRequestLineId` IS NULL AND `reconciliationBatchLineId` IS NULL", lineCheck.Sql, StringComparison.Ordinal);
        Assert.False(line.GetIndexes().Single(index => index.Name == "ixInventoryIssueLinesReconciliationBatchLine").IsUnique);
        Assert.False(issue.GetIndexes().Single(index => index.Name == "ixInventoryIssuesReconciliationBatch").IsUnique);
        Assert.Contains(line.GetForeignKeys(), key => key.Properties.Single().Name == nameof(InventoryIssueLine.MaterialRequestLineId));
        Assert.Contains(line.GetForeignKeys(), key => key.Properties.Single().Name == nameof(InventoryIssueLine.ReconciliationBatchLineId));
    }

    [Fact]
    public async Task Reconciliation_issue_rejects_line_from_another_batch_with_atomic_zero_effects()
    {
        await using var context = CreateContext();
        var fixture = await CreateReconciliationIssueFixtureAsync(context);
        var foreignBatchId = GuidHelper.NewId();
        var foreignLineId = GuidHelper.NewId();
        var (mvF, ibF) = Infrastructure.RelationalTestSeedExtensions.EnsureReconciliationBatchParents(context, fixture.Actor, fixture.Request.IssueDate);
        context.Reconciliationbatches.Add(new ReconciliationBatch
        {
            BatchId = foreignBatchId, MenuVersionId = mvF.MenuVersionId, QuantityImportBatchId = ibF.ImportBatchId,
            Status = "TRANSFERRED", Version = 3, CreatedBy = fixture.Actor, CreatedAt = DateTime.UtcNow,
            Lines =
            [
                new ReconciliationBatchLine
                {
                    BatchLineId = foreignLineId, BatchId = foreignBatchId, IngredientId = fixture.IngredientId,
                    CanonicalUnitId = fixture.UnitId, RequiredQuantity = 2, FrozenTolerance = 0.1m,
                    ToleranceSourceKind = "SYSTEM_DEFAULT", ToleranceSourceVersion = "1", Version = 1
                }
            ]
        });
        await context.SaveChangesAsync();
        var before = CaptureEffects(context);

        await Assert.ThrowsAsync<BusinessRuleException>(() => fixture.Service.CreateAsync(
            new CreateInventoryIssueRequest
            {
                CommandId = fixture.Request.CommandId,
                ExpectedVersion = fixture.Request.ExpectedVersion,
                IssueDate = fixture.Request.IssueDate,
                ReconciliationBatchId = fixture.Request.ReconciliationBatchId,
                Lines =
                [
                    new CreateInventoryIssueLineRequest
                    {
                        ReconciliationBatchLineId = GuidHelper.ToGuidString(foreignLineId),
                        IngredientId = fixture.Request.Lines[0].IngredientId,
                        UnitId = fixture.Request.Lines[0].UnitId,
                        RequestedQty = 2,
                        IssuedQty = 2
                    }
                ]
            }, fixture.ActorId));

        Assert.Equal(before, CaptureEffects(context));
        await fixture.Ledger.DidNotReceiveWithAnyArgs().RemoveStockWithCheckAsync(default!, default!, default!, default, default!, default!, default!, default!, default!, default!);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(20)]
    public async Task Reconciliation_issue_and_supplemental_ignore_physical_stock_and_replay_without_movements(int? physicalQuantity)
    {
        var databasePath = Path.Combine(Path.GetTempPath(), $"ipc-mrx-logical-{Guid.NewGuid():N}.db");
        try
        {
            var source = await SeedRelationalIssueDatabaseAsync(databasePath, "mrx-logical-replay");
            await using (var setup = CreateRelationalContext(databasePath))
            {
                var stock = await setup.Currentstocks.SingleAsync();
                if (physicalQuantity is null) setup.Currentstocks.Remove(stock);
                else stock.CurrentQty = physicalQuantity.Value;
                await setup.SaveChangesAsync();
            }
            InventoryIssueCreatedDto created;
            await using (var command = await CreateRelationalIssueServiceAsync(databasePath, source))
                created = (await command.Service.CreateAsync(CloneRequest(source.Request), source.ActorId))!;
            Assert.Empty(created.Provisions);
            await using (var detailService = await CreateRelationalIssueServiceAsync(databasePath, source))
            {
                var detail = await detailService.Service.GetByIdAsync(created.IssueId, InventoryIssueSourceFamilies.MaterialReconciliation);
                Assert.Empty(detail!.Provisions);
                Assert.Equal(2m, Assert.Single(detail.Lines).IssuedQty);
            }
            await using (var replayService = await CreateRelationalIssueServiceAsync(databasePath, source))
            {
                var replay = await replayService.Service.CreateAsync(CloneRequest(source.Request), source.ActorId);
                Assert.Equal(created.IssueId, replay!.IssueId);
                Assert.Empty(replay.Provisions);
            }
            var supplemental = CloneRequest(source.Request);
            supplemental.CommandId = "mrx-logical-supplemental";
            supplemental.ExpectedVersion = 4;
            supplemental.IsSupplemental = true;
            supplemental.Lines[0].RequestedQty = 0.5m;
            supplemental.Lines[0].IssuedQty = 0.5m;
            supplemental.Lines[0].VarianceReason = "Ghi nhận xuất thêm để đối soát";
            await using (var command = await CreateRelationalIssueServiceAsync(databasePath, source))
            {
                var additional = await command.Service.CreateAsync(supplemental, source.ActorId);
                Assert.NotEqual(created.IssueId, additional!.IssueId);
                Assert.Empty(additional.Provisions);
            }
            await using var verify = CreateRelationalContext(databasePath);
            Assert.Empty(await verify.Stockmovements.ToListAsync());
            var stocks = await verify.Currentstocks.ToListAsync();
            if (physicalQuantity is null) Assert.Empty(stocks);
            else Assert.Equal((decimal)physicalQuantity.Value, Assert.Single(stocks).CurrentQty);
            var lines = await verify.Inventoryissuelines.ToListAsync();
            Assert.Equal(2, lines.Count);
            Assert.Equal(2.5m, lines.Sum(line => line.IssuedQty));
            Assert.All(lines, line => Assert.Equal(
                GuidHelper.ParseGuidString(source.Request.Lines[0].ReconciliationBatchDailyLineId!),
                line.ReconciliationBatchDailyLineId));
            var batch = await verify.Reconciliationbatches.SingleAsync();
            Assert.Equal("IN_PROGRESS", batch.Status);
            Assert.Equal(5, batch.Version);
            Assert.Equal(2, await verify.Lifecycletransitions.CountAsync());
            Assert.Equal(2, await verify.Lifecyclecommandreceipts.CountAsync());
            Assert.Contains(await verify.Auditlogs.ToListAsync(), item => item.Reason == supplemental.Lines[0].VarianceReason);
        }
        finally
        {
            SqliteConnection.ClearAllPools(); File.Delete(databasePath);
        }
    }

    [Fact]
    public async Task Legacy_unbound_command_receipt_requires_readback_and_never_creates_another_issue()
    {
        var path = Path.Combine(Path.GetTempPath(), $"ipc-unbound-receipt-{Guid.NewGuid():N}.db");
        try
        {
            var source = await SeedRelationalIssueDatabaseAsync(path, "unbound-receipt");
            InventoryIssueCreatedDto created;
            await using (var writer = await CreateRelationalIssueServiceAsync(path, source))
                created = (await writer.Service.CreateAsync(CloneRequest(source.Request), source.ActorId))!;
            await using (var setup = CreateRelationalContext(path))
            {
                var receipt = await setup.Lifecyclecommandreceipts.SingleAsync();
                var legacy = System.Text.Json.Nodes.JsonNode.Parse(receipt.ResponseJson)!.AsObject();
                Assert.True(legacy.Remove("CommandFingerprint"));
                receipt.ResponseJson = legacy.ToJsonString();
                await setup.SaveChangesAsync();
            }
            await using var before = CreateRelationalContext(path);
            var ledger = CaptureCompleteLedger(before);
            await using var reader = await CreateRelationalIssueServiceAsync(path, source);
            var error = await Assert.ThrowsAsync<ResourceConflictException>(() => reader.Service.CreateAsync(CloneRequest(source.Request), source.ActorId));
            Assert.Contains("kiểm tra phiếu", error.Message);
            var detail = await reader.Service.GetByIdAsync(created.IssueId, InventoryIssueSourceFamilies.MaterialReconciliation);
            Assert.Equal(created.IssueId, detail!.IssueId);
            await using var after = CreateRelationalContext(path);
            Assert.Equal(ledger, CaptureCompleteLedger(after));
            Assert.Single(await after.Inventoryissues.ToListAsync());
        }
        finally { SqliteConnection.ClearAllPools(); File.Delete(path); }
    }

    [Fact]
    public async Task Reconciliation_manual_issue_response_loss_replay_and_true_relational_duplicate_are_exactly_once()
    {
        var databasePath = Path.Combine(Path.GetTempPath(), $"ipc-phase30-duplicate-{Guid.NewGuid():N}.db");
        try
        {
            var source = await SeedRelationalIssueDatabaseAsync(databasePath, "phase30-relational-duplicate");
            source.Request.Lines[0].IssuedQty = 1.5m;
            using var barrier = new Barrier(2);
            await using var first = await CreateRelationalIssueServiceAsync(databasePath, source, new BarrierPreWriteGate(barrier));
            await using var second = await CreateRelationalIssueServiceAsync(databasePath, source, new BarrierPreWriteGate(barrier));

            static async Task<(InventoryIssueCreatedDto? Result, Exception? Error)> Submit(RelationalIssueService service)
            {
                try { return (await service.Service.CreateAsync(CloneRequest(service.Source.Request), service.Source.ActorId), null); }
                catch (Exception error) { return (null, error); }
            }

            var results = await Task.WhenAll(Submit(first), Submit(second));
            Assert.Single(results, result => result.Result is not null);
            Assert.Single(results, result => result.Error is DbUpdateException or ResourceConflictException or SqliteException);

            await using var verify = CreateRelationalContext(databasePath);
            var winner = await verify.Inventoryissues.AsNoTracking().SingleAsync();
            var response = results.Single(result => result.Result is not null).Result!;
            Assert.Equal(GuidHelper.ToGuidString(winner.IssueId), response.IssueId);
            Assert.Single(await verify.Inventoryissuelines.AsNoTracking().ToListAsync());
            Assert.Empty(await verify.Stockmovements.AsNoTracking().ToListAsync());
            Assert.Equal(20m, await verify.Currentstocks.AsNoTracking().Select(stock => stock.CurrentQty).SingleAsync());
            Assert.Single(await verify.Lifecycletransitions.AsNoTracking().ToListAsync());
            Assert.Single(await verify.Lifecyclecommandreceipts.AsNoTracking().ToListAsync());

            await using var replayService = await CreateRelationalIssueServiceAsync(databasePath, source);
            var replay = await replayService.Service.CreateAsync(CloneRequest(source.Request), source.ActorId);
            Assert.Equal(response.IssueId, replay!.IssueId);
            Assert.Equal(1, await verify.Inventoryissues.CountAsync());
            Assert.Equal(0, await verify.Stockmovements.CountAsync());
            Assert.Equal(20m, await verify.Currentstocks.Select(stock => stock.CurrentQty).SingleAsync());

            var beforeAlteredReplay = CaptureCompleteLedger(verify);
            var persistedLine = await verify.Inventoryissuelines.AsNoTracking().SingleAsync();
            await using var alteredReplayService = await CreateRelationalIssueServiceAsync(databasePath, source);
            var alteredRequest = CloneRequest(source.Request);
            alteredRequest.Lines[0].IssuedQty = 1.75m;
            alteredRequest.Lines[0].VarianceReason = "Changed payload must not replace the original receipt";
            await Assert.ThrowsAsync<ResourceConflictException>(() => alteredReplayService.Service.CreateAsync(alteredRequest, source.ActorId));
            await using var otherActorReplay = await CreateRelationalIssueServiceAsync(databasePath, source);
            await Assert.ThrowsAsync<ResourceConflictException>(() => otherActorReplay.Service.CreateAsync(CloneRequest(source.Request), Guid.NewGuid().ToString()));
            await using var afterAlteredReplay = CreateRelationalContext(databasePath);
            Assert.Equal(beforeAlteredReplay, CaptureCompleteLedger(afterAlteredReplay));
            var retainedLine = await afterAlteredReplay.Inventoryissuelines.AsNoTracking().SingleAsync();
            Assert.Equal(persistedLine.IssueLineId, retainedLine.IssueLineId);
            Assert.Equal(1.5m, retainedLine.IssuedQty);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            File.Delete(databasePath);
        }
    }

    [Fact]
    public async Task Reconciliation_issue_loses_separate_context_mode_change_with_relational_zero_ledger()
    {
        var databasePath = Path.Combine(Path.GetTempPath(), $"ipc-phase30-mode-{Guid.NewGuid():N}.db");
        try
        {
            var source = await SeedRelationalIssueDatabaseAsync(databasePath, "phase30-relational-mode");
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            await using var authorityRead = CreateRelationalContext(databasePath);
            await using var command = await CreateRelationalIssueServiceAsync(
                databasePath, source, new DeterministicPreWriteGate(entered, release), new SystemOperationModeGuard(authorityRead));
            await using var beforeContext = CreateRelationalContext(databasePath);
            var before = await CaptureCompleteLedgerAsync(beforeContext);

            var pending = command.Service.CreateAsync(CloneRequest(source.Request), source.ActorId);
            await entered.Task;
            await using (var authorityContext = CreateRelationalContext(databasePath))
            {
                var authority = new SystemOperationModeService(
                    authorityContext, new SystemOperationModeGuard(authorityContext), new EfTransactionRunner(authorityContext));
                await authority.ChangeAsync(
                    new IPCManagement.Api.Features.SystemOperation.Contracts.ChangeSystemOperationModeRequest(
                        SystemOperationEligibility.Default, source.ModeVersion, true, "Deterministic phase 30 race"),
                    source.ActorId);
            }
            release.SetResult();

            await Assert.ThrowsAsync<SystemOperationConflictException>(() => pending);
            await using var afterContext = CreateRelationalContext(databasePath);
            var after = await CaptureCompleteLedgerAsync(afterContext);
            Assert.Equal(before with { Audits = before.Audits + 1, ModeVersion = before.ModeVersion + 1 }, after);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            File.Delete(databasePath);
        }
    }

    [Fact]
    public async Task Reconciliation_issue_rechecks_mode_version_inside_transaction_before_commit()
    {
        await using var context = CreateContext();
        var fixture = await CreateReconciliationIssueFixtureAsync(context, raceModeVersion: true);
        var before = CaptureEffects(context);

        await Assert.ThrowsAsync<SystemOperationConflictException>(() => fixture.Service.CreateAsync(fixture.Request, fixture.ActorId));

        Assert.Equal(before, CaptureEffects(context));
        await fixture.Ledger.DidNotReceiveWithAnyArgs().RemoveStockWithCheckAsync(default!, default!, default!, default, default!, default!, default!, default!, default!, default!);
    }

    private static async Task<RelationalIssueSource> SeedRelationalIssueDatabaseAsync(string databasePath, string commandId)
    {
        await using var context = CreateRelationalContext(databasePath);
        await context.Database.EnsureDeletedAsync();
        await context.Database.EnsureCreatedAsync();
        await context.Database.ExecuteSqlRawAsync("PRAGMA journal_mode=WAL;");
        await context.Database.ExecuteSqlRawAsync("PRAGMA foreign_keys=OFF;");

        var actor = GuidHelper.NewId();
        var actorId = GuidHelper.ToGuidString(actor);
        var batchId = GuidHelper.NewId();
        var lineId = GuidHelper.NewId();
        var dailyLineId = GuidHelper.NewId();
        var serviceDate = new DateOnly(2026, 8, 26);
        var ingredientId = GuidHelper.NewId();
        var unitId = GuidHelper.NewId();
        var warehouseId = GuidHelper.NewId();
        var unit = new Unit { UnitId = unitId, UnitCode = "KG", UnitName = "kg", BaseUnitCode = "KG", ConvertRateToBase = 1 };
        var warehouse = new Warehouse { WarehouseId = warehouseId, WarehouseCode = "WH-R", WarehouseName = "Relational warehouse", WarehouseType = "KHAC", IsOperationalActive = true };
        var ingredient = new Ingredient { IngredientId = ingredientId, IngredientCode = "ING-R", IngredientName = "Relational ingredient", UnitId = unitId, WarehouseId = warehouseId, Unit = unit, Warehouse = warehouse, IsActive = true };
        var (mvR, ibR) = Infrastructure.RelationalTestSeedExtensions.EnsureReconciliationBatchParents(context, actor, serviceDate);
        context.AddRange(unit, warehouse, ingredient,
            new CurrentStock { WarehouseId = warehouseId, IngredientId = ingredientId, UnitId = unitId, CurrentQty = 20 },
            new SystemOperationMode { Id = 1, Mode = SystemOperationEligibility.MaterialReconciliation, Version = 7, UpdatedAt = DateTime.UtcNow, UpdatedBy = actor },
            new ReconciliationBatch
            {
                BatchId = batchId, MenuVersionId = mvR.MenuVersionId, QuantityImportBatchId = ibR.ImportBatchId,
                Status = "TRANSFERRED", Version = 3, CreatedBy = actor, CreatedAt = DateTime.UtcNow,
                Lines =
                [
                    new ReconciliationBatchLine
                    {
                        BatchLineId = lineId, IngredientId = ingredientId, CanonicalUnitId = unitId,
                        RequiredQuantity = 2, FrozenTolerance = 0.1m, ToleranceSourceKind = "SYSTEM_DEFAULT",
                        ToleranceSourceVersion = "1", Version = 1,
                        DailyLines =
                        [
                            new ReconciliationBatchDailyLine
                            {
                                DailyLineId = dailyLineId, BatchLineId = lineId, BatchId = batchId,
                                IngredientId = ingredientId, CanonicalUnitId = unitId, ServiceDate = serviceDate,
                                RequiredQuantity = 2, Version = 1
                            }
                        ]
                    }
                ]
            });
        await context.SaveChangesAsync();

        return new RelationalIssueSource(
            actorId, 7,
            new CreateInventoryIssueRequest
            {
                CommandId = commandId,
                ExpectedVersion = 3,
                IssueDate = serviceDate,
                ReconciliationBatchId = GuidHelper.ToGuidString(batchId),
                Lines =
                [
                    new CreateInventoryIssueLineRequest
                    {
                        ReconciliationBatchLineId = GuidHelper.ToGuidString(lineId),
                        ReconciliationBatchDailyLineId = GuidHelper.ToGuidString(dailyLineId),
                        IngredientId = GuidHelper.ToGuidString(ingredientId),
                        UnitId = GuidHelper.ToGuidString(unitId),
                        RequestedQty = 2,
                        IssuedQty = 2
                    }
                ]
            });
    }

    private static async Task<RelationalIssueService> CreateRelationalIssueServiceAsync(
        string databasePath,
        RelationalIssueSource source,
        IInventoryIssuePreWriteGate? gate = null,
        SystemOperationModeGuard? guard = null)
    {
        var context = CreateRelationalContext(databasePath);
        await context.Database.ExecuteSqlRawAsync("PRAGMA busy_timeout=5000;");
        var requestContext = new SystemOperationRequestContext
        {
            Mode = SystemOperationEligibility.MaterialReconciliation,
            OperationKey = "inventory.issues.create.reconciliation",
            ExpectedModeVersion = source.ModeVersion,
            Disposition = OperationDisposition.ReconciliationOnly,
        };
        var resolvedGuard = guard ?? new SystemOperationModeGuard(context);
        var service = new InventoryIssueService(
            new InventoryIssueRepository(context),
            new UnitOfWork(context),
            new StockLedgerService(new CurrentStockRepository(context), new StockMovementRepository(context)),
            new SqliteDeferredTransactionRunner(context, requestContext, resolvedGuard),
            new FixedWarehouseResolver(await context.Warehouses.AsNoTracking().Select(item => item.WarehouseId).SingleAsync()),
            new MaterialRequestCompletionTransitionService(context),
            context,
            requestContext,
            resolvedGuard,
            gate);
        return new RelationalIssueService(context, service, source);
    }

    private static RelationalIssueContext CreateRelationalContext(string databasePath)
    {
        var connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Private,
            Pooling = false,
            DefaultTimeout = 5,
            ForeignKeys = false,
        }.ToString();
        return new RelationalIssueContext(new DbContextOptionsBuilder<IpcManagementContext>().UseSqlite(connectionString).Options);
    }

    private static async Task<CompleteLedger> CaptureCompleteLedgerAsync(IpcManagementContext context)
    {
        var batch = await context.Reconciliationbatches.AsNoTracking().SingleAsync();
        var stocks = await context.Currentstocks.AsNoTracking().OrderBy(item => item.IngredientId).Select(item => item.CurrentQty).ToListAsync();
        return new CompleteLedger(
            await context.Inventoryissues.CountAsync(),
            await context.Inventoryissuelines.CountAsync(),
            await context.Stockmovements.CountAsync(),
            string.Join('|', stocks.Select(item => $"{item:F6}")),
            await context.Auditlogs.CountAsync(),
            await context.Lifecycletransitions.CountAsync(),
            string.Join('|', await context.Lifecyclecommandreceipts.AsNoTracking().OrderBy(item => item.CommandId).Select(item => item.CommandId).ToListAsync()),
            batch.Status,
            batch.Version,
            await context.Systemoperationmodes.Select(item => item.Version).SingleAsync());
    }

    private sealed class SqliteDeferredTransactionRunner(
        RelationalIssueContext context,
        SystemOperationRequestContext requestContext,
        SystemOperationModeGuard modeGuard) : IEfTransactionRunner
    {
        public Task ExecuteAsync(Func<CancellationToken, Task> operation, Func<CancellationToken, Task<bool>> verifySucceeded,
            System.Data.IsolationLevel isolationLevel = System.Data.IsolationLevel.ReadCommitted, CancellationToken cancellationToken = default) =>
            ExecuteAsync(async token => { await operation(token); return true; }, verifySucceeded, isolationLevel, cancellationToken);

        public Task<TResult> ExecuteProtectedAsync<TResult>(string operationKey, long expectedModeVersion,
            Func<CancellationToken, Task<TResult>> operation, Func<CancellationToken, Task<bool>> verifySucceeded,
            System.Data.IsolationLevel isolationLevel = System.Data.IsolationLevel.ReadCommitted, CancellationToken cancellationToken = default)
        {
            requestContext.OperationKey = operationKey;
            requestContext.ExpectedModeVersion = expectedModeVersion;
            return ExecuteAsync(operation, verifySucceeded, isolationLevel, cancellationToken);
        }

        public async Task<TResult> ExecuteAsync<TResult>(Func<CancellationToken, Task<TResult>> operation,
            Func<CancellationToken, Task<bool>> verifySucceeded,
            System.Data.IsolationLevel isolationLevel = System.Data.IsolationLevel.ReadCommitted, CancellationToken cancellationToken = default)
        {
            await context.Database.OpenConnectionAsync(cancellationToken);
            var connection = (SqliteConnection)context.Database.GetDbConnection();
            await using var transaction = connection.BeginTransaction(System.Data.IsolationLevel.Serializable, deferred: true);
            await context.Database.UseTransactionAsync(transaction, cancellationToken);
            try
            {
                await modeGuard.ValidateAsync(
                    requestContext.OperationKey ?? throw new InvalidOperationException("Operation key is required."),
                    requestContext.ExpectedModeVersion ?? throw new InvalidOperationException("Expected mode version is required."),
                    requestContext.Disposition,
                    cancellationToken);
                var result = await operation(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                return result;
            }
            catch
            {
                await transaction.RollbackAsync(cancellationToken);
                throw;
            }
            finally
            {
                await context.Database.UseTransactionAsync(null, cancellationToken);
                await context.Database.CloseConnectionAsync();
            }
        }
    }

    private sealed class BarrierPreWriteGate(Barrier barrier) : IInventoryIssuePreWriteGate
    {
        public Task WaitAsync(CancellationToken cancellationToken) => Task.Run(() =>
        {
            if (!barrier.SignalAndWait(TimeSpan.FromSeconds(10), cancellationToken))
                throw new TimeoutException("Both relational submissions did not reach the pre-write barrier.");
        }, cancellationToken);
    }

    private sealed class FixedWarehouseResolver(byte[] warehouseId) : IOperationalWarehouseResolver
    {
        public Task<byte[]> ResolveAsync(CancellationToken cancellationToken = default) => Task.FromResult(warehouseId);
    }

    private sealed class RelationalIssueContext(DbContextOptions<IpcManagementContext> options) : IpcManagementContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);
            modelBuilder.UseCollation("BINARY");
            foreach (var entity in modelBuilder.Model.GetEntityTypes())
                foreach (var index in entity.GetIndexes())
                    index.SetDatabaseName($"{entity.GetTableName()}_{index.GetDatabaseName()}");
            foreach (var property in modelBuilder.Model.GetEntityTypes().SelectMany(entity => entity.GetProperties()))
            {
                if (property.GetColumnType()?.StartsWith("enum(", StringComparison.OrdinalIgnoreCase) == true)
                    property.SetColumnType("TEXT");
                if (property.GetCollation()?.Contains("utf8mb4", StringComparison.OrdinalIgnoreCase) == true)
                    property.SetCollation("BINARY");
                if (property.GetDefaultValueSql()?.Contains("CURRENT_TIMESTAMP(6)", StringComparison.OrdinalIgnoreCase) == true)
                    property.SetDefaultValueSql("CURRENT_TIMESTAMP");
            }
        }
    }

    private sealed record RelationalIssueSource(string ActorId, long ModeVersion, CreateInventoryIssueRequest Request);

    private sealed class RelationalIssueService(RelationalIssueContext context, InventoryIssueService service, RelationalIssueSource source) : IAsyncDisposable
    {
        public InventoryIssueService Service { get; } = service;
        public RelationalIssueSource Source { get; } = source;
        public ValueTask DisposeAsync() => context.DisposeAsync();
    }

    private static async Task<ReconciliationIssueFixture> CreateReconciliationIssueFixtureAsync(
        IpcManagementContext context,
        bool raceModeVersion = false)
    {
        var actorId = Guid.NewGuid().ToString();
        var actor = GuidHelper.ParseGuidString(actorId)!;
        var batchId = GuidHelper.NewId();
        var lineId = GuidHelper.NewId();
        var dailyLineId = GuidHelper.NewId();
        var serviceDate = ServiceCalendar.StartOfWeek(ServiceCalendar.Today());
        var ingredientId = GuidHelper.NewId();
        var unitId = GuidHelper.NewId();
        var warehouseId = GuidHelper.NewId();
        var unit = new Unit { UnitId = unitId, UnitCode = "KG", UnitName = "kg", BaseUnitCode = "KG", ConvertRateToBase = 1 };
        var warehouseEntity = new Warehouse { WarehouseId = warehouseId, WarehouseCode = "WH", WarehouseName = "Kho", WarehouseType = "KHAC", IsOperationalActive = true };
        var ingredient = new Ingredient { IngredientId = ingredientId, IngredientCode = "ING-TDD", IngredientName = "Nguyên liệu", UnitId = unitId, WarehouseId = warehouseId, Unit = unit, Warehouse = warehouseEntity, IsActive = true };
        var (mv, ib) = Infrastructure.RelationalTestSeedExtensions.EnsureReconciliationBatchParents(context, actor, serviceDate);
        context.AddRange(unit, warehouseEntity, ingredient,
            new CurrentStock { WarehouseId = warehouseId, IngredientId = ingredientId, UnitId = unitId, CurrentQty = 20 },
            new SystemOperationMode { Id = 1, Mode = SystemOperationEligibility.MaterialReconciliation, Version = 7, UpdatedAt = DateTime.UtcNow, UpdatedBy = actor },
            new ReconciliationBatch
            {
                BatchId = batchId, MenuVersionId = mv.MenuVersionId, QuantityImportBatchId = ib.ImportBatchId,
                Status = "TRANSFERRED", Version = 3, CreatedBy = actor, CreatedAt = DateTime.UtcNow,
                Lines =
                [
                    new ReconciliationBatchLine
                    {
                        BatchLineId = lineId, BatchId = batchId, IngredientId = ingredientId, CanonicalUnitId = unitId,
                        RequiredQuantity = 2, FrozenTolerance = 0.1m, ToleranceSourceKind = "SYSTEM_DEFAULT",
                        ToleranceSourceVersion = "1", Version = 1, Ingredient = ingredient, CanonicalUnit = unit,
                        DailyLines =
                        [
                            new ReconciliationBatchDailyLine
                            {
                                DailyLineId = dailyLineId, BatchLineId = lineId, BatchId = batchId,
                                IngredientId = ingredientId, CanonicalUnitId = unitId, ServiceDate = serviceDate,
                                RequiredQuantity = 2, Version = 1
                            }
                        ]
                    }
                ]
            });
        await context.SaveChangesAsync();
        var repository = Substitute.For<IInventoryIssueRepository>();
        repository.When(item => item.Add(Arg.Any<InventoryIssue>())).Do(call => context.Inventoryissues.Add(call.Arg<InventoryIssue>()));
        var unitOfWork = Substitute.For<IUnitOfWork>();
        unitOfWork.SaveChangesAsync().Returns(_ => context.SaveChangesAsync());
        var ledger = Substitute.For<IStockLedgerService>();
        var warehouse = Substitute.For<IOperationalWarehouseResolver>();
        warehouse.ResolveAsync(Arg.Any<CancellationToken>()).Returns(warehouseId);
        var requestContext = new SystemOperationRequestContext
        {
            Mode = SystemOperationEligibility.MaterialReconciliation,
            OperationKey = "inventoryissues.create",
            ExpectedModeVersion = 7,
            Disposition = OperationDisposition.Retained
        };
        IEfTransactionRunner runner = raceModeVersion
            ? new ModeRacingTransactionRunner(context, requestContext)
            : new ImmediateTransactionRunner();
        var service = new InventoryIssueService(repository, unitOfWork, ledger, runner, warehouse, new MaterialRequestCompletionTransitionService(context), context, requestContext);
        var request = new CreateInventoryIssueRequest
        {
            CommandId = $"phase30-{Guid.NewGuid():N}", ExpectedVersion = 3,
            IssueDate = serviceDate, ReconciliationBatchId = GuidHelper.ToGuidString(batchId),
            Lines =
            [
                new CreateInventoryIssueLineRequest
                {
                    ReconciliationBatchLineId = GuidHelper.ToGuidString(lineId), ReconciliationBatchDailyLineId = GuidHelper.ToGuidString(dailyLineId),
                    IngredientId = GuidHelper.ToGuidString(ingredientId),
                    UnitId = GuidHelper.ToGuidString(unitId), RequestedQty = 2, IssuedQty = 2
                }
            ]
        };
        return new(service, repository, unitOfWork, ledger, warehouse, requestContext, request, actorId, actor, ingredientId, unitId);
    }

    private static async Task<ReconciliationIssueFixture> CreateDefaultIssueFixtureAsync(IpcManagementContext context)
    {
        var actorId = Guid.NewGuid().ToString();
        var actor = GuidHelper.ParseGuidString(actorId)!;
        var requestId = GuidHelper.NewId();
        var ownedLineId = GuidHelper.NewId();
        var foreignLineId = GuidHelper.NewId();
        var ingredientId = GuidHelper.NewId();
        var unitId = GuidHelper.NewId();
        var warehouseId = GuidHelper.NewId();
        var unit = new Unit { UnitId = unitId, UnitCode = "KG", UnitName = "kg", BaseUnitCode = "KG", ConvertRateToBase = 1 };
        Infrastructure.RelationalTestSeedExtensions.EnsureUser(context, actor);
        var warehouse = new Warehouse { WarehouseId = warehouseId, WarehouseCode = "WH", WarehouseName = "Kho", WarehouseType = "KHAC", IsOperationalActive = true };
        var ingredient = new Ingredient { IngredientId = ingredientId, IngredientCode = "ING-DEFAULT", IngredientName = "Nguyên liệu", UnitId = unitId, WarehouseId = warehouseId, Unit = unit, Warehouse = warehouse, IsActive = true };
        var materialRequest = new MaterialRequest
        {
            RequestId = requestId, RequestCode = "MR-PHASE30", RequestDate = DateOnly.FromDateTime(DateTime.UtcNow),
            RequestScope = "FULLDAY", Status = "SENTTOWAREHOUSE", CreatedBy = actor, PlanId = GuidHelper.NewId(),
            Materialrequestlines =
            [
                new MaterialRequestLine
                {
                    RequestLineId = ownedLineId, RequestId = requestId, PlanLineId = GuidHelper.NewId(), IngredientId = ingredientId,
                    UnitId = unitId, TotalServings = 1, GrossQtyPerServing = 2, BomRatePercent = 100,
                    TotalRequiredQty = 2, CurrentStockQty = 20, SuggestedPurchaseQty = 0, Ingredient = ingredient, Unit = unit
                }
            ]
        };
        context.AddRange(unit, warehouse, ingredient, new CurrentStock
        {
            WarehouseId = warehouseId, IngredientId = ingredientId, UnitId = unitId, CurrentQty = 20,
            Ingredient = ingredient, Unit = unit, Warehouse = warehouse
        });
        await context.SaveChangesAsync();
        var repository = Substitute.For<IInventoryIssueRepository>();
        repository.GetMaterialRequestForIssueAsync(Arg.Is<byte[]>(id => id.SequenceEqual(requestId))).Returns(materialRequest);
        repository.GetIssuedLinesForMaterialRequestAsync(Arg.Any<byte[]>()).Returns([]);
        repository.When(item => item.Add(Arg.Any<InventoryIssue>())).Do(call => context.Inventoryissues.Add(call.Arg<InventoryIssue>()));
        var unitOfWork = Substitute.For<IUnitOfWork>();
        unitOfWork.SaveChangesAsync().Returns(_ => context.SaveChangesAsync());
        var ledger = Substitute.For<IStockLedgerService>();
        var warehouseResolver = Substitute.For<IOperationalWarehouseResolver>();
        warehouseResolver.ResolveAsync(Arg.Any<CancellationToken>()).Returns(warehouseId);
        var service = new InventoryIssueService(repository, unitOfWork, ledger, new ImmediateTransactionRunner(), warehouseResolver, new MaterialRequestCompletionTransitionService(context), context);
        var request = new CreateInventoryIssueRequest
        {
            CommandId = $"phase30-default-{Guid.NewGuid():N}", ExpectedVersion = 0,
            IssueDate = DateOnly.FromDateTime(DateTime.UtcNow), MaterialRequestId = GuidHelper.ToGuidString(requestId),
            Lines =
            [
                new CreateInventoryIssueLineRequest
                {
                    MaterialRequestLineId = GuidHelper.ToGuidString(foreignLineId), IngredientId = GuidHelper.ToGuidString(ingredientId),
                    UnitId = GuidHelper.ToGuidString(unitId), RequestedQty = 2, IssuedQty = 2
                }
            ]
        };
        return new(service, repository, unitOfWork, ledger, warehouseResolver, new SystemOperationRequestContext(), request, actorId, actor, ingredientId, unitId);
    }

    private static CreateInventoryIssueRequest CloneRequest(CreateInventoryIssueRequest source) => new()
    {
        CommandId = source.CommandId,
        ExpectedVersion = source.ExpectedVersion,
        IssueDate = source.IssueDate,
        WarehouseId = source.WarehouseId,
        MaterialRequestId = source.MaterialRequestId,
        ReconciliationBatchId = source.ReconciliationBatchId,
        ReconciliationSourceDeltaId = source.ReconciliationSourceDeltaId,
        ExpectedSourceDeltaVersion = source.ExpectedSourceDeltaVersion,
        Lines = source.Lines.Select(line => new CreateInventoryIssueLineRequest
        {
            MaterialRequestLineId = line.MaterialRequestLineId,
            ReconciliationBatchLineId = line.ReconciliationBatchLineId,
            ReconciliationBatchDailyLineId = line.ReconciliationBatchDailyLineId,
            IngredientId = line.IngredientId,
            UnitId = line.UnitId,
            RequestedQty = line.RequestedQty,
            IssuedQty = line.IssuedQty
        }).ToList()
    };

    private static (int Issues, int Lines, int Movements, string Stock, int Audits, int Lifecycle, string Replays) CaptureEffects(IpcManagementContext context) =>
        (context.Inventoryissues.Count(), context.Inventoryissuelines.Count(), context.Stockmovements.Count(),
            string.Join('|', context.Currentstocks.OrderBy(item => item.IngredientId).Select(item => $"{Convert.ToHexString(item.WarehouseId)}:{Convert.ToHexString(item.IngredientId)}:{item.CurrentQty}")),
            context.Auditlogs.Count(), context.Lifecycletransitions.Count(),
            string.Join('|', context.Lifecyclecommandreceipts.OrderBy(item => item.CommandId).Select(item => $"{item.CommandId}:{item.ResponseJson}")));

    private sealed record ReconciliationIssueFixture(
        InventoryIssueService Service,
        IInventoryIssueRepository Repository,
        IUnitOfWork UnitOfWork,
        IStockLedgerService Ledger,
        IOperationalWarehouseResolver Warehouse,
        SystemOperationRequestContext RequestContext,
        CreateInventoryIssueRequest Request,
        string ActorId,
        byte[] Actor,
        byte[] IngredientId,
        byte[] UnitId);

    private static CompleteLedger CaptureCompleteLedger(IpcManagementContext context)
    {
        var effects = CaptureEffects(context);
        var batch = context.Reconciliationbatches.AsNoTracking().Single();
        var mode = context.Systemoperationmodes.AsNoTracking().Single();
        return new CompleteLedger(effects.Issues, effects.Lines, effects.Movements, effects.Stock, effects.Audits,
            effects.Lifecycle, effects.Replays, batch.Status, batch.Version, mode.Version);
    }

    private sealed record CompleteLedger(
        int Issues, int Lines, int Movements, string Stock, int Audits, int Lifecycle, string Replays,
        string BatchStatus, long BatchVersion, long ModeVersion);

    private sealed class DeterministicPreWriteGate(TaskCompletionSource entered, TaskCompletionSource release) : IInventoryIssuePreWriteGate
    {
        public async Task WaitAsync(CancellationToken token)
        {
            entered.TrySetResult();
            await release.Task.WaitAsync(token);
        }
    }

    private sealed class ModeRacingTransactionRunner(
        IpcManagementContext context,
        SystemOperationRequestContext requestContext) : IEfTransactionRunner
    {
        public Task ExecuteAsync(Func<CancellationToken, Task> operation, Func<CancellationToken, Task<bool>> verifySucceeded,
            System.Data.IsolationLevel isolationLevel = System.Data.IsolationLevel.ReadCommitted, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<TResult> ExecuteAsync<TResult>(Func<CancellationToken, Task<TResult>> operation, Func<CancellationToken, Task<bool>> verifySucceeded,
            System.Data.IsolationLevel isolationLevel = System.Data.IsolationLevel.ReadCommitted, CancellationToken cancellationToken = default) =>
            operation(cancellationToken);

        public async Task<TResult> ExecuteProtectedAsync<TResult>(string operationKey, long expectedModeVersion,
            Func<CancellationToken, Task<TResult>> operation, Func<CancellationToken, Task<bool>> verifySucceeded,
            System.Data.IsolationLevel isolationLevel = System.Data.IsolationLevel.ReadCommitted, CancellationToken cancellationToken = default)
        {
            requestContext.OperationKey = operationKey;
            requestContext.ExpectedModeVersion = expectedModeVersion;
            var authority = await context.Systemoperationmodes.SingleAsync(cancellationToken);
            authority.Version++;
            await context.SaveChangesAsync(cancellationToken);
            await new SystemOperationModeGuard(context).ValidateAsync(operationKey, expectedModeVersion, requestContext.Disposition, cancellationToken);
            return await operation(cancellationToken);
        }
    }

    private static async Task<FrozenSnapshot> CaptureFrozenSnapshotAsync(IpcManagementContext context, byte[] batchId)
    {
        var batch = await context.Reconciliationbatches.AsNoTracking().SingleAsync(item => item.BatchId == batchId);
        var line = await context.Reconciliationbatchlines.AsNoTracking().SingleAsync(item => item.BatchId == batchId);
        var contributors = await context.Reconciliationbatchcontributors.AsNoTracking()
            .Where(item => item.BatchLineId == line.BatchLineId)
            .OrderBy(item => item.ContributorId)
            .Select(item => $"{Convert.ToHexString(item.ContributorId)}:{Convert.ToHexString(item.MenuScheduleId)}:{Convert.ToHexString(item.MealQuantityPlanLineId)}:{Convert.ToHexString(item.DishBomId)}:{item.SourceQuantity}")
            .ToListAsync();
        return new FrozenSnapshot(
            Convert.ToHexString(batch.MenuVersionId), Convert.ToHexString(batch.QuantityImportBatchId), Convert.ToHexString(line.BatchLineId),
            Convert.ToHexString(line.IngredientId), Convert.ToHexString(line.CanonicalUnitId), line.RequiredQuantity, line.FrozenTolerance,
            line.ToleranceSourceKind, line.ToleranceSourceVersion, line.Version, string.Join('|', contributors));
    }

    private static SystemOperationRequestContext ProtectedContext() => new()
    {
        Mode = SystemOperationEligibility.MaterialReconciliation,
        OperationKey = "reconciliationbatches.read",
        ExpectedModeVersion = 7,
        Disposition = OperationDisposition.ReconciliationOnly,
    };

    private sealed record FrozenSnapshot(
        string MenuVersionId, string QuantityImportBatchId, string BatchLineId, string IngredientId, string CanonicalUnitId,
        decimal RequiredQuantity, decimal FrozenTolerance, string ToleranceSourceKind, string ToleranceSourceVersion, long Version, string Contributors);

    private static IpcManagementContext CreateContext()
        => Infrastructure.SqliteRelationalTestDatabase.CreateSingleContext();
}
