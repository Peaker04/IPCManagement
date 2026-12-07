using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace IPCManagement.Api.Tests;

public sealed class OperationalWarehouseTrustSurfaceClosureTests
{
    private static readonly string Root = FindRepositoryRoot();
    private static readonly HashSet<string> AllowedWarehouseFiles = new(StringComparer.OrdinalIgnoreCase)
    {
        "OperationalWarehouseResolver.cs",
        "WarehouseRepository.cs",
        "WarehouseService.cs",
        "WarehousesController.cs",
    };

    [Fact]
    public void Production_source_has_no_direct_warehouse_first_element_selection_outside_resolver_via_roslyn()
    {
        var apiRoot = Path.Combine(Root, "backend", "src", "IPCManagement.Api");
        var sourceFiles = Directory.GetFiles(apiRoot, "*.cs", SearchOption.AllDirectories)
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}Migrations{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
            .Where(path => !AllowedWarehouseFiles.Contains(Path.GetFileName(path)))
            .ToArray();

        Assert.True(sourceFiles.Length >= 50);
        var violations = new List<string>();

        foreach (var file in sourceFiles)
        {
            var tree = CSharpSyntaxTree.ParseText(File.ReadAllText(file), path: file);
            var rootNode = tree.GetRoot();
            var relPath = Path.GetRelativePath(Root, file).Replace('\\', '/');

            foreach (var invocation in rootNode.DescendantNodes().OfType<InvocationExpressionSyntax>())
            {
                if (invocation.Expression is MemberAccessExpressionSyntax memberAccess)
                {
                    var methodName = memberAccess.Name.Identifier.Text;
                    if (methodName is "First" or "FirstOrDefault" or "Single" or "SingleOrDefault")
                    {
                        var targetText = memberAccess.Expression.ToString();
                        if (targetText.EndsWith(".Warehouses", StringComparison.Ordinal) ||
                            string.Equals(targetText, "Warehouses", StringComparison.Ordinal))
                        {
                            var line = tree.GetLineSpan(invocation.Span).StartLinePosition.Line + 1;
                            violations.Add($"{relPath}:{line} direct .{methodName}() on Warehouses");
                        }
                    }
                }
            }

            foreach (var elementAccess in rootNode.DescendantNodes().OfType<ElementAccessExpressionSyntax>())
            {
                var targetText = elementAccess.Expression.ToString();
                if (string.Equals(targetText, "warehouses", StringComparison.OrdinalIgnoreCase) &&
                    elementAccess.ArgumentList.Arguments.Any(arg => arg.ToString() == "0"))
                {
                    var line = tree.GetLineSpan(elementAccess.Span).StartLinePosition.Line + 1;
                    violations.Add($"{relPath}:{line} direct warehouses[0] index access");
                }
            }
        }

        Assert.True(violations.Count == 0, $"Direct warehouse selection bypasses found:\n{string.Join("\n", violations)}");
    }

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "AGENTS.md")))
            directory = directory.Parent;
        return directory?.FullName ?? throw new InvalidOperationException("Repository root not found.");
    }
}
