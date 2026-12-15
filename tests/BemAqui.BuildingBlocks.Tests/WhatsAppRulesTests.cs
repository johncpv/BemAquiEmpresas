using System.Text.Json;
using BemAqui.BuildingBlocks.Webhooks;
using BemAqui.BuildingBlocks.WhatsApp;
using FluentAssertions;

namespace BemAqui.BuildingBlocks.Tests;

/// <summary>ATD-06a: regras puras do WhatsApp pelo Conecta (aviso sem dado pessoal, transições só para a frente, link sem credencial, opt-in).</summary>
public class WhatsAppRulesTests
{
    [Fact]
    public void Aviso_leva_so_id_modelo_e_prazo_e_esta_no_catalogo()
    {
        var log = new WhatsAppLog
        {
            To = "+5511987654321", Template = WhatsAppTemplates.IdentityCode, Variables = "{\"first_name\":\"Maria\",\"code\":\"123456\"}", DedupKey = "k",
            NotAfter = new DateTimeOffset(2026, 11, 29, 15, 0, 0, TimeSpan.Zero),
        };
        var data = WhatsAppDispatcher.NoticeData(log);
        data.Keys.Should().BeEquivalentTo("id", "template", "not_after");
        var json = JsonSerializer.Serialize(data);
        json.Should().NotContain("98765").And.NotContain("Maria").And.NotContain("123456");
        OutboundWebhookCatalog.Find(OutboundWebhookCatalog.WhatsAppMessageRequested)!.Fields.Should().BeEquivalentTo(data.Keys);
        data["not_after"].Should().Be("2026-11-29T15:00:00.000Z");
    }

    /// <summary>ATD-06a CA 11: o aviso do opt-out leva só o id da marca e a ação; sem escopo, módulo conecta, recurso na rota da própria conexão.</summary>
    [Fact]
    public void Aviso_do_opt_out_leva_so_id_e_acao_e_esta_no_catalogo()
    {
        var id = Guid.CreateVersion7();
        var data = WhatsAppOptOutService.NoticeData(id, stop: true);
        data.Keys.Should().Equal("id", "action");
        data["action"].Should().Be("stop");
        WhatsAppOptOutService.NoticeData(id, stop: false)["action"].Should().Be("resume");
        var type = OutboundWebhookCatalog.Find(OutboundWebhookCatalog.WhatsAppOptOutChanged)!;
        type.Fields.Should().BeEquivalentTo(data.Keys);
        type.Scope.Should().BeNull("mesmo escopo da rota do SAIR (CA 9): só o token da conexão");
        type.Module.Should().Be("conecta");
        OutboundWebhookCatalog.ResourceFor(type, id).Should().Be("/api/v1/integration/whatsapp-opt-outs/" + id);
    }

    /// <summary>ATD-06a CA 11: só a mudança vigente que nasceu no ERP é lida pelo Conecta; a que veio dele mesmo nunca volta (sem laço).</summary>
    [Fact]
    public void Mudanca_vigente_diz_a_origem_do_SAIR_ou_do_VOLTAR()
    {
        var at = new DateTimeOffset(2026, 12, 8, 12, 0, 0, TimeSpan.Zero);
        var fromConecta = new WhatsAppOptOut { Phone = "+5511987654321", OptedOutAt = at };
        fromConecta.CurrentSource.Should().Be(WhatsAppOptOutSources.Conecta);
        WhatsAppOptOutSources.FromErp(fromConecta.CurrentSource).Should().BeFalse();

        var markedInErp = new WhatsAppOptOut { Phone = "+5511987654321", OptedOutAt = at, Source = WhatsAppOptOutSources.Erp };
        WhatsAppOptOutSources.FromErp(markedInErp.CurrentSource).Should().BeTrue();
        markedInErp.CurrentAt.Should().Be(at);

        // O cliente pediu VOLTAR no Conecta depois da marca do ERP: a mudança vigente é do Conecta.
        markedInErp.ResumedAt = at.AddHours(1);
        markedInErp.ResumeSource = WhatsAppOptOutSources.Conecta;
        markedInErp.Active.Should().BeFalse();
        WhatsAppOptOutSources.FromErp(markedInErp.CurrentSource).Should().BeFalse();
        markedInErp.ResumeSource = WhatsAppOptOutSources.Erp;
        WhatsAppOptOutSources.FromErp(markedInErp.CurrentSource).Should().BeTrue();
        markedInErp.CurrentAt.Should().Be(at.AddHours(1));
        WhatsAppOptOutSources.FromErp(WhatsAppOptOutSources.Portal).Should().BeTrue();
        WhatsAppOptOutSources.FromErp(null).Should().BeFalse();
    }

    [Theory]
    [InlineData(WhatsAppStatus.Pending, WhatsAppStatus.Sent, true)]
    [InlineData(WhatsAppStatus.Pending, WhatsAppStatus.Read, true)]
    [InlineData(WhatsAppStatus.Sent, WhatsAppStatus.Delivered, true)]
    [InlineData(WhatsAppStatus.Delivered, WhatsAppStatus.Sent, false)]
    [InlineData(WhatsAppStatus.Read, WhatsAppStatus.Delivered, false)]
    [InlineData(WhatsAppStatus.Sent, WhatsAppStatus.Sent, false)]
    [InlineData(WhatsAppStatus.Cancelled, WhatsAppStatus.Sent, false)]
    [InlineData(WhatsAppStatus.Queued, WhatsAppStatus.Sent, false)]
    public void Situacao_so_anda_para_a_frente(WhatsAppStatus current, WhatsAppStatus next, bool expected) =>
        WhatsAppRules.IsForward(current, next).Should().Be(expected);

    [Theory]
    [InlineData("/portal/projetos/0190", true)]
    [InlineData("/portal", true)]
    [InlineData("/portal?token=abc", false)]
    [InlineData("/portal#t=abc", false)]
    [InlineData("//evil.com/x", false)]
    [InlineData("https://evil.com", false)]
    [InlineData("/u:senha@x", false)]
    [InlineData("portal", false)]
    [InlineData("/", false)]
    public void Link_e_so_caminho_do_proprio_host_sem_credencial(string path, bool expected) => WhatsAppRules.IsSafeLinkPath(path).Should().Be(expected);

    [Theory]
    [InlineData("+55 (11) 98765-4321", "+5511987654321")]
    [InlineData("11987654321", "+5511987654321")]
    [InlineData("1133334444", "+551133334444")]
    [InlineData("+1 415 555 0100", "+14155550100")]
    [InlineData("011987654321", null)]
    [InlineData("+0123456789", null)]
    [InlineData("abc", null)]
    [InlineData("+55119876543210000", null)]
    public void Telefone_em_E164(string input, string? expected) => WhatsAppRules.E164(input).Should().Be(expected);

    [Fact]
    public void Opt_in_vale_so_se_mais_novo_que_a_saida_e_voltar_nao_recria()
    {
        var optIn = new DateTimeOffset(2026, 11, 1, 0, 0, 0, TimeSpan.Zero);
        WhatsAppRules.OptInValid(WhatsAppTemplateCategory.Utility, optIn, null).Should().BeTrue();
        WhatsAppRules.OptInValid(WhatsAppTemplateCategory.Utility, null, null).Should().BeFalse();
        WhatsAppRules.OptInValid(WhatsAppTemplateCategory.Utility, optIn, optIn.AddDays(1)).Should().BeFalse("o SAIR depois do opt-in derruba, mesmo com VOLTAR");
        WhatsAppRules.OptInValid(WhatsAppTemplateCategory.Utility, optIn.AddDays(2), optIn.AddDays(1)).Should().BeTrue("opt-in novo no portal depois do SAIR");
        WhatsAppRules.OptInValid(WhatsAppTemplateCategory.Authentication, null, optIn).Should().BeTrue("o código é pedido pela própria pessoa");
    }

    [Fact]
    public void Codigo_sai_do_log_e_motivo_nao_guarda_telefone()
    {
        var redacted = WhatsAppVariables.Redact("{\"first_name\":\"Maria\",\"code\":\"123456\"}");
        redacted.Should().NotContain("123456").And.Contain("Maria");
        WhatsAppIntegrationService.Sanitize("Número +5511987654321 inválido").Should().NotContain("987654321");
        WhatsAppIntegrationService.Sanitize(null).Should().Be("sem motivo");
    }

    [Fact]
    public void Tentativas_com_espera_crescente_e_teto_vai_para_o_dia_seguinte()
    {
        WhatsAppRules.RetryDelay(2).Should().BeGreaterThan(WhatsAppRules.RetryDelay(1));
        var now = new DateTimeOffset(2026, 11, 29, 23, 30, 0, TimeSpan.Zero); // 20:30 em São Paulo
        WhatsAppRules.NextBusinessDay(now).Should().Be(new DateTimeOffset(2026, 11, 30, 3, 0, 0, TimeSpan.Zero));
        WhatsAppRules.DayStart(now).Should().Be(new DateTimeOffset(2026, 11, 29, 3, 0, 0, TimeSpan.Zero));
    }
}
