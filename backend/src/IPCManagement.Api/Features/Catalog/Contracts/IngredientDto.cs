using System.ComponentModel.DataAnnotations;

using System.Text.Json.Serialization;
using IPCManagement.Api.Shared.Contracts;

namespace IPCManagement.Api.Features.Catalog.Contracts;

/// <summary>Response DTO — trả ra ngoài client.</summary>
public class IngredientDto
{
    public string PreparationGroupCode { get; set; } = "UNCLASSIFIED";
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public MrxSupplierGroupDto? MrxSupplierGroup { get; set; }
    public string  IngredientId   { get; set; } = string.Empty;
    public string  IngredientCode { get; set; } = string.Empty;
    public string  IngredientName { get; set; } = string.Empty;
    public bool    IsActive       { get; set; }
    public bool?   IsFreshDaily   { get; set; }
    public decimal ReferencePrice { get; set; }
    public string  UnitId         { get; set; } = string.Empty;
    public string? UnitName       { get; set; }
    public string  WarehouseId    { get; set; } = string.Empty;
    public string? WarehouseName  { get; set; }
}

public sealed record MrxSupplierGroupChangeDto(
    string AuditId, DateTime ChangedAt, string ChangedByName, string PreviousGroupLabel, string NewGroupLabel);

public sealed class UpdateMrxSupplierGroupRequest
{
    [JsonRequired]
    [MaxLength(MrxSupplierGroups.CodeMaxLength)]
    public string? ExpectedCode { get; init; }

    [JsonRequired]
    [MaxLength(MrxSupplierGroups.CodeMaxLength)]
    public string? Code { get; init; }
}

/// <summary>Request DTO — tạo mới nguyên liệu.</summary>
public class CreateIngredientRequest
{
    public string PreparationGroupCode { get; set; } = "UNCLASSIFIED";
    [MaxLength(50)]
    public string? IngredientCode { get; set; }

    [Required]
    [MaxLength(200)]
    public string  IngredientName { get; set; } = string.Empty;

    public bool    IsFreshDaily   { get; set; } = false;

    [Range(0, double.MaxValue)]
    public decimal ReferencePrice { get; set; } = 0;

    [Required]
    public string  UnitId         { get; set; } = string.Empty;

    public string? WarehouseId    { get; set; }
}

/// <summary>Request DTO — cập nhật nguyên liệu.</summary>
public class UpdateIngredientRequest
{
    public string? PreparationGroupCode { get; set; }
    [MaxLength(200)]
    public string? IngredientName { get; set; }

    public bool?   IsFreshDaily   { get; set; }

    [Range(0, double.MaxValue)]
    public decimal? ReferencePrice { get; set; }

    public string?  UnitId        { get; set; }
    public string?  WarehouseId   { get; set; }
    public bool?    IsActive      { get; set; }
}
