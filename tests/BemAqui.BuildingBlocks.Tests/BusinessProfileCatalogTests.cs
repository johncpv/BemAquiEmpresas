using BemAqui.BuildingBlocks.Modules;
using FluentAssertions;

namespace BemAqui.BuildingBlocks.Tests;

/// <summary>PERF-01 (ADR 0046): liberação efetiva por plano, perfil e exceção, e os três estados do menu.</summary>
public class BusinessProfileCatalogTests
{
    // Tabela-verdade completa: plano × perfil × exceção manual → liberado e estado no menu.
    [Theory]
    [InlineData(true, true, null, true, ModuleVisibility.Released)]
    [InlineData(true, false, null, false, ModuleVisibility.Hidden)]
    [InlineData(false, true, null, false, ModuleVisibility.Locked)]
    [InlineData(false, false, null, false, ModuleVisibility.Hidden)]
    [InlineData(true, true, false, false, ModuleVisibility.Locked)]
    [InlineData(true, false, true, true, ModuleVisibility.Released)]
    [InlineData(false, true, true, true, ModuleVisibility.Released)]
    [InlineData(false, false, true, true, ModuleVisibility.Released)]
    [InlineData(false, false, false, false, ModuleVisibility.Hidden)]
    public void Liberacao_efetiva_e_estado(bool inPlan, bool inProfile, bool? exception, bool released, ModuleVisibility state)
    {
        var effective = exception ?? BusinessProfileCatalog.Inherited(inPlan, inProfile);
        effective.Should().Be(released);
        BusinessProfileCatalog.Visibility(effective, inProfile).Should().Be(state);
    }

    [Fact]
    public void Perfis_combinam_por_uniao_e_sem_perfil_nao_ha_filtro()
    {
        var union = BusinessProfileCatalog.ModulesOf([BusinessProfileCatalog.Retail, BusinessProfileCatalog.Ecommerce])!;
        union.Should().Contain("kiosk").And.NotContain("production");
        BusinessProfileCatalog.ModulesOf([]).Should().BeNull();
        BusinessProfileCatalog.InProfile(null, "production").Should().BeTrue();
        BusinessProfileCatalog.Hidden([], new HashSet<string>()).Should().BeEquivalentTo(["configurator", "marketplaces", "marketplace_mercadolivre"], "tenant sem perfil mantém o cadeado de antes, menos nos módulos de exceção manual");
    }

    /// <summary>CFG-01a, B5: módulo de exceção manual não liberado fica oculto, também para o tenant sem perfil; liberado por exceção, aparece.</summary>
    [Fact]
    public void Modulo_de_excecao_manual_nao_liberado_fica_oculto_inclusive_sem_perfil()
    {
        BusinessProfileCatalog.InProfile(null, "configurator").Should().BeFalse();
        BusinessProfileCatalog.Visibility(false, BusinessProfileCatalog.InProfile(null, "configurator")).Should().Be(ModuleVisibility.Hidden);
        BusinessProfileCatalog.Hidden([BusinessProfileCatalog.Factory], new HashSet<string>()).Should().Contain("configurator");
        BusinessProfileCatalog.Hidden([], new HashSet<string> { "configurator" }).Should().Equal("marketplaces", "marketplace_mercadolivre");
    }

    [Fact]
    public void Fabrica_lista_exatamente_os_modulos_que_a_Konebras_tem_hoje() =>
        BusinessProfileCatalog.Find(BusinessProfileCatalog.Factory)!.Modules.Should().BeEquivalentTo(
            ["dashboard", "quotes", "projects", "parties", "engineering", "production", "inventory", "purchasing", "assets", "finance", "fiscal", "hr", "kiosk", "shopfloor", "identity", "settings",
                "pricing", "subscriptions"], "os 16 da Konebras, a Precificação (PRC-01) e as Assinaturas (REC-01a), as duas fora do menu até serem usadas");

    /// <summary>REC-01a (ADR 0056, CA 12 e 14): Assinaturas nos perfis com orçamento; cancel é a ação específica.</summary>
    [Fact]
    public void Assinaturas_nos_perfis_com_orcamento()
    {
        BusinessProfileCatalog.All.Where(p => p.Modules.Contains("subscriptions")).Select(p => p.Code).Should().Equal("factory", "services");
        ModuleCatalog.Find("subscriptions")!.Actions.Should().Equal("view", "edit", "approve", "cancel");
    }

    /// <summary>PRC-01 (ADR 0055): a Precificação está em todos os perfis; nenhum tenant com perfil a tem oculta.</summary>
    [Fact]
    public void Precificacao_em_todos_os_perfis_inclusive_a_Fabrica()
    {
        BusinessProfileCatalog.All.Where(p => p.Modules.Contains("pricing")).Select(p => p.Code).Should().Equal("factory", "retail", "services", "ecommerce");
        BusinessProfileCatalog.Hidden([BusinessProfileCatalog.Factory], new HashSet<string>()).Should().NotContain("pricing");
        ModuleCatalog.Find("pricing")!.Actions.Should().Equal("view", "edit");
    }

    [Fact]
    public void Perfis_e_segmentos_declarados()
    {
        BusinessProfileCatalog.All.Select(p => p.Code).Should().Equal("factory", "retail", "services", "ecommerce");
        BusinessProfileCatalog.Find("retail")!.Segments.Select(s => s.Code).Should().Equal("counter", "supermarket", "bakery", "restaurant", "snack_bar", "food_truck");
        BusinessProfileCatalog.Find("services")!.Segments.Select(s => s.Code).Should().Equal("workshop");
        BusinessProfileCatalog.IsKnown("retail", "workshop").Should().BeFalse();
    }

    /// <summary>CAT-01: o catálogo é de Comércio, Serviços e E-commerce; para a fábrica (Konebras), fica oculto.</summary>
    [Fact]
    public void Catalogo_de_produtos_so_nos_perfis_de_comercio_e_oculto_para_a_fabrica()
    {
        BusinessProfileCatalog.All.Where(p => p.Modules.Contains("catalog")).Select(p => p.Code).Should().Equal("retail", "services", "ecommerce");
        var allButCatalog = ModuleCatalog.All.Select(m => m.Code).Where(c => c != "catalog").ToHashSet(StringComparer.Ordinal);
        BusinessProfileCatalog.Hidden([BusinessProfileCatalog.Factory], allButCatalog).Should().Equal("catalog");
    }

    /// <summary>EXE-RH: o cadastro de pessoas do RH é só do perfil Serviços e é o único recurso que abre parte de um módulo não liberado.</summary>
    [Fact]
    public void Cadastro_de_pessoas_do_RH_so_no_perfil_Servicos_e_abre_so_o_hr()
    {
        BusinessProfileCatalog.Features[BusinessProfileCatalog.PeopleRegistryFeature].Should().Equal(BusinessProfileCatalog.Services);
        BusinessProfileCatalog.HasFeature([BusinessProfileCatalog.Factory], BusinessProfileCatalog.PeopleRegistryFeature).Should().BeFalse("a Konebras tem o RH pelo plano");
        BusinessProfileCatalog.HasFeature([BusinessProfileCatalog.Retail], BusinessProfileCatalog.PeopleRegistryFeature).Should().BeFalse();
        BusinessProfileCatalog.PartialModuleFeatures.Should().BeEquivalentTo(new Dictionary<string, string> { [BusinessProfileCatalog.PeopleRegistryFeature] = "hr" });
        BusinessProfileCatalog.OpensModule(BusinessProfileCatalog.PeopleRegistryFeature, "hr").Should().BeTrue();
        BusinessProfileCatalog.OpensModule(BusinessProfileCatalog.PeopleRegistryFeature, "finance").Should().BeFalse();
        BusinessProfileCatalog.OpensModule(BusinessProfileCatalog.ServiceExecutionFeature, "projects").Should().BeFalse("os demais recursos valem só com o módulo liberado");
    }
}
