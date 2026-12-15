using BemAqui.BuildingBlocks.Integration;
using BemAqui.Identity.Application.ConnectedApps;
using BemAqui.Identity.Domain;
using BemAqui.Platform.Application.PartnerApps;
using BemAqui.Platform.Domain;
using FluentAssertions;

namespace BemAqui.Integration.Tests.Platform;

/// <summary>INT-17: regras puras do checklist de homologação (itens, escopos, item 10, promoção) e das conferências de 429 e de renovação do token.</summary>
public class PartnerChecklistUnitTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 7, 12, 0, 0, TimeSpan.Zero);

    private static readonly IReadOnlyDictionary<string, PartnerChecklistMarkView> NoMarks = new Dictionary<string, PartnerChecklistMarkView>();

    private static PartnerEvidence Fact(string code, double hoursAgo = 1) => new(code, Now.AddHours(-hoursAgo), "chamada " + code);

    private static PartnerChecklistItem Item(IReadOnlyList<PartnerChecklistItem> items, string code) => items.Single(i => i.Code == code);

    [Fact]
    public void Automatico_cumpre_com_todos_os_fatos_e_lista_o_que_falta()
    {
        string[] scopes = ["parties.create", "projects.register_external", "finance.create", "finance.edit"];
        var partial = PartnerAppChecklist.Evaluate(PartnerAppStatus.Certifying, scopes, hasWebhook: true,
            [Fact(PartnerEvidenceCodes.PartySent), Fact(PartnerEvidenceCodes.ReceivableSent)], NoMarks, Now);
        var four = Item(partial, "4");
        four.State.Should().Be("Pending");
        four.Evidence.Should().HaveCount(2);
        four.Missing.Should().HaveCount(4, "contrato, alteração, cancelamento e baixa acima do teto");

        var full = PartnerAppChecklist.Evaluate(PartnerAppStatus.Certifying, scopes, hasWebhook: true,
            [Fact(PartnerEvidenceCodes.PartySent), Fact(PartnerEvidenceCodes.ContractSent), Fact(PartnerEvidenceCodes.ReceivableSent),
                Fact(PartnerEvidenceCodes.ReceivableAltered), Fact(PartnerEvidenceCodes.ReceivableCancelled, 2), Fact(PartnerEvidenceCodes.ReceivablePendingApproval)], NoMarks, Now);
        Item(full, "4").State.Should().Be("Fulfilled");
        Item(full, "4").Evidence[0].At.Should().Be(Now.AddHours(-1), "a mais recente primeiro");
    }

    [Fact]
    public void Passo_sem_escopo_nao_e_exigido_e_item_sem_passo_nao_se_aplica()
    {
        var items = PartnerAppChecklist.Evaluate(PartnerAppStatus.Certifying, ["parties.view"], hasWebhook: false, [], NoMarks, Now);
        Item(items, "4").State.Should().Be("NotApplicable");
        Item(items, "5").State.Should().Be("NotApplicable");
        Item(items, "3").State.Should().Be("NotApplicable");
        Item(items, "7").State.Should().Be("NotApplicable");
        Item(items, "8").State.Should().Be("NotApplicable", "sem URL de avisos");
        Item(items, "8b").State.Should().Be("NotApplicable");
        Item(items, "8b").CanMark.Should().BeFalse();
        Item(items, "1").Missing.Should().ContainSingle("sem avisos, só desconectar");

        var withUsage = PartnerAppChecklist.Evaluate(PartnerAppStatus.Certifying, ["subscriptions.edit"], hasWebhook: false, [], NoMarks, Now);
        Item(withUsage, "7").State.Should().Be("Manual", "até a rota de uso existir, o super admin confere");
        Item(withUsage, "7").CanMark.Should().BeTrue();
    }

    [Fact]
    public void Manual_e_guiado_precisam_da_marca()
    {
        var mark = new Dictionary<string, PartnerChecklistMarkView>
        {
            ["11"] = new(Now, "admin@exemplo.test", "Fila conferida."),
            ["8b"] = new(Now, "admin@exemplo.test", "Releitura conferida."),
        };
        var noFailure = PartnerAppChecklist.Evaluate(PartnerAppStatus.Certifying, [], hasWebhook: true, [], mark, Now);
        Item(noFailure, "11").State.Should().Be("Fulfilled");
        Item(noFailure, "11").Mark!.By.Should().Be("admin@exemplo.test");
        Item(noFailure, "12").State.Should().Be("Manual");
        Item(noFailure, "8b").State.Should().Be("Pending", "falta a falha simulada");

        var guided = PartnerAppChecklist.Evaluate(PartnerAppStatus.Certifying, [], hasWebhook: true, [Fact(PartnerEvidenceCodes.WebhookFailed)], NoMarks, Now);
        Item(guided, "8b").State.Should().Be("Manual");
        Item(PartnerAppChecklist.Evaluate(PartnerAppStatus.Certifying, [], hasWebhook: true, [Fact(PartnerEvidenceCodes.WebhookFailed)], mark, Now), "8b").State
            .Should().Be("Fulfilled");
        Item(PartnerAppChecklist.Evaluate(PartnerAppStatus.Homologated, [], hasWebhook: true, [], NoMarks, Now), "11").CanMark.Should().BeFalse();
    }

    [Fact]
    public void Item_10_pede_atividade_e_nenhuma_recusa_por_dado_pessoal_em_7_dias()
    {
        Item(PartnerAppChecklist.Evaluate(PartnerAppStatus.Certifying, [], false, [], NoMarks, Now), "10").State.Should().Be("Pending");
        Item(PartnerAppChecklist.Evaluate(PartnerAppStatus.Certifying, [], false, [Fact(PartnerEvidenceCodes.WriteAccepted, 24 * 8)], NoMarks, Now), "10").State
            .Should().Be("Pending", "atividade fora dos 7 dias");
        Item(PartnerAppChecklist.Evaluate(PartnerAppStatus.Certifying, [], false,
            [Fact(PartnerEvidenceCodes.WriteAccepted), Fact(PartnerEvidenceCodes.PersonalDataRefused, 24 * 3)], NoMarks, Now), "10").State.Should().Be("Pending");
        Item(PartnerAppChecklist.Evaluate(PartnerAppStatus.Certifying, [], false,
            [Fact(PartnerEvidenceCodes.WriteAccepted), Fact(PartnerEvidenceCodes.PersonalDataRefused, 24 * 8)], NoMarks, Now), "10").State.Should().Be("Fulfilled");
    }

    [Fact]
    public void Promocao_so_em_homologacao_e_sem_pendente()
    {
        var items = PartnerAppChecklist.Evaluate(PartnerAppStatus.Certifying, [], false, [], NoMarks, Now);
        PartnerAppChecklist.PromoteBlocked(PartnerAppStatus.Certifying, items).Should().StartWith("Falta cumprir os itens 1, 2,").And.EndWith(" e 12 do checklist.");
        PartnerAppChecklist.PromoteBlocked(PartnerAppStatus.Testing, items).Should().Be("Só aplicativo Em homologação é promovido a Homologado.");
        var done = items.Select(i => i with { State = "Fulfilled" }).ToList();
        PartnerAppChecklist.PromoteBlocked(PartnerAppStatus.Certifying, done).Should().BeNull();
        PartnerAppChecklist.PromoteBlocked(PartnerAppStatus.Certifying, [.. done.Skip(1), done[0] with { State = "Manual" }]).Should().Be("Falta cumprir o item 1 do checklist.");
        PartnerAppLifecycle.CanMove(PartnerAppStatus.Certifying, PartnerAppStatus.Homologated)!.Verb.Should().Be("Promover a Homologado");
    }

    [Fact]
    public void Retry_After_respeitado_so_sem_outro_429_dentro_da_espera()
    {
        SharedPartnerEvidenceSource.RetryAfterOf(SharedPartnerEvidenceSource.RateLimitMessage(42)).Should().Be(42);
        SharedPartnerEvidenceSource.RetryAfterOf("outra mensagem").Should().BeNull();
        var t = Now.AddMinutes(-10);
        SharedPartnerEvidenceSource.Respected([(t, 30), (t.AddSeconds(1), 29), (t.AddSeconds(2), 28)], t.AddSeconds(20))
            .Should().BeNull("em laço, e a espera do último ainda não passou");
        // M1: chamou de novo 1 s depois de um Retry-After de 30 s; esperar depois não apaga a violação.
        SharedPartnerEvidenceSource.Respected([(t, 30), (t.AddSeconds(1), 29)], Now).Should().BeNull("o segundo 429 veio antes do Retry-After do primeiro");
        SharedPartnerEvidenceSource.Violation([(t.AddSeconds(1), 29), (t, 30)]).Should().Be((t, t.AddSeconds(1), 30));
        SharedPartnerEvidenceSource.Respected([(t, 30), (t.AddSeconds(40), 30)], Now).Should().Be(t.AddSeconds(40));
        SharedPartnerEvidenceSource.Respected([(t, 30), (t.AddSeconds(30), 30)], Now).Should().Be(t.AddSeconds(30), "chegar exatamente no fim da espera vale");
        SharedPartnerEvidenceSource.Respected([(Now.AddSeconds(-5), 30)], Now).Should().BeNull("a espera do mais recente ainda não passou");
        SharedPartnerEvidenceSource.Respected([], Now).Should().BeNull();
        SharedPartnerEvidenceSource.RetryAfterOf(SharedPartnerEvidenceSource.RateLimitMessage(12, suppressed: 40)).Should().Be(12, "o contador não muda a leitura");
    }

    [Fact]
    public void Item_9_fica_pendente_com_violacao_ou_leitura_cortada_mesmo_com_respeito_em_outra_empresa()
    {
        var ok = new List<PartnerEvidence> { Fact(PartnerEvidenceCodes.RateLimited), Fact(PartnerEvidenceCodes.RateLimitRespected) };
        Item(PartnerAppChecklist.Evaluate(PartnerAppStatus.Certifying, [], false, ok, NoMarks, Now), "9").State.Should().Be("Fulfilled");

        var violated = Item(PartnerAppChecklist.Evaluate(PartnerAppStatus.Certifying, [], false, [.. ok, Fact(PartnerEvidenceCodes.RateLimitViolated, 30)], NoMarks, Now), "9");
        violated.State.Should().Be("Pending");
        violated.Missing.Should().ContainSingle(m => m.Contains("antes do Retry-After"));

        var cut = Item(PartnerAppChecklist.Evaluate(PartnerAppStatus.Certifying, [], false, [.. ok, Fact(PartnerEvidenceCodes.RateLimitUnchecked)], NoMarks, Now), "9");
        cut.State.Should().Be("Pending");
        cut.Missing.Should().ContainSingle(m => m.Contains("429 demais"));
    }

    [Fact]
    public void Item_10_pendente_com_teto_de_recusas_ou_empresa_nao_lida()
    {
        var capped = Item(PartnerAppChecklist.Evaluate(PartnerAppStatus.Certifying, [], false,
            [Fact(PartnerEvidenceCodes.WriteAccepted), Fact(PartnerEvidenceCodes.RefusalsCapped, 24 * 2)], NoMarks, Now), "10");
        capped.State.Should().Be("Pending");
        capped.Missing.Should().ContainSingle(m => m.Contains("teto diário"));
        Item(PartnerAppChecklist.Evaluate(PartnerAppStatus.Certifying, [], false,
            [Fact(PartnerEvidenceCodes.WriteAccepted), Fact(PartnerEvidenceCodes.RefusalsCapped, 24 * 8)], NoMarks, Now), "10").State.Should().Be("Fulfilled");

        var unread = Item(PartnerAppChecklist.Evaluate(PartnerAppStatus.Certifying, [], false, [Fact(PartnerEvidenceCodes.WriteAccepted)], NoMarks, Now, ["Empresa B"]), "10");
        unread.State.Should().Be("Pending");
        unread.Missing.Should().Equal("A empresa de teste Empresa B não foi lida; tente de novo.");
    }

    [Fact]
    public void Amostragem_do_429_grava_o_primeiro_e_a_violacao_e_conta_o_resto()
    {
        var sampler = new PartnerRateLimitSampler();
        var t = Now;
        sampler.Decide("a|app", t, 30).Should().Be(new PartnerRateLimitSampler.Decision(true, 0), "primeiro 429 da espera");
        sampler.Decide("a|app", t.AddSeconds(1), 29).Record.Should().BeTrue("a violação é gravada uma vez");
        sampler.Decide("a|app", t.AddSeconds(2), 28).Record.Should().BeFalse();
        sampler.Decide("a|app", t.AddSeconds(3), 27).Should().Be(new PartnerRateLimitSampler.Decision(false, 2));
        sampler.Decide("b|app", t.AddSeconds(3), 30).Record.Should().BeTrue("outra empresa tem a própria espera");
        sampler.Decide("a|app", t.AddSeconds(30), 30).Should().Be(new PartnerRateLimitSampler.Decision(true, 2), "espera nova leva o contador da anterior");
    }

    [Fact]
    public void Renovacao_depois_de_o_acesso_vencer()
    {
        var family = Guid.NewGuid();
        var start = Now.AddHours(-2);
        PartnerConnectionEvidence.TokenRow Access(DateTimeOffset at) => new(family, AppTokenKind.Access, at, at + AppToken.AccessLifetime, null);
        PartnerConnectionEvidence.TokenRow Refresh(DateTimeOffset at, DateTimeOffset? replaced) => new(family, AppTokenKind.Refresh, at, at.AddDays(90), replaced);

        // Renovou antes de vencer: não prova o 401.
        PartnerConnectionEvidence.RefreshedAfterExpiry([Access(start), Refresh(start, start.AddMinutes(10)), Access(start.AddMinutes(10))]).Should().BeNull();
        // Renovou 20 min depois (o acesso de 15 min já tinha vencido).
        var late = start.AddMinutes(20);
        PartnerConnectionEvidence.RefreshedAfterExpiry([Access(start), Refresh(start, late), Access(late)]).Should().Be(late);
    }
}
