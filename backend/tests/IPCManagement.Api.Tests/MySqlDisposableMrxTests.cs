using FluentAssertions;
using IPCManagement.Api.Data;
using IPCManagement.Api.Data.Repositories;
using IPCManagement.Api.Data.Transactions;
using IPCManagement.Api.Features.Inventory.Contracts;
using IPCManagement.Api.Features.Inventory.Services;
using IPCManagement.Api.Features.Reconciliation.Contracts;
using IPCManagement.Api.Features.Reconciliation.Services;
using IPCManagement.Api.Features.SystemOperation.Services;
using IPCManagement.Api.Helpers;
using IPCManagement.Api.Models.Entities;
using IPCManagement.Api.Shared.Contracts;
using IPCManagement.Api.Tests.Infrastructure;
using IPCManagement.DatabaseTool;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using MySqlConnector;

namespace IPCManagement.Api.Tests;

public sealed class MySqlDisposableMrxTests
{
    [MySqlDisposableFact]
    public async Task SupplementalMaterialRequest_ConcurrentCreateAsync_EnforcesUniqueOpenIssueLineInMySql()
    {
        await using var fixture = await MySqlDisposableTestFixture.CreateAsync();

        byte[] issueId;
        byte[] issueLineId;
        byte[] warehouseId;
        byte[] actorId;
        await using (var seedDb = fixture.CreateContext())
        {
            var actor = seedDb.EnsureUser();
            var warehouse = seedDb.EnsureWarehouse(isOperationalActive: true);
            var unit = seedDb.EnsureUnit(code: "KG", name: "kg");
            var ingredient = seedDb.EnsureIngredient(unitId: unit.UnitId, warehouseId: warehouse.WarehouseId);
            var reqLine = seedDb.EnsureMaterialRequestLine(ingredientId: ingredient.IngredientId, unitId: unit.UnitId);

            var issue = new InventoryIssue
            {
                IssueId = GuidHelper.NewId(),
                IssueCode = "ISS-SUP-CONC",
                IssueDate = new DateOnly(2026, 9, 14),
                ShiftName = "MORNING",
                WarehouseId = warehouse.WarehouseId,
                MaterialRequestId = reqLine.RequestId,
                IssuedBy = actor.UserId,
                ReceivedBy = actor.UserId,
                ReceivedAt = DateTime.UtcNow,
                CreatedAt = DateTime.UtcNow,
            };
            var issueLine = new InventoryIssueLine
            {
                IssueLineId = GuidHelper.NewId(),
                IssueId = issue.IssueId,
                MaterialRequestLineId = reqLine.RequestLineId,
                IngredientId = ingredient.IngredientId,
                UnitId = unit.UnitId,
                RequestedQty = 10m,
                IssuedQty = 10m,
            };
            seedDb.Systemoperationmodes.Add(new SystemOperationMode
            {
                Id = 1,
                Mode = SystemOperationEligibility.Default,
                Version = 1,
                UpdatedAt = DateTime.UtcNow,
                UpdatedBy = actor.UserId,
            });
            seedDb.Inventoryissues.Add(issue);
            seedDb.Inventoryissuelines.Add(issueLine);
            await seedDb.SaveChangesAsync();

            issueId = issue.IssueId;
            issueLineId = issueLine.IssueLineId;
            warehouseId = warehouse.WarehouseId;
            actorId = actor.UserId;
        }

        var startGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task<SupplementalMaterialRequestDto> RunConcurrentCreateAsync(string commandId, decimal qty)
        {
            await using var ctx = fixture.CreateContext();
            var reqCtx = new SystemOperationRequestContext
            {
                Mode = SystemOperationEligibility.Default,
                OperationKey = "inventory.supplemental.create",
                ExpectedModeVersion = 1,
                Disposition = OperationDisposition.ExcludedInMaterialReconciliation,
            };
            var runner = new EfTransactionRunner(ctx, reqCtx, new SystemOperationModeGuard(ctx));
            var service = new SupplementalMaterialRequestService(
                ctx,
                new UnitOfWork(ctx),
                new StockLedgerService(new CurrentStockRepository(ctx), new StockMovementRepository(ctx), ctx),
                runner,
                CreateWarehouseResolver(ctx),
                reqCtx);

            await startGate.Task;
            return await service.CreateAsync(new CreateSupplementalMaterialRequest
            {
                CommandId = commandId,
                IssueId = GuidHelper.ToGuidString(issueId),
                IssueLineId = GuidHelper.ToGuidString(issueLineId),
                RequestedQty = qty,
                Reason = $"Yêu cầu đồng thời {commandId}",
            }, GuidHelper.ToGuidString(actorId), GuidHelper.ToGuidString(warehouseId));
        }

        var t1 = RunConcurrentCreateAsync("mysql-sup-conc-1", 2.5m);
        var t2 = RunConcurrentCreateAsync("mysql-sup-conc-2", 3.5m);
        startGate.SetResult();
        var results = await Task.WhenAll(t1, t2);

        results[0].RequestId.Should().Be(results[1].RequestId);
        await using var verifyDb = fixture.CreateContext();
        (await verifyDb.Supplementalmaterialrequests.AsNoTracking().CountAsync()).Should().Be(1);
    }

    [MySqlDisposableFact]
    public async Task ReconciliationIssue_Return_Disposition_And_Completion_PersistWithRealMySqlConstraints()
    {
        await using var fixture = await MySqlDisposableTestFixture.CreateAsync();

        var serviceDate = new DateOnly(2026, 9, 14);
        byte[] actorId;
        byte[] warehouseId;
        byte[] ingredientId;
        byte[] unitId;
        byte[] batchId;
        byte[] batchLineId;
        byte[] dailyLineId;
        byte[] materialRequestId;
        await using (var seedDb = fixture.CreateContext())
        {
            var actor = seedDb.EnsureUser();
            var warehouse = seedDb.EnsureWarehouse(isOperationalActive: true);
            var unit = seedDb.EnsureUnit(code: "KG", name: "kg");
            var ingredient = seedDb.EnsureIngredient(unitId: unit.UnitId, warehouseId: warehouse.WarehouseId);
            var customer = seedDb.EnsureCustomer();
            var menuVersion = seedDb.EnsureMenuVersion(customerId: customer.CustomerId, createdBy: actor.UserId, weekStartDate: serviceDate);
            var importBatch = seedDb.EnsureQuantityImportBatch(menuVersionId: menuVersion.MenuVersionId, importedBy: actor.UserId);
            var reqLine = seedDb.EnsureMaterialRequestLine(ingredientId: ingredient.IngredientId, unitId: unit.UnitId);

            batchId = GuidHelper.NewId();
            batchLineId = GuidHelper.NewId();
            dailyLineId = GuidHelper.NewId();
            var batch = new ReconciliationBatch
            {
                BatchId = batchId,
                MenuVersionId = menuVersion.MenuVersionId,
                QuantityImportBatchId = importBatch.ImportBatchId,
                Status = "TRANSFERRED",
                Version = 2,
                CreatedBy = actor.UserId,
                CreatedAt = DateTime.UtcNow,
                Lines =
                [
                    new ReconciliationBatchLine
                    {
                        BatchLineId = batchLineId,
                        BatchId = batchId,
                        IngredientId = ingredient.IngredientId,
                        CanonicalUnitId = unit.UnitId,
                        RequiredQuantity = 2m,
                        FrozenTolerance = 0m,
                        ToleranceSourceKind = "SYSTEM_DEFAULT",
                        ToleranceSourceVersion = "1",
                        Version = 1,
                        DailyLines =
                        [
                            new ReconciliationBatchDailyLine
                            {
                                DailyLineId = dailyLineId,
                                BatchLineId = batchLineId,
                                BatchId = batchId,
                                IngredientId = ingredient.IngredientId,
                                CanonicalUnitId = unit.UnitId,
                                ServiceDate = serviceDate,
                                RequiredQuantity = 2m,
                                Version = 1,
                            },
                        ],
                    },
                ],
            };
            seedDb.Systemoperationmodes.Add(new SystemOperationMode
            {
                Id = 1,
                Mode = SystemOperationEligibility.MaterialReconciliation,
                Version = 1,
                UpdatedAt = DateTime.UtcNow,
                UpdatedBy = actor.UserId,
            });
            seedDb.Currentstocks.Add(new CurrentStock
            {
                WarehouseId = warehouse.WarehouseId,
                IngredientId = ingredient.IngredientId,
                UnitId = unit.UnitId,
                CurrentQty = 20m,
                LastUpdated = DateTime.UtcNow,
            });
            seedDb.Reconciliationbatches.Add(batch);
            await seedDb.SaveChangesAsync();

            actorId = actor.UserId;
            warehouseId = warehouse.WarehouseId;
            ingredientId = ingredient.IngredientId;
            unitId = unit.UnitId;
            materialRequestId = reqLine.RequestId;
        }

        var actorGuid = GuidHelper.ToGuidString(actorId);
        var warehouseGuid = GuidHelper.ToGuidString(warehouseId);
        string createdIssueId;

        await using (var workDb = fixture.CreateContext())
        {
            var reqCtx = MrxContext("inventory.issues.create.reconciliation", expectedModeVersion: 1);
            var issueService = CreateIssueService(workDb, reqCtx);
            var created = await issueService.CreateAsync(new CreateInventoryIssueRequest
            {
                CommandId = "mysql-mrx-issue-1",
                ExpectedVersion = 2,
                IssueDate = serviceDate,
                WarehouseId = warehouseGuid,
                ReconciliationBatchId = GuidHelper.ToGuidString(batchId),
                Lines =
                [
                    new CreateInventoryIssueLineRequest
                    {
                        ReconciliationBatchLineId = GuidHelper.ToGuidString(batchLineId),
                        ReconciliationBatchDailyLineId = GuidHelper.ToGuidString(dailyLineId),
                        IngredientId = GuidHelper.ToGuidString(ingredientId),
                        UnitId = GuidHelper.ToGuidString(unitId),
                        RequestedQty = 2m,
                        IssuedQty = 5m,
                        VarianceReason = "Xuất nguyên bao 5kg cho ca",
                    },
                ],
            }, actorGuid);

            created.Should().NotBeNull();
            createdIssueId = created!.IssueId;

            // New MRX issues cannot be confirmed by kitchen; stock remains untouched (projection-only).
            var confirmMrxAction = () => issueService.ConfirmReceiptAsync(createdIssueId, new ConfirmInventoryIssueReceiptRequest(), actorGuid);
            await confirmMrxAction.Should().ThrowAsync<IPCManagement.Api.Exceptions.BusinessRuleException>();

            var runner = new EfTransactionRunner(workDb, reqCtx, new SystemOperationModeGuard(workDb));
            var actualService = new ReconciliationActualService(workDb, runner, reqCtx);
            await actualService.SetDailyDispositionAsync(
                GuidHelper.ToGuidString(dailyLineId),
                new SetReconciliationDispositionRequest(
                    ReconciliationDispositionCategories.AcceptedVariance,
                    "Chấp nhận xuất dư 3kg trên lô mới",
                    null),
                actorGuid);

            var batchService = new ReconciliationBatchService(workDb, runner, reqCtx);
            var completionService = new ReconciliationCompletionService(workDb, batchService, runner, reqCtx);
            var completed = await completionService.CompleteAsync(
                GuidHelper.ToGuidString(batchId),
                new CompleteReconciliationBatchRequest(3),
                actorGuid);
            completed.Status.Should().Be("COMPLETED");
            completed.Version.Should().Be(4);
        }

        // Also verify pre-existing compatibility return receipt invalidates daily disposition and updates stock cleanly.
        await using (var compatDb = fixture.CreateContext())
        {
            var reqCtx = MrxContext("inventory.returns.confirm", expectedModeVersion: 1);
            var compatBatchId = GuidHelper.NewId();
            var compatLineId = GuidHelper.NewId();
            var compatDailyLineId = GuidHelper.NewId();
            var mv = compatDb.EnsureMenuVersion(weekStartDate: serviceDate, createdBy: actorId);
            var ib = compatDb.EnsureQuantityImportBatch(menuVersionId: mv.MenuVersionId, importedBy: actorId);
            compatDb.Reconciliationbatches.Add(new ReconciliationBatch
            {
                BatchId = compatBatchId, MenuVersionId = mv.MenuVersionId, QuantityImportBatchId = ib.ImportBatchId,
                Status = "IN_PROGRESS", Version = 3, CreatedBy = actorId, CreatedAt = DateTime.UtcNow,
                Lines =
                [
                    new ReconciliationBatchLine
                    {
                        BatchLineId = compatLineId, BatchId = compatBatchId, IngredientId = ingredientId, CanonicalUnitId = unitId,
                        RequiredQuantity = 2m, FrozenTolerance = 0m, ToleranceSourceKind = "SYSTEM_DEFAULT", ToleranceSourceVersion = "1", Version = 1,
                        DailyLines = [new ReconciliationBatchDailyLine { DailyLineId = compatDailyLineId, BatchId = compatBatchId, IngredientId = ingredientId, CanonicalUnitId = unitId, ServiceDate = serviceDate, RequiredQuantity = 2m, Version = 1 }],
                    },
                ],
            });
            var compatIssueId = GuidHelper.NewId();
            var compatIssueLineId = GuidHelper.NewId();
            compatDb.Inventoryissues.Add(new InventoryIssue
            {
                IssueId = compatIssueId, IssueCode = "ISS-COMPAT-RET", IssueDate = serviceDate, WarehouseId = warehouseId,
                ReconciliationBatchId = compatBatchId, IssuedBy = actorId, ReceivedBy = actorId, ReceivedAt = DateTime.UtcNow, CreatedAt = DateTime.UtcNow,
                Inventoryissuelines = [new InventoryIssueLine { IssueLineId = compatIssueLineId, ReconciliationBatchLineId = compatLineId, ReconciliationBatchDailyLineId = compatDailyLineId, ReconciliationServiceDate = serviceDate, IngredientId = ingredientId, UnitId = unitId, RequestedQty = 2m, IssuedQty = 5m }],
            });
            var staleDispositionId = GuidHelper.NewId();
            compatDb.Reconciliationdailydispositions.Add(new ReconciliationDailyDisposition
            {
                DispositionId = staleDispositionId, DailyLineId = compatDailyLineId,
                Category = ReconciliationDispositionCategories.AcceptedVariance,
                Reason = "Sẽ bị vô hiệu khi xác nhận trả kho", Version = 1, DisposedBy = actorId, DisposedAt = DateTime.UtcNow,
            });
            await compatDb.SaveChangesAsync();

            var returnService = CreateReturnService(compatDb, reqCtx);
            var createdReturn = await returnService.CreateAsync(new CreateInventoryReturnRequest
            {
                CommandId = "mysql-mrx-compat-return-1", ReturnDate = serviceDate, ReturnType = "RETURN",
                WarehouseId = warehouseGuid, IssueId = GuidHelper.ToGuidString(compatIssueId),
                Reason = "Trả lại 1kg từ phiếu tương thích đã xác nhận",
                Lines = [new CreateInventoryReturnLineRequest { SourceIssueLineId = GuidHelper.ToGuidString(compatIssueLineId), IngredientId = GuidHelper.ToGuidString(ingredientId), UnitId = GuidHelper.ToGuidString(unitId), Quantity = 1m }],
            }, actorGuid);
            (await returnService.ConfirmReceiptAsync(createdReturn!.ReturnId, new ConfirmInventoryReturnReceiptRequest
            {
                CommandId = "mysql-mrx-compat-return-confirm-1", ExpectedVersion = 0,
            }, actorGuid)).Should().BeTrue();

            var reloadedDisp = await compatDb.Reconciliationdailydispositions.AsNoTracking()
                .SingleAsync(d => d.DispositionId == staleDispositionId);
            reloadedDisp.InvalidatedAt.Should().NotBeNull();
        }

        await using var assertDb = fixture.CreateContext();
        var stock = await assertDb.Currentstocks.AsNoTracking()
            .SingleAsync(s => s.WarehouseId == warehouseId && s.IngredientId == ingredientId);
        stock.CurrentQty.Should().Be(20m); // MRX issues and compatibility returns never mutate physical stock (DOM-MODE-1)
        (await assertDb.Stockmovements.AsNoTracking().CountAsync()).Should().Be(0);
        var allocations = await assertDb.Reconciliationissueallocations.AsNoTracking()
            .OrderBy(a => a.Purpose)
            .ToListAsync();
        allocations.Select(a => (a.Purpose, a.Quantity)).Should().Equal(
            ("BASELINE_SHORTAGE", 2m),
            ("UNPLANNED_EXTRA", 3m));
        (await assertDb.Reconciliationdailydispositions.AsNoTracking()
            .CountAsync(d => d.DailyLineId == dailyLineId && d.InvalidatedAt == null)).Should().Be(1);

        // Verify check constraint ckInventoryIssuesSourceFamily rejects mixed DEFAULT + MRX keys on InnoDB
        assertDb.Inventoryissues.Add(new InventoryIssue
        {
            IssueId = GuidHelper.NewId(),
            IssueCode = "ISS-INVALID-MIX",
            IssueDate = serviceDate,
            WarehouseId = warehouseId,
            MaterialRequestId = materialRequestId,
            ReconciliationBatchId = batchId,
            IssuedBy = actorId,
            CreatedAt = DateTime.UtcNow,
        });
        var checkAction = async () => await assertDb.SaveChangesAsync();
        await checkAction.Should().ThrowAsync<DbUpdateException>();
    }

    [MySqlDisposableFact]
    public async Task MrxAuditScopeQuery_And_MrxTransactionHistoryQuery_FilterBinary16IdsOnMySql()
    {
        await using var fixture = await MySqlDisposableTestFixture.CreateAsync();

        var serviceDate = new DateOnly(2026, 9, 14);
        byte[] batchAId = GuidHelper.NewId();
        byte[] batchBId = GuidHelper.NewId();
        await using (var seedDb = fixture.CreateContext())
        {
            var actor = seedDb.EnsureUser();
            var warehouse = seedDb.EnsureWarehouse(isOperationalActive: true);
            var unit = seedDb.EnsureUnit(code: "KG", name: "kg");
            var ingredient = seedDb.EnsureIngredient(unitId: unit.UnitId, warehouseId: warehouse.WarehouseId);
            var customer = seedDb.EnsureCustomer();
            var mvA = seedDb.EnsureMenuVersion(customerId: customer.CustomerId, createdBy: actor.UserId, weekStartDate: serviceDate);
            var mvB = seedDb.EnsureMenuVersion(customerId: customer.CustomerId, createdBy: actor.UserId, weekStartDate: serviceDate);
            var ibA = seedDb.EnsureQuantityImportBatch(menuVersionId: mvA.MenuVersionId, importedBy: actor.UserId);
            var ibB = seedDb.EnsureQuantityImportBatch(menuVersionId: mvB.MenuVersionId, importedBy: actor.UserId);
            var req = seedDb.EnsureMaterialRequest(createdBy: actor.UserId, requestDate: serviceDate);

            var lineA = new ReconciliationBatchLine
            {
                BatchLineId = GuidHelper.NewId(), BatchId = batchAId, IngredientId = ingredient.IngredientId, CanonicalUnitId = unit.UnitId,
                RequiredQuantity = 4m, FrozenTolerance = 0m, ToleranceSourceKind = "SYSTEM_DEFAULT", ToleranceSourceVersion = "1", Version = 1,
                DailyLines = [new ReconciliationBatchDailyLine { DailyLineId = GuidHelper.NewId(), BatchId = batchAId, IngredientId = ingredient.IngredientId, CanonicalUnitId = unit.UnitId, ServiceDate = serviceDate, RequiredQuantity = 4m, Version = 1 }],
            };
            var lineB = new ReconciliationBatchLine
            {
                BatchLineId = GuidHelper.NewId(), BatchId = batchBId, IngredientId = ingredient.IngredientId, CanonicalUnitId = unit.UnitId,
                RequiredQuantity = 6m, FrozenTolerance = 0m, ToleranceSourceKind = "SYSTEM_DEFAULT", ToleranceSourceVersion = "1", Version = 1,
                DailyLines = [new ReconciliationBatchDailyLine { DailyLineId = GuidHelper.NewId(), BatchId = batchBId, IngredientId = ingredient.IngredientId, CanonicalUnitId = unit.UnitId, ServiceDate = serviceDate, RequiredQuantity = 6m, Version = 1 }],
            };
            seedDb.Reconciliationbatches.AddRange(
                new ReconciliationBatch { BatchId = batchAId, MenuVersionId = mvA.MenuVersionId, QuantityImportBatchId = ibA.ImportBatchId, Status = "IN_PROGRESS", Version = 2, CreatedBy = actor.UserId, CreatedAt = DateTime.UtcNow, Lines = [lineA] },
                new ReconciliationBatch { BatchId = batchBId, MenuVersionId = mvB.MenuVersionId, QuantityImportBatchId = ibB.ImportBatchId, Status = "IN_PROGRESS", Version = 2, CreatedBy = actor.UserId, CreatedAt = DateTime.UtcNow, Lines = [lineB] });

            var issueA = new InventoryIssue
            {
                IssueId = GuidHelper.NewId(), IssueCode = "ISS-A", IssueDate = serviceDate, WarehouseId = warehouse.WarehouseId,
                ReconciliationBatchId = batchAId, IssuedBy = actor.UserId, ReceivedBy = actor.UserId, ReceivedAt = DateTime.UtcNow, CreatedAt = DateTime.UtcNow,
                Inventoryissuelines = [new InventoryIssueLine { IssueLineId = GuidHelper.NewId(), ReconciliationBatchLineId = lineA.BatchLineId, ReconciliationBatchDailyLineId = lineA.DailyLines.First().DailyLineId, ReconciliationServiceDate = serviceDate, IngredientId = ingredient.IngredientId, UnitId = unit.UnitId, RequestedQty = 4m, IssuedQty = 5m }],
            };
            var issueB = new InventoryIssue
            {
                IssueId = GuidHelper.NewId(), IssueCode = "ISS-B", IssueDate = serviceDate, WarehouseId = warehouse.WarehouseId,
                ReconciliationBatchId = batchBId, IssuedBy = actor.UserId, ReceivedBy = actor.UserId, ReceivedAt = DateTime.UtcNow, CreatedAt = DateTime.UtcNow,
                Inventoryissuelines = [new InventoryIssueLine { IssueLineId = GuidHelper.NewId(), ReconciliationBatchLineId = lineB.BatchLineId, ReconciliationBatchDailyLineId = lineB.DailyLines.First().DailyLineId, ReconciliationServiceDate = serviceDate, IngredientId = ingredient.IngredientId, UnitId = unit.UnitId, RequestedQty = 6m, IssuedQty = 6m }],
            };
            var defaultIssue = new InventoryIssue
            {
                IssueId = GuidHelper.NewId(), IssueCode = "ISS-DEFAULT", IssueDate = serviceDate, WarehouseId = warehouse.WarehouseId,
                MaterialRequestId = req.RequestId, IssuedBy = actor.UserId, CreatedAt = DateTime.UtcNow,
            };
            var returnA = new InventoryReturn
            {
                ReturnId = GuidHelper.NewId(), ReturnCode = "RET-A", ReturnDate = serviceDate, ReturnType = "RETURN",
                WarehouseId = warehouse.WarehouseId, IssueId = issueA.IssueId, Reason = "Trả dư lô A", CreatedBy = actor.UserId,
                CreatedAt = DateTime.UtcNow, ReceivedBy = actor.UserId, ReceivedAt = DateTime.UtcNow,
                Inventoryreturnlines = [new InventoryReturnLine { ReturnLineId = GuidHelper.NewId(), IngredientId = ingredient.IngredientId, UnitId = unit.UnitId, SourceIssueLineId = issueA.Inventoryissuelines.First().IssueLineId, Quantity = 1m }],
            };
            seedDb.Inventoryissues.AddRange(issueA, issueB, defaultIssue);
            seedDb.Inventoryreturns.Add(returnA);
            seedDb.Auditlogs.AddRange(
                new AuditLog { AuditId = GuidHelper.NewId(), ChangedAt = DateTime.UtcNow, ChangedBy = actor.UserId, BusinessArea = "RECONCILIATION", EntityName = nameof(ReconciliationBatch), EntityId = batchAId, FieldName = "Status", OldValue = "READY", NewValue = "IN_PROGRESS", Reason = "Lô A audit" },
                new AuditLog { AuditId = GuidHelper.NewId(), ChangedAt = DateTime.UtcNow, ChangedBy = actor.UserId, BusinessArea = "RECONCILIATION", EntityName = nameof(ReconciliationBatch), EntityId = batchBId, FieldName = "Status", OldValue = "READY", NewValue = "IN_PROGRESS", Reason = "Lô B audit" },
                new AuditLog { AuditId = GuidHelper.NewId(), ChangedAt = DateTime.UtcNow, ChangedBy = actor.UserId, BusinessArea = "Inventory", EntityName = nameof(InventoryIssue), EntityId = defaultIssue.IssueId, FieldName = "Status", NewValue = "ISSUED", Reason = "DEFAULT audit" });
            await seedDb.SaveChangesAsync();
        }

        await using var queryDb = fixture.CreateContext();
        var scopedAudits = await (await new MrxAuditScopeQuery(queryDb).ApplyScopedAsync(queryDb.Auditlogs.AsNoTracking(), batchAId))
            .Select(a => a.Reason)
            .ToListAsync();
        scopedAudits.Should().Equal("Lô A audit");

        var historyQuery = new MrxTransactionHistoryQuery(queryDb);
        var page = await historyQuery.GetPageAsync(batchAId, null, null, new PagedRequestDto { PageNumber = 1, PageSize = 10 }, CancellationToken.None);
        page.TotalCount.Should().Be(2);
        page.Items.Select(i => i.DocumentCode).Should().BeEquivalentTo(["ISS-A", "RET-A"]);
    }

    [MySqlDisposableFact]
    public async Task BaselineSql_Plus_InitEfHistory_Plus_MigrateAsync_ReplaysCleanlyOnEmptyDisposableMySqlDatabase()
    {
        var baseConnectionString = LocalMySqlTestEnvironment.TryResolveBaseConnectionString()
            ?? throw new InvalidOperationException("Local MySQL connection string unavailable.");
        var dbName = $"ipc_mrx_test_{Guid.NewGuid():N}"[..29];
        DatabaseClonePolicy.ValidateDisposableTestTarget(dbName);

        var rootDir = FindRepoRoot();
        var baselineSql = await File.ReadAllTextAsync(Path.Combine(rootDir, "backend", "database", "IPCmanagement.sql"));
        var initEfSql = await File.ReadAllTextAsync(Path.Combine(rootDir, "backend", "database", "Init_EF_History_For_Old_DB.sql"));

        var adminBuilder = new MySqlConnectionStringBuilder(baseConnectionString) { Database = string.Empty };
        var targetBuilder = new MySqlConnectionStringBuilder(baseConnectionString) { Database = dbName };

        await using (var adminConn = new MySqlConnection(adminBuilder.ConnectionString))
        {
            await adminConn.OpenAsync();
            await using var createCmd = new MySqlCommand($"CREATE DATABASE `{dbName}` CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci;", adminConn);
            await createCmd.ExecuteNonQueryAsync();
        }

        try
        {
            await using (var targetConn = new MySqlConnection(targetBuilder.ConnectionString))
            {
                await targetConn.OpenAsync();
                await using (var cmd1 = new MySqlCommand(baselineSql, targetConn)) { await cmd1.ExecuteNonQueryAsync(); }
                await using (var cmd2 = new MySqlCommand(initEfSql, targetConn)) { await cmd2.ExecuteNonQueryAsync(); }
                const string preIncludedMigrationsSql = """
                    INSERT IGNORE INTO `__EFMigrationsHistory` (`MigrationId`, `ProductVersion`) VALUES
                      ('20260702072352_AddProductionPlanUpdatedAt', '9.0.16'),
                      ('20260702124738_AddSupplierQuotations', '9.0.16'),
                      ('20260702164531_AddPurchaseOrders', '9.0.16');
                    """;
                await using (var cmd3 = new MySqlCommand(preIncludedMigrationsSql, targetConn)) { await cmd3.ExecuteNonQueryAsync(); }
            }

            var options = new DbContextOptionsBuilder<IpcManagementContext>()
                .UseMySql(targetBuilder.ConnectionString, ServerVersion.AutoDetect(targetBuilder.ConnectionString))
                .Options;
            await using var ctx = new IpcManagementContext(options);
            await ctx.Database.MigrateAsync();

            var pending = await ctx.Database.GetPendingMigrationsAsync();
            pending.Should().BeEmpty();
            var applied = await ctx.Database.GetAppliedMigrationsAsync();
            applied.Should().Contain(m => m.Contains("PreserveMrxSupplierGroupAuditTime", StringComparison.Ordinal));
        }
        finally
        {
            await using var cleanupConn = new MySqlConnection(adminBuilder.ConnectionString);
            await cleanupConn.OpenAsync();
            await using var dropCmd = new MySqlCommand($"DROP DATABASE IF EXISTS `{dbName}`;", cleanupConn);
            await dropCmd.ExecuteNonQueryAsync();
        }
    }

    private static IOperationalWarehouseResolver CreateWarehouseResolver(IpcManagementContext context)
        => new OperationalWarehouseResolver(new WarehouseRepository(context), new ConfigurationBuilder().Build());

    private static SystemOperationRequestContext MrxContext(string operationKey, long expectedModeVersion) => new()
    {
        Mode = SystemOperationEligibility.MaterialReconciliation,
        OperationKey = operationKey,
        ExpectedModeVersion = expectedModeVersion,
        Disposition = OperationDisposition.ReconciliationOnly,
    };

    private static InventoryIssueService CreateIssueService(IpcManagementContext db, SystemOperationRequestContext reqCtx)
        => new(
            new InventoryIssueRepository(db),
            new UnitOfWork(db),
            new StockLedgerService(new CurrentStockRepository(db), new StockMovementRepository(db), db),
            new EfTransactionRunner(db, reqCtx, new SystemOperationModeGuard(db)),
            CreateWarehouseResolver(db),
            new MaterialRequestCompletionTransitionService(db),
            db,
            reqCtx,
            new SystemOperationModeGuard(db));

    private static InventoryReturnService CreateReturnService(IpcManagementContext db, SystemOperationRequestContext reqCtx)
        => new(
            new InventoryReturnRepository(db),
            new InventoryIssueRepository(db),
            new UnitOfWork(db),
            new StockLedgerService(new CurrentStockRepository(db), new StockMovementRepository(db), db),
            new EfTransactionRunner(db, reqCtx, new SystemOperationModeGuard(db)),
            CreateWarehouseResolver(db),
            db,
            reqCtx);

    private static string FindRepoRoot()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null)
        {
            if (File.Exists(Path.Combine(current.FullName, "backend", "database", "IPCmanagement.sql")))
            {
                return current.FullName;
            }
            current = current.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate backend/database/IPCmanagement.sql.");
    }
}
