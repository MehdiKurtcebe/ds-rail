using System.Reflection;

namespace DsRail.Domain.Tests;

public sealed class ArchitectureGuardTests
{
    [Fact]
    public void DomainAssembly_ShouldHaveNoInfrastructureOrFrameworkDependencies()
    {
        Assembly domainAssembly = Assembly.Load("DsRail.Domain");
        string[] referencedNames = domainAssembly
            .GetReferencedAssemblies()
            .Select(a => a.Name ?? string.Empty)
            .ToArray();

        string[] forbiddenPrefixes =
        [
            "Microsoft.EntityFrameworkCore",
            "Microsoft.AspNetCore",
            "Npgsql",
            "MediatR",
            "FluentValidation",
            "Serilog",
            "DsRail.Application",
            "DsRail.Infrastructure",
            "DsRail.Api"
        ];

        foreach (string prefix in forbiddenPrefixes)
        {
            Assert.DoesNotContain(
                referencedNames,
                name => name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
        }
    }
}
