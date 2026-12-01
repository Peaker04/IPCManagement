using IPCManagement.Api.Helpers;
using IPCManagement.Api.Models.Entities;
using IPCManagement.Api.Features.Catalog.Contracts;
using IPCManagement.Api.Shared.Contracts;

namespace IPCManagement.Api.Helpers.Mappers;

public static class IngredientMapper
{
    public static IngredientDto MapToDto(Ingredient e, bool includeMrxSupplierGroup = false) => new()
    {
        IngredientId   = GuidHelper.ToGuidString(e.IngredientId),
        IngredientCode = e.IngredientCode,
        IngredientName = e.IngredientName,
        PreparationGroupCode = e.PreparationGroupCode,
        MrxSupplierGroup = includeMrxSupplierGroup
            ? new(e.MrxSupplierGroupCode, MrxSupplierGroups.GetLabel(e.MrxSupplierGroupCode))
            : null,
        IsActive       = e.IsActive ?? true,
        IsFreshDaily   = e.IsFreshDaily,
        ReferencePrice = DecimalPolicy.RoundMoney(e.ReferencePrice),
        UnitId         = GuidHelper.ToGuidString(e.UnitId),
        UnitName       = e.Unit?.UnitName,
        WarehouseId    = GuidHelper.ToGuidString(e.WarehouseId),
        WarehouseName  = e.Warehouse?.WarehouseName
    };
}
