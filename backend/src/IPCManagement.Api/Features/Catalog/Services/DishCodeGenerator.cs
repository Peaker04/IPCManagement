using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace IPCManagement.Api.Features.Catalog.Services;

internal static class DishCodeGenerator
{
    private const int MaxDishCodeLength = 50;

    internal static string NormalizeDishName(string? value)
        => Regex.Replace((value ?? string.Empty).Normalize(NormalizationForm.FormC).Trim(), @"\s+", " ");

    internal static string CreateStableCode(string dishName)
    {
        var normalized = NormalizeDishName(dishName).ToUpperInvariant();
        var hash = SHA1.HashData(Encoding.UTF8.GetBytes(normalized));
        return $"DISH-{Convert.ToHexString(hash)[..10]}";
    }

    internal static string CreateUniqueCode(string dishName, ISet<string> usedCodes)
    {
        var baseCode = CreateStableCode(dishName);
        var candidate = baseCode;
        for (var suffix = 2; usedCodes.Contains(candidate); suffix++)
        {
            var suffixText = $"-{suffix}";
            var maxBaseLen = MaxDishCodeLength - suffixText.Length;
            var trimmedBase = baseCode.Length > maxBaseLen ? baseCode[..maxBaseLen] : baseCode;
            candidate = $"{trimmedBase}{suffixText}";
        }

        usedCodes.Add(candidate);
        return candidate;
    }
}
