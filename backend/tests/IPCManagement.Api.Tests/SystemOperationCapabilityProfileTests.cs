using IPCManagement.Api.Data;
using IPCManagement.Api.Features.SystemOperation.Contracts;
using IPCManagement.Api.Features.SystemOperation.Controllers;
using IPCManagement.Api.Features.SystemOperation.Services;
using IPCManagement.Api.Helpers;
using IPCManagement.Api.Models.Entities;
using IPCManagement.Api.Security;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NSubstitute;

namespace IPCManagement.Api.Tests;

public sealed class SystemOperationCapabilityProfileTests
{
    private static readonly string[] ExpectedDefaultNavigation =
    [
        "dashboard", "weekly-menu", "meal-orders", "approvals", "purchasing",
        "warehouse", "chef-dashboard", "reports", "admin-data", "approval-rules"
    ];

    private static readonly IReadOnlyDictionary<string, string[]> ExpectedDefaultPageTabs =
        new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            ["weekly-menu"] = ["schedule", "demand", "production-plan", "purchase-summary", "cost", "dish-materials"],
            ["warehouse"] = ["receiving", "demand", "exceptions", "movement"],
            ["approvals"] = ["queue", "history"],
            ["purchasing"] = ["workflow", "supplemental", "quotations"],
            ["chef"] = ["production", "documents"],
            ["reports"] = ["price", "demand", "purchase", "stock", "movement", "kitchen", "usage", "audit", "data-quality"],
            ["admin-data"] = ["bom-import", "contracts", "cleanup", "inventory", "statistics", "audit", "employees"]
        };

    [Fact]
    public void Default_profile_exposes_exact_complete_legacy_inventory()
    {
        var profile = SystemOperationEligibility.CapabilitiesFor(SystemOperationEligibility.Default);

        Assert.Equal(ExpectedDefaultNavigation, profile.Navigation);
        Assert.Equal(33, profile.PageTabs.Sum(group => group.Value.Count));
        Assert.Equal(ExpectedDefaultPageTabs.Keys, profile.PageTabs.Keys);
        foreach (var expectedGroup in ExpectedDefaultPageTabs)
            Assert.Equal(expectedGroup.Value, profile.PageTabs[expectedGroup.Key]);
    }

    [Fact]
    public void Material_reconciliation_profile_exposes_exact_closed_loop_navigation_and_tabs()
    {
        var profile = SystemOperationEligibility.CapabilitiesFor(SystemOperationEligibility.MaterialReconciliation);

        Assert.Equal(
            ["weekly-menu", "reconciliation", "warehouse", "chef", "admin-data", "advanced-settings", "approvals"],
            profile.Navigation);
        Assert.Equal(["mrx-batch", "mrx-materials", "mrx-plans"], profile.PageTabs["weekly-menu"]);
        Assert.Equal(["mrx-daily", "mrx-issues"], profile.PageTabs["warehouse"]);
        Assert.Equal(["mrx-cooking"], profile.PageTabs["chef"]);
        Assert.Equal(["ingredients", "dishes", "customers"], profile.PageTabs["admin-data"]);
        Assert.Equal(["queue", "history"], profile.PageTabs["approvals"]);
        Assert.Equal(11, profile.PageTabs.Sum(group => group.Value.Count));
    }

    [Fact]
    public void Material_reconciliation_excludes_manual_purchase_and_issue_actual_commands_but_retains_disposition()
    {
        Assert.Equal(OperationDisposition.ExcludedInMaterialReconciliation, SystemOperationEligibility.Classify("ReconciliationActuals", "Purchased"));
        Assert.Equal(OperationDisposition.ExcludedInMaterialReconciliation, SystemOperationEligibility.Classify("ReconciliationActuals", "Issued"));
        Assert.Equal(OperationDisposition.Retained, SystemOperationEligibility.Classify("ReconciliationActuals", "Disposition"));
    }

    [Fact]
    public void Returned_profiles_cannot_mutate_canonical_policy()
    {
        var first = SystemOperationEligibility.CapabilitiesFor(SystemOperationEligibility.Default);

        Assert.False(first.Navigation is IList<string> navigation && !navigation.IsReadOnly);
        Assert.False(first.PageTabs is IDictionary<string, IReadOnlyList<string>> pageTabs && !pageTabs.IsReadOnly);
        Assert.All(first.PageTabs.Values, tabs =>
            Assert.False(tabs is IList<string> mutableTabs && !mutableTabs.IsReadOnly));

        var second = SystemOperationEligibility.CapabilitiesFor(SystemOperationEligibility.Default);
        Assert.Equal(ExpectedDefaultNavigation, second.Navigation);
        Assert.Equal(33, second.PageTabs.Sum(group => group.Value.Count));
    }

    [Fact]
    public async Task Controller_get_publishes_capabilities_inside_the_authenticated_snapshot_envelope()
    {
        await using var context = CreateContext();
        var actor = IPCManagement.Api.Tests.Infrastructure.RelationalTestSeedExtensions.EnsureUser(context);
        context.Systemoperationmodes.Add(new SystemOperationMode
        {
            Id = 1,
            Mode = SystemOperationEligibility.MaterialReconciliation,
            Version = 3,
            UpdatedAt = DateTime.UtcNow,
            UpdatedBy = actor.UserId
        });
        await context.SaveChangesAsync();
        var runner = new ImmediateTransactionRunner();
        var service = new SystemOperationModeService(context, new SystemOperationModeGuard(context), runner);
        var controller = new SystemOperationModeController(
            service,
            new SystemOperationModeInitializer(context, runner),
            Substitute.For<ICurrentUserService>());

        var result = await controller.GetAsync(CancellationToken.None);

        var ok = Assert.IsType<OkObjectResult>(result);
        var payload = Assert.IsType<ApiResponse<SystemOperationModeDto>>(ok.Value);
        Assert.NotNull(payload.Data);
        Assert.Equal(
            ["weekly-menu", "reconciliation", "warehouse", "chef", "admin-data", "advanced-settings", "approvals"],
            payload.Data.Capabilities.Navigation);
        Assert.Equal(["mrx-batch", "mrx-materials", "mrx-plans"], payload.Data.Capabilities.PageTabs["weekly-menu"]);
        Assert.Equal(["mrx-daily", "mrx-issues"], payload.Data.Capabilities.PageTabs["warehouse"]);
        Assert.Equal(["mrx-cooking"], payload.Data.Capabilities.PageTabs["chef"]);
        Assert.Equal(["ingredients", "dishes", "customers"], payload.Data.Capabilities.PageTabs["admin-data"]);
    }

    [Fact]
    public async Task Get_and_successful_change_return_capabilities_for_resulting_mode()
    {
        await using var context = CreateContext();
        var actor = IPCManagement.Api.Tests.Infrastructure.RelationalTestSeedExtensions.EnsureUser(context);
        var updatedAt = DateTime.UtcNow.AddMinutes(-5);
        context.Systemoperationmodes.Add(new SystemOperationMode
        {
            Id = 1,
            Mode = SystemOperationEligibility.Default,
            Version = 1,
            UpdatedAt = updatedAt,
            UpdatedBy = actor.UserId
        });
        await context.SaveChangesAsync();
        var service = new SystemOperationModeService(
            context,
            new SystemOperationModeGuard(context),
            new ImmediateTransactionRunner());

        var before = await service.GetAsync();
        var after = await service.ChangeAsync(
            new ChangeSystemOperationModeRequest(
                SystemOperationEligibility.MaterialReconciliation,
                ExpectedVersion: 1,
                Confirmed: true,
                Reason: null),
            GuidHelper.ToGuidString(actor.UserId));

        Assert.Equal(ExpectedDefaultNavigation, before.Capabilities.Navigation);
        Assert.Equal(33, before.Capabilities.PageTabs.Sum(group => group.Value.Count));
        Assert.Equal(SystemOperationEligibility.MaterialReconciliation, after.Mode);
        Assert.Equal(
            ["weekly-menu", "reconciliation", "warehouse", "chef", "admin-data", "advanced-settings", "approvals"],
            after.Capabilities.Navigation);
        Assert.Equal(["mrx-batch", "mrx-materials", "mrx-plans"], after.Capabilities.PageTabs["weekly-menu"]);
        Assert.Equal(["mrx-daily", "mrx-issues"], after.Capabilities.PageTabs["warehouse"]);
        Assert.Equal(["mrx-cooking"], after.Capabilities.PageTabs["chef"]);
        Assert.Equal(["ingredients", "dishes", "customers"], after.Capabilities.PageTabs["admin-data"]);
    }

    private static IpcManagementContext CreateContext()
        => IPCManagement.Api.Tests.Infrastructure.SqliteRelationalTestDatabase.CreateSingleContext();
}
