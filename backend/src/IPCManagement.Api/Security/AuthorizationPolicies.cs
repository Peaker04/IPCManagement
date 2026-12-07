namespace IPCManagement.Api.Security;

public static class AuthorizationPolicies
{
    public const string AdminAccess = "AdminAccess";
    public const string CatalogAccess = "CatalogAccess";
    public const string CatalogReadAccess = "CatalogReadAccess";
    public const string CoordinationAccess = "CoordinationAccess";
    public const string InventoryAccess = "InventoryAccess";
    public const string InventoryReceiptReadAccess = "InventoryReceiptReadAccess";
    public const string InventoryApproveAccess = "InventoryApproveAccess";
    public const string InventoryIssueAccess = "InventoryIssueAccess";
    public const string SupplementalMaterialRequestReadAccess = "SupplementalMaterialRequestReadAccess";
    public const string ProductionAccess = "ProductionAccess";
    public const string DemandGenerateAccess = "DemandGenerateAccess";
    public const string PurchaseAccess = "PurchaseAccess";
    public const string PurchaseOrderReadAccess = "PurchaseOrderReadAccess";
    public const string PurchaseGenerateAccess = "PurchaseGenerateAccess";
    public const string WarehouseAccess = "WarehouseAccess";
    public const string WarehouseCatalogAccess = "WarehouseCatalogAccess";
    public const string WarehouseSelectorAccess = "WarehouseSelectorAccess";
    public const string WarehousePurchaseReceive = "WarehousePurchaseReceive";
    public const string ReportAccess = "ReportAccess";
    public const string ReconciliationReadAccess = "ReconciliationReadAccess";
    public const string ReconciliationTransactionHistoryAccess = "ReconciliationTransactionHistoryAccess";
    public const string ReconciliationRegisterReadAccess = "ReconciliationRegisterReadAccess";
    public const string ReconciliationSourceReadAccess = "ReconciliationSourceReadAccess";
    public const string ReconciliationSourceEditAccess = "ReconciliationSourceEditAccess";
    public const string ReconciliationWarehouseReadAccess = "ReconciliationWarehouseReadAccess";
    public const string ReconciliationFrozenBomReadAccess = "ReconciliationFrozenBomReadAccess";
    public const string ReconciliationKitchenAccess = "ReconciliationKitchenAccess";
    public const string ReconciliationDispositionAccess = "ReconciliationDispositionAccess";
    public const string ReconciliationCompleteAccess = "ReconciliationCompleteAccess";
    public const string ReconciliationSupplementalDemandWriteAccess = "ReconciliationSupplementalDemandWriteAccess";
    public const string ReconciliationSupplementalDemandReadAccess = "ReconciliationSupplementalDemandReadAccess";
    public const string ReconciliationSupplementalDemandApproveAccess = "ReconciliationSupplementalDemandApproveAccess";

    public static readonly string[] AdminRoles =
    [
        "Admin", "ADMIN", "Quản trị"
    ];

    /// <summary>
    /// Duyệt kiểm kê kho: người tạo phiếu (thủ kho) không được tự duyệt, nhưng quản lý
    /// phải duyệt được — nên hẹp hơn InventoryRoles và rộng hơn AdminRoles.
    /// </summary>
    public static readonly string[] InventoryApproveRoles =
    [
        "Admin", "ADMIN",
        "Manager", "MANAGER", "Quản lý"
    ];

    public static readonly string[] CatalogRoles =
    [
        "Admin", "ADMIN",
        "Manager", "MANAGER", "Quản lý"
    ];

    public static readonly string[] CoordinationRoles =
    [
        "Admin", "ADMIN",
        "Manager", "MANAGER", "Quản lý",
        "Coordinator", "COORDINATOR", "Điều phối"
    ];

    public static readonly string[] InventoryRoles =
    [
        "Admin", "ADMIN",
        "Manager", "MANAGER", "Quản lý",
        "ProcurementStaff", "Procurement Staff",
        "WarehouseManager", "Warehouse Manager", "WarehouseStaff", "Warehouse Staff", "Thủ kho"
    ];

    public static readonly string[] ProductionRoles =
    [
        "Admin", "ADMIN",
        "Manager", "MANAGER", "Quản lý",
        "Chef", "HeadChef", "Head Chef", "Kitchen", "Bếp trưởng"
    ];

    public static readonly string[] PurchaseRoles =
    [
        "Admin", "ADMIN",
        "Manager", "MANAGER", "Quản lý",
        "Purchasing", "PURCHASING", "PurchaseStaff", "Purchase Staff", "Nhân viên mua hàng", "Thu mua"
    ];

    public static readonly string[] WarehouseRoles =
    [
        "Admin", "ADMIN",
        "Manager", "MANAGER", "Quản lý",
        "ProcurementStaff", "Procurement Staff",
        "WarehouseManager", "Warehouse Manager", "WarehouseStaff", "Warehouse Staff", "Thủ kho"
    ];

    public static readonly string[] WarehouseCatalogRoles = WarehouseRoles
        .Concat(PurchaseRoles)
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .ToArray();

    public static readonly string[] WarehouseSelectorRoles = WarehouseCatalogRoles
        .Concat(CoordinationRoles)
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .ToArray();

    public static readonly string[] ReportRoles = AdminRoles
        .Concat(CoordinationRoles)
        .Concat(PurchaseRoles)
        .Concat(WarehouseRoles)
        .Concat(ProductionRoles)
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .ToArray();

    public static readonly string[] ReconciliationDecisionRoles =
    [
        "Admin", "ADMIN", "Quản trị",
        "Manager", "MANAGER", "Quản lý"
    ];

    /// <summary>BR-MRX-EDIT-1: áp dụng trực tiếp và duyệt thay đổi nguồn MRX = Admin + Quản lý (cùng alias với quyết định đối chiếu).</summary>
    public static readonly string[] ReconciliationSourceEditRoles = ReconciliationDecisionRoles;

    public static readonly string[] ReconciliationWarehouseIssueRoles = AdminRoles
        .Concat([
            "WarehouseManager", "Warehouse Manager", "WarehouseStaff", "Warehouse Staff", "Thủ kho"
        ])
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .ToArray();

    public static readonly string[] ReconciliationReadRoles = AdminRoles
        .Concat(CoordinationRoles)
        .Concat(ReconciliationWarehouseIssueRoles)
        .Concat(ProductionRoles)
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .ToArray();

    public static readonly string[] ReconciliationTransactionHistoryRoles = ReconciliationDecisionRoles
        .Concat(ReconciliationWarehouseIssueRoles)
        .Concat(CoordinationRoles)
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .ToArray();

    public static readonly string[] ReconciliationRegisterReadRoles = ReconciliationDecisionRoles
        .Concat(CoordinationRoles)
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .ToArray();

    public static readonly string[] ReconciliationWarehouseReadRoles = ReconciliationWarehouseIssueRoles;
    public static readonly string[] ReconciliationSupplementalDemandReadRoles = ReconciliationReadRoles
        .Concat(ReconciliationDecisionRoles).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    public static readonly string[] ReconciliationSupplementalDemandWriteRoles = ReconciliationWarehouseIssueRoles
        .Concat(ReconciliationDecisionRoles).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    public static readonly string[] ReconciliationSourceReadRoles = ReconciliationSourceEditRoles
        .Concat([
            "Coordinator", "COORDINATOR", "Điều phối"
        ])
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .ToArray();

    public static readonly string[] ReconciliationKitchenRoles = AdminRoles
        .Concat([
            "Chef", "HeadChef", "Head Chef", "Kitchen", "Bếp trưởng"
        ])
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .ToArray();

    public static readonly string[] WarehousePurchaseReceiveRoles =
    [
        "Admin", "ADMIN", "Quản trị",
        "WarehouseManager", "Warehouse Manager", "WarehouseStaff", "Warehouse Staff", "Thủ kho"
    ];

    public static readonly string[] CatalogReadRoles = CatalogRoles
        .Concat(CoordinationRoles)
        .Concat(ProductionRoles)
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .ToArray();

    public static readonly string[] PurchaseOrderReadRoles = PurchaseRoles
        .Concat(WarehouseRoles)
        .Concat(CoordinationRoles)
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .ToArray();

    public static readonly string[] InventoryReceiptReadRoles = InventoryRoles
        .Concat(CoordinationRoles)
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .ToArray();

    public static readonly string[] SupplementalMaterialRequestReadRoles = InventoryRoles
        .Concat(ProductionRoles)
        .Concat(PurchaseRoles)
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .ToArray();

    public const string AuthProfileRead = "auth.profile.read";
    public const string DashboardRead = "dashboard.read";
    public const string CatalogRead = "catalog.read";
    public const string CatalogWrite = "catalog.write";
    public const string CoordinationRead = "coordination.read";
    public const string CoordinationOrderLock = "coordination.order.lock";
    public const string CoordinationOrderAdjust = "coordination.order.adjust";
    public const string CoordinationOrderSignoff = "coordination.order.signoff";
    public const string DemandGenerate = "demand.generate";
    public const string InventoryRead = "inventory.read";
    public const string PurchaseRead = "purchase.read";
    public const string PurchaseGenerate = "purchase.generate";
    public const string MaterialDemandApprove = "material-demand.approve";
    public const string PurchasePriceExceptionApprove = "purchase.price-exception.approve";
    public const string PurchaseRequestApprove = "purchase.request.approve";
    public const string PurchaseQuotationManage = "purchase.quotation.manage";
    public const string InventoryReceiptApprove = "inventory.receipt.approve";
    public const string InventoryIssueApprove = "inventory.issue.approve";
    public const string InventoryAdjustmentApprove = "inventory.adjustment.approve";
    public const string ProductionRead = "production.read";
    public const string WarehouseRead = "warehouse.read";
    public const string ReportRead = "report.read";
    public const string ReconciliationRead = "reconciliation.read";
    public const string ReconciliationSourceRead = "reconciliation.source.read";
    public const string ReconciliationWarehouseRead = "reconciliation.warehouse.read";
    public const string ReconciliationKitchenRead = "reconciliation.kitchen.read";
    public const string ReconciliationDisposition = "reconciliation.disposition";
    public const string ReconciliationComplete = "reconciliation.complete";

    public static readonly string[] AllPermissions =
    [
        AuthProfileRead,
        DashboardRead,
        CatalogRead,
        CatalogWrite,
        CoordinationRead,
        CoordinationOrderLock,
        CoordinationOrderAdjust,
        CoordinationOrderSignoff,
        DemandGenerate,
        InventoryRead,
        PurchaseRead,
        PurchaseGenerate,
        MaterialDemandApprove,
        PurchasePriceExceptionApprove,
        PurchaseRequestApprove,
        PurchaseQuotationManage,
        InventoryReceiptApprove,
        InventoryIssueApprove,
        InventoryAdjustmentApprove,
        ProductionRead,
        WarehouseRead,
        ReportRead,
        ReconciliationRead,
        ReconciliationSourceRead,
        ReconciliationWarehouseRead,
        ReconciliationKitchenRead,
        ReconciliationDisposition,
        ReconciliationComplete
    ];

    private static readonly string[] ManagerPermissions =
    [
        AuthProfileRead,
        DashboardRead,
        CatalogRead,
        CatalogWrite,
        CoordinationRead,
        CoordinationOrderLock,
        CoordinationOrderAdjust,
        CoordinationOrderSignoff,
        DemandGenerate,
        InventoryRead,
        PurchaseRead,
        PurchaseGenerate,
        MaterialDemandApprove,
        PurchasePriceExceptionApprove,
        PurchaseRequestApprove,
        PurchaseQuotationManage,
        InventoryReceiptApprove,
        InventoryIssueApprove,
        InventoryAdjustmentApprove,
        ProductionRead,
        WarehouseRead,
        ReportRead,
        ReconciliationRead,
        ReconciliationSourceRead,
        ReconciliationDisposition,
        ReconciliationComplete
    ];

    private static readonly string[] CoordinatorPermissions =
    [
        AuthProfileRead,
        DashboardRead,
        CatalogRead,
        CoordinationRead,
        CoordinationOrderLock,
        CoordinationOrderAdjust,
        CoordinationOrderSignoff,
        DemandGenerate,
        WarehouseRead,
        ReportRead,
        ReconciliationRead,
        ReconciliationSourceRead
    ];

    private static readonly string[] ProcurementPermissions =
    [
        AuthProfileRead,
        DashboardRead,
        InventoryRead,
        PurchaseRead,
        PurchaseGenerate,
        PurchaseQuotationManage,
        InventoryReceiptApprove,
        ReportRead
    ];

    private static readonly string[] WarehousePermissions =
    [
        AuthProfileRead,
        DashboardRead,
        InventoryRead,
        InventoryReceiptApprove,
        InventoryIssueApprove,
        InventoryAdjustmentApprove,
        WarehouseRead,
        ReportRead,
        ReconciliationRead,
        ReconciliationWarehouseRead
    ];

    private static readonly string[] ProductionPermissions =
    [
        AuthProfileRead,
        DashboardRead,
        CatalogRead,
        ProductionRead,
        ReportRead,
        ReconciliationKitchenRead
    ];

    public static IReadOnlyList<string> ResolvePermissions(string? roleName)
    {
        if (string.IsNullOrWhiteSpace(roleName))
        {
            return [];
        }

        if (IsAdminRole(roleName))
        {
            return AllPermissions;
        }

        if (MatchesRole(roleName, "Manager", "MANAGER", "Quản lý"))
        {
            return ManagerPermissions;
        }

        if (MatchesRole(roleName, "Coordinator", "COORDINATOR", "Điều phối"))
        {
            return CoordinatorPermissions;
        }

        if (MatchesRole(roleName, "ProcurementStaff", "Procurement Staff", "Purchasing", "PURCHASING", "PurchaseStaff", "Purchase Staff", "Nhân viên mua hàng", "Thu mua"))
        {
            return ProcurementPermissions;
        }

        if (MatchesRole(roleName, "WarehouseManager", "Warehouse Manager", "WarehouseStaff", "Warehouse Staff", "Thủ kho"))
        {
            return WarehousePermissions;
        }

        if (MatchesRole(roleName, "Chef", "HeadChef", "Head Chef", "Kitchen", "Bếp trưởng"))
        {
            return ProductionPermissions;
        }

        return [];
    }

    public static bool IsAdminRole(string? roleName)
        => MatchesRole(roleName, "Admin", "ADMIN", "Quản trị");

    public static bool IsInventoryRole(string? roleName)
        => MatchesRole(roleName, InventoryRoles);

    public static bool MatchesManagerRole(string? roleName)
        => MatchesRole(roleName, "Manager", "MANAGER", "Quản lý");

    public static bool IsProductionRole(string? roleName)
        => MatchesRole(roleName, ProductionRoles);

    private static bool MatchesRole(string? roleName, params string[] candidates)
    {
        if (string.IsNullOrWhiteSpace(roleName))
        {
            return false;
        }

        var trimmedRoleName = roleName.Trim();
        return candidates.Any(candidate =>
            string.Equals(trimmedRoleName, candidate, StringComparison.OrdinalIgnoreCase));
    }
}
