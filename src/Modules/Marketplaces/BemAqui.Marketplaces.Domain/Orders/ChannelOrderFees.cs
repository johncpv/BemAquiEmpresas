using System.Globalization;
using System.Text.RegularExpressions;
using BemAqui.SharedKernel;

namespace BemAqui.Marketplaces.Domain;

/// <summary>
/// Tipos neutros das tarifas do canal (MKT-00l, glossário): texto conferido aqui, sem <c>CHECK</c> fechado no banco (A-10). Nenhum nome de canal. <b>A comissão é
/// uma das tarifas</b>, não uma parcela à parte. Tipo que o conector não conhece entra como <see cref="Other"/> (CA 5), nunca descartado nem somado a outro tipo.
/// </summary>
public static class ChannelFeeKinds
{
    public const int KindMax = 24;

    public const string Commission = "Commission";
    public const string FixedFee = "FixedFee";
    public const string SellerShipping = "SellerShipping";
    public const string Advance = "Advance";
    public const string WithheldTax = "WithheldTax";
    public const string Refund = "Refund";
    public const string Adjustment = "Adjustment";
    public const string Other = "Other";

    /// <summary>Na ordem da tela ("Onde lançar cada tarifa" e a tabela do pedido).</summary>
    public static readonly IReadOnlyList<string> All = [Commission, FixedFee, SellerShipping, Advance, WithheldTax, Refund, Adjustment, Other];

    public static bool IsKnown(string? kind) => kind is not null && All.Contains(kind, StringComparer.Ordinal);

    /// <summary>Rótulo da tela (vocabulário da revisão §6: "tarifas do canal", nunca "taxas").</summary>
    public static string Label(string kind) => kind switch
    {
        Commission => "Comissão",
        FixedFee => "Tarifa fixa",
        SellerShipping => "Frete do vendedor",
        Advance => "Antecipação",
        WithheldTax => "Impostos retidos",
        Refund => "Estornos",
        Adjustment => "Ajustes",
        _ => "Outras tarifas",
    };
}

/// <summary>Cobrança (o canal desconta) ou crédito (o canal devolve). O valor é sempre positivo; o sentido diz se soma ou subtrai.</summary>
public enum ChannelFeeDirection
{
    Charge,
    Credit,
}

/// <summary>Esperada (o canal diz no pedido e no envio que vai descontar; regravada a cada reconsulta) ou final (a do repasse, MKT-00m1).</summary>
public enum ChannelFeeStage
{
    Expected,
    Final,
}

/// <summary>De onde a tarifa veio: o pedido, o envio, o relatório de repasse (MKT-00m1) ou digitada (fora desta história).</summary>
public enum ChannelFeeSource
{
    OrderResource,
    ShipmentResource,
    PayoutReport,
    Manual,
}

/// <summary>Situação das tarifas do pedido: ainda não lidas, informadas pelo canal, ou "Tarifas a confirmar" (canal fora do ar, sem tarifas ou valores recusados).</summary>
public enum ChannelOrderFeesState
{
    NotInformed,
    Informed,
    ToConfirm,
}

/// <summary>
/// Tarifa do pedido do canal (<c>marketplaces.channel_order_fees</c>, modelo §2.4). Única por (pedido, tipo, etapa, referência externa), com nulos iguais. As
/// <c>Expected</c> são regravadas a cada reconsulta (CA 4); as <c>Final</c> só entram pelo repasse e nunca são tocadas aqui.
/// </summary>
public sealed class ChannelOrderFee : Entity
{
    public const string UniqueIndex = "ux_channel_order_fees_kind";
    public const int ExternalRefMax = 80;

    public Guid ChannelOrderId { get; private set; }

    public string Kind { get; private set; } = string.Empty;

    public decimal Amount { get; private set; }

    public ChannelFeeDirection Direction { get; private set; }

    public ChannelFeeStage Stage { get; private set; }

    public ChannelFeeSource Source { get; private set; }

    public string? ExternalRef { get; private set; }

    public DateTimeOffset NotedAt { get; private set; }

    public decimal SignedAmount => Direction == ChannelFeeDirection.Credit ? -Amount : Amount;

    public static ChannelOrderFee Expected(Guid orderId, ChannelFeeLine line, DateTimeOffset at)
    {
        ArgumentNullException.ThrowIfNull(line);
        return new ChannelOrderFee
        {
            ChannelOrderId = orderId, Kind = line.Kind, Amount = line.Amount, Direction = line.Direction, Stage = ChannelFeeStage.Expected, Source = line.Source,
            ExternalRef = line.ExternalRef, NotedAt = at,
        };
    }

    /// <summary>Tarifa final, do relatório de repasse (MKT-00m1). A reconsulta das esperadas nunca a toca (CA 4).</summary>
    public static ChannelOrderFee Final(Guid orderId, ChannelFeeLine line, DateTimeOffset at)
    {
        ArgumentNullException.ThrowIfNull(line);
        return new ChannelOrderFee
        {
            ChannelOrderId = orderId, Kind = line.Kind, Amount = line.Amount, Direction = line.Direction, Stage = ChannelFeeStage.Final, Source = ChannelFeeSource.PayoutReport,
            ExternalRef = line.ExternalRef, NotedAt = at,
        };
    }
}

/// <summary>Tarifa crua, como o conector a devolveu (entrada não confiável).</summary>
public sealed record ChannelFeeRaw(string? Kind, decimal Amount, ChannelFeeDirection Direction, ChannelFeeSource Source, string? ExternalRef);

/// <summary>
/// Tarifas cruas de um pedido: moeda, o total do pedido segundo o canal (para conferir com o pedido de venda), as tarifas e as datas previstas de repasse e de
/// entrega que o canal informa (podem faltar).
/// </summary>
public sealed record ChannelFeesRaw(string? Currency, decimal? OrderTotal, IReadOnlyList<ChannelFeeRaw>? Fees, DateOnly? ExpectedPayoutDate, DateOnly? ExpectedDeliveryDate);

/// <summary>Tarifa saneada: tipo neutro, valor positivo em centavos, sentido, origem e referência externa limpa.</summary>
public sealed record ChannelFeeLine(string Kind, decimal Amount, ChannelFeeDirection Direction, ChannelFeeSource Source, string? ExternalRef)
{
    public decimal SignedAmount => Direction == ChannelFeeDirection.Credit ? -Amount : Amount;
}

/// <summary>As tarifas saneadas e as datas do canal; <see cref="UnknownKinds"/> são os tipos que viraram <c>Other</c> (vão para a Saúde, CA 5).</summary>
public sealed record ChannelFeesSnapshot(IReadOnlyList<ChannelFeeLine> Lines, IReadOnlyList<string> UnknownKinds, DateOnly? ExpectedPayoutDate, DateOnly? ExpectedDeliveryDate)
{
    /// <summary>Cobranças menos créditos, <b>com a comissão dentro</b> (CA 3).</summary>
    public decimal Total => Lines.Sum(l => l.SignedAmount);
}

/// <summary>Por que as tarifas foram recusadas (código e texto seguro, sem nada do canal). Vai para a Saúde da integração.</summary>
public sealed record ChannelFeesRejection(string Code, string Message);

/// <summary>
/// Saneamento das tarifas lidas no canal (MKT-00l CA 5 e 7, S-11): os valores do canal não são confiáveis. Moeda diferente de BRL, valor negativo, fora dos centavos
/// ou acima do teto, origem que o conector não pode informar, referência fora do formato, tarifa repetida, mais de <see cref="MaxFees"/> linhas, total negativo,
/// tarifa igual ou maior que o bruto e total do canal diferente do total do pedido de venda recusam <b>todas</b> as tarifas (nada é gravado pela metade).
/// </summary>
public static partial class ChannelFeesInput
{
    public const int MaxFees = 50;
    public const string Currency = "BRL";
    private const string UnknownRefPrefix = "tipo-";

    [GeneratedRegex("^[A-Za-z0-9_.:-]{1,80}$")]
    private static partial Regex RefPattern();

    [GeneratedRegex("[^A-Za-z0-9_-]")]
    private static partial Regex NotKindChar();

    /// <param name="raw">O que o conector devolveu.</param>
    /// <param name="gross">O bruto do pedido de venda (lido pelo contrato do Vendas); nulo quando o pedido ainda não é pedido de venda.</param>
    public static (ChannelFeesSnapshot? Snapshot, ChannelFeesRejection? Rejection) Sanitize(ChannelFeesRaw raw, decimal? gross)
    {
        ArgumentNullException.ThrowIfNull(raw);
        if (!string.Equals(raw.Currency, Currency, StringComparison.Ordinal))
        {
            return Reject("fees_currency", "O canal informou as tarifas em outra moeda.");
        }

        if (raw.Fees is null || raw.Fees.Count > MaxFees || raw.Fees.Any(f => f is null))
        {
            return Reject("fees_invalid", "O canal devolveu uma lista de tarifas fora do esperado.");
        }

        var lines = new List<ChannelFeeLine>(raw.Fees.Count);
        var unknown = new List<string>();
        foreach (var fee in raw.Fees)
        {
            if (fee.Amount < 0)
            {
                return Reject("fees_negative", "O canal informou uma tarifa com valor negativo.");
            }

            if (fee.Amount > ChannelOrderInput.MaxAmount || decimal.Round(fee.Amount, 2) != fee.Amount)
            {
                return Reject("fees_amount_invalid", "O canal informou uma tarifa com valor fora do esperado.");
            }

            if (fee.Source is not (ChannelFeeSource.OrderResource or ChannelFeeSource.ShipmentResource))
            {
                return Reject("fees_source_invalid", "O canal informou uma tarifa de origem fora do esperado.");
            }

            if (fee.ExternalRef is not null && !RefPattern().IsMatch(fee.ExternalRef))
            {
                return Reject("fees_ref_invalid", "O canal informou uma tarifa com referência fora do formato.");
            }

            var kind = fee.Kind;
            var reference = fee.ExternalRef;
            if (!ChannelFeeKinds.IsKnown(kind))
            {
                // CA 5: o tipo desconhecido vira "Outras tarifas", com o código do canal na referência.
                var code = NotKindChar().Replace(kind ?? string.Empty, string.Empty);
                code = code.Length == 0 ? "sem-tipo" : code.Length > 40 ? code[..40] : code;
                unknown.Add(code);
                kind = ChannelFeeKinds.Other;
                // Revisão B9: a referência sempre leva o código do tipo (com a do canal depois), para dois tipos desconhecidos com a mesma referência não colidirem.
                reference = UnknownRefPrefix + code + (reference is null ? string.Empty : ":" + reference);
                reference = reference.Length > ChannelOrderFee.ExternalRefMax ? reference[..ChannelOrderFee.ExternalRefMax] : reference;
            }

            lines.Add(new ChannelFeeLine(kind!, fee.Amount, fee.Direction, fee.Source, reference));
        }

        if (lines.GroupBy(l => (l.Kind, l.ExternalRef)).Any(g => g.Count() > 1))
        {
            return Reject("fees_duplicated", "O canal informou a mesma tarifa duas vezes.");
        }

        var snapshot = new ChannelFeesSnapshot(lines, unknown.Distinct(StringComparer.Ordinal).ToList(), raw.ExpectedPayoutDate, raw.ExpectedDeliveryDate);
        if (snapshot.Total < 0)
        {
            return Reject("fees_negative_total", "Os créditos do canal passam das cobranças.");
        }

        if (gross is { } value)
        {
            if (raw.OrderTotal is not { } channelTotal || channelTotal != value)
            {
                return Reject("fees_total_differs", "O total do pedido no canal é diferente do total do pedido de venda.");
            }

            if (snapshot.Total >= value)
            {
                return Reject("fees_above_gross", "As tarifas do canal passam do valor do pedido.");
            }
        }

        return (snapshot, null);
    }

    private static (ChannelFeesSnapshot?, ChannelFeesRejection?) Reject(string code, string message) => (null, new ChannelFeesRejection(code, message));
}

/// <summary>
/// Data prevista do repasse (MKT-00l CA 9): a que o canal informa; sem ela, a entrega prevista mais o prazo do parâmetro da conta do canal ("Dias para o repasse
/// depois da entrega"); sem nenhum dos dois, a data do pagamento, com o selo "Data do repasse a confirmar". Nenhum prazo é constante do código. Data do canal antes
/// do pagamento ou mais de <see cref="MaxDaysAhead"/> dias à frente é descartada (entrada não confiável).
/// </summary>
public static class ChannelPayoutDate
{
    public const int MaxDaysAhead = 400;

    public static (DateOnly Date, bool ToConfirm) Choose(DateOnly? payout, DateOnly? delivery, int? daysAfterDelivery, DateOnly paidOn)
    {
        if (payout is { } informed && Plausible(informed, paidOn))
        {
            return (informed, false);
        }

        if (delivery is { } delivered && daysAfterDelivery is { } days && days >= 0 && Plausible(delivered.AddDays(days), paidOn))
        {
            return (delivered.AddDays(days), false);
        }

        return (paidOn, true);
    }

    private static bool Plausible(DateOnly date, DateOnly paidOn) => date >= paidOn && date.DayNumber - paidOn.DayNumber <= MaxDaysAhead;
}

/// <summary>Textos das tarifas e do título contra o canal (os mesmos da tela e da Saúde).</summary>
public static class ChannelFeeMessages
{
    public static string Rejected(string number, string reason) => "Tarifas do pedido " + number + " recusadas: " + reason;

    public static string UnknownKinds(string number, IEnumerable<string> kinds) =>
        "Tarifa de tipo desconhecido no pedido " + number + " (" + string.Join(", ", kinds) + "): lançada como Outras tarifas.";

    public static string ReceivableFailed(string number, string reason) => "Não foi possível gravar o título do pedido " + number + ": " + reason;

    public static string ChangedAfterSettlement(decimal recorded, decimal expected) =>
        string.Create(CultureInfo.GetCultureInfo("pt-BR"), $"Tarifa esperada mudou depois da baixa: o título tem {recorded:C} e o canal informa {expected:C}.");
}
