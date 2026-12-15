using BemAqui.BuildingBlocks.Modules;
using BemAqui.Identity.Application.Shopfloor;
using FluentAssertions;

namespace BemAqui.Integration.Tests.Marketplaces;

/// <summary>MKT-00a CA 4 e 5: o módulo no catálogo, fora de perfil e de plano, e as ações que nunca vão a aplicativo conectado nem a PIN.</summary>
public class MarketplacesCatalogTests
{
    private static readonly string[] Actions = ["view", "create", "edit", "approve", "delete", "view_buyer_data", "ship", "publish"];

    [Fact]
    public void Modulo_Canais_de_venda_esta_na_area_Loja_depois_do_PDV_com_as_oito_acoes()
    {
        var module = ModuleCatalog.Find("marketplaces")!;
        module.Name.Should().Be("Canais de venda");
        module.Area.Should().Be(ModuleAreas.Store);
        module.Order.Should().Be(48);
        module.Actions.Should().BeEquivalentTo(Actions);
        module.ApproveMeaning.Should().Be("confirmar o repasse e liberar publicação retida");
        module.Specific.Single(a => a.Code == "view_buyer_data").Label.Should().Be("Ver dados do comprador");
        module.Specific.Single(a => a.Code == "ship").Label.Should().Be("Imprimir etiqueta e corrigir o endereço de entrega");
        // MKT-06a (P6-01): publicar tem ação própria, só do Proprietário por padrão (sem seed patch) e nunca de aplicativo conectado.
        module.Specific.Single(a => a.Code == "publish").Label.Should().Be("Publicar e encerrar anúncio");
        ConnectedAppScopes.IsNeverGranted("marketplaces.publish").Should().BeTrue();
        BusinessProfileCatalog.All.SelectMany(p => p.Modules).Should().NotContain("marketplaces", "sem perfil, nenhum grupo padrão ganha a ação");
        ModuleCatalog.All.Where(m => m.Area == ModuleAreas.Store).OrderBy(m => m.Order).Select(m => m.Code).Should().Equal("catalog", "sales", "pos", "marketplaces", "marketplace_mercadolivre");
    }

    [Fact]
    public void Modulo_fica_fora_de_todos_os_perfis_e_de_todos_os_planos()
    {
        BusinessProfileCatalog.All.SelectMany(p => p.Modules).Should().NotContain("marketplaces");
        ModuleCatalog.PlanEligible.Select(m => m.Code).Should().NotContain("marketplaces");
        ModuleCatalog.Find("marketplaces")!.ManualOnly.Should().BeTrue();
        // Sem perfil e com a Fábrica, o módulo novo fica oculto (A-11); liberado por exceção manual, aparece.
        BusinessProfileCatalog.Hidden([], new HashSet<string>()).Should().Contain("marketplaces");
        BusinessProfileCatalog.Hidden([BusinessProfileCatalog.Factory], new HashSet<string>()).Should().Contain("marketplaces");
        BusinessProfileCatalog.Hidden([BusinessProfileCatalog.Retail], new HashSet<string>()).Should().Contain("marketplaces");
        BusinessProfileCatalog.Hidden([], new HashSet<string> { "marketplaces" }).Should().NotContain("marketplaces");
    }

    [Fact]
    public void Dados_do_comprador_e_approve_nunca_vao_a_aplicativo_conectado_nem_a_PIN()
    {
        ModuleCatalog.ReservedActions.Should().Contain("marketplaces.view_buyer_data");
        ConnectedAppScopes.IsNeverGranted("marketplaces.view_buyer_data").Should().BeTrue();
        PinProfile.IsSensitive("marketplaces.view_buyer_data").Should().BeTrue();
        ConnectedAppScopes.IsNeverGranted("marketplaces.approve").Should().BeTrue("o .approve já fica fora pela regra");
        PinProfile.IsSensitive("marketplaces.approve").Should().BeTrue();
        // "ship" é outra ação: imprimir etiqueta não abre o documento do comprador, que segue mascarado.
        ModuleCatalog.Find("marketplaces")!.HasAction("ship").Should().BeTrue();
        // Mas não vai a aplicativo conectado (ConnectedAppScopes.NeverGranted), sem entrar em ReservedActions: o auxiliar de expedição segue sem PIN.
        ModuleCatalog.ReservedActions.Should().NotContain("marketplaces.ship");
        ConnectedAppScopes.IsNeverGranted("marketplaces.ship").Should().BeTrue();
        PinProfile.IsSensitive("marketplaces.ship").Should().BeFalse();
    }

    /// <summary>MKT-00o CA 2: o seed sugere o grupo Expedição, com ship e o que a fila de separação pede, sem o dado do comprador; tudo do catálogo.</summary>
    [Fact]
    public void Grupo_Expedicao_sugerido_sem_o_dado_do_comprador()
    {
        var group = ModuleCatalog.SuggestedGroups.Single(g => g.Key == "expedicao");
        group.Name.Should().Be("Expedição");
        group.Permissions.Should().Contain(["marketplaces.view", "marketplaces.ship"]).And.NotContain("marketplaces.view_buyer_data");
        group.Permissions.Should().OnlyContain(p => ModuleCatalog.IsKnownPermission(p));
    }

    /// <summary>MKT-01a CA 2 (A-11): o módulo do canal, com view e edit e nada mais, fora de perfis e planos, liberado só por exceção manual.</summary>
    [Fact]
    public void Modulo_do_Mercado_Livre_so_com_view_e_edit_fora_de_perfil_e_de_plano()
    {
        var module = ModuleCatalog.Find(ModuleCatalog.MercadoLivreCode)!;
        module.Name.Should().Be("Mercado Livre");
        module.Actions.Should().Equal("view", "edit");
        module.ManualOnly.Should().BeTrue();
        BusinessProfileCatalog.All.SelectMany(p => p.Modules).Should().NotContain(ModuleCatalog.MercadoLivreCode);
        ModuleCatalog.PlanEligible.Select(m => m.Code).Should().NotContain(ModuleCatalog.MercadoLivreCode);
        BusinessProfileCatalog.Hidden([BusinessProfileCatalog.Retail], new HashSet<string> { "marketplaces" }).Should().Contain(ModuleCatalog.MercadoLivreCode);
        BusinessProfileCatalog.Hidden([], new HashSet<string> { "marketplaces", ModuleCatalog.MercadoLivreCode }).Should().NotContain(ModuleCatalog.MercadoLivreCode);
    }
}
