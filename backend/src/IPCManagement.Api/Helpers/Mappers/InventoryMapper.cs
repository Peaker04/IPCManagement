using IPCManagement.Api.Helpers;
using IPCManagement.Api.Models.Entities;
using IPCManagement.Api.Features.Inventory.Contracts;
using IPCManagement.Api.Shared.Contracts;

namespace IPCManagement.Api.Helpers.Mappers;

public static class InventoryMapper
{
    public static InventoryReceiptDto MapReceipt(InventoryReceipt receipt, bool includeLines = false, bool includeMrxGroup = false) => new()
    {
        ReceiptId = GuidHelper.ToGuidString(receipt.ReceiptId),
        ReceiptCode = receipt.ReceiptCode,
        ReceiptDate = receipt.ReceiptDate,
        SupplierId = GuidHelper.ToGuidString(receipt.SupplierId),
        SupplierName = receipt.Supplier?.SupplierName,
        WarehouseId = GuidHelper.ToGuidString(receipt.WarehouseId),
        WarehouseName = receipt.Warehouse?.WarehouseName,
        PurchaseRequestId = receipt.PurchaseRequestId is not null
            ? GuidHelper.ToGuidString(receipt.PurchaseRequestId)
            : null,
        PurchaseOrderId = receipt.PurchaseOrderId is not null
            ? GuidHelper.ToGuidString(receipt.PurchaseOrderId)
            : null,
        CreatedBy = GuidHelper.ToGuidString(receipt.CreatedBy),
        CreatedByName = receipt.CreatedByNavigation?.FullName,
        CreatedAt = receipt.CreatedAt,
        Status = receipt.Status,
        QualityStatus = receipt.QualityStatus,
        QualityCheckedAt = receipt.QualityCheckedAt,
        ConcurrencyVersion = receipt.ConcurrencyVersion,
        ManagerApprovedAt = receipt.ManagerApprovedAt,
        PostedAt = receipt.PostedAt,
        Lines = includeLines
            ? receipt.Inventoryreceiptlines.Select(line => MapReceiptLine(line, includeMrxGroup)).ToList()
            : new List<InventoryReceiptLineDto>()
    };

    public static InventoryReceiptLineDto MapReceiptLine(InventoryReceiptLine line, bool includeMrxGroup = false) => new()
    {
        ReceiptLineId = GuidHelper.ToGuidString(line.ReceiptLineId),
        IngredientId = GuidHelper.ToGuidString(line.IngredientId),
        IngredientName = line.Ingredient?.IngredientName,
        CurrentMrxSupplierGroupLabel = includeMrxGroup ? GetHistoricalIngredientGroup(line.Ingredient) : null,
        Quantity = DecimalPolicy.RoundQuantity(line.Quantity),
        UnitId = GuidHelper.ToGuidString(line.UnitId),
        UnitName = line.Unit?.UnitName,
        UnitPrice = DecimalPolicy.RoundMoney(line.UnitPrice),
        Amount = DecimalPolicy.RoundMoney(line.Amount ?? 0),
        AcceptedQuantity = line.AcceptedQuantity is null ? null : DecimalPolicy.RoundQuantity(line.AcceptedQuantity.Value),
        RejectedQuantity = line.RejectedQuantity is null ? null : DecimalPolicy.RoundQuantity(line.RejectedQuantity.Value),
        QualityReason = line.QualityReason,
        LotNumber = line.LotNumber,
        ManufactureDate = line.ManufactureDate,
        ExpiredDate = line.ExpiredDate
    };

    public static InventoryIssueDto MapIssue(InventoryIssue issue, bool includeLines = false, bool includeMrxGroup = false) => new()
    {
        IssueId = GuidHelper.ToGuidString(issue.IssueId),
        SourceFamily = issue.MaterialRequestId is not null && issue.ReconciliationBatchId is null &&
            issue.Inventoryissuelines.Count > 0 &&
            issue.Inventoryissuelines.All(line => line.MaterialRequestLineId is not null && line.ReconciliationBatchLineId is null)
                ? InventoryIssueSourceFamilies.Default
                : issue.MaterialRequestId is null && issue.ReconciliationBatchId is not null &&
                    issue.Inventoryissuelines.Count > 0 &&
                    issue.Inventoryissuelines.All(line => line.MaterialRequestLineId is null && line.ReconciliationBatchLineId is not null)
                    ? InventoryIssueSourceFamilies.MaterialReconciliation
                    : InventoryIssueSourceFamilies.LegacyUnclassified,
        IssueCode = issue.IssueCode,
        IssueDate = issue.IssueDate,
        ShiftName = issue.ShiftName,
        WarehouseId = GuidHelper.ToGuidString(issue.WarehouseId),
        WarehouseName = issue.Warehouse?.WarehouseName,
        MaterialRequestId = issue.MaterialRequestId is null ? null : GuidHelper.ToGuidString(issue.MaterialRequestId),
        ReconciliationBatchId = issue.ReconciliationBatchId is null ? null : GuidHelper.ToGuidString(issue.ReconciliationBatchId),
        PreparationGroupId = issue.PreparationGroupId is null ? null : GuidHelper.ToGuidString(issue.PreparationGroupId),
        IssuedBy = GuidHelper.ToGuidString(issue.IssuedBy),
        IssuedByName = issue.IssuedByNavigation?.FullName,
        ReceivedBy = issue.ReceivedBy is not null ? GuidHelper.ToGuidString(issue.ReceivedBy) : null,
        ReceivedByName = issue.ReceivedByNavigation?.FullName,
        ReceivedAt = issue.ReceivedAt,
        CreatedAt = issue.CreatedAt,
        Lines = includeLines
            ? issue.Inventoryissuelines.Select(line => MapIssueLine(line, includeMrxGroup)).ToList()
            : new List<InventoryIssueLineDto>()
    };

    public static InventoryIssueLineDto MapIssueLine(InventoryIssueLine line, bool includeMrxGroup = false) => new()
    {
        IssueLineId = GuidHelper.ToGuidString(line.IssueLineId),
        MaterialRequestLineId = line.MaterialRequestLineId is null ? null : GuidHelper.ToGuidString(line.MaterialRequestLineId),
        ReconciliationBatchLineId = line.ReconciliationBatchLineId is null ? null : GuidHelper.ToGuidString(line.ReconciliationBatchLineId),
        ReconciliationBatchDailyLineId = line.ReconciliationBatchDailyLineId is null ? null : GuidHelper.ToGuidString(line.ReconciliationBatchDailyLineId),
        ReconciliationServiceDate = line.ReconciliationServiceDate,
        IngredientId = GuidHelper.ToGuidString(line.IngredientId),
        IngredientName = line.Ingredient?.IngredientName,
        CurrentMrxSupplierGroupLabel = includeMrxGroup ? GetHistoricalIngredientGroup(line.Ingredient) : null,
        RequestedQty = DecimalPolicy.RoundQuantity(line.RequestedQty),
        IssuedQty = DecimalPolicy.RoundQuantity(line.IssuedQty),
        UnitId = GuidHelper.ToGuidString(line.UnitId),
        UnitName = line.Unit?.UnitName
    };

    private static string GetHistoricalIngredientGroup(Ingredient? ingredient) =>
        ingredient is null ? "Chưa xác định nguyên liệu" : MrxSupplierGroups.GetLabel(ingredient.MrxSupplierGroupCode);

    public static InventoryReturnDto MapReturn(InventoryReturn inventoryReturn, bool includeLines = false) => new()
    {
        ReturnId = GuidHelper.ToGuidString(inventoryReturn.ReturnId),
        ReturnCode = inventoryReturn.ReturnCode,
        ReturnDate = inventoryReturn.ReturnDate,
        ShiftName = inventoryReturn.ShiftName,
        ReturnType = inventoryReturn.ReturnType,
        WarehouseId = GuidHelper.ToGuidString(inventoryReturn.WarehouseId),
        WarehouseName = inventoryReturn.Warehouse?.WarehouseName,
        IssueId = GuidHelper.ToGuidString(inventoryReturn.IssueId),
        IssueCode = inventoryReturn.Issue?.IssueCode,
        Reason = inventoryReturn.Reason,
        CreatedBy = GuidHelper.ToGuidString(inventoryReturn.CreatedBy),
        CreatedByName = inventoryReturn.CreatedByNavigation?.FullName,
        CreatedAt = inventoryReturn.CreatedAt,
        Status = inventoryReturn.ReceivedAt.HasValue
            ? inventoryReturn.ReturnType == "WASTE" ? "RECORDED" : "RECEIVED"
            : "PENDING_RECEIPT",
        ReceivedBy = inventoryReturn.ReceivedBy is null ? null : GuidHelper.ToGuidString(inventoryReturn.ReceivedBy),
        ReceivedByName = inventoryReturn.ReceivedByNavigation?.FullName,
        ReceivedAt = inventoryReturn.ReceivedAt,
        ConcurrencyVersion = inventoryReturn.ReceivedAt.HasValue ? 1 : 0,
        Lines = includeLines
            ? inventoryReturn.Inventoryreturnlines.Select(MapReturnLine).ToList()
            : new List<InventoryReturnLineDto>()
    };

    public static InventoryReturnLineDto MapReturnLine(InventoryReturnLine line) => new()
    {
        ReturnLineId = GuidHelper.ToGuidString(line.ReturnLineId),
        SourceIssueLineId = line.SourceIssueLineId is null ? null : GuidHelper.ToGuidString(line.SourceIssueLineId),
        IngredientId = GuidHelper.ToGuidString(line.IngredientId),
        IngredientName = line.Ingredient?.IngredientName,
        Quantity = DecimalPolicy.RoundQuantity(line.Quantity),
        UnitId = GuidHelper.ToGuidString(line.UnitId),
        UnitName = line.Unit?.UnitName
    };
}
