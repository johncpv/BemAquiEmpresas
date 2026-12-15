using BemAqui.Finance.Domain;
using FluentAssertions;

namespace BemAqui.Integration.Tests.Finance;

/// <summary>REC-01b, regras puras: proporcional (28 a 31 dias, bissexto), vencimento do 1º título, carência, competências sem retroativo e descrição.</summary>
public sealed class SubscriptionScheduleUnitTests
{
    [Theory]
    [InlineData(2026, 2, 15, 300, 150.00)] // 28 dias: 14 de uso
    [InlineData(2028, 2, 15, 290, 150.00)] // bissexto, 29 dias: 15 de uso
    [InlineData(2026, 4, 16, 300, 150.00)] // 30 dias: 15 de uso
    [InlineData(2026, 1, 17, 310, 150.00)] // 31 dias: 15 de uso
    [InlineData(2026, 1, 31, 100, 3.23)] // 1 de 31 dias: 3,2258 → 3,23 (meio para cima)
    public void Proporcional_usa_os_dias_do_mes(int year, int month, int day, decimal monthly, decimal expected) =>
        SubscriptionSchedule.Prorated(monthly, new DateOnly(year, month, day)).Should().Be(expected);

    [Fact]
    public void Primeiro_mes_proporcional_tem_tipo_e_descricao()
    {
        var charge = SubscriptionSchedule.ChargeFor(310m, 20, new DateOnly(2026, 1, 17), 0, true, new DateOnly(2026, 1, 1));
        charge.Kind.Should().Be(SubscriptionInvoiceKind.Prorated);
        charge.Amount.Should().Be(150m);
        charge.DueDate.Should().Be(new DateOnly(2026, 1, 20));
        SubscriptionSchedule.Description("Suporte", charge).Should().Be("Mensalidade Suporte 01/2026 (proporcional a 15 dias)");
    }

    [Fact]
    public void Primeiro_mes_cheio_e_inicio_no_dia_1_cobram_a_mensalidade()
    {
        SubscriptionSchedule.ChargeFor(450m, 10, new DateOnly(2026, 3, 5), 0, false, new DateOnly(2026, 3, 1)).Should()
            .Be(new SubscriptionCharge(new DateOnly(2026, 3, 1), SubscriptionInvoiceKind.Regular, 450m, new DateOnly(2026, 3, 10), null));
        SubscriptionSchedule.ChargeFor(450m, 10, new DateOnly(2026, 3, 1), 0, true, new DateOnly(2026, 3, 1)).Kind.Should().Be(SubscriptionInvoiceKind.Regular);
    }

    [Fact]
    public void Vencimento_do_primeiro_titulo_fica_a_pelo_menos_3_dias_do_inicio()
    {
        // Início dia 20 com vencimento dia 10: o 1º vence em 23 (decisão do maintainer); o 2º volta ao dia fixo.
        var start = new DateOnly(2026, 5, 20);
        SubscriptionSchedule.ChargeFor(100m, 10, start, 0, false, new DateOnly(2026, 5, 1)).DueDate.Should().Be(new DateOnly(2026, 5, 23));
        SubscriptionSchedule.ChargeFor(100m, 22, start, 0, false, new DateOnly(2026, 5, 1)).DueDate.Should().Be(new DateOnly(2026, 5, 23));
        SubscriptionSchedule.ChargeFor(100m, 10, start, 0, false, new DateOnly(2026, 6, 1)).DueDate.Should().Be(new DateOnly(2026, 6, 10));
    }

    [Fact]
    public void Carencia_vira_cortesia_e_fidelidade_conta_desde_o_inicio()
    {
        var start = new DateOnly(2026, 1, 10);
        var charges = SubscriptionSchedule.DueUntil(200m, 15, start, 2, true, new DateOnly(2026, 4, 10), 10).ToList();
        charges.Select(c => c.Competence).Should().Equal(new DateOnly(2026, 1, 1), new DateOnly(2026, 2, 1), new DateOnly(2026, 3, 1), new DateOnly(2026, 4, 1));
        charges.Take(2).Should().OnlyContain(c => c.Kind == SubscriptionInvoiceKind.Waived && c.Amount == 0m);
        charges[2].Kind.Should().Be(SubscriptionInvoiceKind.Regular);
        SubscriptionSchedule.MonthIndex(start, new DateOnly(2027, 1, 1)).Should().Be(12);
    }

    [Fact]
    public void Antecedencia_limita_as_competencias_e_nao_ha_retroativo_antes_do_inicio()
    {
        var start = new DateOnly(2026, 6, 2);
        // Hoje 30/06, antecedência 10: a de julho (vence 10/07) entra; a de agosto não.
        var charges = SubscriptionSchedule.DueUntil(99.9m, 10, start, 0, false, new DateOnly(2026, 6, 30), 10).ToList();
        charges.Select(c => c.Competence).Should().Equal(new DateOnly(2026, 6, 1), new DateOnly(2026, 7, 1));
        var act = () => SubscriptionSchedule.ChargeFor(99.9m, 10, start, 0, false, new DateOnly(2026, 5, 1));
        act.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Fact]
    public void Tentativas_esgotam_em_tres_e_manual_zera()
    {
        var invoice = new SubscriptionInvoice();
        for (var i = 0; i < SubscriptionInvoice.MaxAttempts; i++)
        {
            invoice.RecordAttempt(DateTimeOffset.UtcNow);
        }

        invoice.MarkPending("O Inter ainda não liberou a cobrança.");
        invoice.Exhausted.Should().BeTrue();
        invoice.ResetAttempts();
        invoice.Exhausted.Should().BeFalse();
        invoice.MarkBilled();
        invoice.Status.Should().Be(SubscriptionInvoiceStatus.Billed);
        invoice.MarkPending("nova falha");
        invoice.Status.Should().Be(SubscriptionInvoiceStatus.Billed);
    }
}
