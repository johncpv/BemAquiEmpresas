using BemAqui.BuildingBlocks.Integration;
using BemAqui.BuildingBlocks.Modules;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.BuildingBlocks.Webhooks;
using FluentAssertions;
using Microsoft.Extensions.Options;

namespace BemAqui.BuildingBlocks.Tests;

/// <summary>INT-06a-2: regras de carga do aplicativo parceiro, disponibilidade, segredos aceitos, avisos permitidos e tetos de busca por aplicativo.</summary>
public class PartnerAppRulesTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 3, 12, 0, 0, TimeSpan.Zero);

    private static PartnerAppRecord Record(string clientId = "parceiro-x", string startUrl = "https://parceiro.test/iniciar", AppStatus status = AppStatus.Homologated,
        string[]? scopes = null, string[]? events = null, string[]? redirects = null, AppSecretHash[]? secrets = null) =>
        new(clientId, "Parceiro X", status, redirects ?? ["https://parceiro.test/cb"], startUrl, "https://parceiro.test/avisos", [], scopes ?? ["parties.view"], events ?? [], false,
            secrets ?? []);

    private static ResolvedTenant Tenant(params string[] released) => new(new TenantInfo(Guid.NewGuid(), "a", TenantStatus.Active), "A", null, "a.localhost", "x")
    {
        ReleasedPartnerApps = new HashSet<string>(released, StringComparer.Ordinal),
    };

    [Fact]
    public void Carga_tira_escopo_proibido_reservado_ou_desconhecido_e_marca_o_problema()
    {
        var load = PartnerAppRules.Load(Record(scopes: ["parties.view", "finance.view", "conecta.send_whatsapp", "partner_apps.view", "settings.edit", "identity.view", "pos.view",
            "kiosk.view", "shopfloor.view", "nao.existe", "parties.view"]));

        load.Definition!.AllowedScopes.Should().Equal(["parties.view", "finance.view"]);
        load.Problems.Should().HaveCount(8).And.OnlyContain(p => p.StartsWith("parceiro-x: escopo ", StringComparison.Ordinal));
        load.Definition.Contracts.Should().BeEquivalentTo([AppContracts.PartnerFinanceV1]);
        load.Definition.RequiredModule.Should().Be(ModuleCatalog.PartnerAppsCode);
        load.Definition.IsFirstParty.Should().BeFalse();
        load.Definition.RequiresTenantRelease.Should().BeTrue();
        load.Definition.Notifications.Type.Should().Be(PartnerAppRules.NotificationType);
    }

    [Theory]
    [InlineData("")]
    [InlineData("http://parceiro.test/iniciar")]
    [InlineData("parceiro.test/iniciar")]
    public void StartUrl_ausente_ou_fora_de_https_ignora_o_aplicativo(string startUrl)
    {
        var load = PartnerAppRules.Load(Record(startUrl: startUrl));
        load.Definition.Should().BeNull();
        load.Problems.Should().ContainSingle().Which.Should().Contain("StartUrl");
    }

    [Theory]
    [InlineData("A")]
    [InlineData("ab")]
    [InlineData("Maiusculo")]
    [InlineData("com espaco")]
    [InlineData("-comeca-com-hifen")]
    [InlineData("um-client-id-que-passa-de-quarenta-caracteres-x")]
    public void Client_id_fora_do_formato_ignora_o_aplicativo(string clientId) => PartnerAppRules.Load(Record(clientId: clientId)).Definition.Should().BeNull();

    [Fact]
    public void Retorno_fora_de_https_e_aviso_proibido_saem_e_sem_tipo_valido_a_inscricao_so_tem_o_desconectado()
    {
        var load = PartnerAppRules.Load(Record(redirects: ["https://parceiro.test/cb", "http://parceiro.test/cb"],
            events: [OutboundWebhookCatalog.WhatsAppMessageRequested, OutboundWebhookCatalog.Ping, "nao.existe"]));
        load.Definition!.RedirectUris.Should().Equal(["https://parceiro.test/cb"]);
        load.Definition.DefaultEventTypes.Should().Equal([OutboundWebhookCatalog.AppDisconnected], "nunca 'todos do catálogo', que é a regra do Conecta");
        load.Problems.Should().HaveCount(4);

        PartnerAppRules.Load(Record(events: ["billing_slip.issued"])).Definition!.DefaultEventTypes.Should().Equal(["billing_slip.issued"]);
    }

    [Fact]
    public void WhatsApp_do_conecta_nunca_vai_para_parceiro_e_a_primeira_parte_continua_podendo()
    {
        var whatsapp = OutboundWebhookCatalog.Find(OutboundWebhookCatalog.WhatsAppMessageRequested)!;
        var partner = PartnerAppRules.Load(Record()).Definition!;
        PartnerAppRules.IsEventAllowed(partner, whatsapp).Should().BeFalse();
        PartnerAppRules.IsEventAllowed(partner with { IsFirstParty = true }, whatsapp).Should().BeTrue();
        PartnerAppRules.IsEventAllowed(partner, OutboundWebhookCatalog.Find(OutboundWebhookCatalog.Ping)!).Should().BeFalse();
    }

    [Theory]
    [InlineData(AppStatus.Homologated, true, true)]
    [InlineData(AppStatus.Homologated, false, false)]
    [InlineData(AppStatus.Suspended, true, false)]
    [InlineData(AppStatus.Draft, true, false)]
    [InlineData(AppStatus.Testing, true, false)]
    [InlineData(AppStatus.Certifying, true, false)]
    public void Parceiro_so_esta_disponivel_homologado_e_liberado_para_o_tenant(AppStatus status, bool released, bool available)
    {
        var app = PartnerAppRules.Load(Record(status: status)).Definition!;
        PartnerAppRules.IsAvailable(app, released ? Tenant("parceiro-x") : Tenant()).Should().Be(available);
        PartnerAppRules.IsAvailable(app, null).Should().BeFalse("sem tenant resolvido, nada de parceiro");
    }

    [Fact]
    public void Aplicativo_sem_liberacao_por_tenant_segue_so_a_situacao()
    {
        var app = PartnerAppRules.Load(Record()).Definition! with { RequiresTenantRelease = false, IsFirstParty = true };
        PartnerAppRules.IsAvailable(app, Tenant()).Should().BeTrue();
        PartnerAppRules.IsAvailable(app with { Status = AppStatus.Suspended }, Tenant()).Should().BeFalse();
    }

    [Fact]
    public void Segredos_aceitos_sao_os_de_producao_dentro_do_vencimento()
    {
        var app = PartnerAppRules.Load(Record(secrets:
        [
            new AppSecretHash("a"), new AppSecretHash("b", Now.AddHours(1)), new AppSecretHash("c", Now.AddSeconds(-1)),
            new AppSecretHash("d", null, AppCredentialEnvironment.Test),
        ])).Definition!;
        PartnerAppRules.AcceptedSecrets(app, Now).Select(h => h.Hash).Should().Equal(["a", "b"]);
    }

    [Fact]
    public void Teto_diario_de_busca_e_por_aplicativo_e_o_do_tenant_vira_global()
    {
        var tenant = Guid.NewGuid();
        var guard = new IntegrationLookupGuard(new StaticOptions(new IntegrationLookupOptions { LookupDailyCap = 5, PartnerLookupDailyCap = 2, LookupPerMinute = 100 }),
            TimeProvider.System);
        guard.Acquire(tenant, Guid.NewGuid(), "delta", false).Allowed.Should().BeTrue();
        guard.Acquire(tenant, Guid.NewGuid(), "delta", false).Allowed.Should().BeTrue();
        guard.Acquire(tenant, Guid.NewGuid(), "delta", false).Allowed.Should().BeFalse("o parceiro esgotou o dele");
        guard.Peek(tenant, Guid.NewGuid(), "delta", false).Allowed.Should().BeFalse();
        guard.Acquire(tenant, Guid.NewGuid(), "epsilon", false).Allowed.Should().BeTrue("o outro parceiro tem o seu");
        guard.Acquire(tenant, Guid.NewGuid(), "conecta", true).Allowed.Should().BeTrue("o Conecta não para por causa do parceiro");
        guard.Acquire(tenant, Guid.NewGuid(), "conecta", true).Allowed.Should().BeTrue();
        guard.Acquire(tenant, Guid.NewGuid(), "conecta", true).Allowed.Should().BeFalse("teto global do tenant: 5");
    }

    private sealed class StaticOptions(IntegrationLookupOptions value) : IOptionsMonitor<IntegrationLookupOptions>
    {
        public IntegrationLookupOptions CurrentValue => value;

        public IntegrationLookupOptions Get(string? name) => value;

        public IDisposable? OnChange(Action<IntegrationLookupOptions, string?> listener) => null;
    }
}
