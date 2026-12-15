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
        Kind = BemAqui.SharedKernel.TenantKind.Live,
        ReleasedPartnerApps = new HashSet<string>(released, StringComparer.Ordinal),
    };

    private static ResolvedTenant SandboxTenant(params string[] released) => Tenant(released) with { IsSandbox = true };

    /// <summary>INT-06b CA 11: o consentimento nunca mostra "{ação} em {módulo}" para um escopo do contrato do parceiro.</summary>
    [Fact]
    public void Todo_escopo_do_contrato_do_parceiro_tem_texto_proprio_e_nao_o_generico()
    {
        foreach (var scope in PartnerAppRules.PartnerFinanceV1Scopes)
        {
            var parts = scope.Split('.');
            var generic = StandardActions.Label(parts[1]) + " em " + ModuleCatalog.Find(parts[0])!.Name;
            ConnectedAppScopes.Text(scope).Should().NotBe(generic, scope + " caiu no texto genérico").And.NotBe(scope);
        }

        ConnectedAppScopes.Text("finance.create").Should().Be("Lançar títulos a receber, liquidações e fechamentos");
        ConnectedAppScopes.Text("finance.edit").Should().Be("Cancelar títulos lançados pelo aplicativo");
        ConnectedAppScopes.Text("subscriptions.view").Should().Be("Ver assinaturas");
        ConnectedAppScopes.Text("subscriptions.edit").Should().Be("Informar a quantidade do mês das assinaturas");
    }

    [Fact]
    public void Carga_leva_a_descricao_e_se_ha_logo_para_a_definicao()
    {
        var load = PartnerAppRules.Load(Record() with { Description = "Emite cobranças.", HasLogo = true });
        load.Definition!.Description.Should().Be("Emite cobranças.");
        load.Definition.HasLogo.Should().BeTrue();
        PartnerAppRules.Load(Record()).Definition!.HasLogo.Should().BeFalse();
    }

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

    [Fact]
    public void Carga_restringe_escopos_ao_contrato_do_parceiro_e_os_avisos_aos_escopos_dele()
    {
        // Escopos do catálogo que um aplicativo pode ter, mas fora do partner-finance-v1: saem na carga.
        var load = PartnerAppRules.Load(Record(scopes: ["parties.view", "sales.create", "catalog.view", "quotes.create", "finance.view"],
            events: ["billing_slip.issued", "invoice.authorized", OutboundWebhookCatalog.AppDisconnected]));
        load.Definition!.AllowedScopes.Should().Equal(["parties.view", "finance.view"]);
        load.Problems.Should().HaveCount(3).And.OnlyContain(p => p.Contains("fora do contrato", StringComparison.Ordinal));
        load.Definition.DefaultEventTypes.Should().Equal(["billing_slip.issued", "invoice.authorized", OutboundWebhookCatalog.AppDisconnected]);
        PartnerAppRules.PartnerFinanceV1Scopes.Should().OnlyContain(s => PartnerAppRules.IsScopeAllowed(s));

        var outside = OutboundWebhookCatalog.All.Where(t => t.Scope is { } scope && !PartnerAppRules.PartnerFinanceV1Scopes.Contains(scope)).ToList();
        outside.Should().NotBeEmpty("o catálogo tem aviso de escopo fora do contrato (o do WhatsApp, ao menos)");
        PartnerAppRules.Load(Record(events: [.. outside.Select(t => t.Type)])).Definition!.DefaultEventTypes
            .Should().Equal([OutboundWebhookCatalog.AppDisconnected], "aviso de escopo fora do contrato não entra na inscrição do parceiro");
        outside.Should().OnlyContain(t => !PartnerAppRules.IsPartnerEventScope(t));
    }

    [Theory]
    [InlineData("http://parceiro.test/avisos", new string[0])]
    [InlineData("https://parceiro.test:8443/avisos", new string[0])]
    [InlineData("https://usuario:senha@parceiro.test/avisos", new string[0])]
    [InlineData("https://10.0.0.5/avisos", new string[0])]
    [InlineData("https://outro.test/avisos", new[] { "parceiro.test" })]
    [InlineData("https://parceiro.test/avisos", new[] { "parceiro.test", "127.0.0.1" })]
    [InlineData("https://parceiro.test/avisos", new[] { "parceiro.test", "x/y" })]
    [InlineData("https://parceiro.test/avisos", new[] { "parceiro.test", " " })]
    [InlineData("", new[] { "169.254.169.254" })]
    public void Endereco_ou_host_de_aviso_invalido_ignora_o_aplicativo_e_vira_problema(string webhookUrl, string[] hosts)
    {
        var load = PartnerAppRules.Load(Record() with { WebhookUrl = webhookUrl, WebhookAllowedHosts = hosts });
        load.Definition.Should().BeNull();
        load.Problems.Should().ContainSingle().Which.Should().StartWith("parceiro-x: ").And.EndWith("aplicativo ignorado");
    }

    [Theory]
    [InlineData("", new string[0])]
    [InlineData("https://parceiro.test/avisos", new string[0])]
    [InlineData("https://hooks.parceiro.test/avisos", new[] { "hooks.parceiro.test", "parceiro.test" })]
    public void Endereco_de_aviso_valido_ou_vazio_carrega(string webhookUrl, string[] hosts) =>
        PartnerAppRules.Load(Record() with { WebhookUrl = webhookUrl, WebhookAllowedHosts = hosts }).Definition.Should().NotBeNull();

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

        // ATD-06a CA 11: o opt-out que nasce no ERP também é só do Conecta (módulo conecta), mesmo sem escopo.
        var optOut = OutboundWebhookCatalog.Find(OutboundWebhookCatalog.WhatsAppOptOutChanged)!;
        PartnerAppRules.IsEventAllowed(partner, optOut).Should().BeFalse();
        PartnerAppRules.IsEventAllowed(partner with { IsFirstParty = true }, optOut).Should().BeTrue();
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

    /// <summary>INT-12a CA 20: matriz 2 × 2 (ambiente da credencial × tipo da empresa), dentro do vencimento; sem tenant, nenhum.</summary>
    [Fact]
    public void Segredos_aceitos_seguem_o_ambiente_da_empresa_dentro_do_vencimento()
    {
        var app = PartnerAppRules.Load(Record(secrets:
        [
            new AppSecretHash("a"), new AppSecretHash("b", Now.AddHours(1)), new AppSecretHash("c", Now.AddSeconds(-1)),
            new AppSecretHash("d", null, AppCredentialEnvironment.Test), new AppSecretHash("e", Now.AddSeconds(-1), AppCredentialEnvironment.Test),
        ])).Definition!;
        PartnerAppRules.AcceptedSecrets(app, Tenant(), Now).Select(h => h.Hash).Should().Equal(["a", "b"]);
        PartnerAppRules.AcceptedSecrets(app, SandboxTenant(), Now).Select(h => h.Hash).Should().Equal(["d"]);
        PartnerAppRules.AcceptedSecrets(app, null, Now).Should().BeEmpty();
    }

    /// <summary>INT-12a CA 21: fonte única das situações.</summary>
    [Fact]
    public void Situacoes_aceitas_dependem_do_tipo_da_empresa()
    {
        PartnerAppRules.AcceptedStatuses(Tenant()).Should().BeEquivalentTo([AppStatus.Homologated]);
        PartnerAppRules.AcceptedStatuses(SandboxTenant()).Should().BeEquivalentTo([AppStatus.Testing, AppStatus.Certifying, AppStatus.Homologated]);
        PartnerAppRules.AcceptedStatuses(null).Should().BeEmpty();
    }

    [Theory]
    [InlineData(AppStatus.Homologated, true, true)]
    [InlineData(AppStatus.Testing, true, true)]
    [InlineData(AppStatus.Certifying, true, true)]
    [InlineData(AppStatus.Testing, false, false)]
    [InlineData(AppStatus.Suspended, true, false)]
    [InlineData(AppStatus.Draft, true, false)]
    public void Em_empresa_de_teste_vale_em_teste_e_em_homologacao_se_liberado(AppStatus status, bool released, bool available)
    {
        var app = PartnerAppRules.Load(Record(status: status)).Definition!;
        PartnerAppRules.IsAvailable(app, released ? SandboxTenant("parceiro-x") : SandboxTenant()).Should().Be(available);
    }

    /// <summary>INT-12a CA 22: a primeira parte (o Conecta) não depende de liberação; em empresa de teste é recusada de forma explícita.</summary>
    [Fact]
    public void Primeira_parte_e_recusada_em_empresa_de_teste()
    {
        var app = PartnerAppRules.Load(Record()).Definition! with { RequiresTenantRelease = false, IsFirstParty = true };
        PartnerAppRules.IsAvailable(app, SandboxTenant()).Should().BeFalse();
        PartnerAppRules.IsAvailable(app with { IsFirstParty = false }, SandboxTenant()).Should().BeFalse("sem liberação por empresa também não");
        PartnerAppRules.IsAvailable(app with { IsFirstParty = true, RequiresTenantRelease = true }, SandboxTenant("parceiro-x")).Should().BeFalse();
    }

    /// <summary>INT-12a CA 23: só pelo prefixo; sem prefixo conhecido ou sem tenant segue o caminho normal.</summary>
    [Theory]
    [InlineData("bqa_test_abc", false, "sandbox_only")]
    [InlineData("bqa_live_abc", false, null)]
    [InlineData("bqa_live_abc", true, "live_only")]
    [InlineData("bqa_test_abc", true, null)]
    [InlineData("outro", true, null)]
    [InlineData("outro", false, null)]
    [InlineData("", true, null)]
    public void Ambiente_errado_e_decidido_pelo_prefixo(string secret, bool sandbox, string? expected)
    {
        PartnerAppRules.EnvironmentMismatch(secret, sandbox ? SandboxTenant() : Tenant()).Should().Be(expected);
        PartnerAppRules.EnvironmentMismatch(secret, null).Should().BeNull();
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
