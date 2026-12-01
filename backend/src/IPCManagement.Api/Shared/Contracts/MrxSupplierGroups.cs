using System.Collections.Frozen;
using System.Text.Json.Serialization;

namespace IPCManagement.Api.Shared.Contracts;

public sealed record MrxSupplierGroupDto([property: JsonRequired] string? Code, string Label);

public static class MrxSupplierGroups
{
    public const int CodeMaxLength = 24;
    internal const string AuditBusinessArea = "MRX_CATALOG";

    public static readonly FrozenDictionary<string, string> Labels = new Dictionary<string, string>
    {
        ["PRODUCE"] = "NCC Rau",
        ["SEASONING"] = "NCC Gia vị",
        ["FRESH_FISH"] = "NCC Cá tươi",
        ["FRESH_PORK_BEEF"] = "NCC Thịt heo bò tươi",
        ["FRESH_POULTRY"] = "NCC Thịt gà vịt tươi",
        ["SHRIMP"] = "NCC Tôm",
        ["NOODLES"] = "NCC Bún/Mỳ/phở",
        ["VEGETARIAN"] = "NCC Chay",
        ["FROZEN"] = "NCC Đông lạnh",
        ["EGGS"] = "NCC Trứng",
        ["MAM"] = "NCC Mắm",
        ["RICE"] = "NCC Gạo",
        ["DAIRY"] = "NCC Sữa và chế phẩm",
        ["PACKAGING"] = "NCC Vật tư và bao bì",
        ["BAKERY"] = "NCC Bánh",
        ["BEVERAGES"] = "NCC Nước giải khát",
        ["ICE"] = "NCC Nước đá"
    }.ToFrozenDictionary(StringComparer.Ordinal);

    public static string GetLabel(string? code) =>
        code is not null && Labels.TryGetValue(code, out var label) ? label : "Chưa phân nhóm";
}
