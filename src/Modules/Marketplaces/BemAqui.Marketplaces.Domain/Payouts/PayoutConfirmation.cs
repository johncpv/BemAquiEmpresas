using System.Globalization;
using System.Text.Json.Serialization;

namespace BemAqui.Marketplaces.Domain;

/// <summary>O que fazer com a diferença de um pedido <c>AmountDiffers</c> (MKT-00m2 CA 10): nenhuma é resolvida sozinha.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<PayoutDifferenceDecision>))]
public enum PayoutDifferenceDecision
{
    /// <summary>"Aceitar como tarifa": o que falta vira despesa do tipo "Outras tarifas" e o título fecha.</summary>
    AcceptAsFee,

    /// <summary>"Lançar ajuste": o que falta vira despesa do tipo "Ajustes" e o título fecha.</summary>
    Adjust,

    /// <summary>"Deixar em aberto": o título fica com o saldo.</summary>
    LeaveOpen,
}

/// <summary>O que fazer com as movimentações sem pedido (CA 11): nunca entram caladas.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<PayoutNoOrderDecision>))]
public enum PayoutNoOrderDecision
{
    /// <summary>"Lançar como ajuste": cada uma vira despesa (a tarifa no tipo dela; o resto em "Ajustes").</summary>
    Adjust,

    /// <summary>"Deixar fora deste repasse": nada é lançado e o que o canal descontou fica em aberto nos títulos.</summary>
    LeaveOut,
}

/// <summary>As escolhas da pessoa: por pedido (id no canal), para as movimentações sem pedido e a justificativa.</summary>
public sealed record PayoutDecisions(IReadOnlyDictionary<string, PayoutDifferenceDecision> Orders, PayoutNoOrderDecision? NoOrder, string? Justification)
{
    public static readonly PayoutDecisions None = new(new Dictionary<string, PayoutDifferenceDecision>(StringComparer.Ordinal), null, null);
}

/// <summary>O título contra o canal lido do Financeiro na hora da confirmação.</summary>
public sealed record PayoutTitle(Guid ReceivableId, decimal Gross, decimal ExpectedFee, decimal Paid, bool Open, uint Version);

/// <summary>Por que o repasse não pode ser confirmado agora: código, texto e a ação que resolve (CA 9).</summary>
public sealed record PayoutBlock(string Code, string Message, string? Action = null, string? OrderExternalId = null);

/// <summary>Um título da confirmação: a tarifa final que ele passa a ter, o dinheiro da linha que o baixa e o que fica em aberto.</summary>
public sealed record PayoutPlanItem(Guid ReceivableId, string OrderExternalId, uint Version, decimal ExpectedFee, decimal Cash, decimal LeftOpen);

/// <summary>Um pedido <c>AmountDiffers</c> que pede decisão: a diferença (com sinal) e a decisão tomada, se houver.</summary>
public sealed record PayoutDifference(string OrderExternalId, decimal Difference, PayoutDifferenceDecision? Decision);

/// <summary>
/// O que a confirmação vai fazer (CA 7): os títulos, os recebimentos à mão ligados, as despesas por tipo, o dinheiro da linha, a diferença aceita, o que fica em aberto
/// e os bloqueios. Sem bloqueio, <see cref="CanConfirm"/>; sem decisão a tomar, <see cref="NoDifference"/> (entra em "Confirmar N repasses sem diferença").
/// </summary>
public sealed record PayoutPlan(
    IReadOnlyList<PayoutPlanItem> Items,
    IReadOnlyList<Guid> Linked,
    IReadOnlyList<(string Kind, decimal Amount)> Expenses,
    decimal Cash,
    decimal AcceptedDifference,
    decimal LeftOpen,
    IReadOnlyList<PayoutDifference> Differences,
    decimal NoOrderTotal,
    int NoOrderCount,
    IReadOnlyList<PayoutBlock> Blocks)
{
    public bool CanConfirm => Blocks.Count == 0;

    public bool NeedsDecision => Differences.Count > 0 || NoOrderCount > 0;

    public bool NoDifference => CanConfirm && !NeedsDecision;

    public decimal ExpenseTotal => Expenses.Sum(e => e.Amount);
}

/// <summary>
/// Monta a confirmação de um repasse (MKT-00m2), pura e relida na fonte a cada chamada. Regras (premissas na história):
/// <list type="bullet">
/// <item>As despesas são as tarifas finais do repasse, por tipo (a descontada na liberação e a cobrada à parte), também as dos títulos já baixados à mão.</item>
/// <item>O título contra o canal vale o líquido esperado; na confirmação, a tarifa dele passa a ser a final do pedido (bruto − tarifa final), para que receita (pela venda)
/// menos despesa (as tarifas) seja igual ao que caiu, sem contar nada em dobro.</item>
/// <item>O dinheiro de cada pedido baixa o título dele; o que falta para fechar: com estorno ou contestação, fica em aberto (a devolução resolve, MKT-00k2); o resto segue
/// a decisão ("Aceitar como tarifa", "Lançar ajuste" ou "Deixar em aberto"). <c>WithinTolerance</c> sem decisão fica em aberto (nunca resolvida sozinha).</item>
/// <item>O canal repassar mais que o saldo do título, entrada sem pedido, estorno maior que o repasse do pedido e linha do extrato que não fecha bloqueiam.</item>
/// <item>A movimentação sem pedido (saída) diminui o que caiu na conta: "Lançar como ajuste" vira despesa e fecha essa parte nos últimos títulos; "Deixar fora" deixa em aberto.</item>
/// </list>
/// </summary>
public static class PayoutConfirmationPlanner
{
    public static PayoutPlan Plan(
        IReadOnlyList<PayoutRelease> releases,
        IReadOnlyDictionary<Guid, PayoutTitle> titles,
        IReadOnlyDictionary<Guid, decimal> orderFinalFees,
        IReadOnlyDictionary<Guid, decimal> linkable,
        IReadOnlySet<string> mappedFeeKinds,
        decimal? lineAmount,
        PayoutDecisions decisions)
    {
        ArgumentNullException.ThrowIfNull(releases);
        ArgumentNullException.ThrowIfNull(titles);
        ArgumentNullException.ThrowIfNull(orderFinalFees);
        ArgumentNullException.ThrowIfNull(linkable);
        ArgumentNullException.ThrowIfNull(mappedFeeKinds);
        ArgumentNullException.ThrowIfNull(decisions);
        var blocks = new List<PayoutBlock>();
        var expenses = new Dictionary<string, decimal>(StringComparer.Ordinal);
        void AddExpense(string kind, decimal amount)
        {
            if (amount != 0)
            {
                expenses[kind] = expenses.GetValueOrDefault(kind) + amount;
            }
        }

        if (releases.Any(r => r.Match == PayoutMatch.Pending))
        {
            blocks.Add(new PayoutBlock("payout_to_check", "Repasse ainda não conferido: um pedido ainda não tem título.", "Ver os pedidos"));
        }

        foreach (var release in releases.Where(r => r.Match is not (PayoutMatch.NoOrder or PayoutMatch.Pending) && r.FeeKind is not null))
        {
            AddExpense(release.FeeKind!, FeeOf(release));
        }

        var items = new List<PayoutPlanItem>();
        var linked = new List<Guid>();
        var differences = new List<PayoutDifference>();
        decimal accepted = 0, linkedCash = 0;
        var openByItem = new Dictionary<Guid, decimal>();
        foreach (var group in releases.Where(r => r.Match is not (PayoutMatch.NoOrder or PayoutMatch.Pending) && r.ChannelOrderId is not null)
                     .GroupBy(r => r.ChannelOrderId!.Value).OrderBy(g => g.First().ChannelOrderExternalId, StringComparer.Ordinal))
        {
            var first = group.First();
            var external = first.ChannelOrderExternalId ?? string.Empty;
            var released = group.Sum(r => r.NetAmount);
            var reversals = -group.Where(r => PayoutReleaseKinds.IsReversal(r.Kind)).Sum(r => r.NetAmount);
            if (first.ReceivableId is not { } receivableId)
            {
                blocks.Add(new PayoutBlock("payout_title_missing", $"O pedido {external} ainda não tem título.", "Ver os pedidos", external));
                continue;
            }

            if (first.Match == PayoutMatch.AlreadySettled)
            {
                // Um recebimento entra por um caminho só: a baixa à mão, do mesmo valor, na conta do repasse, é ligada à linha do extrato; nada é baixado de novo.
                if (linkable.TryGetValue(receivableId, out var manual) && manual == released)
                {
                    linked.Add(receivableId);
                    linkedCash += manual;
                }
                else
                {
                    blocks.Add(new PayoutBlock("payout_settled_elsewhere",
                        $"O título do pedido {external} foi baixado à mão em outra conta ou por outro valor. Concilie pelo Financeiro.", "Abrir a conciliação", external));
                }

                continue;
            }

            if (!titles.TryGetValue(receivableId, out var title) || !title.Open && title.Paid == 0)
            {
                blocks.Add(new PayoutBlock("payout_title_missing", $"O título do pedido {external} não está em aberto.", "Ver os pedidos", external));
                continue;
            }

            PayoutDifferenceDecision? decision = decisions.Orders.TryGetValue(external, out var chosen) ? chosen : null;
            if (first.Match == PayoutMatch.AmountDiffers)
            {
                differences.Add(new PayoutDifference(external, first.Difference ?? 0m, decision));
                if (decision is null)
                {
                    blocks.Add(new PayoutBlock("payout_decision_required", $"Decida a diferença do pedido {external}.", "Decidir a diferença", external));
                }
            }
            else
            {
                // Fora de AmountDiffers não há o que decidir: o que faltar fica em aberto.
                decision = PayoutDifferenceDecision.LeaveOpen;
            }

            var fee = orderFinalFees.TryGetValue(group.Key, out var final) ? final : title.ExpectedFee;
            var net = title.Gross - fee;
            if (net <= 0 || net < title.Paid)
            {
                blocks.Add(new PayoutBlock("payout_order_paid_before",
                    $"O pedido {external} já tem baixa com outro valor ou tarifa maior que o bruto. Concilie pelo Financeiro.", "Abrir a conciliação", external));
                continue;
            }

            if (released < 0)
            {
                blocks.Add(new PayoutBlock("payout_reversal_over_release",
                    $"O pedido {external} tem estorno maior que o repasse dele. Aguarde a devolução e confirme depois.", "Ver o pedido", external));
                continue;
            }

            var balance = net - title.Paid;
            if (released > balance)
            {
                blocks.Add(new PayoutBlock("payout_over_balance",
                    $"O canal repassou {Money(released - balance)} a mais que o saldo do título do pedido {external}. Confira no canal antes de confirmar.", "Ver o pedido", external));
                continue;
            }

            var residual = balance - released;
            var forcedOpen = Math.Min(residual, reversals);
            var closable = residual - forcedOpen;
            var open = forcedOpen;
            if (closable > 0 && decision is PayoutDifferenceDecision.AcceptAsFee or PayoutDifferenceDecision.Adjust)
            {
                AddExpense(decision == PayoutDifferenceDecision.AcceptAsFee ? ChannelFeeKinds.Other : ChannelFeeKinds.Adjustment, closable);
                fee += closable;
                accepted += closable;
            }
            else
            {
                open += closable;
            }

            items.Add(new PayoutPlanItem(receivableId, external, title.Version, fee, released, open));
        }

        var noOrder = releases.Where(r => r.Match == PayoutMatch.NoOrder && r.Kind != PayoutReleaseKinds.Withdrawal).ToList();
        var absorb = 0m;
        var closeAbsorbed = false;
        if (noOrder.Count > 0)
        {
            if (noOrder.FirstOrDefault(r => r.NetAmount > 0) is { } inflow)
            {
                blocks.Add(new PayoutBlock("payout_no_order_inflow",
                    $"Entrada sem pedido de {Money(inflow.NetAmount)}: confira no canal ou lance pelo Financeiro.", "Ver as movimentações sem pedido"));
            }

            absorb = -noOrder.Where(r => r.NetAmount < 0).Sum(r => r.NetAmount);
            switch (decisions.NoOrder)
            {
                case PayoutNoOrderDecision.Adjust:
                    foreach (var release in noOrder.Where(r => r.NetAmount < 0))
                    {
                        AddExpense(release.Kind == PayoutReleaseKinds.Fee && release.FeeKind is not null ? release.FeeKind : ChannelFeeKinds.Adjustment, -release.NetAmount);
                    }

                    closeAbsorbed = true;
                    break;
                case PayoutNoOrderDecision.LeaveOut:
                    break;
                default:
                    blocks.Add(new PayoutBlock("payout_no_order_decision", "Escolha o que fazer com as movimentações sem pedido.", "Decidir as movimentações sem pedido"));
                    break;
            }
        }

        var cash = items.Sum(i => i.Cash) + linkedCash;
        if (lineAmount is not { } line)
        {
            blocks.Add(new PayoutBlock("payout_no_statement_line",
                "Nenhuma linha do extrato da conta Onde o dinheiro cai com o valor do repasse. Importe o extrato e abra o repasse de novo.", "Ver a conciliação"));
        }
        else if (cash - line != absorb)
        {
            blocks.Add(new PayoutBlock("payout_line_mismatch",
                $"A linha do extrato ({Money(line)}) não fecha com o repasse ({Money(cash - absorb)}). Confira no canal.", "Ver a conciliação"));
        }
        else if (absorb > 0)
        {
            // O que o canal descontou sem pedido saiu do dinheiro dos pedidos: tira dos últimos títulos (os maiores primeiro), fechando (ajuste) ou deixando em aberto.
            var left = absorb;
            for (var i = items.Count - 1; i >= 0 && left > 0; i--)
            {
                var item = items[i];
                var take = Math.Min(item.Cash, left);
                left -= take;
                items[i] = closeAbsorbed
                    ? item with { Cash = item.Cash - take, ExpectedFee = item.ExpectedFee + take }
                    : item with { Cash = item.Cash - take, LeftOpen = item.LeftOpen + take };
            }

            if (left > 0)
            {
                blocks.Add(new PayoutBlock("payout_line_mismatch", "O que o canal descontou sem pedido passa do dinheiro dos pedidos deste repasse. Confira no canal.", "Ver a conciliação"));
            }

            cash -= absorb;
        }

        foreach (var kind in expenses.Where(e => e.Value > 0 && !mappedFeeKinds.Contains(e.Key)).Select(e => e.Key))
        {
            var label = ChannelFeeKinds.Label(kind);
            blocks.Add(new PayoutBlock("payout_fee_account_missing", $"Escolha a conta para lançar {label}.", $"Escolha a conta para lançar {label}"));
        }

        if (differences.Sum(d => d.Difference) != 0 && string.IsNullOrWhiteSpace(decisions.Justification))
        {
            blocks.Add(new PayoutBlock("payout_justification_required", "Escreva a justificativa da diferença.", "Decidir a diferença"));
        }

        var ordered = expenses.Where(e => e.Value != 0).OrderBy(e => IndexOf(e.Key)).Select(e => (e.Key, e.Value)).ToList();
        if (ordered.Any(e => e.Value < 0))
        {
            blocks.Add(new PayoutBlock("payout_negative_fee", "O repasse traz crédito de tarifa maior que a cobrança. Confira no canal antes de confirmar.", "Ver as tarifas"));
        }

        return new PayoutPlan(items, linked, ordered, cash, accepted, items.Sum(i => i.LeftOpen), differences, absorb, noOrder.Count, blocks);
    }

    /// <summary>A tarifa de uma liberação: a descontada na liberação do pedido, ou o valor da tarifa cobrada à parte.</summary>
    public static decimal FeeOf(PayoutRelease release)
    {
        ArgumentNullException.ThrowIfNull(release);
        return release.Kind == PayoutReleaseKinds.Fee ? -release.NetAmount : release.Kind == PayoutReleaseKinds.OrderRelease ? release.FeeAmount : 0m;
    }

    private static int IndexOf(string kind)
    {
        var index = ChannelFeeKinds.All.ToList().IndexOf(kind);
        return index < 0 ? int.MaxValue : index;
    }

    private static string Money(decimal value) => value.ToString("C", CultureInfo.GetCultureInfo("pt-BR"));
}
