using System.Data;
using System.Reflection;
using FluentAssertions;
using IPCManagement.Api.Data;
using IPCManagement.Api.Exceptions;
using IPCManagement.Api.Features.Reconciliation.Contracts;
using IPCManagement.Api.Features.Reconciliation.Services;
using IPCManagement.Api.Features.SampleData.Contracts;
using IPCManagement.Api.Features.SampleData.Controllers;
using IPCManagement.Api.Features.SampleData.Services;
using IPCManagement.Api.Helpers;
using IPCManagement.Api.Models.Entities;
using IPCManagement.Api.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Storage;
using IPCManagement.Api.Data.Transactions;

namespace IPCManagement.Api.Tests;

/// <summary>
/// BR-MRX-EDIT-1..9: đường ghi duy nhất cho sửa nguồn MRX (áp dụng trực tiếp, duyệt yêu cầu).
/// Lô có hai ngày 2026-06-15 (đã xuất, khóa) và 2026-06-17 (mở), một nguyên liệu, 100 suất mặn mỗi ngày, BOM 2 kg/suất.
/// </summary>
public sealed class MrxSourceChangeApplierTests
{
    [Fact]
    public async Task Direct_apply_sets_mrx_origin_mode_and_appears_in_source_history()
    {
        await using var scenario = await Scenario.CreateAsync();

        var result = await scenario.Service().ApplyMrxAsync(
            scenario.Request(Servings(OpenDay, 150, 0)),
            scenario.ManagerIdString,
            ManagerRoles);

        result.Status.Should().Be("EXECUTED");
        await using var verify = scenario.Fixture.CreateContext();
        var persisted = await verify.Menuamendments.AsNoTracking().SingleAsync();
        persisted.OriginMode.Should().Be("MATERIAL_RECONCILIATION");

        var history = new ReconciliationSourceHistoryService(verify);
        var page = await history.GetPageAsync(new ReconciliationSourceHistoryPageQuery
        {
            BatchId = GuidHelper.ToGuidString(scenario.Batch.BatchId),
        });
        page.TotalCount.Should().Be(1);
        var entry = Assert.Single(page.Items);
        entry.ChangeRoute.Should().Be("DIRECT");
        entry.Status.Should().Be("APPLIED");

        var detail = await history.GetDetailAsync(entry.EventId);
        detail.Should().NotBeNull();
        detail!.Materials.TotalCount.Should().Be(1);
        var material = Assert.Single(detail.Materials.Items);
        material.PreviousQuantity.Should().Be(200m);
        material.NewQuantity.Should().Be(300m);
        material.IsApplied.Should().BeTrue();
    }

    [Fact]
    public async Task Reimport_apply_enforces_mrx_origin_mode_and_rejects_existing_default_amendment()
    {
        await using var scenario = await Scenario.CreateAsync(batchStatus: "DRAFT", initialIssue: false);
        var applier = new MrxSourceChangeApplier(scenario.Context);
        var preview = await applier.PreviewAsync(scenario.Request(Servings(OpenDay, 150, 0)));

        var defaultInitializedAmendment = new MenuAmendment
        {
            MenuAmendmentId = GuidHelper.NewId(),
            CustomerId = scenario.OpenPlanLine.CustomerId,
            WeekStartDate = LockedDay,
            BaseMenuVersionId = scenario.BaseVersion.MenuVersionId,
            // Caller omits OriginMode so entity property defaults to "DEFAULT".
            Status = "PENDING_REVIEW",
            Reason = "Import lại thực đơn trong MRX",
            ImpactSnapshotJson = System.Text.Json.JsonSerializer.Serialize(preview),
            CreatedBy = scenario.ManagerId,
            CreatedAt = DateTime.UtcNow,
        };

        var applied = await applier.ApplyAsync(
            defaultInitializedAmendment,
            scenario.ManagerId,
            "MANAGER",
            MrxSourceChangeApplier.ReimportMode,
            scenario.Batch.Version,
            CancellationToken.None);

        applied.Status.Should().Be("EXECUTED");
        await using (var verify = scenario.Fixture.CreateContext())
        {
            var persisted = await verify.Menuamendments.AsNoTracking()
                .SingleAsync(item => item.MenuAmendmentId == defaultInitializedAmendment.MenuAmendmentId);
            persisted.OriginMode.Should().Be("MATERIAL_RECONCILIATION");

            var history = new ReconciliationSourceHistoryService(verify);
            var page = await history.GetPageAsync(new ReconciliationSourceHistoryPageQuery
            {
                BatchId = GuidHelper.ToGuidString(scenario.Batch.BatchId),
            });
            page.Items.Should().ContainSingle(item => item.EventId == $"amendment:{GuidHelper.ToGuidString(defaultInitializedAmendment.MenuAmendmentId)}");
        }

        var existingDefaultAmendment = new MenuAmendment
        {
            MenuAmendmentId = GuidHelper.NewId(),
            CustomerId = scenario.OpenPlanLine.CustomerId,
            WeekStartDate = LockedDay,
            BaseMenuVersionId = scenario.BaseVersion.MenuVersionId,
            OriginMode = "DEFAULT",
            Status = "PENDING_REVIEW",
            Reason = "Yêu cầu thuộc chế độ DEFAULT",
            ImpactSnapshotJson = System.Text.Json.JsonSerializer.Serialize(preview),
            CreatedBy = scenario.CoordinatorId,
            CreatedAt = DateTime.UtcNow,
        };
        scenario.Context.Menuamendments.Add(existingDefaultAmendment);
        await scenario.Context.SaveChangesAsync();

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => applier.ApplyAsync(
            existingDefaultAmendment,
            scenario.ManagerId,
            "MANAGER",
            MrxSourceChangeApplier.ApprovedRequestMode,
            scenario.Batch.Version + 1,
            CancellationToken.None));
    }

    [Fact]
    public async Task Direct_apply_retries_with_fresh_input_after_rolled_back_save()
    {
        await using var scenario = await Scenario.CreateAsync();
        var failOnce = new FailFirstSourceSave();
        await using var context = new IpcManagementContext(new DbContextOptionsBuilder<IpcManagementContext>()
            .UseSqlite(scenario.Context.Database.GetDbConnection()).AddInterceptors(failOnce).Options);
        var strategy = new SourceRetryStrategy(context);
        var runner = new EfTransactionRunner(context, () => strategy);
        var result = await new MenuAmendmentService(context, runner).ApplyMrxAsync(
            scenario.Request(Servings(OpenDay, 150, 0)), scenario.ManagerIdString, ManagerRoles);
        result.Status.Should().Be("EXECUTED");
        failOnce.Saves.Should().BeGreaterThan(1);
        context.ChangeTracker.Clear();
        (await context.Menuamendments.SingleAsync()).Status.Should().Be("EXECUTED");
        (await context.Menuversions.CountAsync(x => x.CustomerId == scenario.BaseVersion.CustomerId
            && x.WeekStartDate == LockedDay)).Should().Be(2);
        (await context.Reconciliationsourcerevisions.CountAsync()).Should().Be(1);
        (await context.Reconciliationbatchdailylines.SingleAsync(x => x.DailyLineId == scenario.OpenDaily.DailyLineId))
            .RequiredQuantity.Should().Be(300m);
    }

    private sealed class SourceRetryFailure : Exception;
    private sealed class SourceRetryStrategy(DbContext context) : ExecutionStrategy(context, 1, TimeSpan.Zero)
    {
        protected override bool ShouldRetryOn(Exception exception) => exception is SourceRetryFailure;
    }
    private sealed class FailFirstSourceSave : SaveChangesInterceptor
    {
        public int Saves { get; private set; }
        public override ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData, int result,
            CancellationToken cancellationToken = default)
        {
            if (++Saves == 1) throw new SourceRetryFailure();
            return ValueTask.FromResult(result);
        }
    }

    internal static readonly DateOnly LockedDay = new(2026, 6, 15);
    internal static readonly DateOnly OpenDay = new(2026, 6, 17);
    private static readonly string[] ManagerRoles = ["Quản lý"];

    [Fact]
    public async Task Manager_direct_apply_updates_open_day()
    {
        await using var scenario = await Scenario.CreateAsync();
        var originalMenu = await scenario.Context.Menus.SingleAsync(item => item.MenuId == scenario.OpenMenuId);
        var originalName = new string('Đ', 200);
        originalMenu.MenuName = originalName;
        var historicalMenuId = GuidHelper.NewId();
        var reservedLegacyCode = $"{originalMenu.MenuCode}-A02";
        scenario.Context.Menus.Add(new Menu
        {
            MenuId = historicalMenuId,
            MenuCode = reservedLegacyCode,
            MenuName = "Phiên bản thực đơn lịch sử",
            IsActive = false
        });
        await scenario.Context.SaveChangesAsync();

        var result = await scenario.Service().ApplyMrxAsync(scenario.Request(Servings(OpenDay, 150, 0)), scenario.ManagerIdString, ManagerRoles);

        result.Status.Should().Be("EXECUTED");
        await using var verify = scenario.Fixture.CreateContext();
        var currentSchedule = await verify.Menuschedules.AsNoTracking().Include(item => item.Menu)
            .SingleAsync(item => item.MenuScheduleId == scenario.OpenPlanLine.MenuScheduleId);
        currentSchedule.MenuId.Should().NotEqual(scenario.OpenMenuId);
        currentSchedule.Menu.MenuCode.Should().NotBe(reservedLegacyCode);
        currentSchedule.Menu.MenuCode.Length.Should().BeLessThanOrEqualTo(50);
        (await verify.Menus.AsNoTracking().SingleAsync(item => item.MenuId == historicalMenuId)).MenuCode
            .Should().Be(reservedLegacyCode);
        currentSchedule.Menu.MenuName.Should().Be(originalName, "amendments must not grow a valid menu name beyond its persisted limit");
        (await verify.Menus.AsNoTracking().SingleAsync(item => item.MenuId == scenario.OpenMenuId)).MenuName.Should().Be(originalName);
        var openPlan = await verify.Mealquantityplanlines.AsNoTracking().SingleAsync(item => item.QuantityPlanLineId == scenario.OpenPlanLine.QuantityPlanLineId);
        openPlan.SavoryServings.Should().Be(150);
        openPlan.VegetarianServings.Should().Be(0);
        openPlan.FinalServings.Should().Be(150);
        var openDaily = await verify.Reconciliationbatchdailylines.AsNoTracking().SingleAsync(item => item.DailyLineId == scenario.OpenDaily.DailyLineId);
        openDaily.RequiredQuantity.Should().Be(300m);
        openDaily.Version.Should().Be(2);
        var lockedDaily = await verify.Reconciliationbatchdailylines.AsNoTracking().SingleAsync(item => item.DailyLineId == scenario.LockedDaily.DailyLineId);
        lockedDaily.RequiredQuantity.Should().Be(200m);
        lockedDaily.Version.Should().Be(1);
        (await verify.Reconciliationbatchlines.AsNoTracking().SingleAsync()).RequiredQuantity.Should().Be(500m);
        var contributor = await verify.Reconciliationbatchcontributors.AsNoTracking()
            .SingleAsync(item => item.DailyLineId == scenario.OpenDaily.DailyLineId && item.InvalidatedAt == null);
        contributor.FrozenServings.Should().Be(150);
        contributor.FrozenBomUnitToBaseRate.Should().Be(1m);
        contributor.FrozenCanonicalUnitToBaseRate.Should().Be(1m);
        var lockedContributor = await verify.Reconciliationbatchcontributors.AsNoTracking()
            .SingleAsync(item => item.DailyLineId == scenario.LockedDaily.DailyLineId);
        lockedContributor.FrozenBomUnitToBaseRate.Should().BeNull("locked historical evidence is not backfilled");
        var batch = await verify.Reconciliationbatches.AsNoTracking().SingleAsync();
        batch.Version.Should().Be(2);
        batch.MenuVersionId.Should().Equal(GuidHelper.ParseGuidString(result.AppliedMenuVersionId)!);
        var revision = await verify.Reconciliationsourcerevisions.AsNoTracking().SingleAsync();
        revision.AppliedByRole.Should().Be("MANAGER");
        revision.ApplyMode.Should().Be("DIRECT");
        revision.AppliedBy.Should().Equal(scenario.ManagerId);
        var amendment = await verify.Menuamendments.AsNoTracking().SingleAsync();
        amendment.Status.Should().Be("EXECUTED");
        amendment.CreatedBy.Should().Equal(scenario.ManagerId);
        amendment.ExecutedBy.Should().Equal(scenario.ManagerId);
        var savoryAudit = await verify.Auditlogs.AsNoTracking().SingleAsync(item =>
            item.EntityName == nameof(MealQuantityPlanLine) && item.FieldName == nameof(MealQuantityPlanLine.SavoryServings));
        savoryAudit.OldValue.Should().Be("100");
        savoryAudit.NewValue.Should().Be("150");
        savoryAudit.Reason.Should().Be(Scenario.Reason);
        savoryAudit.EntityId.Should().Equal(scenario.OpenPlanLine.QuantityPlanLineId);
        (await verify.Auditlogs.AsNoTracking().AnyAsync(item => item.FieldName == nameof(MealQuantityPlanLine.VegetarianServings))).Should().BeFalse();
        result.LockedDates.Should().Equal(LockedDay);
        result.MaterialImpact.Should().ContainSingle().Which.Should().Be(
            new MrxMaterialImpactDto(OpenDay, "ING", "Ingredient", "kg", 200m, 300m));
    }

    [Fact]
    public async Task First_split_before_batch_creates_source_servings_line()
    {
        await using var scenario = await Scenario.CreateAsync();
        scenario.Context.Inventoryissues.RemoveRange(await scenario.Context.Inventoryissues.ToListAsync());
        scenario.Context.Reconciliationbatches.RemoveRange(await scenario.Context.Reconciliationbatches.ToListAsync());
        scenario.Context.Mealquantityplanlines.Remove(scenario.OpenPlanLine);
        scenario.Context.Mealquantityplans.Remove(await scenario.Context.Mealquantityplans.SingleAsync(item => item.QuantityPlanId == scenario.OpenPlanLine.QuantityPlanId));
        await scenario.Context.SaveChangesAsync();
        scenario.Context.ChangeTracker.Clear();
        var request = scenario.Request(Servings(OpenDay, 150, 25));
        request.ExpectedBatchVersion = null;

        var result = await scenario.Service().ApplyMrxAsync(request, scenario.ManagerIdString, ManagerRoles);

        result.Status.Should().Be("EXECUTED");
        await using var verify = scenario.Fixture.CreateContext();
        var created = await verify.Mealquantityplanlines.AsNoTracking().SingleAsync(item => item.MenuScheduleId == scenario.OpenPlanLine.MenuScheduleId);
        created.SavoryServings.Should().Be(150);
        created.VegetarianServings.Should().Be(25);
        created.FinalServings.Should().Be(175);
    }

    [Fact]
    public async Task Change_touching_locked_day_is_rejected_and_writes_nothing()
    {
        await using var scenario = await Scenario.CreateAsync();
        var before = await scenario.CountsAsync();

        var action = () => scenario.Service().ApplyMrxAsync(
            scenario.Request(Servings(OpenDay, 150, 0), Servings(LockedDay, 120, 0)), scenario.ManagerIdString, ManagerRoles);

        var error = (await action.Should().ThrowAsync<MrxSourceChangeException>()).Which;
        error.Code.Should().Be(MrxErrorCodes.DayLocked);
        error.StatusCode.Should().Be(409);
        error.LockedDates.Should().Equal(LockedDay);
        (await scenario.CountsAsync()).Should().Be(before);
        await scenario.AssertSourceUnchangedAsync();
    }

    [Fact]
    public async Task Unchanged_locked_day_line_is_ignored()
    {
        await using var scenario = await Scenario.CreateAsync();

        // Lưới tuần gửi cả ô của ngày khóa với giá trị y như nguồn: không phải "chạm ngày khóa".
        var result = await scenario.Service().ApplyMrxAsync(
            scenario.Request(Servings(LockedDay, 100, 0), Servings(OpenDay, 150, 0)), scenario.ManagerIdString, ManagerRoles);

        result.Status.Should().Be("EXECUTED");
        result.ImpactLines.Should().ContainSingle().Which.ServiceDate.Should().Be(OpenDay);
        await using var verify = scenario.Fixture.CreateContext();
        var lockedDaily = await verify.Reconciliationbatchdailylines.AsNoTracking().SingleAsync(item => item.DailyLineId == scenario.LockedDaily.DailyLineId);
        lockedDaily.RequiredQuantity.Should().Be(200m);
        lockedDaily.Version.Should().Be(1);
        (await verify.Reconciliationbatchdailylines.AsNoTracking().SingleAsync(item => item.DailyLineId == scenario.OpenDaily.DailyLineId))
            .RequiredQuantity.Should().Be(300m);
        (await verify.Auditlogs.AsNoTracking().CountAsync(item => item.FieldName == nameof(MealQuantityPlanLine.SavoryServings))).Should().Be(1);
    }

    [Fact]
    public async Task Replacement_without_bom_writes_nothing()
    {
        await using var scenario = await Scenario.CreateAsync();
        var before = await scenario.CountsAsync();
        var dishWithoutBom = await scenario.Context.Dishes.AsNoTracking()
            .Where(dish => !scenario.Context.Dishboms.Any(bom => bom.DishId == dish.DishId)).Select(dish => dish.DishId).FirstAsync();

        var action = () => scenario.Service().ApplyMrxAsync(
            scenario.Request(Servings(LockedDay, 100, 0), Dish(OpenDay, dishWithoutBom)), scenario.ManagerIdString, ManagerRoles);

        var error = (await action.Should().ThrowAsync<MrxSourceChangeException>()).Which;
        error.Code.Should().Be(MrxErrorCodes.BomMissing);
        error.StatusCode.Should().Be(422);
        (await scenario.CountsAsync()).Should().Be(before);
        await scenario.AssertSourceUnchangedAsync();
    }

    [Fact]
    public async Task Double_apply_with_same_versions_creates_one_revision()
    {
        await using var scenario = await Scenario.CreateAsync();
        var request = scenario.Request(Servings(OpenDay, 150, 0));
        await scenario.Service().ApplyMrxAsync(request, scenario.ManagerIdString, ManagerRoles);

        await using var secondContext = scenario.Fixture.CreateContext();
        var action = () => new MenuAmendmentService(secondContext).ApplyMrxAsync(request, scenario.ManagerIdString, ManagerRoles);

        (await action.Should().ThrowAsync<MrxSourceChangeException>()).Which.Code.Should().Be(MrxErrorCodes.SourceStale);
        await using var verify = scenario.Fixture.CreateContext();
        (await verify.Reconciliationsourcerevisions.CountAsync()).Should().Be(1);
        (await verify.Menuversions.CountAsync()).Should().Be(2);
        (await verify.Menuamendments.CountAsync()).Should().Be(1);
    }

    [Fact]
    public async Task Completed_batch_is_rejected()
    {
        await using var scenario = await Scenario.CreateAsync();
        (await scenario.Context.Reconciliationbatches.SingleAsync()).Status = "COMPLETED";
        await scenario.Context.SaveChangesAsync();
        scenario.Context.ChangeTracker.Clear();
        var before = await scenario.CountsAsync();

        var action = () => scenario.Service().ApplyMrxAsync(scenario.Request(Servings(OpenDay, 150, 0)), scenario.ManagerIdString, ManagerRoles);

        var error = (await action.Should().ThrowAsync<MrxSourceChangeException>()).Which;
        error.Code.Should().Be(MrxErrorCodes.BatchCompleted);
        error.StatusCode.Should().Be(409);
        (await scenario.CountsAsync()).Should().Be(before);
        await scenario.AssertSourceUnchangedAsync();
    }

    [Fact]
    public async Task Second_edit_after_issue_still_reaches_batch()
    {
        await using var scenario = await Scenario.CreateAsync();
        var first = await scenario.Service().ApplyMrxAsync(scenario.Request(Servings(OpenDay, 150, 0)), scenario.ManagerIdString, ManagerRoles);

        // P2: lần sửa thứ hai dựa trên phiên bản mới và version lô mới vẫn phải tới được lô (tìm theo căn tin × tuần).
        await using var secondContext = scenario.Fixture.CreateContext();
        var second = scenario.Request(Servings(OpenDay, 120, 10));
        second.ExpectedBaseMenuVersionId = first.AppliedMenuVersionId;
        second.ExpectedBatchVersion = 2;
        var result = await new MenuAmendmentService(secondContext).ApplyMrxAsync(second, scenario.ManagerIdString, ManagerRoles);

        result.Status.Should().Be("EXECUTED");
        await using var verify = scenario.Fixture.CreateContext();
        var openDaily = await verify.Reconciliationbatchdailylines.AsNoTracking().SingleAsync(item => item.DailyLineId == scenario.OpenDaily.DailyLineId);
        openDaily.RequiredQuantity.Should().Be(240m);
        openDaily.Version.Should().Be(3);
        (await verify.Reconciliationbatchdailylines.AsNoTracking().SingleAsync(item => item.DailyLineId == scenario.LockedDaily.DailyLineId))
            .RequiredQuantity.Should().Be(200m);
        var batch = await verify.Reconciliationbatches.AsNoTracking().SingleAsync();
        batch.Version.Should().Be(3);
        batch.MenuVersionId.Should().Equal(GuidHelper.ParseGuidString(result.AppliedMenuVersionId)!);
        (await verify.Reconciliationsourcerevisions.CountAsync()).Should().Be(2);
        var openPlan = await verify.Mealquantityplanlines.AsNoTracking().SingleAsync(item => item.QuantityPlanLineId == scenario.OpenPlanLine.QuantityPlanLineId);
        openPlan.FinalServings.Should().Be(130);
        openPlan.VegetarianServings.Should().Be(10);
    }

    [Fact]
    public async Task Approval_after_day_became_locked_sets_correction_required()
    {
        await using var scenario = await Scenario.CreateAsync();
        var submitted = await scenario.Service().SubmitMrxAsync(scenario.Request(Servings(OpenDay, 150, 0)), scenario.CoordinatorIdString);
        submitted.Status.Should().Be("PENDING_REVIEW");
        // Thủ kho xuất ngày 17 sau khi Điều phối gửi yêu cầu.
        await scenario.AddIssueAsync(OpenDay);

        await using var approverContext = scenario.Fixture.CreateContext();
        var action = () => new MenuAmendmentService(approverContext).DecideMrxAsync(
            submitted.MenuAmendmentId, new ReviewMenuAmendmentRequest { Approved = true }, scenario.ManagerIdString, ManagerRoles);

        var error = (await action.Should().ThrowAsync<MrxSourceChangeException>()).Which;
        error.Code.Should().Be(MrxErrorCodes.DayLocked);
        error.LockedDates.Should().Equal(OpenDay);
        await using var verify = scenario.Fixture.CreateContext();
        var amendment = await verify.Menuamendments.AsNoTracking().SingleAsync();
        amendment.Status.Should().Be("CORRECTION_REQUIRED");
        amendment.ReviewedBy.Should().Equal(scenario.ManagerId);
        (await verify.Auditlogs.AsNoTracking().AnyAsync(item => item.EntityName == nameof(MenuAmendment) && item.NewValue == "CORRECTION_REQUIRED")).Should().BeTrue();
        (await verify.Reconciliationsourcerevisions.CountAsync()).Should().Be(0);
        (await verify.Menuversions.CountAsync()).Should().Be(1);
        (await verify.Mealquantityplanlines.AsNoTracking().SingleAsync(item => item.QuantityPlanLineId == scenario.OpenPlanLine.QuantityPlanLineId))
            .SavoryServings.Should().Be(100);
    }

    [Fact]
    public async Task Preview_returns_material_impact_and_locked_dates_without_writes()
    {
        await using var scenario = await Scenario.CreateAsync();
        var before = await scenario.CountsAsync();

        var preview = await scenario.Service().PreviewMrxAsync(scenario.Request(Servings(LockedDay, 100, 0), Servings(OpenDay, 150, 0)));

        preview.Status.Should().Be("PREVIEW");
        preview.LockedDates.Should().Equal(LockedDay);
        preview.MaterialImpact.Should().ContainSingle().Which.Should().Be(
            new MrxMaterialImpactDto(OpenDay, "ING", "Ingredient", "kg", 200m, 300m));
        var line = preview.ImpactLines.Should().ContainSingle().Subject;
        line.ServiceDate.Should().Be(OpenDay);
        line.CurrentSavoryServings.Should().Be(100);
        line.CurrentVegetarianServings.Should().Be(0);
        line.NewSavoryServings.Should().Be(150);
        line.NewVegetarianServings.Should().Be(0);
        line.NewServings.Should().Be(150);
        preview.AffectedReconciliationBatchIds.Should().Equal(GuidHelper.ToGuidString(scenario.Batch.BatchId));
        (await scenario.CountsAsync()).Should().Be(before);
        await scenario.AssertSourceUnchangedAsync();
    }

    [Fact]
    public void Endpoints_use_expected_policies()
    {
        static string? Policy(string template)
        {
            var method = typeof(WeeklyMenuImportsController).GetMethods(BindingFlags.Instance | BindingFlags.Public)
                .Where(item => item.GetCustomAttributes<HttpMethodAttribute>().Any(attribute => attribute.Template == template))
                .Should().ContainSingle($"route {template} must exist exactly once").Subject;
            return method.GetCustomAttribute<AuthorizeAttribute>()?.Policy;
        }

        Policy("weekly-menu/amendments/mrx-apply").Should().Be(AuthorizationPolicies.ReconciliationSourceEditAccess);
        Policy("weekly-menu/amendments/{amendmentId}/mrx-decision").Should().Be(AuthorizationPolicies.ReconciliationSourceEditAccess);
        Policy("weekly-menu/amendments/mrx-inbox").Should().Be(AuthorizationPolicies.ReconciliationSourceEditAccess);
        Policy("weekly-menu/amendments/mrx-submit").Should().Be(AuthorizationPolicies.ReconciliationSourceReadAccess);
        typeof(WeeklyMenuImportsController).GetMethods()
            .SelectMany(item => item.GetCustomAttributes<HttpMethodAttribute>())
            .Should().NotContain(attribute => attribute.Template != null && attribute.Template.Contains("admin-confirm"));
        AuthorizationPolicies.ReconciliationSourceEditRoles.Should().BeEquivalentTo(
            ["Admin", "ADMIN", "Quản trị", "Manager", "MANAGER", "Quản lý"]);
    }

    [Fact]
    public async Task MenuScheduleService_blocks_rules_version_and_rollback_when_mrx_batch_exists()
    {
        await using var scenario = await Scenario.CreateAsync();
        var secondVersion = new MenuVersion
        {
            MenuVersionId = GuidHelper.NewId(),
            CustomerId = scenario.OpenPlanLine.CustomerId,
            WeekStartDate = LockedDay,
            VersionNo = 2,
            Status = "PUBLISHED",
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };
        scenario.Context.Menuversions.Add(secondVersion);
        await scenario.Context.SaveChangesAsync();
        scenario.Context.ChangeTracker.Clear();

        var scheduleService = new IPCManagement.Api.Features.Coordination.Services.MenuScheduleService(
            scenario.Context,
            new IPCManagement.Api.Data.Transactions.EfTransactionRunner(scenario.Context));
        var openScheduleId = GuidHelper.ToGuidString(scenario.OpenPlanLine.MenuScheduleId);

        var updateRules = () => scheduleService.UpdateMenuScheduleRulesAsync(
            openScheduleId,
            new IPCManagement.Api.Features.Coordination.Contracts.UpdateMenuScheduleRulesRequest { MenuPrice = 50000m, Reason = "Sửa giá" },
            scenario.ManagerIdString);
        var updateVersion = () => scheduleService.UpdateMenuScheduleVersionAsync(
            openScheduleId,
            new IPCManagement.Api.Features.Coordination.Contracts.UpdateMenuScheduleVersionRequest { Status = "ACTIVE", Reason = "Kích hoạt" },
            scenario.ManagerIdString);
        var rollback = () => scheduleService.RollbackMenuVersionAsync(
            new IPCManagement.Api.Features.Coordination.Contracts.RollbackMenuVersionRequest
            {
                CustomerId = scenario.Fixture.CustomerIdString,
                WeekStartDate = LockedDay.ToString("yyyy-MM-dd"),
                TargetVersionNo = 1,
                Reason = "Rollback"
            },
            scenario.ManagerIdString);

        await updateRules.Should().ThrowAsync<BusinessRuleException>()
            .WithMessage(IPCManagement.Api.Features.Coordination.Services.MrxReconBatchGuard.BatchExistsMessage);
        await updateVersion.Should().ThrowAsync<BusinessRuleException>()
            .WithMessage(IPCManagement.Api.Features.Coordination.Services.MrxReconBatchGuard.BatchExistsMessage);
        await rollback.Should().ThrowAsync<BusinessRuleException>()
            .WithMessage(IPCManagement.Api.Features.Coordination.Services.MrxReconBatchGuard.BatchExistsMessage);
    }

    [Fact]
    public async Task SubmitMrx_does_not_create_default_reconciliation_cases_and_inbox_excludes_default_amendments()
    {
        await using var scenario = await Scenario.CreateAsync();
        var defaultAmendment = new MenuAmendment
        {
            MenuAmendmentId = GuidHelper.NewId(),
            CustomerId = scenario.OpenPlanLine.CustomerId,
            WeekStartDate = LockedDay,
            BaseMenuVersionId = null,
            Status = "RECONCILIATION_REQUIRED",
            Reason = "Yêu cầu chế độ DEFAULT",
            ImpactSnapshotJson = System.Text.Json.JsonSerializer.Serialize(new MenuAmendmentResultDto
            {
                Status = "RECONCILIATION_REQUIRED",
                RequiresReconciliation = true,
                ImpactLines = [new MenuAmendmentImpactLineDto { ServiceDate = OpenDay, ShiftName = "MORNING", DishSlot = "savory-main", CurrentServings = 100, NewServings = 120 }]
            }),
            CreatedBy = scenario.CoordinatorId,
            CreatedAt = DateTime.UtcNow.AddMinutes(-5)
        };
        scenario.Context.Menuamendments.Add(defaultAmendment);
        await scenario.Context.SaveChangesAsync();

        var submitted = await scenario.Service().SubmitMrxAsync(scenario.Request(Servings(OpenDay, 150, 0)), scenario.CoordinatorIdString);

        submitted.Status.Should().Be("PENDING_REVIEW");
        submitted.RequiresReconciliation.Should().BeFalse();
        var inbox = await scenario.Service().GetMrxInboxAsync();
        inbox.Should().ContainSingle(item => item.MenuAmendmentId == submitted.MenuAmendmentId);
        inbox.Should().NotContain(item => item.MenuAmendmentId == GuidHelper.ToGuidString(defaultAmendment.MenuAmendmentId));
    }

    [Fact]
    public async Task MrxEditScopeQuery_filters_meal_quantity_plan_lines_by_batch_import_id()
    {
        await using var scenario = await Scenario.CreateAsync();
        var unattachedPlan = new MealQuantityPlan
        {
            QuantityPlanId = GuidHelper.NewId(),
            ImportBatchId = null,
            PlanCode = "QTY-UNATTACHED",
            ServiceDate = OpenDay,
            Status = "COMPLETED",
            ConfirmationTime = new TimeOnly(10, 0),
            ConfirmedBy = scenario.Fixture.UserId
        };
        var unattachedPlanLine = new MealQuantityPlanLine
        {
            QuantityPlanLineId = GuidHelper.NewId(),
            QuantityPlanId = unattachedPlan.QuantityPlanId,
            MenuScheduleId = scenario.OpenPlanLine.MenuScheduleId,
            CustomerId = scenario.OpenPlanLine.CustomerId,
            MenuId = scenario.OpenMenuId,
            ShiftName = "MORNING",
            ForecastServings = 999,
            ConfirmedServings = 999,
            FinalServings = 999,
            SavoryServings = 999,
            VegetarianServings = 0,
            UpdatedAt = DateTime.UtcNow.AddHours(2)
        };
        scenario.Context.Mealquantityplans.Add(unattachedPlan);
        scenario.Context.Mealquantityplanlines.Add(unattachedPlanLine);
        await scenario.Context.SaveChangesAsync();
        scenario.Context.ChangeTracker.Clear();

        var scope = await new IPCManagement.Api.Features.Reconciliation.Services.MrxEditScopeQuery(scenario.Context)
            .GetAsync(scenario.Fixture.CustomerIdString, LockedDay);

        scope.Should().NotBeNull();
        var openDayScope = scope!.Days.Single(day => day.ServiceDate == OpenDay);
        var morningShift = openDayScope.Shifts.Single(shift => shift.ShiftName == "MORNING");
        morningShift.SavoryServings.Should().Be(100);
        morningShift.VegetarianServings.Should().Be(0);
    }

    [Fact]
    public async Task Issue_and_apply_race_has_one_winner()
    {
        await using var scenario = await Scenario.CreateAsync();
        var databasePath = Path.Combine(Path.GetTempPath(), $"mrx-issue-apply-{Guid.NewGuid():N}.db");
        try
        {
            await using (var destination = new SqliteConnection($"Data Source={databasePath}"))
            {
                await destination.OpenAsync();
                ((SqliteConnection)scenario.Context.Database.GetDbConnection()).BackupDatabase(destination);
            }

            var options = new DbContextOptionsBuilder<IpcManagementContext>()
                .UseSqlite($"Data Source={databasePath};Default Timeout=30")
                .Options;
            await using var issueContext = new IpcManagementContext(options);
            await using var applyContext = new IpcManagementContext(options);
            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var issue = Task.Run(async () =>
            {
                await gate.Task;
                return await Record.ExceptionAsync(async () =>
                {
                    // Cùng hợp đồng với tạo phiếu xuất: kiểm tra version lô đã đọc, tăng version, ghi phiếu.
                    await using var transaction = await issueContext.Database.BeginTransactionAsync(IsolationLevel.Serializable);
                    var batch = await issueContext.Reconciliationbatches.SingleAsync(item => item.BatchId == scenario.Batch.BatchId);
                    issueContext.Entry(batch).Property(item => item.Version).OriginalValue = 1;
                    batch.Version++;
                    issueContext.Inventoryissues.Add(NewIssue(scenario, OpenDay, "ISS-RACE-0617"));
                    await issueContext.SaveChangesAsync();
                    await transaction.CommitAsync();
                });
            });
            var apply = Task.Run(async () =>
            {
                await gate.Task;
                return await Record.ExceptionAsync(() => new MenuAmendmentService(applyContext).ApplyMrxAsync(
                    scenario.Request(Servings(OpenDay, 150, 0)), scenario.ManagerIdString, ManagerRoles));
            });
            gate.SetResult();
            var outcomes = await Task.WhenAll(issue, apply);

            outcomes.Count(item => item is null).Should().Be(1, "exactly one of issue and source apply may commit");
            await using var verify = new IpcManagementContext(options);
            var issued = await verify.Inventoryissues.AnyAsync(item => item.IssueDate == OpenDay);
            var revisions = await verify.Reconciliationsourcerevisions.CountAsync();
            if (outcomes[1] is null)
            {
                issued.Should().BeFalse();
                revisions.Should().Be(1);
                (await verify.Reconciliationbatchdailylines.SingleAsync(item => item.DailyLineId == scenario.OpenDaily.DailyLineId)).RequiredQuantity.Should().Be(300m);
            }
            else
            {
                outcomes[1].Should().BeOfType<MrxSourceChangeException>()
                    .Which.Code.Should().BeOneOf(MrxErrorCodes.DayLocked, MrxErrorCodes.SourceStale);
                issued.Should().BeTrue();
                revisions.Should().Be(0);
                (await verify.Menuversions.CountAsync()).Should().Be(1);
                (await verify.Reconciliationbatchdailylines.SingleAsync(item => item.DailyLineId == scenario.OpenDaily.DailyLineId)).RequiredQuantity.Should().Be(200m);
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            File.Delete(databasePath);
        }
    }

    private static CreateMenuAmendmentLineRequest Servings(DateOnly date, int savory, int vegetarian) => new()
    {
        ServiceDate = date, ShiftName = "MORNING", DishSlot = "savory-main",
        NewSavoryServings = savory, NewVegetarianServings = vegetarian
    };

    private static CreateMenuAmendmentLineRequest Dish(DateOnly date, byte[] dishId) => new()
    {
        ServiceDate = date, ShiftName = "MORNING", DishSlot = "savory-main", NewDishId = GuidHelper.ToGuidString(dishId)
    };

    private static InventoryIssue NewIssue(Scenario scenario, DateOnly date, string code) => new()
    {
        IssueId = GuidHelper.NewId(), IssueCode = code, IssueDate = date, WarehouseId = scenario.Fixture.WarehouseId,
        ReconciliationBatchId = scenario.Batch.BatchId, IssuedBy = scenario.Fixture.UserId, CreatedAt = DateTime.UtcNow
    };

    internal sealed record Counts(int MenuVersions, int Amendments, int Revisions, int Deltas, int Audits, int Adjustments, int Menus, long BatchVersion);

    internal sealed class Scenario : IAsyncDisposable
    {
        public const string Reason = "Khách hàng báo tăng suất thứ tư.";

        public required WorkflowGenerationTests.WorkflowFixture Fixture { get; init; }
        public required IpcManagementContext Context { get; init; }
        public required ReconciliationBatch Batch { get; init; }
        public required ReconciliationBatchDailyLine LockedDaily { get; init; }
        public required ReconciliationBatchDailyLine OpenDaily { get; init; }
        public required MenuVersion BaseVersion { get; init; }
        public required MealQuantityPlanLine LockedPlanLine { get; init; }
        public required MealQuantityPlanLine OpenPlanLine { get; init; }
        public required byte[] OpenMenuId { get; init; }
        public required byte[] ManagerId { get; init; }
        public required byte[] CoordinatorId { get; init; }
        public string ManagerIdString => GuidHelper.ToGuidString(ManagerId);
        public string CoordinatorIdString => GuidHelper.ToGuidString(CoordinatorId);

        public MenuAmendmentService Service() => new(Context);

        public CreateMenuAmendmentRequest Request(params CreateMenuAmendmentLineRequest[] lines) => new()
        {
            CustomerId = Fixture.CustomerIdString, WeekStartDate = LockedDay,
            ExpectedBaseMenuVersionId = GuidHelper.ToGuidString(BaseVersion.MenuVersionId),
            ExpectedBatchVersion = 1, Reason = Reason, Lines = [.. lines]
        };

        public async Task<Counts> CountsAsync()
        {
            await using var verify = Fixture.CreateContext();
            return new Counts(
                await verify.Menuversions.CountAsync(), await verify.Menuamendments.CountAsync(),
                await verify.Reconciliationsourcerevisions.CountAsync(), await verify.Reconciliationsourcedeltas.CountAsync(),
                await verify.Auditlogs.CountAsync(), await verify.Quantityadjustments.CountAsync(), await verify.Menus.CountAsync(),
                (await verify.Reconciliationbatches.AsNoTracking().SingleAsync()).Version);
        }

        public async Task AssertSourceUnchangedAsync()
        {
            await using var verify = Fixture.CreateContext();
            var openPlan = await verify.Mealquantityplanlines.AsNoTracking().SingleAsync(item => item.QuantityPlanLineId == OpenPlanLine.QuantityPlanLineId);
            openPlan.SavoryServings.Should().Be(100);
            openPlan.FinalServings.Should().Be(100);
            openPlan.MenuId.Should().Equal(OpenMenuId);
            (await verify.Mealquantityplanlines.AsNoTracking().SingleAsync(item => item.QuantityPlanLineId == LockedPlanLine.QuantityPlanLineId))
                .SavoryServings.Should().Be(100);
            (await verify.Menuschedules.AsNoTracking().Where(item => item.MenuVersionId != BaseVersion.MenuVersionId).CountAsync()).Should().Be(0);
            foreach (var daily in await verify.Reconciliationbatchdailylines.AsNoTracking().ToListAsync())
            {
                daily.RequiredQuantity.Should().Be(200m);
                daily.Version.Should().Be(1);
            }
        }

        public async Task AddIssueAsync(DateOnly date)
        {
            await using var issueContext = Fixture.CreateContext();
            issueContext.Inventoryissues.Add(NewIssue(this, date, $"ISS-{date:MMdd}-LATE"));
            var batch = await issueContext.Reconciliationbatches.SingleAsync(item => item.BatchId == Batch.BatchId);
            batch.Version++;
            await issueContext.SaveChangesAsync();
        }

        public static async Task<Scenario> CreateAsync(string batchStatus = "IN_PROGRESS", bool initialIssue = true)
        {
            var fixture = await WorkflowGenerationTests.WorkflowFixture.CreateAsync();
            await fixture.SeedMenuWithDemandAsync(includeMissingDish: false);
            var context = fixture.CreateContext();
            await WorkflowGenerationTests.EnsureMrxRevisionSchemaAsync(context);

            var lockedSchedule = await context.Menuschedules.Include(item => item.Menu).ThenInclude(menu => menu.Menuitems).ThenInclude(item => item.Dish)
                .SingleAsync(item => item.ServiceDate == LockedDay);
            var lockedMenuItem = lockedSchedule.Menu.Menuitems.Single();
            lockedMenuItem.DishSlot = "savory-main";
            var lockedPlanLine = await context.Mealquantityplanlines.SingleAsync(item => item.MenuScheduleId == lockedSchedule.MenuScheduleId);
            var batchImportId = GuidHelper.NewId();
            (await context.Mealquantityplans.SingleAsync(item => item.QuantityPlanId == lockedPlanLine.QuantityPlanId)).ImportBatchId = batchImportId;
            lockedPlanLine.SavoryServings = 100;
            lockedPlanLine.VegetarianServings = 0;
            var dish = lockedMenuItem.Dish;
            var bom = await context.Dishboms.Include(item => item.Ingredient).SingleAsync(item => item.DishId == dish.DishId);

            var baseVersion = new MenuVersion
            {
                MenuVersionId = GuidHelper.NewId(), CustomerId = lockedSchedule.CustomerId, WeekStartDate = LockedDay,
                VersionNo = 1, Status = "ACTIVE", CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow
            };
            context.Menuversions.Add(baseVersion);
            lockedSchedule.MenuVersionId = baseVersion.MenuVersionId;

            var openMenu = new Menu { MenuId = GuidHelper.NewId(), MenuCode = "MENU-WED", MenuName = "Menu thứ tư", IsActive = true };
            var openSchedule = new MenuSchedule
            {
                MenuScheduleId = GuidHelper.NewId(), CustomerId = lockedSchedule.CustomerId, MenuId = openMenu.MenuId,
                ServiceDate = OpenDay, WeekStartDate = LockedDay, ShiftName = "MORNING", MenuPrice = lockedSchedule.MenuPrice,
                BomRatePercent = 100, Status = "ACTIVE", MenuVersionId = baseVersion.MenuVersionId
            };
            var openPlan = new MealQuantityPlan
            {
                QuantityPlanId = GuidHelper.NewId(), ImportBatchId = batchImportId, PlanCode = "QTY-20260617", ServiceDate = OpenDay,
                Status = "COMPLETED", ConfirmationTime = new TimeOnly(9, 0), ConfirmedBy = fixture.UserId
            };
            var openPlanLine = new MealQuantityPlanLine
            {
                QuantityPlanLineId = GuidHelper.NewId(), QuantityPlanId = openPlan.QuantityPlanId, MenuScheduleId = openSchedule.MenuScheduleId,
                CustomerId = lockedSchedule.CustomerId, MenuId = openMenu.MenuId, ShiftName = "MORNING",
                ForecastServings = 100, ConfirmedServings = 100, FinalServings = 100, SavoryServings = 100, VegetarianServings = 0
            };
            context.Menus.Add(openMenu);
            context.Menuitems.Add(new MenuItem { MenuItemId = GuidHelper.NewId(), MenuId = openMenu.MenuId, DishId = dish.DishId, DisplayOrder = 1, DishSlot = "savory-main" });
            context.Menuschedules.Add(openSchedule);
            context.Mealquantityplans.Add(openPlan);
            context.Mealquantityplanlines.Add(openPlanLine);

            var batch = new ReconciliationBatch
            {
                BatchId = GuidHelper.NewId(), MenuVersionId = baseVersion.MenuVersionId, QuantityImportBatchId = batchImportId,
                Status = batchStatus, Version = 1, CreatedBy = fixture.UserId, CreatedAt = DateTime.UtcNow
            };
            var batchLine = new ReconciliationBatchLine
            {
                BatchLineId = GuidHelper.NewId(), BatchId = batch.BatchId, IngredientId = bom.IngredientId,
                CanonicalUnitId = bom.Ingredient.UnitId, RequiredQuantity = 400m, FrozenTolerance = 0.5m,
                ToleranceSourceKind = "SYSTEM_DEFAULT", ToleranceSourceVersion = "1", Version = 1, Batch = batch
            };
            batch.Lines.Add(batchLine);
            ReconciliationBatchDailyLine Daily(DateOnly date, MenuSchedule schedule, MealQuantityPlanLine planLine)
            {
                var daily = new ReconciliationBatchDailyLine
                {
                    DailyLineId = GuidHelper.NewId(), BatchLineId = batchLine.BatchLineId, BatchId = batch.BatchId,
                    IngredientId = batchLine.IngredientId, CanonicalUnitId = batchLine.CanonicalUnitId,
                    ServiceDate = date, RequiredQuantity = 200m, Version = 1, BatchLine = batchLine
                };
                batchLine.DailyLines.Add(daily);
                batchLine.Contributors.Add(new ReconciliationBatchContributor
                {
                    ContributorId = GuidHelper.NewId(), BatchLineId = batchLine.BatchLineId, DailyLineId = daily.DailyLineId,
                    MenuScheduleId = schedule.MenuScheduleId, MealQuantityPlanLineId = planLine.QuantityPlanLineId,
                    DishBomId = bom.BomId, DishId = dish.DishId, FrozenShiftName = "MORNING", FrozenDishCode = dish.DishCode,
                    FrozenDishName = dish.DishName, FrozenMenuVariant = "savory", FrozenServings = 100,
                    FrozenBomQuantityPerServing = bom.GrossQtyPerServing, FrozenWasteRatePercent = bom.WasteRatePercent, SourceQuantity = 200m
                });
                return daily;
            }
            var lockedDaily = Daily(LockedDay, lockedSchedule, lockedPlanLine);
            var openDaily = Daily(OpenDay, openSchedule, openPlanLine);
            context.Reconciliationbatches.Add(batch);
            context.Reconciliationtolerances.Add(new ReconciliationTolerance
            {
                ToleranceId = GuidHelper.NewId(), ScopeKind = "SYSTEM_DEFAULT", Value = 0.5m, Version = 1,
                CreatedBy = fixture.UserId, CreatedAt = DateTime.UtcNow
            });

            var managerRole = new Role { RoleId = GuidHelper.NewId(), RoleCode = "MANAGER", RoleName = "Quản lý" };
            var coordinatorRole = new Role { RoleId = GuidHelper.NewId(), RoleCode = "COORDINATOR", RoleName = "Điều phối" };
            var manager = new User { UserId = GuidHelper.NewId(), Username = "mrx-manager", FullName = "Quản lý MRX", PasswordHash = "hash", RoleId = managerRole.RoleId, IsActive = true, CreatedAt = DateTime.UtcNow };
            var coordinator = new User { UserId = GuidHelper.NewId(), Username = "mrx-coordinator", FullName = "Điều phối MRX", PasswordHash = "hash", RoleId = coordinatorRole.RoleId, IsActive = true, CreatedAt = DateTime.UtcNow };
            context.Roles.AddRange(managerRole, coordinatorRole);
            context.Users.AddRange(manager, coordinator);
            await context.SaveChangesAsync();

            var scenario = new Scenario
            {
                Fixture = fixture, Context = context, Batch = batch, LockedDaily = lockedDaily, OpenDaily = openDaily,
                BaseVersion = baseVersion, LockedPlanLine = lockedPlanLine, OpenPlanLine = openPlanLine, OpenMenuId = openMenu.MenuId,
                ManagerId = manager.UserId, CoordinatorId = coordinator.UserId
            };
            if (initialIssue)
            {
                context.Inventoryissues.Add(NewIssue(scenario, LockedDay, "ISS-MRX-0615"));
                await context.SaveChangesAsync();
            }
            context.ChangeTracker.Clear();
            return scenario;
        }

        public async ValueTask DisposeAsync()
        {
            await Context.DisposeAsync();
            await Fixture.DisposeAsync();
        }
    }
}
