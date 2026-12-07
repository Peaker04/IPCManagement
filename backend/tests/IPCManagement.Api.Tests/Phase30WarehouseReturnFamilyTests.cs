using FluentAssertions;
using IPCManagement.Api.Data;
using IPCManagement.Api.Data.Repositories;
using IPCManagement.Api.Data.Transactions;
using IPCManagement.Api.Exceptions;
using IPCManagement.Api.Features.Inventory.Contracts;
using IPCManagement.Api.Features.Inventory.Services;
using IPCManagement.Api.Features.Reconciliation.Contracts;
using IPCManagement.Api.Features.Reconciliation.Services;
using IPCManagement.Api.Features.SystemOperation.Services;
using IPCManagement.Api.Helpers;
using IPCManagement.Api.Models.Entities;
using Microsoft.EntityFrameworkCore;
using NSubstitute;
using Xunit;

namespace IPCManagement.Api.Tests;

public partial class Phase30WarehouseReturnFamilyTests
{
    [Theory]
    [InlineData("DEFAULT")]
    [InlineData("MATERIAL_RECONCILIATION")]
    public async Task CreateAsync_AcceptsOnlyTheExactIssueLineFamily(string family)
    {
        var fixture = CreateFixture(family);

        var result = await fixture.Service.CreateAsync(fixture.Request, fixture.UserId);

        result.Should().NotBeNull();
        fixture.ReturnRepository.Received(1).Add(Arg.Is<InventoryReturn>(created =>
            created.Inventoryreturnlines.Single().SourceIssueLineId!
                .SequenceEqual(fixture.Issue.Inventoryissuelines.Single().IssueLineId)));
        await fixture.UnitOfWork.Received(1).SaveChangesAsync();
    }

    [Theory]
    [InlineData("LEGACY_UNCLASSIFIED")]
    [InlineData("BOTH_FAMILIES")]
    [InlineData("HEADER_LINE_MISMATCH")]
    public async Task CreateAsync_RejectsMalformedLineageBeforeAnyDurableEffect(string lineage)
    {
        var fixture = CreateFixture(lineage);

        var act = () => fixture.Service.CreateAsync(fixture.Request, fixture.UserId);

        await act.Should().ThrowAsync<BusinessRuleException>()
            .WithMessage("*lineage*");
        fixture.ReturnRepository.DidNotReceive().Add(Arg.Any<InventoryReturn>());
        await fixture.UnitOfWork.DidNotReceive().SaveChangesAsync();
        await fixture.StockLedger.DidNotReceiveWithAnyArgs().AddStockAsync(
            default!, default!, default!, default, default!, default!, default!, default!, default!, default!);
    }

    [Fact]
    public async Task CreateAsync_RejectsForeignExactSourceLineBeforeAnyDurableEffect()
    {
        var fixture = CreateFixture("DEFAULT");
        fixture.Request.Lines.Single().SourceIssueLineId = Guid.NewGuid().ToString();

        var act = () => fixture.Service.CreateAsync(fixture.Request, fixture.UserId);

        await act.Should().ThrowAsync<BusinessRuleException>()
            .WithMessage("*không thuộc phiếu xuất gốc*");
        fixture.ReturnRepository.DidNotReceive().Add(Arg.Any<InventoryReturn>());
        await fixture.UnitOfWork.DidNotReceive().SaveChangesAsync();
    }

    internal static Fixture CreateFixture(string lineage, string? mode = null)
    {
        var returnRepository = Substitute.For<IInventoryReturnRepository>();
        var issueRepository = Substitute.For<IInventoryIssueRepository>();
        var unitOfWork = Substitute.For<IUnitOfWork>();
        var stockLedger = Substitute.For<IStockLedgerService>();
        var warehouseResolver = Substitute.For<IOperationalWarehouseResolver>();
        var warehouseId = Guid.NewGuid().ToString();
        var issueId = Guid.NewGuid().ToString();
        var ingredientId = Guid.NewGuid().ToString();
        var unitId = Guid.NewGuid().ToString();
        var issueBytes = GuidHelper.ParseGuidString(issueId)!;
        var materialRequestId = GuidHelper.NewId();
        var reconciliationBatchId = GuidHelper.NewId();
        var line = new InventoryIssueLine
        {
            IssueLineId = GuidHelper.NewId(),
            IssueId = issueBytes,
            IngredientId = GuidHelper.ParseGuidString(ingredientId)!,
            UnitId = GuidHelper.ParseGuidString(unitId)!,
            RequestedQty = 5m,
            IssuedQty = 5m
        };
        var issue = new InventoryIssue
        {
            IssueId = issueBytes,
            IssueCode = "ISS-PHASE30",
            IssueDate = DateOnly.FromDateTime(DateTime.UtcNow),
            WarehouseId = GuidHelper.ParseGuidString(warehouseId)!,
            IssuedBy = GuidHelper.NewId(),
            ReceivedBy = GuidHelper.NewId(),
            ReceivedAt = DateTime.UtcNow,
            CreatedAt = DateTime.UtcNow,
            Inventoryissuelines = [line]
        };

        switch (lineage)
        {
            case "DEFAULT":
                issue.MaterialRequestId = materialRequestId;
                line.MaterialRequestLineId = GuidHelper.NewId();
                break;
            case "MATERIAL_RECONCILIATION":
                issue.ReconciliationBatchId = reconciliationBatchId;
                line.ReconciliationBatchLineId = GuidHelper.NewId();
                break;
            case "BOTH_FAMILIES":
                issue.MaterialRequestId = materialRequestId;
                issue.ReconciliationBatchId = reconciliationBatchId;
                line.MaterialRequestLineId = GuidHelper.NewId();
                line.ReconciliationBatchLineId = GuidHelper.NewId();
                break;
            case "HEADER_LINE_MISMATCH":
                issue.MaterialRequestId = materialRequestId;
                line.ReconciliationBatchLineId = GuidHelper.NewId();
                break;
        }

        warehouseResolver.ResolveAsync(Arg.Any<CancellationToken>())
            .Returns(issue.WarehouseId);
        issueRepository.GetByIdWithLinesAsync(Arg.Any<byte[]>()).Returns(issue);
        returnRepository.GetReturnedQuantitiesBySourceIssueLineAsync(Arg.Any<byte[]>())
            .Returns(new Dictionary<string, decimal>());

        var requestContext = new SystemOperationRequestContext
        {
            Mode = mode,
            OperationKey = "inventoryreturns.create",
            ExpectedModeVersion = 3,
            Disposition = OperationDisposition.Retained,
        };
        var service = new InventoryReturnService(
            returnRepository,
            issueRepository,
            unitOfWork,
            stockLedger,
            new ImmediateTransactionRunner(),
            warehouseResolver,
            requestContext: requestContext);
        var request = new CreateInventoryReturnRequest
        {
            ReturnDate = DateOnly.FromDateTime(DateTime.UtcNow),
            WarehouseId = warehouseId,
            IssueId = issueId,
            Reason = "Phase 30 exact-family return",
            Lines =
            [
                new CreateInventoryReturnLineRequest
                {
                    SourceIssueLineId = GuidHelper.ToGuidString(line.IssueLineId),
                    IngredientId = ingredientId,
                    UnitId = unitId,
                    Quantity = 1m
                }
            ]
        };

        return new Fixture(service, returnRepository, unitOfWork, stockLedger, issue, request, Guid.NewGuid().ToString(), requestContext);
    }

    internal sealed record Fixture(
        InventoryReturnService Service,
        IInventoryReturnRepository ReturnRepository,
        IUnitOfWork UnitOfWork,
        IStockLedgerService StockLedger,
        InventoryIssue Issue,
        CreateInventoryReturnRequest Request,
        string UserId,
        SystemOperationRequestContext RequestContext);
}

public partial class WorkflowGenerationTests
{
    [Fact]
    public async Task Phase30WarehouseReturnFamily_DefaultCorrectionChangesStockAndNetOnlyOnceOnRetry()
    {
        await using var fixture = await WorkflowFixture.CreateAsync();
        await fixture.SeedMenuWithDemandAsync(includeMissingDish: false);
        await using var context = fixture.CreateContext();
        var issueId = GuidHelper.NewId();
        var issueLineId = GuidHelper.NewId();
        var materialRequestId = GuidHelper.NewId();
        var materialRequestLineId = GuidHelper.NewId();
        context.Inventoryissues.Add(new InventoryIssue
        {
            IssueId = issueId,
            IssueCode = "ISS-DEFAULT-RETURN",
            IssueDate = new DateOnly(2026, 6, 15),
            WarehouseId = fixture.WarehouseId,
            MaterialRequestId = materialRequestId,
            IssuedBy = fixture.UserId,
            ReceivedBy = fixture.UserId,
            ReceivedAt = DateTime.UtcNow,
            CreatedAt = DateTime.UtcNow,
            Inventoryissuelines =
            [
                new InventoryIssueLine
                {
                    IssueLineId = issueLineId,
                    IngredientId = fixture.IngredientId,
                    UnitId = fixture.UnitId,
                    MaterialRequestLineId = materialRequestLineId,
                    RequestedQty = 5m,
                    IssuedQty = 5m,
                }
            ]
        });
        context.Currentstocks.Add(new CurrentStock
        {
            WarehouseId = fixture.WarehouseId,
            IngredientId = fixture.IngredientId,
            UnitId = fixture.UnitId,
            CurrentQty = 10m,
            LastUpdated = DateTime.UtcNow,
        });
        await context.SaveChangesAsync();
        var service = CreateInventoryReturnService(context);
        var command = new CreateInventoryReturnRequest
        {
            CommandId = "phase30-default-return-create",
            ReturnDate = new DateOnly(2026, 6, 15),
            ReturnType = "RETURN",
            IssueId = GuidHelper.ToGuidString(issueId),
            Reason = "DEFAULT family correction",
            Lines =
            [
                new CreateInventoryReturnLineRequest
                {
                    SourceIssueLineId = GuidHelper.ToGuidString(issueLineId),
                    IngredientId = fixture.IngredientIdString,
                    UnitId = GuidHelper.ToGuidString(fixture.UnitId),
                    Quantity = 2m,
                }
            ]
        };

        var created = await service.CreateAsync(command, fixture.UserIdString);
        var createReplay = await service.CreateAsync(command, fixture.UserIdString);
        var confirmation = new ConfirmInventoryReturnReceiptRequest { CommandId = "phase30-default-return-confirm" };
        await service.ConfirmReceiptAsync(created!.ReturnId, confirmation, fixture.UserIdString);
        await service.ConfirmReceiptAsync(created.ReturnId, confirmation, fixture.UserIdString);

        createReplay!.ReturnId.Should().Be(created.ReturnId);
        (await context.Inventoryreturns.CountAsync()).Should().Be(1);
        var persistedReturnLine = await context.Inventoryreturnlines.SingleAsync();
        persistedReturnLine.SourceIssueLineId.Should().Equal(issueLineId);
        (await context.Currentstocks.Select(item => item.CurrentQty).SingleAsync()).Should().Be(12m);
        (await context.Stockmovements.CountAsync(item => item.MovementType == "RETURN")).Should().Be(1);
        (await context.Lifecycletransitions.CountAsync(item => item.AggregateType == "InventoryReturn")).Should().Be(2);

        var defaultIssued = await context.Inventoryissuelines
            .Where(line => line.MaterialRequestLineId == materialRequestLineId)
            .SumAsync(line => line.IssuedQty);
        var defaultReturned = await context.Inventoryreturnlines
            .Where(line => line.SourceIssueLineId == issueLineId)
            .SumAsync(line => line.Quantity);
        var reconciliationReturned = await (
            from returnLine in context.Inventoryreturnlines
            join inventoryReturn in context.Inventoryreturns on returnLine.ReturnId equals inventoryReturn.ReturnId
            join sourceIssue in context.Inventoryissues on inventoryReturn.IssueId equals sourceIssue.IssueId
            where sourceIssue.ReconciliationBatchId != null
            select (decimal?)returnLine.Quantity).SumAsync() ?? 0m;
        (defaultIssued - defaultReturned).Should().Be(3m);
        reconciliationReturned.Should().Be(0m);
    }

    [Fact]
    public async Task Phase30WarehouseReturnFamily_ReconciliationCorrectionChangesStockAndNetOnlyOnceOnRetry()
    {
        await using var fixture = await WorkflowFixture.CreateAsync();
        await fixture.SeedMenuWithDemandAsync(includeMissingDish: false);
        await using var context = fixture.CreateContext();
        var issueId = GuidHelper.NewId();
        var issueLineId = GuidHelper.NewId();
        var reconciliationBatchId = GuidHelper.NewId();
        var reconciliationBatchLineId = GuidHelper.NewId();
        var reconciliationDailyLineId = GuidHelper.NewId();
        var sourceDeltaId = GuidHelper.NewId();
        await context.Database.ExecuteSqlRawAsync("""
            CREATE TABLE IF NOT EXISTS reconciliationbatches (batchId BLOB PRIMARY KEY, menuVersionId BLOB NOT NULL, quantityImportBatchId BLOB NOT NULL, status TEXT NOT NULL, version INTEGER NOT NULL, createdBy BLOB NOT NULL, createdAt TEXT NOT NULL, readyBy BLOB NULL, readyAt TEXT NULL, completedBy BLOB NULL, completedAt TEXT NULL);
            CREATE TABLE reconciliationbatchlines (batchLineId BLOB PRIMARY KEY, batchId BLOB NOT NULL, ingredientId BLOB NOT NULL, canonicalUnitId BLOB NOT NULL, requiredQuantity TEXT NOT NULL, frozenTolerance TEXT NOT NULL, toleranceSourceKind TEXT NOT NULL, toleranceSourceVersion TEXT NOT NULL, version INTEGER NOT NULL);
            CREATE TABLE reconciliationbatchcontributors (contributorId BLOB PRIMARY KEY, batchLineId BLOB NOT NULL, menuScheduleId BLOB NOT NULL, mealQuantityPlanLineId BLOB NOT NULL, dishBomId BLOB NOT NULL, DailyLineId BLOB NULL, DishId BLOB NULL, FrozenShiftName TEXT NULL, FrozenDishCode TEXT NULL, FrozenDishName TEXT NULL, FrozenServings INTEGER NULL, FrozenBomQuantityPerServing TEXT NULL, FrozenWasteRatePercent TEXT NULL, sourceQuantity TEXT NOT NULL, FrozenMenuVariant TEXT NULL);
            CREATE TABLE reconciliationbatchdailylines (dailyLineId BLOB PRIMARY KEY, batchLineId BLOB NOT NULL, batchId BLOB NOT NULL, ingredientId BLOB NOT NULL, canonicalUnitId BLOB NOT NULL, serviceDate TEXT NOT NULL, requiredQuantity TEXT NOT NULL, version INTEGER NOT NULL, UNIQUE (dailyLineId, batchId, ingredientId, canonicalUnitId));
            CREATE TABLE reconciliationsourcerevisions (SourceRevisionId BLOB PRIMARY KEY, MenuAmendmentId BLOB NULL, BatchId BLOB NOT NULL, PreviousMenuVersionId BLOB NOT NULL, AppliedMenuVersionId BLOB NOT NULL, RevisionNumber INTEGER NOT NULL, Status TEXT NOT NULL, Reason TEXT NOT NULL, AppliedBy BLOB NOT NULL, AppliedAt TEXT NOT NULL, AppliedByRole TEXT NULL, ApplyMode TEXT NULL);
            CREATE TABLE reconciliationsourcedeltas (SourceDeltaId BLOB PRIMARY KEY, SourceRevisionId BLOB NOT NULL, BatchId BLOB NOT NULL, DailyLineId BLOB NULL, ServiceDate TEXT NOT NULL, IngredientId BLOB NOT NULL, CanonicalUnitId BLOB NOT NULL, PreviousRequiredQuantity TEXT NOT NULL, NewRequiredQuantity TEXT NOT NULL, DeltaQuantity TEXT NOT NULL, WorkKind TEXT NOT NULL, Status TEXT NOT NULL, Version INTEGER NOT NULL, CreatedAt TEXT NOT NULL, ResolvedAt TEXT NULL, ResolvedBy BLOB NULL, ResolutionEntity TEXT NULL, ResolutionId BLOB NULL, ResolutionCommandId TEXT NULL);
            CREATE TABLE reconciliationdailydispositions (dispositionId BLOB PRIMARY KEY, dailyLineId BLOB NOT NULL, category TEXT NOT NULL, reason TEXT NOT NULL, version INTEGER NOT NULL, disposedBy BLOB NOT NULL, disposedAt TEXT NOT NULL, InvalidatedAt TEXT NULL, InvalidatedBy BLOB NULL, InvalidationReason TEXT NULL, ActiveOwnerKey BLOB GENERATED ALWAYS AS (CASE WHEN InvalidatedAt IS NULL THEN dailyLineId ELSE NULL END) VIRTUAL);
            CREATE TABLE reconciliationactuals (actualId BLOB PRIMARY KEY, batchLineId BLOB NOT NULL, side TEXT NOT NULL, quantity TEXT NOT NULL, version INTEGER NOT NULL, enteredBy BLOB NOT NULL, enteredAt TEXT NOT NULL);
            CREATE TABLE reconciliationdispositions (dispositionId BLOB PRIMARY KEY, batchLineId BLOB NOT NULL, category TEXT NOT NULL, reason TEXT NOT NULL, version INTEGER NOT NULL, disposedBy BLOB NOT NULL, disposedAt TEXT NOT NULL, InvalidatedAt TEXT NULL, InvalidatedBy BLOB NULL, InvalidationReason TEXT NULL, ActiveOwnerKey BLOB GENERATED ALWAYS AS (CASE WHEN InvalidatedAt IS NULL THEN batchLineId ELSE NULL END) VIRTUAL);
            """);
        context.Reconciliationbatches.Add(new ReconciliationBatch
        {
            BatchId = reconciliationBatchId,
            MenuVersionId = GuidHelper.NewId(),
            QuantityImportBatchId = GuidHelper.NewId(),
            Status = "IN_PROGRESS",
            Version = 1,
            CreatedBy = fixture.UserId,
            CreatedAt = DateTime.UtcNow,
            Lines =
            [
                new ReconciliationBatchLine
                {
                    BatchLineId = reconciliationBatchLineId,
                    IngredientId = fixture.IngredientId,
                    CanonicalUnitId = fixture.UnitId,
                    RequiredQuantity = 3m,
                    FrozenTolerance = 100m,
                    ToleranceSourceKind = "SYSTEM_DEFAULT",
                    ToleranceSourceVersion = "1",
                    Version = 1,
                    DailyLines =
                    [
                        new ReconciliationBatchDailyLine
                        {
                            DailyLineId = reconciliationDailyLineId, BatchId = reconciliationBatchId,
                            IngredientId = fixture.IngredientId, CanonicalUnitId = fixture.UnitId,
                            ServiceDate = new DateOnly(2026, 6, 15), RequiredQuantity = 3m, Version = 1
                        }
                    ]
                }
            ]
        });
        context.Inventoryissues.Add(new InventoryIssue
        {
            IssueId = issueId,
            IssueCode = "ISS-RECON-RETURN",
            IssueDate = new DateOnly(2026, 6, 15),
            WarehouseId = fixture.WarehouseId,
            ReconciliationBatchId = reconciliationBatchId,
            IssuedBy = fixture.UserId,
            ReceivedBy = fixture.UserId,
            ReceivedAt = DateTime.UtcNow,
            CreatedAt = DateTime.UtcNow,
            Inventoryissuelines =
            [
                new InventoryIssueLine
                {
                    IssueLineId = issueLineId,
                    IngredientId = fixture.IngredientId,
                    UnitId = fixture.UnitId,
                    ReconciliationBatchLineId = reconciliationBatchLineId,
                    ReconciliationBatchDailyLineId = reconciliationDailyLineId,
                    ReconciliationServiceDate = new DateOnly(2026, 6, 15),
                    RequestedQty = 5m,
                    IssuedQty = 5m,
                }
            ]
        });
        context.Reconciliationsourcedeltas.Add(new ReconciliationSourceDelta
        {
            SourceDeltaId = sourceDeltaId, SourceRevisionId = GuidHelper.NewId(), BatchId = reconciliationBatchId,
            DailyLineId = reconciliationDailyLineId, ServiceDate = new DateOnly(2026, 6, 15),
            IngredientId = fixture.IngredientId, CanonicalUnitId = fixture.UnitId,
            PreviousRequiredQuantity = 5m, NewRequiredQuantity = 3m, DeltaQuantity = -2m,
            WorkKind = "RETURN_REQUIRED", Status = "PENDING", Version = 1, CreatedAt = DateTime.UtcNow
        });
        context.Currentstocks.Add(new CurrentStock
        {
            WarehouseId = fixture.WarehouseId,
            IngredientId = fixture.IngredientId,
            UnitId = fixture.UnitId,
            CurrentQty = 10m,
            LastUpdated = DateTime.UtcNow,
        });
        await context.SaveChangesAsync();
        var service = CreateInventoryReturnService(context);
        var command = new CreateInventoryReturnRequest
        {
            CommandId = "phase30-recon-return-create",
            ReturnDate = new DateOnly(2026, 6, 15),
            ReturnType = "RETURN",
            IssueId = GuidHelper.ToGuidString(issueId),
            ReconciliationSourceDeltaId = GuidHelper.ToGuidString(sourceDeltaId),
            ExpectedSourceDeltaVersion = 1,
            Reason = "Reconciliation family correction",
            Lines =
            [
                new CreateInventoryReturnLineRequest
                {
                    SourceIssueLineId = GuidHelper.ToGuidString(issueLineId),
                    IngredientId = fixture.IngredientIdString,
                    UnitId = GuidHelper.ToGuidString(fixture.UnitId),
                    Quantity = 2m,
                }
            ]
        };

        var created = await service.CreateAsync(command, fixture.UserIdString);
        (await context.Reconciliationsourcedeltas.SingleAsync()).Status.Should().Be("PENDING");
        var createReplay = await service.CreateAsync(command, fixture.UserIdString);
        context.Reconciliationdailydispositions.Add(new ReconciliationDailyDisposition
        {
            DispositionId = GuidHelper.NewId(), DailyLineId = reconciliationDailyLineId,
            Category = "ACCEPTED_VARIANCE", Reason = "Kết luận trước khi nhận trả", Version = 1,
            DisposedBy = fixture.UserId, DisposedAt = DateTime.UtcNow
        });
        context.Reconciliationdispositions.Add(new ReconciliationDisposition
        {
            DispositionId = GuidHelper.NewId(), BatchLineId = reconciliationBatchLineId,
            Category = "ACCEPTED_VARIANCE", Reason = "Kết luận tuần trước khi nhận trả", Version = 1,
            DisposedBy = fixture.UserId, DisposedAt = DateTime.UtcNow
        });
        await context.SaveChangesAsync();
        var confirmation = new ConfirmInventoryReturnReceiptRequest { CommandId = "phase30-recon-return-confirm" };
        await service.ConfirmReceiptAsync(created!.ReturnId, confirmation, fixture.UserIdString);
        await service.ConfirmReceiptAsync(created.ReturnId, confirmation, fixture.UserIdString);

        createReplay!.ReturnId.Should().Be(created.ReturnId);
        (await context.Inventoryreturns.CountAsync()).Should().Be(1);
        var persistedReturnLine = await context.Inventoryreturnlines.SingleAsync();
        persistedReturnLine.SourceIssueLineId.Should().Equal(issueLineId);
        (await context.Currentstocks.Select(item => item.CurrentQty).SingleAsync()).Should().Be(10m);
        (await context.Stockmovements.CountAsync(item => item.MovementType == "RETURN")).Should().Be(0);
        var resolvedDelta = await context.Reconciliationsourcedeltas.SingleAsync();
        resolvedDelta.Status.Should().Be("RESOLVED");
        resolvedDelta.Version.Should().Be(2);
        resolvedDelta.ResolutionEntity.Should().Be(nameof(InventoryReturn));
        resolvedDelta.ResolutionId.Should().Equal(GuidHelper.ParseGuidString(created.ReturnId)!);
        resolvedDelta.ResolutionCommandId.Should().Be(confirmation.CommandId);
        (await context.Lifecycletransitions.CountAsync(item => item.AggregateType == "InventoryReturn")).Should().Be(2);

        var defaultReturned = await (
            from returnLine in context.Inventoryreturnlines
            join inventoryReturn in context.Inventoryreturns on returnLine.ReturnId equals inventoryReturn.ReturnId
            join sourceIssue in context.Inventoryissues on inventoryReturn.IssueId equals sourceIssue.IssueId
            where sourceIssue.MaterialRequestId != null
            select (decimal?)returnLine.Quantity).SumAsync() ?? 0m;
        var reconciliationIssued = await context.Inventoryissuelines
            .Where(line => line.ReconciliationBatchLineId == reconciliationBatchLineId)
            .SumAsync(line => line.IssuedQty);
        var reconciliationReturned = await context.Inventoryreturnlines
            .Where(line => line.SourceIssueLineId == issueLineId)
            .SumAsync(line => line.Quantity);
        defaultReturned.Should().Be(0m);
        (reconciliationIssued - reconciliationReturned).Should().Be(3m);
        var retainedWeekly = await context.Reconciliationdispositions.SingleAsync();
        retainedWeekly.InvalidatedAt.Should().NotBeNull();
        retainedWeekly.InvalidatedBy.Should().Equal(fixture.UserId);
        retainedWeekly.InvalidationReason.Should().Contain("Confirmed inventory return");
        var retainedDaily = await context.Reconciliationdailydispositions.SingleAsync();
        retainedDaily.InvalidatedAt.Should().NotBeNull();
        retainedDaily.InvalidatedBy.Should().Equal(fixture.UserId);
        retainedDaily.InvalidationReason.Should().Contain("Confirmed inventory return");

        var requestContext = new SystemOperationRequestContext
        {
            Mode = SystemOperationEligibility.MaterialReconciliation,
            OperationKey = "reconciliation.batches.complete",
            ExpectedModeVersion = 3,
            Disposition = OperationDisposition.ReconciliationOnly,
        };
        var transactions = new ImmediateTransactionRunner();
        var batches = new ReconciliationBatchService(context, transactions, requestContext);
        var completed = await new ReconciliationCompletionService(context, batches, transactions, requestContext)
            .CompleteAsync(GuidHelper.ToGuidString(reconciliationBatchId), new CompleteReconciliationBatchRequest(1), fixture.UserIdString);

        completed.Status.Should().Be("COMPLETED");
        completed.Lines.Single().IssuedQuantity.Should().Be(3m);
        (await context.Inventoryissuelines.Where(line => line.MaterialRequestLineId != null).SumAsync(line => (decimal?)line.IssuedQty) ?? 0m)
            .Should().Be(0m);
    }

    [Fact]
    public async Task Phase30WarehouseReturnFamily_ReconciliationCorrection_Rejects_AdjustedLines_At_Receipt_Confirmation()
    {
        await using var fixture = await WorkflowFixture.CreateAsync();
        await fixture.SeedMenuWithDemandAsync(includeMissingDish: false);
        await using var context = fixture.CreateContext();
        var issueId = GuidHelper.NewId();
        var issueLineId = GuidHelper.NewId();
        var reconciliationBatchId = GuidHelper.NewId();
        var reconciliationBatchLineId = GuidHelper.NewId();
        var reconciliationDailyLineId = GuidHelper.NewId();
        var sourceDeltaId = GuidHelper.NewId();
        await context.Database.ExecuteSqlRawAsync("""
            CREATE TABLE IF NOT EXISTS reconciliationbatches (batchId BLOB PRIMARY KEY, menuVersionId BLOB NOT NULL, quantityImportBatchId BLOB NOT NULL, status TEXT NOT NULL, version INTEGER NOT NULL, createdBy BLOB NOT NULL, createdAt TEXT NOT NULL, readyBy BLOB NULL, readyAt TEXT NULL, completedBy BLOB NULL, completedAt TEXT NULL);
            CREATE TABLE reconciliationbatchlines (batchLineId BLOB PRIMARY KEY, batchId BLOB NOT NULL, ingredientId BLOB NOT NULL, canonicalUnitId BLOB NOT NULL, requiredQuantity TEXT NOT NULL, frozenTolerance TEXT NOT NULL, toleranceSourceKind TEXT NOT NULL, toleranceSourceVersion TEXT NOT NULL, version INTEGER NOT NULL);
            CREATE TABLE reconciliationbatchcontributors (contributorId BLOB PRIMARY KEY, batchLineId BLOB NOT NULL, menuScheduleId BLOB NOT NULL, mealQuantityPlanLineId BLOB NOT NULL, dishBomId BLOB NOT NULL, DailyLineId BLOB NULL, DishId BLOB NULL, FrozenShiftName TEXT NULL, FrozenDishCode TEXT NULL, FrozenDishName TEXT NULL, FrozenServings INTEGER NULL, FrozenBomQuantityPerServing TEXT NULL, FrozenWasteRatePercent TEXT NULL, sourceQuantity TEXT NOT NULL, FrozenMenuVariant TEXT NULL);
            CREATE TABLE reconciliationbatchdailylines (dailyLineId BLOB PRIMARY KEY, batchLineId BLOB NOT NULL, batchId BLOB NOT NULL, ingredientId BLOB NOT NULL, canonicalUnitId BLOB NOT NULL, serviceDate TEXT NOT NULL, requiredQuantity TEXT NOT NULL, version INTEGER NOT NULL, UNIQUE (dailyLineId, batchId, ingredientId, canonicalUnitId));
            CREATE TABLE reconciliationsourcerevisions (SourceRevisionId BLOB PRIMARY KEY, MenuAmendmentId BLOB NULL, BatchId BLOB NOT NULL, PreviousMenuVersionId BLOB NOT NULL, AppliedMenuVersionId BLOB NOT NULL, RevisionNumber INTEGER NOT NULL, Status TEXT NOT NULL, Reason TEXT NOT NULL, AppliedBy BLOB NOT NULL, AppliedAt TEXT NOT NULL, AppliedByRole TEXT NULL, ApplyMode TEXT NULL);
            CREATE TABLE reconciliationsourcedeltas (SourceDeltaId BLOB PRIMARY KEY, SourceRevisionId BLOB NOT NULL, BatchId BLOB NOT NULL, DailyLineId BLOB NULL, ServiceDate TEXT NOT NULL, IngredientId BLOB NOT NULL, CanonicalUnitId BLOB NOT NULL, PreviousRequiredQuantity TEXT NOT NULL, NewRequiredQuantity TEXT NOT NULL, DeltaQuantity TEXT NOT NULL, WorkKind TEXT NOT NULL, Status TEXT NOT NULL, Version INTEGER NOT NULL, CreatedAt TEXT NOT NULL, ResolvedAt TEXT NULL, ResolvedBy BLOB NULL, ResolutionEntity TEXT NULL, ResolutionId BLOB NULL, ResolutionCommandId TEXT NULL);
            CREATE TABLE reconciliationdailydispositions (dispositionId BLOB PRIMARY KEY, dailyLineId BLOB NOT NULL, category TEXT NOT NULL, reason TEXT NOT NULL, version INTEGER NOT NULL, disposedBy BLOB NOT NULL, disposedAt TEXT NOT NULL, InvalidatedAt TEXT NULL, InvalidatedBy BLOB NULL, InvalidationReason TEXT NULL, ActiveOwnerKey BLOB GENERATED ALWAYS AS (CASE WHEN InvalidatedAt IS NULL THEN dailyLineId ELSE NULL END) VIRTUAL);
            CREATE TABLE reconciliationactuals (actualId BLOB PRIMARY KEY, batchLineId BLOB NOT NULL, side TEXT NOT NULL, quantity TEXT NOT NULL, version INTEGER NOT NULL, enteredBy BLOB NOT NULL, enteredAt TEXT NOT NULL);
            CREATE TABLE reconciliationdispositions (dispositionId BLOB PRIMARY KEY, batchLineId BLOB NOT NULL, category TEXT NOT NULL, reason TEXT NOT NULL, version INTEGER NOT NULL, disposedBy BLOB NOT NULL, disposedAt TEXT NOT NULL, InvalidatedAt TEXT NULL, InvalidatedBy BLOB NULL, InvalidationReason TEXT NULL, ActiveOwnerKey BLOB GENERATED ALWAYS AS (CASE WHEN InvalidatedAt IS NULL THEN batchLineId ELSE NULL END) VIRTUAL);
            """);
        context.Reconciliationbatches.Add(new ReconciliationBatch
        {
            BatchId = reconciliationBatchId,
            MenuVersionId = GuidHelper.NewId(),
            QuantityImportBatchId = GuidHelper.NewId(),
            Status = "IN_PROGRESS",
            Version = 1,
            CreatedBy = fixture.UserId,
            CreatedAt = DateTime.UtcNow,
            Lines =
            [
                new ReconciliationBatchLine
                {
                    BatchLineId = reconciliationBatchLineId,
                    IngredientId = fixture.IngredientId,
                    CanonicalUnitId = fixture.UnitId,
                    RequiredQuantity = 3m,
                    FrozenTolerance = 100m,
                    ToleranceSourceKind = "SYSTEM_DEFAULT",
                    ToleranceSourceVersion = "1",
                    Version = 1,
                    DailyLines =
                    [
                        new ReconciliationBatchDailyLine
                        {
                            DailyLineId = reconciliationDailyLineId, BatchId = reconciliationBatchId,
                            IngredientId = fixture.IngredientId, CanonicalUnitId = fixture.UnitId,
                            ServiceDate = new DateOnly(2026, 6, 15), RequiredQuantity = 3m, Version = 1
                        }
                    ]
                }
            ]
        });
        context.Inventoryissues.Add(new InventoryIssue
        {
            IssueId = issueId,
            IssueCode = "ISS-RECON-RETURN-ADJ",
            IssueDate = new DateOnly(2026, 6, 15),
            WarehouseId = fixture.WarehouseId,
            ReconciliationBatchId = reconciliationBatchId,
            IssuedBy = fixture.UserId,
            ReceivedBy = fixture.UserId,
            ReceivedAt = DateTime.UtcNow,
            CreatedAt = DateTime.UtcNow,
            Inventoryissuelines =
            [
                new InventoryIssueLine
                {
                    IssueLineId = issueLineId,
                    IngredientId = fixture.IngredientId,
                    UnitId = fixture.UnitId,
                    ReconciliationBatchLineId = reconciliationBatchLineId,
                    ReconciliationBatchDailyLineId = reconciliationDailyLineId,
                    ReconciliationServiceDate = new DateOnly(2026, 6, 15),
                    RequestedQty = 5m,
                    IssuedQty = 5m,
                }
            ]
        });
        context.Reconciliationsourcedeltas.Add(new ReconciliationSourceDelta
        {
            SourceDeltaId = sourceDeltaId, SourceRevisionId = GuidHelper.NewId(), BatchId = reconciliationBatchId,
            DailyLineId = reconciliationDailyLineId, ServiceDate = new DateOnly(2026, 6, 15),
            IngredientId = fixture.IngredientId, CanonicalUnitId = fixture.UnitId,
            PreviousRequiredQuantity = 5m, NewRequiredQuantity = 3m, DeltaQuantity = -2m,
            WorkKind = "RETURN_REQUIRED", Status = "PENDING", Version = 1, CreatedAt = DateTime.UtcNow
        });
        context.Currentstocks.Add(new CurrentStock
        {
            WarehouseId = fixture.WarehouseId,
            IngredientId = fixture.IngredientId,
            UnitId = fixture.UnitId,
            CurrentQty = 10m,
            LastUpdated = DateTime.UtcNow,
        });
        await context.SaveChangesAsync();
        var service = CreateInventoryReturnService(context);
        var command = new CreateInventoryReturnRequest
        {
            CommandId = "phase30-recon-return-adj-create",
            ReturnDate = new DateOnly(2026, 6, 15),
            ReturnType = "RETURN",
            IssueId = GuidHelper.ToGuidString(issueId),
            ReconciliationSourceDeltaId = GuidHelper.ToGuidString(sourceDeltaId),
            ExpectedSourceDeltaVersion = 1,
            Reason = "Reconciliation family correction",
            Lines =
            [
                new CreateInventoryReturnLineRequest
                {
                    SourceIssueLineId = GuidHelper.ToGuidString(issueLineId),
                    IngredientId = fixture.IngredientIdString,
                    UnitId = GuidHelper.ToGuidString(fixture.UnitId),
                    Quantity = 2m,
                }
            ]
        };

        var created = await service.CreateAsync(command, fixture.UserIdString);
        var returnLineId = (await context.Inventoryreturnlines.SingleAsync()).ReturnLineId;
        var confirmation = new ConfirmInventoryReturnReceiptRequest
        {
            CommandId = "phase30-recon-return-adj-confirm",
            AdjustedLines = [new ConfirmInventoryReturnLineRequest { ReturnLineId = GuidHelper.ToGuidString(returnLineId), NewQuantity = 1.5m }]
        };

        var action = () => service.ConfirmReceiptAsync(created!.ReturnId, confirmation, fixture.UserIdString);
        await action.Should().ThrowAsync<BusinessRuleException>().WithMessage("*Không thể điều chỉnh số lượng*");
    }
}
