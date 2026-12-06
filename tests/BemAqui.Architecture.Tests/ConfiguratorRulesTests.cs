using BemAqui.BuildingBlocks.Modules;
using FluentAssertions;
using NetArchTest.Rules;

namespace BemAqui.Architecture.Tests;

/// <summary>
/// CFG-01a (A-12, S-10, M-8): o módulo Configurador tem as 5 camadas e dependência de mão única; fica fora de perfis e de planos; e o
/// domínio do motor não usa API de execução de código, reflexão, relógio, E/S nem rede.
/// </summary>
public class ConfiguratorRulesTests
{
    private static ProjectInfo Project(string layer) => Solution.Projects.Single(p => p.Name == $"BemAqui.Configurator.{layer}");

    [Fact]
    public void Contracts_nao_referencia_outro_modulo() =>
        Project("Contracts").ProjectReferences.Select(Solution.Classify).Where(t => t.Module is not null).Should().BeEmpty();

    [Fact]
    public void Domain_nao_referencia_EF_ASPNET_nem_outro_modulo()
    {
        Project("Domain").ProjectReferences.Select(Solution.Classify).Where(t => t.Module is not null).Should().BeEmpty();
        Rules.DomainInfrastructure([Project("Domain")]).Should().BeEmpty();
    }

    [Fact]
    public void Application_so_referencia_de_fora_o_Inventory_Contracts()
    {
        var others = Project("Application").ProjectReferences.Select(Solution.Classify)
            .Where(t => t.Module is not null && t.Module != "Configurator")
            .Select(t => $"BemAqui.{t.Module}.{t.Layer}");
        others.Should().BeEquivalentTo(["BemAqui.Inventory.Contracts"]);
    }

    /// <summary>Mão única: Comercial e Engenharia podem ler o Configurador; o Configurador não referencia Engenharia, Comercial nem Produção.</summary>
    [Fact]
    public void Configurador_nao_referencia_Engenharia_Comercial_nem_Producao()
    {
        var modules = Solution.Projects.Where(p => p.Module == "Configurator")
            .SelectMany(p => p.ProjectReferences.Select(Solution.Classify))
            .Where(t => t.Module is not null)
            .Select(t => t.Module!)
            .Distinct()
            .ToList();
        modules.Should().NotContain(["Engineering", "Commercial", "Production"]);

        // Quem pode referenciar o Contracts do Configurador: só Commercial.Application, Engineering.Application (CFG-03) e Production.Application (CFG-04c e CFG-06, só leitura).
        Solution.Projects.Where(p => p.Module is not null and not "Configurator" && p.ProjectReferences.Any(r => r == "BemAqui.Configurator.Contracts"))
            .Select(p => p.Name).Should().BeSubsetOf(["BemAqui.Commercial.Application", "BemAqui.Engineering.Application", "BemAqui.Production.Application"]);
    }

    [Fact]
    public void Tipos_do_Configurador_so_dependem_de_Contracts_de_outro_modulo()
    {
        var own = Solution.Assemblies.Where(a => a.GetName().Name!.StartsWith("BemAqui.Configurator.", StringComparison.Ordinal)).ToArray();
        var forbidden = Solution.ModuleNames.Where(m => m != "Configurator")
            .SelectMany(m => new[] { "Domain", "Application", "Infrastructure", "Endpoints" }.Select(l => $"BemAqui.{m}.{l}")).ToArray();
        var result = Types.InAssemblies(own).ShouldNot().HaveDependencyOnAny(forbidden).GetResult();
        result.IsSuccessful.Should().BeTrue(string.Join(", ", result.FailingTypeNames ?? []));
    }

    /// <summary>S-10 (CA 2 e 3): o módulo está no catálogo, é de exceção manual e não está em nenhum perfil.</summary>
    [Fact]
    public void Configurator_esta_no_catalogo_fora_de_todos_os_perfis_e_de_todos_os_planos()
    {
        var module = ModuleCatalog.Find("configurator")!;
        module.ManualOnly.Should().BeTrue();
        module.Area.Should().Be(ModuleAreas.Factory);
        module.Actions.Should().Equal("view", "create", "edit", "approve", "delete", "configure");
        module.Specific.Single().Should().Be(new ModuleAction("configure", "Configurar", "Responder às perguntas de um configurador e calcular o memorial, sem alterar as regras."));
        module.ApproveMeaning.Should().Be("liberar a revisão do configurador e validar o memorial de cálculo");
        BusinessProfileCatalog.All.SelectMany(p => p.Modules).Should().NotContain("configurator");
        ModuleCatalog.PlanEligible.Select(m => m.Code).Should().NotContain("configurator");
        ModuleCatalog.TwoFactorActions.Should().NotContain("configurator.configure");
    }

    [Fact]
    public void Modulo_de_excecao_manual_nunca_esta_em_perfil() =>
        PermissionRules.ManualOnlyProblems(BusinessProfileCatalog.All).Should().BeEmpty();

    [Fact]
    public void Perfil_com_modulo_de_excecao_manual_viola() =>
        PermissionRules.ManualOnlyProblems([new BusinessProfileDefinition("x", "X", "X", ["finance", "configurator"], [])])
            .Should().ContainSingle().Which.Should().Contain("configurator");

    // ---- M-8: varredura de APIs proibidas no domínio do motor ----

    [Fact]
    public void Dominio_do_motor_nao_usa_API_de_execucao_de_codigo_reflexao_relogio_ES_nem_rede()
    {
        var sources = ConfiguratorDomainRules.DomainSources().ToList();
        sources.Should().NotBeEmpty();
        ConfiguratorDomainRules.SourceViolations(sources).Should().BeEmpty();
    }

    [Fact]
    public void Dominio_do_motor_nao_tem_pacote_e_so_referencia_o_SharedKernel() =>
        ConfiguratorDomainRules.ProjectViolations(Project("Domain")).Should().BeEmpty();

    [Fact]
    public void Tipos_do_dominio_do_motor_nao_dependem_de_reflexao_expressoes_compiladas_ES_nem_rede()
    {
        var domain = Solution.Assemblies.Single(a => a.GetName().Name == "BemAqui.Configurator.Domain");
        var result = Types.InAssembly(domain).ShouldNot().HaveDependencyOnAny(
            "System.Reflection", "System.Linq.Expressions", "Microsoft.CodeAnalysis", "System.IO", "System.Net", "System.Text.RegularExpressions",
            "Microsoft.EntityFrameworkCore", "Npgsql", "System.Diagnostics.Process").GetResult();
        result.IsSuccessful.Should().BeTrue(string.Join(", ", result.FailingTypeNames ?? []));
    }

    /// <summary>A varredura precisa falhar quando a API proibida aparece (prova de que a regra não é vazia).</summary>
    [Theory]
    [InlineData("var m = typeof(string).GetMethod(\"X\"); using System.Reflection;")]
    [InlineData("var f = System.Reflection.Emit.OpCodes.Nop;")]
    [InlineData("var x = Activator.CreateInstance(t);")]
    [InlineData("var t = Type.GetType(name);")]
    [InlineData("var e = Expression.Lambda(body).Compile();")]
    [InlineData("using Microsoft.CodeAnalysis.CSharp.Scripting;")]
    [InlineData("dynamic d = 1;")]
    [InlineData("var now = DateTime.UtcNow;")]
    [InlineData("var now = DateTime.Now;")]
    [InlineData("var sw = Stopwatch.StartNew();")]
    [InlineData("var r = new Random();")]
    [InlineData("var v = Environment.GetEnvironmentVariable(\"X\");")]
    [InlineData("var t = File.ReadAllText(path);")]
    [InlineData("var c = new HttpClient();")]
    [InlineData("var rx = new Regex(\"a+\");")]
    [InlineData("class X : DbContext { }")]
    [InlineData("var g = Guid.NewGuid();")]
    public void Varredura_reprova_API_proibida(string source) =>
        ConfiguratorDomainRules.SourceViolations([("X.cs", source)]).Should().NotBeEmpty();

    /// <summary>B7: o código dentro das chaves de um texto interpolado é código e precisa ser varrido (verbatim e bruto também).</summary>
    [Theory]
    [InlineData("var s = $\"{DateTime.Now}\";")]
    [InlineData("var s = $@\"linha {DateTime.UtcNow:O} \"\"x\"\" \";")]
    [InlineData("var s = @$\"{Guid.NewGuid()}\";")]
    [InlineData("var s = $\"\"\"{Environment.TickCount}\"\"\";")]
    [InlineData("var s = @\"texto\"\" \"; var r = new Random();")]
    [InlineData("var s = \"\"\" aspas \" dentro \"\"\"; var r = new Random();")]
    public void Varredura_reprova_codigo_em_texto_interpolado_e_depois_de_texto_verbatim_ou_bruto(string source) =>
        ConfiguratorDomainRules.SourceViolations([("X.cs", source)]).Should().NotBeEmpty();

    [Theory]
    [InlineData("var s = @\"Não use Random nem \"\"File.Read\"\" aqui\";")]
    [InlineData("var s = \"\"\"Random \" File.Read\"\"\";")]
    [InlineData("var s = $\"valor {Math.Round(x, 4)} em reais\";")]
    public void Varredura_aceita_texto_verbatim_bruto_e_interpolado_sem_API_proibida(string source) =>
        ConfiguratorDomainRules.SourceViolations([("X.cs", source)]).Should().BeEmpty();

    [Theory]
    [InlineData("// DateTime.UtcNow no comentário não conta")]
    [InlineData("/* Activator.CreateInstance */ var a = 1;")]
    [InlineData("var m = \"Não use Random nem File.Read\";")]
    [InlineData("var rounded = Math.Round(x, 4, MidpointRounding.AwayFromZero); var h = SHA256.HashData(bytes);")]
    public void Varredura_aceita_comentario_texto_e_codigo_puro(string source) =>
        ConfiguratorDomainRules.SourceViolations([("X.cs", source)]).Should().BeEmpty();

    [Fact]
    public void Projeto_de_dominio_com_pacote_ou_referencia_indevida_viola()
    {
        var bad = new ProjectInfo("BemAqui.Configurator.Domain", "Configurator", "Domain", ["BemAqui.Inventory.Contracts"], ["NCalc"], []);
        ConfiguratorDomainRules.ProjectViolations(bad).Should().HaveCount(2);
    }
}
