using BemAqui.SharedKernel;

namespace BemAqui.Marketplaces.Domain;

/// <summary>Origem do imposto copiado no pedido (MKT-00n): a nota emitida pelo sistema, o XML da nota enviada pelo lojista (MKT-00p) ou estimado (reservado).</summary>
public enum ChannelTaxSource
{
    Invoice,
    ExternalXml,
    Estimated,
}

/// <summary>
/// Os estados do imposto do pedido (MKT-00n, U-5): da nota do sistema, da nota enviada pelo lojista, "Imposto estimado" (percentual da conta) ou "Sem imposto: falta
/// a nota". Nenhum é zero calado.
/// </summary>
public enum ChannelTaxState
{
    Invoice,
    ExternalXml,
    Estimated,
    Missing,
}

/// <summary>
/// As contas do Resultado do canal (MKT-00n CA 5, 11, 12 e 15). <b>Não calcula margem de venda</b> (A-8): recebe a margem que o Vendas devolve e só subtrai as
/// tarifas do canal (a comissão é uma delas) e o imposto. Margem nula (venda sem custo) deixa a sobra nula: nunca margem como se o custo fosse zero. Dinheiro em
/// centavos; percentual com 1 casa, nulo quando a receita é zero (a mesma regra da margem de projeto do Painel).
/// </summary>
public static class ChannelResultRules
{
    /// <summary>Teto da plataforma para o percentual do imposto estimado (padrão; a opção <c>Marketplaces:Results:MaxEstimatedTaxPercent</c> muda).</summary>
    public const decimal DefaultMaxEstimatedTaxPercent = 40m;

    /// <summary>Sobra = margem da venda − tarifas do canal − imposto (sem imposto: falta a nota, o imposto não entra). Margem nula: nula.</summary>
    public static decimal? Leftover(decimal? margin, decimal fees, decimal? tax) => margin is { } m ? m - fees - (tax ?? 0m) : null;

    /// <summary>Sobra ÷ receita, em %, com 1 casa; nula sem sobra ou com receita zero ou negativa ("—" na tela; revisão B1).</summary>
    public static decimal? Percent(decimal? leftover, decimal revenue) =>
        leftover is { } l && revenue > 0m ? Math.Round(l / revenue * 100m, 1, MidpointRounding.AwayFromZero) : null;

    /// <summary>
    /// Tributos da nota que não entram no imposto do pedido (revisão B5): o IPI e o ICMS-ST são cobrados por fora do preço (o comprador paga e a empresa repassa),
    /// então não saem da sobra. Premissa a confirmar com a contadora (registrada na story).
    /// </summary>
    public static readonly IReadOnlySet<string> TaxesOutsideThePrice = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "IPI", "ICMS_ST" };

    /// <summary>
    /// O imposto da nota para o pedido (CA 13): a soma dos tributos, sem o IPI e o ICMS-ST (B5). Nota sem tributo (a informada por fora sem itens, revisão A1): nulo,
    /// e o pedido continua no imposto estimado ou em "Sem imposto: falta a nota" (nunca zero calado).
    /// </summary>
    public static decimal? InvoiceTax(IReadOnlyCollection<(string Tax, decimal Amount)> taxes)
    {
        ArgumentNullException.ThrowIfNull(taxes);
        return taxes.Count == 0 ? null : taxes.Where(t => !TaxesOutsideThePrice.Contains(t.Tax)).Sum(t => t.Amount);
    }

    /// <summary>Imposto estimado = receita do pedido × percentual da conta, em centavos.</summary>
    public static decimal EstimatedTax(decimal revenue, decimal percent) => Math.Round(revenue * percent / 100m, 2, MidpointRounding.AwayFromZero);

    /// <summary>O imposto do pedido e o estado: a nota copiada vale; sem ela, o estimado pelo percentual da conta; sem os dois, "Sem imposto: falta a nota" (nulo).</summary>
    public static (decimal? Tax, ChannelTaxState State) Tax(decimal revenue, decimal? invoiceTax, ChannelTaxSource? source, decimal? estimatedPercent)
    {
        if (invoiceTax is { } fromInvoice && source is ChannelTaxSource.Invoice or ChannelTaxSource.ExternalXml)
        {
            return (fromInvoice, source == ChannelTaxSource.ExternalXml ? ChannelTaxState.ExternalXml : ChannelTaxState.Invoice);
        }

        return estimatedPercent is { } percent ? (EstimatedTax(revenue, percent), ChannelTaxState.Estimated) : (null, ChannelTaxState.Missing);
    }

    /// <summary>Total das tarifas de uma etapa: cobranças menos créditos, com a comissão dentro. Nulo quando a etapa não tem tarifa (o final, antes do repasse).</summary>
    public static decimal? Fees(IEnumerable<ChannelOrderFee> fees, ChannelFeeStage stage)
    {
        ArgumentNullException.ThrowIfNull(fees);
        var list = fees.Where(f => f.Stage == stage).ToList();
        return list.Count == 0 ? null : list.Sum(f => f.SignedAmount);
    }

    /// <summary>Quanto da receita já foi confirmado pelo repasse, em % inteiro ("62% já confirmado pelo repasse"); nulo sem receita.</summary>
    public static int? ConfirmedPercent(decimal confirmedRevenue, decimal revenue) =>
        revenue > 0m ? (int)Math.Round(Math.Clamp(confirmedRevenue / revenue, 0m, 1m) * 100m, 0, MidpointRounding.AwayFromZero) : null;

    /// <summary>
    /// Rateio de um valor do pedido (tarifa, imposto, devolução) entre os produtos pela receita de cada linha, com o resto dos centavos na maior linha (CA 15). A soma
    /// dos produtos é igual à do pedido.
    /// </summary>
    public static decimal[] SplitByLine(decimal amount, IReadOnlyList<decimal> lineRevenues) => MoneySplit.ByWeight(amount, lineRevenues);
}
