using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using FluentAssertions;
using IPCManagement.Api.Data;
using IPCManagement.Api.Data.Repositories;
using IPCManagement.Api.Data.Transactions;
using IPCManagement.Api.Exceptions;
using IPCManagement.Api.Features.Catalog.Contracts;
using IPCManagement.Api.Features.Catalog.Services;
using IPCManagement.Api.Features.Inventory.Contracts;
using IPCManagement.Api.Features.Inventory.Services;
using IPCManagement.Api.Features.Reconciliation.Contracts;
using IPCManagement.Api.Features.Reconciliation.Controllers;
using IPCManagement.Api.Features.Reconciliation.Services;
using IPCManagement.Api.Features.SystemOperation.Services;
using IPCManagement.Api.Helpers;
using IPCManagement.Api.Models.Entities;
using IPCManagement.Api.Security;
using IPCManagement.Api.Shared.Contracts;
using IPCManagement.Api.Tests.Infrastructure;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace IPCManagement.Api.Tests;

public sealed class MrxPhase4CoverageGapTests
{
    [Theory]
    [InlineData("Purchasing")]
    [InlineData("PURCHASING")]
    [InlineData("PurchaseStaff")]
    [InlineData("Thu mua")]
    public async Task PurchasingRole_HasZeroReconciliationPermissions_AndIsDeniedEveryMrxControllerPolicy(string roleName)
    {
        var permissions = AuthorizationPolicies.ResolvePermissions(roleName);
        permissions.Should().NotContain(permission => permission.StartsWith("reconciliation.", StringComparison.OrdinalIgnoreCase));

        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Development" });
        builder.Services.AddAuthorization(options =>
        {
            options.AddPolicy(AuthorizationPolicies.AdminAccess, p => p.RequireAuthenticatedUser().RequireRole(AuthorizationPolicies.AdminRoles));
            options.AddPolicy(AuthorizationPolicies.CatalogAccess, p => p.RequireAuthenticatedUser().RequireRole(AuthorizationPolicies.CatalogRoles));
            options.AddPolicy(AuthorizationPolicies.CoordinationAccess, p => p.RequireAuthenticatedUser().RequireRole(AuthorizationPolicies.CoordinationRoles));
            options.AddPolicy(AuthorizationPolicies.PurchaseAccess, p => p.RequireAuthenticatedUser().RequireRole(AuthorizationPolicies.PurchaseRoles));
            options.AddPolicy(AuthorizationPolicies.WarehouseAccess, p => p.RequireAuthenticatedUser().RequireRole(AuthorizationPolicies.WarehouseRoles));
            options.AddPolicy(AuthorizationPolicies.ReconciliationReadAccess, p => p.RequireAuthenticatedUser().RequireRole(AuthorizationPolicies.ReconciliationReadRoles));
            options.AddPolicy(AuthorizationPolicies.ReconciliationTransactionHistoryAccess, p => p.RequireAuthenticatedUser().RequireRole(AuthorizationPolicies.ReconciliationTransactionHistoryRoles));
            options.AddPolicy(AuthorizationPolicies.ReconciliationRegisterReadAccess, p => p.RequireAuthenticatedUser().RequireRole(AuthorizationPolicies.ReconciliationRegisterReadRoles));
            options.AddPolicy(AuthorizationPolicies.ReconciliationSourceReadAccess, p => p.RequireAuthenticatedUser().RequireRole(AuthorizationPolicies.ReconciliationSourceReadRoles));
            options.AddPolicy(AuthorizationPolicies.ReconciliationSourceEditAccess, p => p.RequireAuthenticatedUser().RequireRole(AuthorizationPolicies.ReconciliationSourceEditRoles));
            options.AddPolicy(AuthorizationPolicies.ReconciliationWarehouseReadAccess, p => p.RequireAuthenticatedUser().RequireRole(AuthorizationPolicies.ReconciliationWarehouseReadRoles));
            options.AddPolicy(AuthorizationPolicies.ReconciliationFrozenBomReadAccess, p => p.RequireAuthenticatedUser().RequireRole(AuthorizationPolicies.ReconciliationWarehouseReadRoles.Concat(AuthorizationPolicies.ReconciliationSourceReadRoles)));
            options.AddPolicy(AuthorizationPolicies.ReconciliationKitchenAccess, p => p.RequireAuthenticatedUser().RequireRole(AuthorizationPolicies.ReconciliationKitchenRoles));
            options.AddPolicy(AuthorizationPolicies.ReconciliationDispositionAccess, p => p.RequireAuthenticatedUser().RequireRole(AuthorizationPolicies.ReconciliationDecisionRoles));
            options.AddPolicy(AuthorizationPolicies.ReconciliationCompleteAccess, p => p.RequireAuthenticatedUser().RequireRole(AuthorizationPolicies.ReconciliationDecisionRoles));
            options.AddPolicy(AuthorizationPolicies.ReconciliationSupplementalDemandReadAccess, p => p.RequireAuthenticatedUser().RequireRole(AuthorizationPolicies.ReconciliationSupplementalDemandReadRoles));
            options.AddPolicy(AuthorizationPolicies.ReconciliationSupplementalDemandWriteAccess, p => p.RequireAuthenticatedUser().RequireRole(AuthorizationPolicies.ReconciliationSupplementalDemandWriteRoles));
            options.AddPolicy(AuthorizationPolicies.ReconciliationSupplementalDemandApproveAccess, p => p.RequireAuthenticatedUser().RequireRole(AuthorizationPolicies.ReconciliationDecisionRoles));
        });
        builder.Services.AddControllers().AddApplicationPart(typeof(ReconciliationBatchesController).Assembly);
        await using var app = builder.Build();
        var auth = app.Services.GetRequiredService<IAuthorizationService>();
        var descriptors = app.Services.GetRequiredService<IActionDescriptorCollectionProvider>();
        var user = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString()), new Claim(ClaimTypes.Role, roleName)],
            "Test"));

        var mrxActions = descriptors.ActionDescriptors.Items.OfType<ControllerActionDescriptor>()
            .Where(d => d.ControllerTypeInfo.Namespace?.Contains(".Features.Reconciliation.", StringComparison.Ordinal) == true)
            .ToArray();
        mrxActions.Should().NotBeEmpty();

        foreach (var action in mrxActions)
        {
            var policies = action.MethodInfo.GetCustomAttributes(true).OfType<AuthorizeAttribute>()
                .Concat(action.ControllerTypeInfo.GetCustomAttributes(true).OfType<AuthorizeAttribute>())
                .Select(attr => attr.Policy)
                .Where(policy => !string.IsNullOrWhiteSpace(policy))
                .Distinct(StringComparer.Ordinal)
                .ToArray();

            if (action.ControllerName == "ReconciliationActuals" && action.ActionName == nameof(ReconciliationActualsController.Purchased))
            {
                // Retired endpoint deliberately retains PurchaseAccess to return 410 Gone for purchasing callers.
                continue;
            }

            policies.Should().NotBeEmpty($"{action.ControllerName}.{action.ActionName} must require an explicit authorization policy");
            foreach (var policy in policies)
            {
                var decision = await auth.AuthorizeAsync(user, resource: null, policyName: policy!);
                decision.Succeeded.Should().BeFalse($"Purchasing role '{roleName}' must not satisfy policy '{policy}' on {action.ControllerName}.{action.ActionName}");
            }
        }
    }

    [Fact]
    public async Task All17MrxSupplierGroupCodes_RoundtripWithOptimisticConcurrencyAndAuditTrail()
    {
        MrxSupplierGroups.Labels.Should().HaveCount(17);

        await using var sqlite = SqliteRelationalTestDatabase.Create();
        byte[] actorId;
        string ingredientId;
        await using (var seed = sqlite.CreateContext())
        {
            var actor = seed.EnsureUser();
            var warehouse = seed.EnsureWarehouse(isOperationalActive: true);
            var unit = seed.EnsureUnit(code: "KG", name: "Kilogram");
            var ingredient = seed.EnsureIngredient(unitId: unit.UnitId, warehouseId: warehouse.WarehouseId);
            seed.Systemoperationmodes.Add(new SystemOperationMode
            {
                Id = 1,
                Mode = SystemOperationEligibility.MaterialReconciliation,
                Version = 1,
                UpdatedAt = DateTime.UtcNow,
                UpdatedBy = actor.UserId,
            });
            await seed.SaveChangesAsync();
            actorId = actor.UserId;
            ingredientId = GuidHelper.ToGuidString(ingredient.IngredientId);
        }

        string? expectedCode = null;
        var orderedCodes = MrxSupplierGroups.Labels.Keys.ToList();
        await using (var db = sqlite.CreateContext())
        {
            var op = new SystemOperationRequestContext
            {
                Mode = SystemOperationEligibility.MaterialReconciliation,
                OperationKey = "ingredients.updatemrxsuppliergroup",
                ExpectedModeVersion = 1,
                Disposition = OperationDisposition.ReconciliationOnly,
            };
            var service = new IngredientService(
                new IngredientRepository(db),
                new OperationalWarehouseResolver(new WarehouseRepository(db), new ConfigurationBuilder().Build()),
                db,
                new EfTransactionRunner(db, op, new SystemOperationModeGuard(db)),
                op);

            foreach (var nextCode in orderedCodes)
            {
                var updated = await service.UpdateMrxSupplierGroupAsync(
                    ingredientId,
                    new UpdateMrxSupplierGroupRequest { ExpectedCode = expectedCode, Code = nextCode },
                    actorId,
                    CancellationToken.None);
                updated.Should().NotBeNull();
                updated!.Code.Should().Be(nextCode);
                updated.Label.Should().Be(MrxSupplierGroups.Labels[nextCode]);

                var fetched = await service.GetByIdAsync(ingredientId);
                fetched!.MrxSupplierGroup.Should().Be(updated);
                expectedCode = nextCode;
            }

            var conflict = async () => await service.UpdateMrxSupplierGroupAsync(
                ingredientId,
                new UpdateMrxSupplierGroupRequest { ExpectedCode = null, Code = "PRODUCE" },
                actorId,
                CancellationToken.None);
            await conflict.Should().ThrowAsync<ResourceConflictException>();

            var cleared = await service.UpdateMrxSupplierGroupAsync(
                ingredientId,
                new UpdateMrxSupplierGroupRequest { ExpectedCode = expectedCode, Code = null },
                actorId,
                CancellationToken.None);
            cleared.Should().Be(new MrxSupplierGroupDto(null, "Chưa phân nhóm"));

            var history = await service.GetMrxSupplierGroupHistoryAsync(
                ingredientId,
                new PagedRequestDto { PageNumber = 1, PageSize = 50 },
                CancellationToken.None);
            history!.TotalCount.Should().Be(18);
            history.Items.Should().HaveCount(18);
            history.Items.First().PreviousGroupLabel.Should().Be(MrxSupplierGroups.Labels[orderedCodes[^1]]);
            history.Items.First().NewGroupLabel.Should().Be("Chưa phân nhóm");
        }

        await using (var verify = sqlite.CreateContext())
        {
            var audits = await verify.Auditlogs.AsNoTracking()
                .Where(log => log.BusinessArea == MrxSupplierGroups.AuditBusinessArea)
                .ToListAsync();
            audits.Should().HaveCount(18);
            audits.Should().OnlyContain(log => log.MrxSupplierGroupChangedAt != null);
        }
    }

    [Fact]
    public async Task PostReturnInvalidation_BlocksCompletionUntilReDisposed_AndLeavesPhysicalStockUntouched()
    {
        await using var sqlite = SqliteRelationalTestDatabase.Create();
        var serviceDate = new DateOnly(2026, 9, 14);
        byte[] actorId;
        byte[] warehouseId;
        byte[] ingredientId;
        byte[] unitId;
        byte[] batchId;
        byte[] issueId;
        byte[] issueLineId;
        byte[] dailyLineId;
        await using (var seed = sqlite.CreateContext())
        {
            var actor = seed.EnsureUser();
            var warehouse = seed.EnsureWarehouse(isOperationalActive: true);
            var unit = seed.EnsureUnit(code: "KG", name: "Kilogram");
            var ingredient = seed.EnsureIngredient(unitId: unit.UnitId, warehouseId: warehouse.WarehouseId);
            var customer = seed.EnsureCustomer();
            var menuVersion = seed.EnsureMenuVersion(customerId: customer.CustomerId, createdBy: actor.UserId, weekStartDate: serviceDate);
            var importBatch = seed.EnsureQuantityImportBatch(menuVersionId: menuVersion.MenuVersionId, importedBy: actor.UserId);

            batchId = GuidHelper.NewId();
            var batchLineId = GuidHelper.NewId();
            dailyLineId = GuidHelper.NewId();
            seed.Reconciliationbatches.Add(new ReconciliationBatch
            {
                BatchId = batchId,
                MenuVersionId = menuVersion.MenuVersionId,
                QuantityImportBatchId = importBatch.ImportBatchId,
                Status = "IN_PROGRESS",
                Version = 3,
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
            });

            issueId = GuidHelper.NewId();
            issueLineId = GuidHelper.NewId();
            seed.Inventoryissues.Add(new InventoryIssue
            {
                IssueId = issueId,
                IssueCode = "ISS-RET-CHAIN",
                IssueDate = serviceDate,
                WarehouseId = warehouse.WarehouseId,
                ReconciliationBatchId = batchId,
                IssuedBy = actor.UserId,
                ReceivedBy = actor.UserId,
                ReceivedAt = DateTime.UtcNow,
                CreatedAt = DateTime.UtcNow,
                Inventoryissuelines =
                [
                    new InventoryIssueLine
                    {
                        IssueLineId = issueLineId,
                        ReconciliationBatchLineId = batchLineId,
                        ReconciliationBatchDailyLineId = dailyLineId,
                        ReconciliationServiceDate = serviceDate,
                        IngredientId = ingredient.IngredientId,
                        UnitId = unit.UnitId,
                        RequestedQty = 2m,
                        IssuedQty = 5m,
                    },
                ],
            });
            seed.Reconciliationdailydispositions.Add(new ReconciliationDailyDisposition
            {
                DispositionId = GuidHelper.NewId(),
                DailyLineId = dailyLineId,
                Category = ReconciliationDispositionCategories.AcceptedVariance,
                Reason = "Quyết định ban đầu trước khi trả kho",
                Version = 1,
                DisposedBy = actor.UserId,
                DisposedAt = DateTime.UtcNow.AddMinutes(-5),
            });
            seed.Currentstocks.Add(new CurrentStock
            {
                WarehouseId = warehouse.WarehouseId,
                IngredientId = ingredient.IngredientId,
                UnitId = unit.UnitId,
                CurrentQty = 20m,
                LastUpdated = DateTime.UtcNow,
            });
            seed.Systemoperationmodes.Add(new SystemOperationMode
            {
                Id = 1,
                Mode = SystemOperationEligibility.MaterialReconciliation,
                Version = 1,
                UpdatedAt = DateTime.UtcNow,
                UpdatedBy = actor.UserId,
            });
            await seed.SaveChangesAsync();
            actorId = actor.UserId;
            warehouseId = warehouse.WarehouseId;
            ingredientId = ingredient.IngredientId;
            unitId = unit.UnitId;
        }

        var actorGuid = GuidHelper.ToGuidString(actorId);
        var batchGuid = GuidHelper.ToGuidString(batchId);
        var dailyLineGuid = GuidHelper.ToGuidString(dailyLineId);

        await using (var db = sqlite.CreateContext())
        {
            var reqCtx = new SystemOperationRequestContext
            {
                Mode = SystemOperationEligibility.MaterialReconciliation,
                OperationKey = "inventory.returns.confirm",
                ExpectedModeVersion = 1,
                Disposition = OperationDisposition.ReconciliationOnly,
            };
            var runner = new EfTransactionRunner(db, reqCtx, new SystemOperationModeGuard(db));
            var warehouseResolver = new OperationalWarehouseResolver(new WarehouseRepository(db), new ConfigurationBuilder().Build());
            var returnService = new InventoryReturnService(
                new InventoryReturnRepository(db),
                new InventoryIssueRepository(db),
                new UnitOfWork(db),
                new StockLedgerService(new CurrentStockRepository(db), new StockMovementRepository(db), db),
                runner,
                warehouseResolver,
                db,
                reqCtx);

            var createdReturn = await returnService.CreateAsync(new CreateInventoryReturnRequest
            {
                CommandId = "phase4-ret-1",
                ReturnDate = serviceDate,
                ReturnType = "RETURN",
                WarehouseId = GuidHelper.ToGuidString(warehouseId),
                IssueId = GuidHelper.ToGuidString(issueId),
                Reason = "Trả kho 1kg để kiểm tra chuỗi hoàn tất",
                Lines =
                [
                    new CreateInventoryReturnLineRequest
                    {
                        SourceIssueLineId = GuidHelper.ToGuidString(issueLineId),
                        IngredientId = GuidHelper.ToGuidString(ingredientId),
                        UnitId = GuidHelper.ToGuidString(unitId),
                        Quantity = 1m,
                    },
                ],
            }, actorGuid);
            (await returnService.ConfirmReceiptAsync(createdReturn!.ReturnId, new ConfirmInventoryReturnReceiptRequest
            {
                CommandId = "phase4-ret-confirm-1",
                ExpectedVersion = 0,
            }, actorGuid)).Should().BeTrue();
        }

        await using (var db = sqlite.CreateContext())
        {
            var reqCtx = new SystemOperationRequestContext
            {
                Mode = SystemOperationEligibility.MaterialReconciliation,
                OperationKey = "reconciliation.batches.complete",
                ExpectedModeVersion = 1,
                Disposition = OperationDisposition.ReconciliationOnly,
            };
            var runner = new EfTransactionRunner(db, reqCtx, new SystemOperationModeGuard(db));
            var batches = new ReconciliationBatchService(db, runner, reqCtx);
            var completion = new ReconciliationCompletionService(db, batches, runner, reqCtx);

            var blocked = () => completion.CompleteAsync(batchGuid, new CompleteReconciliationBatchRequest(3), actorGuid);
            await blocked.Should().ThrowAsync<BusinessRuleException>();

            var actuals = new ReconciliationActualService(db, runner, reqCtx);
            var staleExpected = () => actuals.SetDailyDispositionAsync(
                dailyLineGuid,
                new SetReconciliationDispositionRequest(ReconciliationDispositionCategories.AcceptedVariance, "Sai version sau vô hiệu", ExpectedVersion: 1),
                actorGuid);
            await staleExpected.Should().ThrowAsync<DbUpdateConcurrencyException>();

            await actuals.SetDailyDispositionAsync(
                dailyLineGuid,
                new SetReconciliationDispositionRequest(ReconciliationDispositionCategories.AcceptedVariance, "Chấp nhận lại phần vượt còn 2kg sau khi trả 1kg", ExpectedVersion: null),
                actorGuid);

            var completed = await completion.CompleteAsync(batchGuid, new CompleteReconciliationBatchRequest(3), actorGuid);
            completed.Status.Should().Be("COMPLETED");
            completed.Version.Should().Be(4);
        }

        await using (var verify = sqlite.CreateContext())
        {
            var stock = await verify.Currentstocks.AsNoTracking()
                .SingleAsync(x => x.WarehouseId == warehouseId && x.IngredientId == ingredientId);
            stock.CurrentQty.Should().Be(20m);
            (await verify.Stockmovements.AsNoTracking().CountAsync()).Should().Be(0);
            var dispositions = await verify.Reconciliationdailydispositions.AsNoTracking()
                .OrderBy(d => d.Version)
                .ToListAsync();
            dispositions.Select(d => (d.Version, IsInvalidated: d.InvalidatedAt != null)).Should().Equal(
                (1L, true),
                (2L, false));
        }
    }

    [Theory]
    [InlineData(SystemOperationEligibility.Default)]
    [InlineData(SystemOperationEligibility.MaterialReconciliation)]
    public async Task RetiredActualsEndpoints_ReturnHttp410GoneInBothModes(string activeMode)
    {
        await using var sqlite = SqliteRelationalTestDatabase.Create();
        await using (var seed = sqlite.CreateContext())
        {
            var actor = seed.EnsureUser();
            seed.Systemoperationmodes.Add(new SystemOperationMode
            {
                Id = 1,
                Mode = activeMode,
                Version = 1,
                UpdatedAt = DateTime.UtcNow,
                UpdatedBy = actor.UserId,
            });
            await seed.SaveChangesAsync();
        }

        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Development" });
        builder.WebHost.UseTestServer();
        builder.Services
            .AddAuthentication(TestRoleAuthHandler.AuthScheme)
            .AddScheme<AuthenticationSchemeOptions, TestRoleAuthHandler>(TestRoleAuthHandler.AuthScheme, _ => { });
        builder.Services.AddAuthorization(options =>
        {
            options.AddPolicy(AuthorizationPolicies.PurchaseAccess, p => p.RequireAuthenticatedUser().RequireRole(AuthorizationPolicies.PurchaseRoles));
            options.AddPolicy(AuthorizationPolicies.WarehouseAccess, p => p.RequireAuthenticatedUser().RequireRole(AuthorizationPolicies.WarehouseRoles));
            options.AddPolicy(AuthorizationPolicies.ReconciliationDispositionAccess, p => p.RequireAuthenticatedUser().RequireRole(AuthorizationPolicies.ReconciliationDecisionRoles));
        });
        builder.Services.AddScoped(_ => sqlite.CreateContext());
        builder.Services.AddScoped<SystemOperationRequestContext>();
        builder.Services.AddScoped<SystemOperationModeGuard>();
        builder.Services.AddScoped<IEfTransactionRunner>(sp => new EfTransactionRunner(
            sp.GetRequiredService<IpcManagementContext>(),
            sp.GetRequiredService<SystemOperationRequestContext>(),
            sp.GetRequiredService<SystemOperationModeGuard>()));
        builder.Services.AddScoped<ReconciliationActualService>();
        builder.Services.AddScoped<ICurrentUserService>(_ => new CurrentUserService(new ConfigurationBuilder().Build()));
        builder.Services.AddScoped<SystemOperationModeFilter>();
        builder.Services.AddControllers(options => options.Filters.AddService<SystemOperationModeFilter>())
            .AddApplicationPart(typeof(ReconciliationActualsController).Assembly);

        await using var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapControllers();
        await app.StartAsync();

        using var client = app.GetTestClient();
        var lineId = Guid.NewGuid().ToString("D");
        var payload = new UpsertReconciliationActualRequest(5m, null, false, null);

        var purchased = await client.PutAsJsonAsync($"/api/reconciliation/lines/{lineId}/purchased", payload);
        purchased.StatusCode.Should().Be(HttpStatusCode.Gone);
        var purchasedBody = await purchased.Content.ReadFromJsonAsync<ApiResponse>();
        purchasedBody!.Success.Should().BeFalse();

        var issued = await client.PutAsJsonAsync($"/api/reconciliation/lines/{lineId}/issued", payload);
        issued.StatusCode.Should().Be(HttpStatusCode.Gone);
        var issuedBody = await issued.Content.ReadFromJsonAsync<ApiResponse>();
        issuedBody!.Success.Should().BeFalse();
    }

    [Fact]
    public async Task AllPublicApiControllerActions_ClassifyExplicitlyAndIsolateModes()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Development" });
        builder.Services.AddControllers().AddApplicationPart(typeof(ReconciliationBatchesController).Assembly);
        await using var app = builder.Build();
        var descriptors = app.Services.GetRequiredService<IActionDescriptorCollectionProvider>()
            .ActionDescriptors.Items.OfType<ControllerActionDescriptor>().ToArray();
        descriptors.Should().NotBeEmpty();

        var defaultOnlyControllers = new[]
        {
            "MaterialDemand", "ProductionPlans", "CoordinationOrders", "ServiceRunVarianceDeclarations",
            "InventoryReceipts", "Stocktakes", "LegacyLineageDispositions",
            "PurchaseOrders", "PurchaseRequests", "PurchaseWorkflow", "SupplierQuotations", "Suppliers"
        };

        foreach (var action in descriptors)
        {
            var isAnonymous = action.MethodInfo.IsDefined(typeof(AllowAnonymousAttribute), true)
                || action.ControllerTypeInfo.IsDefined(typeof(AllowAnonymousAttribute), true);
            if (isAnonymous) continue;

            var explicitAttr = action.MethodInfo.GetCustomAttributes(true).OfType<SystemOperationAttribute>().FirstOrDefault()
                ?? action.ControllerTypeInfo.GetCustomAttributes(true).OfType<SystemOperationAttribute>().FirstOrDefault();
            var neutral = action.MethodInfo.IsDefined(typeof(SystemOperationNeutralAttribute), true)
                || action.ControllerTypeInfo.IsDefined(typeof(SystemOperationNeutralAttribute), true);
            var disposition = neutral
                ? OperationDisposition.Neutral
                : explicitAttr?.Disposition ?? SystemOperationEligibility.Classify(action.ControllerName, action.ActionName);

            Enum.IsDefined(disposition).Should().BeTrue();

            if (defaultOnlyControllers.Contains(action.ControllerName, StringComparer.OrdinalIgnoreCase))
            {
                disposition.Should().Be(
                    OperationDisposition.ExcludedInMaterialReconciliation,
                    $"{action.ControllerName}.{action.ActionName} must stay isolated from MATERIAL_RECONCILIATION");
            }

            if (action.ControllerTypeInfo.Namespace?.Contains(".Features.Reconciliation.", StringComparison.Ordinal) == true)
            {
                if (action.ControllerName == "ReconciliationActuals" && action.ActionName is "Purchased" or "Issued")
                {
                    disposition.Should().Be(OperationDisposition.Neutral);
                }
                else
                {
                    disposition.Should().NotBe(
                        OperationDisposition.ExcludedInMaterialReconciliation,
                        $"{action.ControllerName}.{action.ActionName} belongs to Reconciliation module");
                }
            }
        }
    }

    private sealed class TestRoleAuthHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        public const string AuthScheme = "Phase4TestAuth";

        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var identity = new ClaimsIdentity(
                [new Claim(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString()), new Claim(ClaimTypes.Role, "Admin")],
                AuthScheme);
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), AuthScheme)));
        }
    }
}
