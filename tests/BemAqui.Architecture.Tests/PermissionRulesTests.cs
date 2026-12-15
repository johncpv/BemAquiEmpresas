using BemAqui.BuildingBlocks.Modules;
using FluentAssertions;

namespace BemAqui.Architecture.Tests;

public class PermissionRulesTests
{
    [Fact]
    public void Codigo_so_usa_modulos_e_permissoes_do_catalogo() =>
        PermissionRules.Violations(PermissionRules.SolutionSources()).Should().BeEmpty();

    [Fact]
    public void Catalogo_de_modulos_e_consistente() =>
        PermissionRules.CatalogProblems().Should().BeEmpty();

    [Theory]
    [InlineData("""x.RequirePermission("finance.entry.approve")""")]
    [InlineData("""x.RequirePermission("finance.publish")""")]
    [InlineData("""x.RequireModule("crm")""")]
    public void Permissao_de_tres_niveis_ou_fora_do_catalogo_viola(string source) =>
        PermissionRules.Violations([("X.cs", source)]).Should().ContainSingle();

    [Theory]
    [InlineData("""x.RequirePermission("finance.pay")""")]
    [InlineData("""x.RequirePermission("hr.view_sensitive")""")]
    [InlineData("""x.RequireModule("settings")""")]
    public void Permissao_do_catalogo_e_aceita(string source) =>
        PermissionRules.Violations([("X.cs", source)]).Should().BeEmpty();

    /// <summary>
    /// Os 16 módulos da ADR 0010, os do PDV, um por story (CAT-01: <c>catalog</c>; VND-01: <c>sales</c>; os dois fora do perfil Fábrica), e o
    /// <c>conecta</c> (INT-01, ADR 0053 §12), fora de todos os perfis, e o <c>pricing</c> (PRC-01, ADR 0055), em todos, e o <c>subscriptions</c> (REC-01a, ADR 0056), e o
    /// <c>partner_apps</c> (INT-06a-2, ADR 0058 §4), fora de todos os perfis, e o <c>marketplaces</c> (MKT-00a, ADR 0060 §1), fora de todos os perfis e dos planos,
    /// e o <c>marketplace_mercadolivre</c> (MKT-01a, A-11), módulo do canal, também fora de todos os perfis e dos planos.
    /// </summary>
    [Fact]
    public void Catalogo_tem_os_16_modulos_aprovados_na_ADR_0010_e_os_do_PDV() =>
        ModuleCatalog.All.Select(m => m.Code).Should().BeEquivalentTo(
            ["dashboard", "quotes", "projects", "parties", "engineering", "production", "inventory", "purchasing", "assets", "finance", "fiscal", "hr", "kiosk", "shopfloor", "identity", "settings",
                "catalog", "sales", "pos", "conecta", "pricing", "subscriptions", "configurator", "partner_apps", "marketplaces", "marketplace_mercadolivre"]);

    /// <summary>PERF-01 CA 2: perfil de negócio só cita módulo do <c>ModuleCatalog</c>; a falha diz o perfil e o código.</summary>
    [Fact]
    public void Perfil_de_negocio_so_cita_modulo_do_catalogo() =>
        PermissionRules.ProfileProblems(BusinessProfileCatalog.All).Should().BeEmpty();

    [Fact]
    public void Perfil_com_modulo_inexistente_viola() =>
        PermissionRules.ProfileProblems([new BusinessProfileDefinition("x", "X", "X", ["finance", "crm"], [])])
            .Should().ContainSingle().Which.Should().Be("perfil x: módulo crm fora do ModuleCatalog");
}
