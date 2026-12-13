using BemAqui.Marketplaces.Domain;
using FluentAssertions;

namespace BemAqui.Integration.Tests.Marketplaces;

/// <summary>
/// MKT-00m2, unidade: a confirmação montada pelo planejador (CA 7, 9, 10 e 11). O título é de 300 brutos com 60 de tarifa (240 líquidos); o repasse libera o líquido
/// do pedido; a linha do extrato fecha com o dinheiro dos pedidos menos o que o canal descontou sem pedido.
/// </summary>
public class PayoutConfirmationPlannerTests
{
    private static readonly DateOnly Day = new(2026, 12, 9);
    private static readonly Guid Order = Guid.NewGuid();
    private static readonly Guid Title = Guid.NewGuid();
    private static readonly HashSet<string> Mapped = [ChannelFeeKinds.Commission, ChannelFeeKinds.Other, ChannelFeeKinds.Adjustment];

    private static PayoutRelease Release(decimal net, PayoutMatch match = PayoutMatch.Matched, decimal fee = 60m, string kind = PayoutReleaseKinds.OrderRelease,
        string? feeKind = ChannelFeeKinds.Commission, bool withOrder = true, decimal? difference = null)
    {
        var release = PayoutRelease.Create(Guid.NewGuid(), Guid.NewGuid(),
            new PayoutLine("R" + Guid.NewGuid().ToString("N")[..8], kind, feeKind, withOrder ? "2000001" : null, net + fee, fee, net, Day));
        release.SetMatch(match, withOrder ? Order : null, withOrder ? Title : null, withOrder ? 240m : null, difference);
        return release;
    }

    private static PayoutPlan Plan(IReadOnlyList<PayoutRelease> releases, decimal? line, PayoutDecisions? decisions = null, decimal paid = 0m,
        IReadOnlyDictionary<Guid, decimal>? linkable = null, IReadOnlySet<string>? mapped = null) =>
        PayoutConfirmationPlanner.Plan(releases,
            new Dictionary<Guid, PayoutTitle> { [Title] = new(Title, 300m, 60m, paid, true, 7) },
            new Dictionary<Guid, decimal> { [Order] = releases.Where(r => r.ChannelOrderId == Order).Sum(PayoutConfirmationPlanner.FeeOf) },
            linkable ?? new Dictionary<Guid, decimal>(), mapped ?? Mapped, line, decisions ?? PayoutDecisions.None);

    private static PayoutDecisions Decide(PayoutDifferenceDecision? order = null, PayoutNoOrderDecision? noOrder = null, string? justification = "Conferido no canal") =>
        new(order is { } d ? new Dictionary<string, PayoutDifferenceDecision> { ["2000001"] = d } : new Dictionary<string, PayoutDifferenceDecision>(), noOrder, justification);

    [Fact]
    public void Sem_diferenca_baixa_o_liquido_e_lanca_a_tarifa_final()
    {
        var plan = Plan([Release(240m)], 240m);

        plan.NoDifference.Should().BeTrue();
        plan.Items.Should().ContainSingle().Which.Should().Be(new PayoutPlanItem(Title, "2000001", 7, 60m, 240m, 0m));
        plan.Expenses.Should().Equal((ChannelFeeKinds.Commission, 60m));
        (plan.Cash, plan.LeftOpen, plan.AcceptedDifference).Should().Be((240m, 0m, 0m));
    }

    [Theory]
    [InlineData(null, 0, 0, "payout_decision_required")]
    [InlineData(PayoutDifferenceDecision.AcceptAsFee, 10, 0, null)]
    [InlineData(PayoutDifferenceDecision.Adjust, 10, 0, null)]
    [InlineData(PayoutDifferenceDecision.LeaveOpen, 0, 10, null)]
    public void Diferenca_acima_da_tolerancia_so_fecha_com_decisao(PayoutDifferenceDecision? decision, decimal accepted, decimal open, string? block)
    {
        var plan = Plan([Release(230m, PayoutMatch.AmountDiffers, difference: -10m)], 230m, Decide(decision));

        plan.NoDifference.Should().BeFalse("diferença nunca entra no lote sem diferença");
        if (block is null)
        {
            plan.Blocks.Should().BeEmpty();
            var item = plan.Items.Single();
            (item.Cash, item.LeftOpen, item.ExpectedFee, plan.AcceptedDifference).Should().Be((230m, open, 60m + accepted, accepted));
            var kind = decision == PayoutDifferenceDecision.AcceptAsFee ? ChannelFeeKinds.Other : ChannelFeeKinds.Adjustment;
            plan.Expenses.Any(e => e.Kind == kind && e.Amount == 10m).Should().Be(accepted > 0);
        }
        else
        {
            plan.Blocks.Should().Contain(b => b.Code == block && b.OrderExternalId == "2000001");
        }
    }

    [Fact]
    public void Diferenca_sem_justificativa_bloqueia()
    {
        Plan([Release(230m, PayoutMatch.AmountDiffers, difference: -10m)], 230m, Decide(PayoutDifferenceDecision.AcceptAsFee, justification: " "))
            .Blocks.Should().ContainSingle(b => b.Code == "payout_justification_required");
    }

    [Fact]
    public void Dentro_da_tolerancia_sem_decisao_fica_em_aberto()
    {
        var plan = Plan([Release(239.50m, PayoutMatch.WithinTolerance, difference: -0.50m)], 239.50m);

        plan.NoDifference.Should().BeTrue();
        plan.Items.Single().LeftOpen.Should().Be(0.50m, "a diferença dentro da tolerância nunca é resolvida sozinha");
        plan.AcceptedDifference.Should().Be(0m);
    }

    [Theory]
    [InlineData(PayoutNoOrderDecision.Adjust, 0, 65)]
    [InlineData(PayoutNoOrderDecision.LeaveOut, 5, 60)]
    public void Saida_sem_pedido_pede_decisao_e_fecha_com_a_linha(PayoutNoOrderDecision decision, decimal open, decimal fee)
    {
        var releases = new[] { Release(240m), Release(-5m, PayoutMatch.NoOrder, fee: 0m, kind: PayoutReleaseKinds.Fee, feeKind: ChannelFeeKinds.Commission, withOrder: false) };

        Plan(releases, 235m).Blocks.Should().ContainSingle(b => b.Code == "payout_no_order_decision");
        var plan = Plan(releases, 235m, Decide(noOrder: decision));

        plan.Blocks.Should().BeEmpty();
        var item = plan.Items.Single();
        (item.Cash, item.LeftOpen, item.ExpectedFee, plan.Cash).Should().Be((235m, open, fee, 235m));
        plan.ExpenseTotal.Should().Be(decision == PayoutNoOrderDecision.Adjust ? 65m : 60m);
    }

    [Theory]
    [InlineData("entrada_sem_pedido", "payout_no_order_inflow")]
    [InlineData("acima_do_saldo", "payout_over_balance")]
    [InlineData("sem_linha", "payout_no_statement_line")]
    [InlineData("linha_diferente", "payout_line_mismatch")]
    [InlineData("conta_da_tarifa", "payout_fee_account_missing")]
    [InlineData("pendente", "payout_to_check")]
    [InlineData("baixado_em_outra_conta", "payout_settled_elsewhere")]
    public void O_que_nao_fecha_bloqueia_com_a_acao(string caso, string code)
    {
        var plan = caso switch
        {
            "entrada_sem_pedido" => Plan([Release(240m), Release(10m, PayoutMatch.NoOrder, fee: 0m, kind: PayoutReleaseKinds.Adjustment, feeKind: null, withOrder: false)], 250m,
                Decide(noOrder: PayoutNoOrderDecision.Adjust)),
            "acima_do_saldo" => Plan([Release(240m)], 240m, paid: 100m),
            "sem_linha" => Plan([Release(240m)], null),
            "linha_diferente" => Plan([Release(240m)], 239m),
            "conta_da_tarifa" => Plan([Release(240m)], 240m, mapped: new HashSet<string>()),
            "pendente" => Plan([Release(240m, PayoutMatch.Pending)], 240m),
            _ => Plan([Release(240m, PayoutMatch.AlreadySettled)], 240m, linkable: new Dictionary<Guid, decimal> { [Title] = 200m }),
        };

        plan.CanConfirm.Should().BeFalse();
        plan.Blocks.Should().Contain(b => b.Code == code).Which.Action.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public void Baixa_a_mao_do_mesmo_valor_e_ligada_e_nao_baixa_de_novo()
    {
        var plan = Plan([Release(240m, PayoutMatch.AlreadySettled)], 240m, linkable: new Dictionary<Guid, decimal> { [Title] = 240m });

        plan.Blocks.Should().BeEmpty();
        plan.Items.Should().BeEmpty();
        plan.Linked.Should().Equal(Title);
        plan.Cash.Should().Be(240m);
    }

    [Fact]
    public void Estorno_fica_em_aberto_mesmo_com_decisao_de_aceitar()
    {
        var plan = Plan([Release(240m, PayoutMatch.AmountDiffers, difference: -100m), Release(-100m, PayoutMatch.AmountDiffers, fee: 0m, kind: PayoutReleaseKinds.Refund, feeKind: null)],
            140m, Decide(PayoutDifferenceDecision.AcceptAsFee));

        plan.Blocks.Should().BeEmpty();
        var item = plan.Items.Single();
        (item.Cash, item.LeftOpen, plan.AcceptedDifference).Should().Be((140m, 100m, 0m), "a devolução resolve o estorno, não a confirmação");
    }
}
