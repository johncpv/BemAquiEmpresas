using BemAqui.Commercial.Contracts;
using BemAqui.Commercial.Domain;
using BemAqui.Finance.Application;
using BemAqui.Finance.Domain;
using FluentAssertions;

namespace BemAqui.Integration.Tests.Commercial;

/// <summary>
/// REC-01e, regras sem banco: última competência cobrada pelo aviso prévio (limites de mês), fidelidade restante, multa (0%, arredondamento, fidelidade
/// reiniciada), retomada sem retroativo, diferença da troca, máquina de estados, degraus de preço da troca e o fim da cobrança.
/// </summary>
public class SubscriptionLifecycleRulesTests
{
    private static DateOnly D(int y, int m, int d) => new(y, m, d);

    [Theory]
    [InlineData(2026, 11, 30, 30, 2026, 12)]
    [InlineData(2026, 12, 1, 30, 2026, 12)]
    [InlineData(2026, 12, 2, 30, 2027, 1)]
    [InlineData(2027, 1, 31, 28, 2027, 2)]
    [InlineData(2027, 1, 31, 29, 2027, 3)]
    [InlineData(2026, 11, 15, 0, 2026, 11)]
    public void Ultima_competencia_e_a_que_contem_o_fim_do_aviso(int y, int m, int d, int notice, int ly, int lm) =>
        SubscriptionLifecycleRules.LastBilledCompetence(D(y, m, d), notice).Should().Be(D(ly, lm, 1));

    [Fact]
    public void Fidelidade_restante_conta_depois_da_ultima_cobrada()
    {
        // Início 15/01/2026, 12 meses: cobre jan/2026 a dez/2026.
        SubscriptionLifecycleRules.RemainingFidelityMonths(D(2026, 1, 15), 12, D(2026, 6, 1)).Should().Be(6);
        SubscriptionLifecycleRules.RemainingFidelityMonths(D(2026, 1, 15), 12, D(2026, 12, 1)).Should().Be(0);
        SubscriptionLifecycleRules.RemainingFidelityMonths(D(2026, 1, 15), 12, D(2027, 3, 1)).Should().Be(0, "fidelidade cumprida");
        SubscriptionLifecycleRules.RemainingFidelityMonths(D(2026, 1, 15), 0, D(2026, 2, 1)).Should().Be(0);
        SubscriptionLifecycleRules.RemainingFidelityMonths(null, 12, D(2026, 2, 1)).Should().Be(0, "agendada: sem início");
    }

    [Fact]
    public void Multa_e_mensalidade_vezes_meses_vezes_pct_com_duas_casas()
    {
        SubscriptionLifecycleRules.Fee(500m, 6, 30m).Should().Be(900m);
        SubscriptionLifecycleRules.Fee(333.33m, 7, 30m).Should().Be(699.99m, "333,33 × 7 × 0,3 = 699,993");
        SubscriptionLifecycleRules.Fee(99.99m, 1, 12.5m).Should().Be(12.50m, "12,49875 → 12,50 (meio para cima)");
        SubscriptionLifecycleRules.Fee(500m, 6, 0m).Should().Be(0m, "0% = sem multa");
        SubscriptionLifecycleRules.Fee(500m, 6, null).Should().Be(0m);
        SubscriptionLifecycleRules.Fee(500m, 0, 30m).Should().Be(0m);
    }

    [Fact]
    public void Termos_do_cancelamento_com_aviso_e_fidelidade()
    {
        // Pedido em 10/06/2026, 30 dias de aviso → 10/07: última = jul/2026, fim 31/07; fidelidade de 12 desde jan → ago a dez = 5 meses.
        var t = SubscriptionLifecycleRules.Cancellation(D(2026, 6, 10), 30, D(2026, 1, 15), D(2026, 1, 15), 12, 500m, 30m);
        t.LastBilledCompetence.Should().Be(D(2026, 7, 1));
        t.EndsOn.Should().Be(D(2026, 7, 31));
        t.RemainingFidelityMonths.Should().Be(5);
        t.Fee.Should().Be(750m);

        // Fidelidade reiniciada pela troca em mar/2026 (12 meses): vai até fev/2027 → ago/2026 a fev/2027 = 7.
        SubscriptionLifecycleRules.Cancellation(D(2026, 6, 10), 30, D(2026, 1, 15), D(2026, 3, 1), 12, 500m, 30m).RemainingFidelityMonths.Should().Be(7);

        // Agendada (sem início): sem cobrança e sem multa, fim no pedido.
        var scheduled = SubscriptionLifecycleRules.Cancellation(D(2026, 6, 10), 30, null, null, 12, 500m, 30m);
        scheduled.Fee.Should().Be(0m);
        scheduled.EndsOn.Should().Be(D(2026, 6, 10));
    }

    [Fact]
    public void Retomada_cobra_a_partir_do_proximo_vencimento_sem_retroativo()
    {
        SubscriptionLifecycleRules.ResumeFloor(D(2026, 6, 3), 10).Should().Be(D(2026, 6, 1), "o vencimento de junho (10) ainda vem");
        SubscriptionLifecycleRules.ResumeFloor(D(2026, 6, 10), 10).Should().Be(D(2026, 7, 1), "no dia do vencimento, a próxima");
        SubscriptionLifecycleRules.ResumeFloor(D(2026, 6, 25), 10).Should().Be(D(2026, 7, 1));
    }

    [Fact]
    public void Diferenca_da_troca_so_no_aumento_e_proporcional_no_mes_corrente()
    {
        // 16/06 a 30/06 = 15 de 30 dias de junho; julho inteiro; vigência ago.
        DateOnly[] both = [D(2026, 6, 1), D(2026, 7, 1)];
        SubscriptionLifecycleRules.Difference(500m, 800m, D(2026, 6, 16), D(2026, 8, 1), both).Should().Be(450m, "300 × 15/30 + 300");
        SubscriptionLifecycleRules.Difference(500m, 800m, D(2026, 6, 16), D(2026, 7, 1), both).Should().Be(150m);
        SubscriptionLifecycleRules.Difference(800m, 500m, D(2026, 6, 16), D(2026, 8, 1), both).Should().Be(0m, "queda de plano não gera crédito");
    }

    [Fact]
    public void Diferenca_so_nas_competencias_com_mensalidade_titulada_e_a_partir_do_piso()
    {
        // Revisão M1: julho sem título (suspensa, cortesia, migrada ou cancelada) não entra; junho antes do piso também não.
        SubscriptionLifecycleRules.Difference(500m, 800m, D(2026, 6, 16), D(2026, 8, 1), [D(2026, 6, 1)]).Should().Be(150m);
        SubscriptionLifecycleRules.Difference(500m, 800m, D(2026, 6, 16), D(2026, 8, 1), []).Should().Be(0m);
        SubscriptionLifecycleRules.Difference(500m, 800m, D(2026, 6, 16), D(2026, 8, 1), [D(2026, 6, 1), D(2026, 7, 1)], floor: D(2026, 7, 1)).Should().Be(300m);
    }

    [Fact]
    public void Desfazer_restaura_o_piso_que_o_cancelamento_da_suspensa_subiu()
    {
        // Revisão M2.
        var now = DateTimeOffset.UtcNow;
        var s = ContractSubscription.From(Guid.NewGuid(), Guid.NewGuid(), null, null, "Plano", SubscriptionTerms.Defaults(500m, 10), now);
        s.Activate(D(2026, 1, 15));
        s.Suspend("Pausa", now);
        var cancel = SubscriptionChange.Applied(s, SubscriptionChangeKind.Cancel, D(2026, 6, 10), "Fim", null, now, D(2026, 7, 31));
        cancel.FromBillingStart.Should().BeNull();
        s.Cancel(D(2026, 6, 10), D(2026, 7, 31), "Fim", 0m, null, null, now);
        s.BillingStartCompetence.Should().Be(D(2026, 8, 1));
        s.UndoCancel(cancel.FromStatus!.Value, cancel.FromEndsOn, cancel.FromBillingStart).Should().BeTrue();
        s.Status.Should().Be(SubscriptionStatus.Suspended);
        s.BillingStartCompetence.Should().BeNull("o piso volta ao de antes do cancelamento");
    }

    [Fact]
    public void Suspensa_com_prazo_vencido_tambem_encerra()
    {
        // Revisão B6.
        var now = DateTimeOffset.UtcNow;
        var s = ContractSubscription.From(Guid.NewGuid(), Guid.NewGuid(), null, null, "Plano", SubscriptionTerms.Defaults(500m, 10), now);
        s.Activate(D(2026, 1, 15));
        s.ChangePlan(null, "Plano", 0, false, autoRenew: false, D(2026, 6, 30), D(2026, 3, 1));
        s.Suspend("Pausa", now);
        s.End(D(2026, 6, 30)).Should().BeFalse();
        s.End(D(2026, 7, 1)).Should().BeTrue();
        s.Status.Should().Be(SubscriptionStatus.Ended);
    }

    [Fact]
    public void Maquina_de_estados()
    {
        SubscriptionLifecycleRules.CanSuspend(SubscriptionStatus.Active).Should().BeTrue();
        SubscriptionLifecycleRules.CanSuspend(SubscriptionStatus.Suspended).Should().BeFalse();
        SubscriptionLifecycleRules.CanResume(SubscriptionStatus.Suspended).Should().BeTrue();
        SubscriptionLifecycleRules.CanResume(SubscriptionStatus.Active).Should().BeFalse();
        SubscriptionLifecycleRules.CanChangePlan(SubscriptionStatus.Cancelled).Should().BeFalse();
        SubscriptionLifecycleRules.CanCancel(SubscriptionStatus.Ended).Should().BeFalse();
        SubscriptionLifecycleRules.CanCancel(SubscriptionStatus.Scheduled).Should().BeTrue();

        var now = DateTimeOffset.UtcNow;
        var s = ContractSubscription.From(Guid.NewGuid(), Guid.NewGuid(), null, null, "Plano", SubscriptionTerms.Defaults(500m, 10), now);
        s.Activate(D(2026, 1, 15));
        s.Suspend("Pedido do cliente", now).Should().BeTrue();
        s.Suspend("De novo", now).Should().BeFalse();
        s.Resume(D(2026, 7, 1)).Should().BeTrue();
        s.BillingStartCompetence.Should().Be(D(2026, 7, 1));
        s.Cancel(D(2026, 8, 5), D(2026, 9, 30), "Mudou de fornecedor", 750m, null, null, now).Should().BeTrue();
        s.IsOver(D(2026, 9, 30)).Should().BeFalse("cobra até o fim");
        s.IsOver(D(2026, 10, 1)).Should().BeTrue();
        s.BillUntil.Should().Be(D(2026, 9, 1));
        SubscriptionLifecycleRules.CanUndoCancel(s, D(2026, 9, 30)).Should().BeTrue();
        SubscriptionLifecycleRules.CanUndoCancel(s, D(2026, 10, 1)).Should().BeFalse();
        s.UndoCancel(SubscriptionStatus.Active, null, D(2026, 7, 1)).Should().BeTrue();
        s.Status.Should().Be(SubscriptionStatus.Active);
        s.BillUntil.Should().BeNull();

        // Prazo final: encerra só depois do fim.
        s.ChangePlan(null, "Plano", 12, false, autoRenew: false, D(2026, 12, 31), D(2026, 10, 1));
        s.End(D(2026, 12, 31)).Should().BeFalse();
        s.End(D(2027, 1, 1)).Should().BeTrue();
        s.Status.Should().Be(SubscriptionStatus.Ended);
    }

    [Fact]
    public void Cancelar_a_suspensa_nao_volta_a_cobrar_no_aviso()
    {
        var now = DateTimeOffset.UtcNow;
        var s = ContractSubscription.From(Guid.NewGuid(), Guid.NewGuid(), null, null, "Plano", SubscriptionTerms.Defaults(500m, 10), now);
        s.Activate(D(2026, 1, 15));
        s.Suspend("Atraso", now);
        s.Cancel(D(2026, 6, 10), D(2026, 7, 31), "Atraso", 0m, null, null, now);
        var billable = new BillableSubscription(s.Id, s.ContractId, s.PartyId, s.PlanName, 500m, 10, s.StartedOn!.Value, 0, false, s.BillingStartCompetence, null, s.BillUntil);
        SubscriptionSchedule.DueUntil(billable.AmountFor, 10, billable.StartedOn, 0, false, D(2026, 7, 20), 10, billable.BillFrom, billable.BillUntil).Should().BeEmpty();
    }

    [Fact]
    public void Troca_substitui_os_degraus_anteriores_e_o_nome_do_plano_vale_da_vigencia()
    {
        var b = new BillableSubscription(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "Básico", 500m, 10, D(2025, 1, 10), 0, false,
            PriceSteps: [new SubscriptionPriceStep(D(2026, 1, 1), 530m), new SubscriptionPriceStep(D(2026, 7, 1), 900m, "Premium")]);
        b.AmountFor(D(2025, 12, 1)).Should().Be(500m);
        b.AmountFor(D(2026, 6, 1)).Should().Be(530m, "reajuste");
        b.AmountFor(D(2026, 7, 1)).Should().Be(900m, "a troca vale da vigência; o reajuste antigo não incide");
        b.PlanNameFor(D(2026, 6, 1)).Should().Be("Básico");
        b.PlanNameFor(D(2026, 7, 1)).Should().Be("Premium");
    }

    [Fact]
    public void Cobranca_para_no_fim_e_a_releitura_desiste_quando_o_valor_ou_o_fim_muda()
    {
        var read = new BillableSubscription(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "Plano", 500m, 10, D(2026, 1, 10), 0, false);
        SubscriptionSchedule.DueUntil(500m, 10, D(2026, 1, 10), 0, false, D(2026, 6, 1), 10, null, D(2026, 3, 1)).Select(c => c.Competence)
            .Should().Equal(D(2026, 1, 1), D(2026, 2, 1), D(2026, 3, 1));
        var charge = SubscriptionSchedule.ChargeFor(500m, 10, D(2026, 1, 10), 0, false, D(2026, 5, 1));
        SubscriptionInvoiceService.StillDue(read, read, charge).Should().BeTrue();
        SubscriptionInvoiceService.StillDue(read, read with { BillUntil = D(2026, 4, 1) }, charge).Should().BeFalse("cancelada antes");
        SubscriptionInvoiceService.StillDue(read, read with { PriceSteps = [new SubscriptionPriceStep(D(2026, 5, 1), 800m)] }, charge).Should().BeFalse("troca no meio");
        SubscriptionInvoiceService.StillDue(read, read with { BillFrom = D(2026, 6, 1) }, charge).Should().BeFalse("piso subiu");
    }
}
