using BemAqui.Commercial.Application;
using BemAqui.Commercial.Application.Documents;
using BemAqui.Commercial.Domain;
using BemAqui.SharedKernel;
using FluentAssertions;

namespace BemAqui.Integration.Tests.Commercial;

/// <summary>REC-01a: regras da assinatura sem banco (condições, máquina Scheduled → Active, conclusão do contrato e textos do PDF).</summary>
public class SubscriptionRulesTests
{
    private static readonly DateOnly Today = new(2026, 11, 28);

    private static readonly string[] Execution = ["B", "D"];

    /// <summary>O ICU formata R$ com espaço sem quebra.</summary>
    private static string N(string text) => text.Replace((char)0xA0, ' ');

    private static SubscriptionTerms Terms(decimal monthly = 450m) => SubscriptionTerms.Defaults(monthly, 10);

    [Fact]
    public void Padroes_propostos_sao_validos_e_ja_preenchidos()
    {
        var terms = Terms();
        terms.Should().Be(new SubscriptionTerms(450m, 10, SubscriptionStartMode.Approval, null, null, null, 12, 0, FirstMonthMode.Full, AdjustmentIndex.Ipca, null, 30m, 30));
        terms.Validate(Today, false, ExecutionKind.Service, []).Should().BeNull();
        SubscriptionTerms.Defaults(100m, 31).DueDay.Should().Be(10, "o parâmetro inválido cai no padrão");
    }

    [Theory]
    [InlineData(0, 10, 12, 0, "monthlyAmount")]
    [InlineData(100, 0, 12, 0, "dueDay")]
    [InlineData(100, 29, 12, 0, "dueDay")]
    [InlineData(100, 31, 12, 0, "dueDay")]
    [InlineData(100, 28, 61, 0, "fidelityMonths")]
    [InlineData(100, 28, -1, 0, "fidelityMonths")]
    [InlineData(100, 1, 6, 7, "freeMonths")]
    [InlineData(100, 1, 6, -1, "freeMonths")]
    public void Campos_numericos_fora_da_faixa_sao_recusados_no_campo(int monthly, int dueDay, int fidelity, int free, string field)
    {
        var terms = Terms(monthly) with { DueDay = dueDay, FidelityMonths = fidelity, FreeMonths = free };
        terms.Validate(Today, false, ExecutionKind.Service, []).Should().NotBeNull().And.Match<SubscriptionViolation>(v => v.Field == field);
    }

    [Fact]
    public void Multa_obrigatoria_com_fidelidade_e_aviso_e_percentuais_na_faixa()
    {
        (Terms() with { EarlyCancelFeePct = null }).Validate(Today, false, ExecutionKind.Service, [])!.Field.Should().Be("earlyCancelFeePct");
        (Terms() with { FidelityMonths = 0, EarlyCancelFeePct = null }).Validate(Today, false, ExecutionKind.Service, []).Should().BeNull("sem fidelidade, multa é opcional");
        (Terms() with { EarlyCancelFeePct = 101m }).Validate(Today, false, ExecutionKind.Service, [])!.Field.Should().Be("earlyCancelFeePct");
        (Terms() with { NoticeDays = 400 }).Validate(Today, false, ExecutionKind.Service, [])!.Field.Should().Be("noticeDays");
        (Terms() with { AdjustmentIndex = AdjustmentIndex.Fixed }).Validate(Today, false, ExecutionKind.Service, [])!.Field.Should().Be("adjustmentFixedPct");
        (Terms() with { AdjustmentIndex = AdjustmentIndex.Fixed, AdjustmentFixedPct = 5m }).Validate(Today, false, ExecutionKind.Service, []).Should().BeNull();
    }

    [Fact]
    public void Inicio_por_data_nao_aceita_passado_no_salvar_e_aceita_na_aprovacao()
    {
        var past = Terms() with { StartMode = SubscriptionStartMode.Date, StartDate = Today.AddDays(-1) };
        past.Validate(Today, false, ExecutionKind.Service, [])!.Field.Should().Be("startDate");
        past.Validate(null, false, ExecutionKind.Service, []).Should().BeNull("na aprovação, a data que passou ativa na hora (CA 8)");
        (Terms() with { StartMode = SubscriptionStartMode.Date }).Validate(Today, false, ExecutionKind.Service, [])!.Field.Should().Be("startDate");
    }

    [Fact]
    public void Inicio_por_evento_exige_projeto_e_as_regras_da_etapa()
    {
        var delivered = Terms() with { StartMode = SubscriptionStartMode.Event, TriggerEvent = TriggerEvent.Delivered };
        delivered.Validate(Today, false, ExecutionKind.Service, [])!.Field.Should().Be("startMode", "sem itens além do plano não há projeto");
        delivered.Validate(Today, true, ExecutionKind.Fabrication, []).Should().BeNull();
        (delivered with { TriggerEvent = TriggerEvent.Signature }).Validate(Today, true, ExecutionKind.Service, [])!.Field.Should().Be("triggerEvent");
        (delivered with { TriggerEvent = TriggerEvent.FabricationDone }).Validate(Today, true, ExecutionKind.Fabrication, [])!.Field.Should().Be("triggerEvent");

        var stage = delivered with { TriggerEvent = TriggerEvent.StageCompleted, TriggerStageCode = "d" };
        stage.Validate(Today, true, ExecutionKind.Fabrication, Execution)!.Message.Should().Contain("projeto de serviço");
        stage.Validate(Today, true, ExecutionKind.Service, Execution).Should().BeNull("a letra é conferida em maiúscula");
        (stage with { TriggerStageCode = "C" }).Validate(Today, true, ExecutionKind.Service, Execution)!.Field.Should().Be("triggerStageCode");
    }

    [Fact]
    public void Normalizar_limpa_os_campos_que_nao_valem_no_modo()
    {
        var terms = (Terms(100.005m) with { StartDate = Today, TriggerEvent = TriggerEvent.Delivered, TriggerStageCode = "b", AdjustmentFixedPct = 3m }).Normalized();
        terms.StartDate.Should().BeNull();
        terms.TriggerEvent.Should().BeNull();
        terms.TriggerStageCode.Should().BeNull();
        terms.AdjustmentFixedPct.Should().BeNull();
        terms.MonthlyAmount.Should().Be(100.01m);
        (Terms() with { StartMode = SubscriptionStartMode.Event, TriggerEvent = TriggerEvent.StageCompleted, TriggerStageCode = " b " }).Normalized().TriggerStageCode.Should().Be("B");
    }

    [Fact]
    public void Agendada_ativa_uma_vez_e_evento_repetido_nao_muda_o_inicio()
    {
        var subscription = ContractSubscription.From(Guid.NewGuid(), Guid.NewGuid(), null, null, "Plano", Terms() with { StartMode = SubscriptionStartMode.Event, TriggerEvent = TriggerEvent.Delivered }, DateTimeOffset.UtcNow);
        subscription.Status.Should().Be(SubscriptionStatus.Scheduled);
        subscription.StartsOn(TriggerEvent.TechnicalAcceptance, null).Should().BeFalse();
        subscription.StartsOn(TriggerEvent.Delivered, null).Should().BeTrue();
        subscription.Activate(Today).Should().BeTrue();
        subscription.Activate(Today.AddDays(3)).Should().BeFalse();
        subscription.StartedOn.Should().Be(Today);
        subscription.AdjustmentBaseDate.Should().Be(Today);
        subscription.Status.Should().Be(SubscriptionStatus.Active);
        subscription.CancelWithContract().Should().BeTrue();
        subscription.Activate(Today).Should().BeFalse("cancelada não volta a ativa");
        subscription.IsFinished.Should().BeTrue();
    }

    [Fact]
    public void Etapa_so_ativa_na_letra_certa()
    {
        var subscription = ContractSubscription.From(Guid.NewGuid(), Guid.NewGuid(), null, null, "Plano",
            Terms() with { StartMode = SubscriptionStartMode.Event, TriggerEvent = TriggerEvent.StageCompleted, TriggerStageCode = "B" }, DateTimeOffset.UtcNow);
        subscription.StartsOn(TriggerEvent.StageCompleted, "D").Should().BeFalse();
        subscription.StartsOn(TriggerEvent.StageCompleted, "B").Should().BeTrue();
    }

    [Fact]
    public void Conclusao_do_contrato_espera_as_assinaturas_acabarem()
    {
        SubscriptionCompletion.AllFinished([]).Should().BeTrue("contrato sem assinatura conclui como hoje (regressão)");
        SubscriptionCompletion.AllFinished([SubscriptionStatus.Ended, SubscriptionStatus.Cancelled]).Should().BeTrue();
        SubscriptionCompletion.AllFinished([SubscriptionStatus.Ended, SubscriptionStatus.Active]).Should().BeFalse();
        SubscriptionCompletion.AllFinished([SubscriptionStatus.Suspended]).Should().BeFalse();
        SubscriptionCompletion.CanComplete(false, [SubscriptionStatus.Cancelled]).Should().BeTrue();
        SubscriptionCompletion.CanComplete(true, [SubscriptionStatus.Cancelled]).Should().BeFalse("projeto aberto segura o contrato");
        SubscriptionCompletion.CanComplete(false, [SubscriptionStatus.Scheduled]).Should().BeFalse();
    }

    [Fact]
    public void Textos_do_resumo_da_regra_de_inicio_e_do_PDF()
    {
        N(SubscriptionTexts.Summary(Terms())).Should().Be("Mensalidade R$ 450,00, vence dia 10, início na aprovação");
        SubscriptionTexts.StartRule(Terms() with { StartMode = SubscriptionStartMode.Event, TriggerEvent = TriggerEvent.TechnicalAcceptance }).Should().Be("Começa quando o projeto for aceito");
        SubscriptionTexts.StartRule(Terms() with { StartMode = SubscriptionStartMode.Event, TriggerEvent = TriggerEvent.StageCompleted, TriggerStageCode = "B" }, ExecutionKind.Service, "Instalação")
            .Should().Be("Começa ao concluir a etapa B — Instalação");
        SubscriptionTexts.StartRule(Terms() with { StartMode = SubscriptionStartMode.Date, StartDate = new DateOnly(2026, 12, 1) }).Should().Be("Começa em 01/12/2026");
        var block = SubscriptionPdf.Block("Manutenção mensal", Terms() with { FirstMonthMode = FirstMonthMode.Prorated, FreeMonths = 1 }, ExecutionKind.Service, null);
        block.Clauses.Select(c => c.Label).Should().Equal("Mensalidade", "Vencimento", "Início", "Fidelidade", "Carência", "1º mês", "Reajuste", "Multa de rescisão", "Aviso prévio");
        block.Clauses.Select(c => N(c.Text)).Should().Contain(["R$ 450,00 por mês", "todo dia 10", "na aprovação", "12 meses", "1 mês sem cobrança", "proporcional aos dias de uso", "anual pelo IPCA",
            "30% das mensalidades que faltam para completar a fidelidade", "30 dias"]);
    }

    [Fact]
    public void Inicio_por_evento_nunca_fica_no_passado()
    {
        var today = new DateOnly(2026, 11, 29);
        SubscriptionActivationConsumer.EffectiveStart(today.AddDays(-40), today).Should().Be(today, "evento antigo não gera mensalidade retroativa (revisão da REC-01b)");
        SubscriptionActivationConsumer.EffectiveStart(today, today).Should().Be(today);
        SubscriptionActivationConsumer.EffectiveStart(today.AddDays(3), today).Should().Be(today.AddDays(3));
    }
}
