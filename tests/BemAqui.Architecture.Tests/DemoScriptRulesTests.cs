using FluentAssertions;
using NetArchTest.Rules;

namespace BemAqui.Architecture.Tests;

/// <summary>
/// DEMO-03 CA 2 (ADR 0063 §3): os roteiros de demonstração só chamam casos de uso (serviços de aplicação e contratos dos módulos). O projeto
/// <c>BemAqui.DemoScripts</c> não referencia <c>Infrastructure</c> nem <c>Endpoints</c> de módulo, e nenhum tipo dele depende de EF Core, Npgsql ou de um
/// <c>DbContext</c>: a única operação fora dos casos de uso (a cópia do banco por <c>TEMPLATE</c>) fica atrás da porta <c>IDemoDatabaseAdmin</c>, na Plataforma.
/// </summary>
public class DemoScriptRulesTests
{
    [Fact]
    public void Roteiros_nao_referenciam_infraestrutura_nem_endpoints_de_modulo()
    {
        var project = Solution.Projects.Single(p => p.Name == "BemAqui.DemoScripts");
        project.ProjectReferences.Where(r => r.EndsWith(".Infrastructure", StringComparison.Ordinal) || r.EndsWith(".Endpoints", StringComparison.Ordinal) || r.EndsWith(".Host", StringComparison.Ordinal))
            .Should().BeEmpty();
        project.PackageReferences.Where(p => p.StartsWith("Microsoft.EntityFrameworkCore", StringComparison.Ordinal) || p.StartsWith("Npgsql", StringComparison.Ordinal))
            .Should().BeEmpty();
    }

    [Fact]
    public void Tipos_dos_roteiros_nao_usam_banco_direto()
    {
        var assembly = Solution.Assemblies.Single(a => a.GetName().Name == "BemAqui.DemoScripts");
        var result = Types.InAssembly(assembly).ShouldNot()
            .HaveDependencyOnAny("Microsoft.EntityFrameworkCore", "Npgsql", "BemAqui.BuildingBlocks.Persistence")
            .GetResult();

        result.IsSuccessful.Should().BeTrue(string.Join(", ", result.FailingTypeNames ?? []));
    }
}
