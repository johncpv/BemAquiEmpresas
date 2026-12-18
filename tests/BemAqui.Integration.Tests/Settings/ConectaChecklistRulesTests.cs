using BemAqui.BuildingBlocks.Integration.Overview;
using BemAqui.BuildingBlocks.WhatsApp;
using BemAqui.Identity.Application.ConnectedApps;
using FluentAssertions;

namespace BemAqui.Integration.Tests.Settings;

/// <summary>
/// ITG-05 CA 1 (unidade, sem banco): checklist do Conecta e do WhatsApp derivado do dado (decisão 1 do PO), com a situação da conexão: suspensa (crítico,
/// decisão 2) ou a autorização vencendo em 30 dias (limiar da ITG-02).
/// </summary>
public class ConectaChecklistRulesTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 18, 15, 0, 0, TimeSpan.Zero);

    private static AppConnectionView Connection(string status, int dueDays = 200, string reason = "None", string reasonText = "Conectado em 01/12 por Ana · conta Loja") =>
        new(Guid.NewGuid(), status, reason, status, reasonText, "Loja", Guid.NewGuid(), "Ana", Now.AddDays(-30), Now.AddDays(dueDays).AddHours(1), null, null, []);

    private static WhatsAppCentralFacts Facts(bool enabled = true, string connection = "active", bool ready = true, bool confirmed = true, int dueDays = 200) =>
        new(enabled, connection, ready, ready ? null : connection == "none" ? WhatsAppSettingsService.ConnectStep : WhatsAppSettingsService.ReauthorizeStep, 3, confirmed,
            connection == "none" ? null : Now.AddDays(dueDays).AddHours(1));

    private static bool? Done(IntegrationStatus status, string code) => status.Steps.Single(s => s.Code == code).Done;

    private static string? Note(IntegrationStatus status, string code) => status.Steps.Single(s => s.Code == code).Note;

    [Fact]
    public void Passos_na_ordem_do_roteiro_todos_de_dentro()
    {
        ConnectedAppsIntegrationStatusSource.Conecta(null, Now).Steps.Select(s => s.Code).Should()
            .Equal(IntegrationCatalog.ConectaPairingCode, IntegrationCatalog.ConectaConnected, IntegrationCatalog.ConectaAuthorized);
        WhatsAppIntegrationStatusSource.Status(Facts(), Now).Steps.Select(s => s.Code).Should()
            .Equal(IntegrationCatalog.WhatsAppConectaReady, IntegrationCatalog.WhatsAppNumberActive, IntegrationCatalog.WhatsAppEnabled);
        IntegrationCatalog.Find(IntegrationCatalog.Conecta)!.Steps.Concat(IntegrationCatalog.Find(IntegrationCatalog.WhatsApp)!.Steps)
            .Should().OnlyContain(s => s.Origin == IntegrationStepOrigin.Data, "decisão 1: sem anotação manual");
    }

    [Fact]
    public void Conecta_sem_conexao_nada_feito_e_codigo_diz_quem_faz()
    {
        var status = ConnectedAppsIntegrationStatusSource.Conecta(null, Now);
        status.Tone.Should().Be(IntegrationTone.NotStarted);
        status.Steps.Should().OnlyContain(s => s.Done == false);
        status.Steps[0].Who.Should().Be(IntegrationCatalog.ConectaAdmin);
    }

    [Fact]
    public void Conecta_ativo_mostra_ate_quando_vale_sem_quem_autorizou_nem_a_conta()
    {
        var status = ConnectedAppsIntegrationStatusSource.Conecta(Connection("Active"), Now);
        status.Tone.Should().Be(IntegrationTone.Ok);
        status.Steps.Should().OnlyContain(s => s.Done == true);
        Note(status, IntegrationCatalog.ConectaAuthorized).Should().StartWith("Autorizada até ");
        status.Steps.Select(s => s.Note).Should().NotContain(n => n != null && (n.Contains("Ana", StringComparison.Ordinal) || n.Contains("Loja", StringComparison.Ordinal)));
    }

    /// <summary>Revisão de segurança da ITG-06 (B2): o PDF repassado só usa o cartão; nem quem autorizou nem a conta do Conecta aparecem em texto nenhum dele.</summary>
    [Fact]
    public void Conecta_ativo_nao_leva_quem_autorizou_nem_a_conta_a_nenhum_texto_do_cartao()
    {
        const string grantor = "Joana Autorizadora";
        const string account = "Conta Reservada Loja Centro";
        var connection = Connection("Active", reasonText: "Conectado em 01/12 por " + grantor + " · conta " + account) with { GrantorName = grantor, AccountLabel = account };

        var status = ConnectedAppsIntegrationStatusSource.Conecta(connection, Now);

        var texts = new[] { status.Label, status.NextStep, status.Summary, status.FileNextStep }
            .Concat(status.Steps.SelectMany(s => new[] { s.Code, s.Who, s.Note, s.FileNote }))
            .Concat(status.Items.SelectMany(i => new[] { i.Name, i.Label, i.Detail, i.FileDetail }))
            .Where(t => t is not null).ToList();
        texts.Should().NotBeEmpty();
        texts.Should().NotContain(t => t!.Contains("Joana", StringComparison.Ordinal) || t.Contains("Reservada", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(30, "A autorização vence em 30 dias. Autorize de novo para não parar.")]
    [InlineData(1, "A autorização vence amanhã. Autorize de novo para não parar.")]
    public void Conecta_vencendo_em_30_dias_e_alerta_com_o_prazo_no_passo(int days, string note)
    {
        var status = ConnectedAppsIntegrationStatusSource.Conecta(Connection("Active", days), Now);
        status.Tone.Should().Be(IntegrationTone.Warning);
        status.Action!.Label.Should().Be("Autorizar de novo");
        Done(status, IntegrationCatalog.ConectaAuthorized).Should().BeTrue();
        Note(status, IntegrationCatalog.ConectaAuthorized).Should().Be(note);
    }

    [Fact]
    public void Conecta_suspenso_e_critico_com_o_motivo_da_plataforma_e_autorizar_pendente()
    {
        var status = ConnectedAppsIntegrationStatusSource.Conecta(Connection("Suspended", reason: "GrantorInactive", reasonText: "Quem autorizou perdeu o acesso"), Now);
        status.Tone.Should().Be(IntegrationTone.Critical);
        status.Label.Should().Be("Suspensa");
        status.Stalls.Should().BeEmpty("o Conecta não pode parar na pauta (CanStall da ITG-02); os Proprietários já recebem o aviso da suspensão");
        Done(status, IntegrationCatalog.ConectaPairingCode).Should().BeTrue();
        Done(status, IntegrationCatalog.ConectaConnected).Should().BeTrue();
        Done(status, IntegrationCatalog.ConectaAuthorized).Should().BeFalse();
        Note(status, IntegrationCatalog.ConectaAuthorized).Should().Be("Suspensa: Quem autorizou perdeu o acesso");
        IntegrationCatalog.Find(IntegrationCatalog.Conecta)!.CanStall.Should().BeFalse();
    }

    [Fact]
    public void Conecta_desconectado_volta_ao_comeco()
    {
        var status = ConnectedAppsIntegrationStatusSource.Conecta(Connection("Revoked", reason: "CredentialReuse"), Now);
        status.Tone.Should().Be(IntegrationTone.Critical);
        status.Steps.Should().OnlyContain(s => s.Done == false);
        Note(status, IntegrationCatalog.ConectaAuthorized).Should().BeNull();
    }

    [Fact]
    public void Parceiro_suspenso_continua_alerta()
    {
        var partner = new ConnectedAppListItem("parceiro", "Parceiro", Connection("Suspended", reasonText: "Autorização vencida: autorize de novo para continuar."),
            ConnectedAppListItem.Partner, "", false, "Homologated", "/app/configuracoes/integracoes/aplicativos/parceiro");
        ConnectedAppsIntegrationStatusSource.Partners([partner], Now).Tone.Should().Be(IntegrationTone.Warning);
    }

    [Fact]
    public void WhatsApp_ligado_sem_mensagem_confirmada_deixa_o_numero_pendente_com_o_texto()
    {
        var status = WhatsAppIntegrationStatusSource.Status(Facts(confirmed: false), Now);
        status.Tone.Should().Be(IntegrationTone.Ok);
        Done(status, IntegrationCatalog.WhatsAppNumberActive).Should().BeFalse();
        Note(status, IntegrationCatalog.WhatsAppNumberActive).Should().Be(WhatsAppIntegrationStatusSource.NumberPendingNote);
        status.Steps.Single(s => s.Code == IntegrationCatalog.WhatsAppNumberActive).Who.Should().Be(IntegrationCatalog.CompanyOnConecta);
        Done(status, IntegrationCatalog.WhatsAppEnabled).Should().BeTrue();
        status.NextStep.Should().Contain("primeira mensagem");

        var confirmed = WhatsAppIntegrationStatusSource.Status(Facts(), Now);
        confirmed.Steps.Should().OnlyContain(s => s.Done == true);
        Note(confirmed, IntegrationCatalog.WhatsAppNumberActive).Should().BeNull();
    }

    [Theory]
    [InlineData(30, IntegrationTone.Warning)]
    [InlineData(31, IntegrationTone.Ok)]
    public void WhatsApp_com_a_autorizacao_do_conecta_vencendo_e_alerta(int days, IntegrationTone tone)
    {
        var status = WhatsAppIntegrationStatusSource.Status(Facts(dueDays: days), Now);
        status.Tone.Should().Be(tone);
        if (tone == IntegrationTone.Warning)
        {
            status.Label.Should().Be("Autorizar de novo: vence em 30 dias");
            status.Action!.Link.Should().Be("/app/configuracoes/integracoes/conecta");
            Note(status, IntegrationCatalog.WhatsAppConectaReady).Should().Be("A autorização do Conecta vence em 30 dias.");
        }
        else
        {
            Note(status, IntegrationCatalog.WhatsAppConectaReady).Should().BeNull();
        }
    }

    [Theory]
    [InlineData(true, IntegrationTone.Critical)] // decisão 2: os avisos estão ligados e não saem
    [InlineData(false, IntegrationTone.Warning)]
    public void WhatsApp_com_o_conecta_suspenso(bool enabled, IntegrationTone tone)
    {
        var status = WhatsAppIntegrationStatusSource.Status(Facts(enabled: enabled, connection: "suspended", ready: false), Now);
        status.Tone.Should().Be(tone);
        status.Label.Should().Be("Conecta suspenso");
        status.Action!.Label.Should().Be("Autorizar de novo");
        Done(status, IntegrationCatalog.WhatsAppConectaReady).Should().BeFalse();
        Done(status, IntegrationCatalog.WhatsAppEnabled).Should().BeFalse();
        Note(status, IntegrationCatalog.WhatsAppConectaReady).Should().Contain("suspensa");
    }

    [Fact]
    public void WhatsApp_sem_conecta_nao_comecou_e_sem_escopo_pede_autorizar_de_novo()
    {
        var none = WhatsAppIntegrationStatusSource.Status(Facts(enabled: false, connection: "none", ready: false, confirmed: false), Now);
        none.Tone.Should().Be(IntegrationTone.NotStarted);
        none.Action!.Label.Should().Be("Conectar o Conecta");

        var scope = WhatsAppIntegrationStatusSource.Status(Facts(enabled: false, ready: false), Now);
        scope.Label.Should().Be("Conecta sem autorização");
        Note(scope, IntegrationCatalog.WhatsAppConectaReady).Should().Be(WhatsAppSettingsService.ReauthorizeStep + ".");
    }
}
