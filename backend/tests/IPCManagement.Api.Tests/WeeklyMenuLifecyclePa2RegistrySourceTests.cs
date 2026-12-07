using FluentAssertions;
using IPCManagement.Api.Features.Coordination.Controllers;
using IPCManagement.Api.Features.Planning.Controllers;
using IPCManagement.Api.Features.SampleData.Controllers;
using IPCManagement.Api.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace IPCManagement.Api.Tests;

public sealed class WeeklyMenuLifecyclePa2RegistrySourceTests
{
    [Fact]
    public void Registered_authorization_policies_bind_coordination_roles_without_weakening()
    {
        var programPath = Path.Combine(FindWorkspaceRoot(), "backend", "src", "IPCManagement.Api", "Program.cs");
        var tree = CSharpSyntaxTree.ParseText(File.ReadAllText(programPath), path: programPath);
        var addPolicyCalls = tree.GetRoot()
            .DescendantNodes()
            .OfType<InvocationExpressionSyntax>()
            .Where(invocation =>
                invocation.Expression is MemberAccessExpressionSyntax access &&
                access.Name.Identifier.Text == "AddPolicy" &&
                invocation.ArgumentList.Arguments.Count >= 2)
            .ToList();

        foreach (var policyConst in new[]
        {
            "AuthorizationPolicies.CoordinationAccess",
            "AuthorizationPolicies.DemandGenerateAccess",
        })
        {
            var policyInvocation = addPolicyCalls.Single(call =>
                call.ArgumentList.Arguments[0].Expression.ToString() == policyConst);
            var roleRequirementInvocations = policyInvocation.ArgumentList.Arguments[1]
                .DescendantNodes()
                .OfType<InvocationExpressionSyntax>()
                .Where(inner =>
                    inner.Expression is MemberAccessExpressionSyntax access &&
                    access.Name.Identifier.Text == "RequireRole")
                .ToList();

            roleRequirementInvocations.Should().ContainSingle(
                $"{policyConst} phải gắn chính xác một RequireRole(...)");
            roleRequirementInvocations[0].ArgumentList.Arguments.ToString()
                .Should().Contain("AuthorizationPolicies.CoordinationRoles");
        }
    }

    [Fact]
    public void Backend_controller_policies_used_by_pa2_registry_are_still_authoritative()
    {
        AuthorizationPolicies.CoordinationRoles.Should().Contain(["Admin", "Manager", "Coordinator"]);
        AuthorizationPolicies.AllPermissions.Should().Contain(AuthorizationPolicies.CoordinationOrderLock);
        AuthorizationPolicies.AllPermissions.Should().NotContain("orders.lock");
        AuthorizationPolicies.DemandGenerateAccess.Should().Be("DemandGenerateAccess");

        GetControllerPolicy<WeeklyMenuImportsController>()
            .Should().Be(AuthorizationPolicies.CoordinationAccess);
        GetControllerPolicy<MenuSchedulesController>()
            .Should().Be(AuthorizationPolicies.CoordinationAccess);
        GetControllerPolicy<MealQuantityPlansController>()
            .Should().Be(AuthorizationPolicies.CoordinationAccess);
        GetControllerPolicy<MaterialDemandController>()
            .Should().Be(AuthorizationPolicies.DemandGenerateAccess);
    }

    private static string GetControllerPolicy<T>()
        => typeof(T).GetCustomAttributes(typeof(AuthorizeAttribute), true)
            .Cast<AuthorizeAttribute>()
            .Single(attribute => attribute.Policy is not null)
            .Policy!;

    private static string FindWorkspaceRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "package.json")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName
            ?? throw new InvalidOperationException("Không tìm thấy workspace root cho PA-2 policy assertions.");
    }
}
