using System.Collections.Frozen;
using BemAqui.SharedKernel;

namespace BemAqui.Finance.Domain;

/// <summary>Cancelar o título à mão (MKT-00l0): permitido, recusado com código e mensagem, ou só com o documento de origem cancelado.</summary>
public enum ManualCancelRule
{
    Allowed,
    Refused,
    WhenSourceCancelled,
}

/// <summary>Regra de cancelamento à mão; <see cref="Code"/> e <see cref="Message"/> só na recusa.</summary>
public sealed record ManualCancel(ManualCancelRule Rule, string? Code = null, string? Message = null)
{
    public static readonly ManualCancel Allowed = new(ManualCancelRule.Allowed);

    public static readonly ManualCancel WhenSourceCancelled = new(ManualCancelRule.WhenSourceCancelled);
}

/// <summary>Editar o título à mão (MKT-00l0).</summary>
public enum ManualEditRule
{
    /// <summary>Descrição, conta, centro, projeto e valor mudam (o valor só sem baixa).</summary>
    Free,

    /// <summary>O valor não muda à mão: ajuste pelo contrato ou pelo aditivo (COM-04b).</summary>
    AmountByContract,

    /// <summary>Só a descrição muda à mão: valor, vencimento, conta, centro e projeto mudam pelo aplicativo (INT-08a CA 5).</summary>
    ByPartnerApp,

    /// <summary>Valor e vencimento mudam só pelo pedido do canal (MKT-00l CA 18): a recusa responde <c>receivable_from_channel</c>.</summary>
    ByChannel,
}

/// <summary>Filtro "Origem" da lista de títulos a receber: em quais valores a origem aparece e se fica fora da visão padrão (sem filtro, sem cliente e sem contrato).</summary>
public sealed record OriginListFilters(bool Sales, bool Cards, bool OutOfDefaultView)
{
    public static readonly OriginListFilters None = new(false, false, false);
}

/// <summary>Uma linha da tabela: todas as respostas fixas de uma origem de título a receber.</summary>
/// <param name="Origin">A origem.</param>
/// <param name="Collects">Entra na régua de cobrança (FIN-09).</param>
/// <param name="CountsAsOverdue">Conta no atraso, no atraso por projeto e no aviso de vencidos.</param>
/// <param name="RevenueByTitle">A receita do DRE entra pelo próprio título (as demais entram pela venda, pela competência da assinatura ou pelas partes do mapa).</param>
/// <param name="InDre">Entra no DRE e na lista de mudanças do DRE (falso só na implantação, FIN-00).</param>
/// <param name="InPunctuality">Entra na pontualidade e no faturado do cliente.</param>
/// <param name="ManualCancel">Cancelar à mão.</param>
/// <param name="ManualEdit">Editar à mão.</param>
/// <param name="ManualDueDateChange">Mudar o vencimento à mão.</param>
/// <param name="SalesWriter">O gravador de título de venda aceita (nasce e muda pelas vendas, VND-01).</param>
/// <param name="DepositSettlesMany">Vários títulos se baixam por um depósito na Conciliação (CX-03).</param>
/// <param name="ListFilters">Filtro "Origem" da lista.</param>
/// <param name="Label">Rótulo no PDF do título.</param>
/// <param name="OpeningBalance">Título de implantação: "É de implantação?" na exportação e cancelamento sem limite com a implantação aberta (FIN-00 CA 8).</param>
public sealed record ReceivableOriginTrait(
    DocumentOrigin Origin,
    bool Collects,
    bool CountsAsOverdue,
    bool RevenueByTitle,
    bool InDre,
    bool InPunctuality,
    ManualCancel ManualCancel,
    ManualEditRule ManualEdit,
    bool ManualDueDateChange,
    bool SalesWriter,
    bool DepositSettlesMany,
    OriginListFilters ListFilters,
    string Label,
    bool OpeningBalance);

/// <summary>
/// Características por origem de título a receber (MKT-00l0): uma linha por valor de <see cref="DocumentOrigin"/>, sem padrão. Origem sem linha é erro de teste
/// (o teste exaustivo reprova), nunca "falso para tudo". As consultas EF usam as listas de <see cref="OriginsWhere"/>, que viram <c>IN</c> no banco.
/// Só o Financeiro lê: não é contrato.
/// </summary>
public static class ReceivableOriginTraits
{
    /// <summary>Tamanho da coluna <c>origin</c> de <c>receivables</c> e <c>payables</c> (MKT-00l0 CA 8): todo nome do enum cabe.</summary>
    public const int OriginColumnLength = 32;

    public const string FromSalesCode = "receivable_from_sales";

    public const string FromSalesOrderCode = "receivable_from_sales_order";

    /// <summary>MKT-00l CA 18: o título contra o canal muda pelo pedido do canal (cancelar, valor e vencimento).</summary>
    public const string FromChannelCode = "receivable_from_channel";

    public const string FromChannelMessage = "Este título vem de um pedido do canal: ele muda pelo pedido.";

    private static readonly ManualCancel FromChannel = new(ManualCancelRule.Refused, FromChannelCode, FromChannelMessage);

    private static readonly OriginListFilters SalesOutOfDefaultView = new(Sales: true, Cards: false, OutOfDefaultView: true);

    private static readonly ManualCancel FromSales = new(ManualCancelRule.Refused, FromSalesCode, "Este recebível vem das vendas: para tirá-lo, cancele a venda.");

    private static readonly ManualCancel FromSalesOrder = new(ManualCancelRule.Refused, FromSalesOrderCode, "Este título é a cobrança de um pedido de venda: cancele pelo pedido.");

    private static readonly OriginListFilters SalesOnly = new(Sales: true, Cards: false, OutOfDefaultView: false);

    private static readonly OriginListFilters CardsList = new(Sales: true, Cards: true, OutOfDefaultView: true);

    /// <summary>A tabela. Colunas: régua, atraso, receita pelo título, DRE, pontualidade, cancelar, editar, vencimento, gravador de venda, depósito, filtro, rótulo, implantação.</summary>
    public static IReadOnlyList<ReceivableOriginTrait> All { get; } =
    [
        new(DocumentOrigin.Manual, true, true, true, true, true, ManualCancel.Allowed, ManualEditRule.Free, true, false, false, OriginListFilters.None, "Manual", false),
        new(DocumentOrigin.Opening, false, true, false, false, false, ManualCancel.Allowed, ManualEditRule.Free, true, false, false, OriginListFilters.None, "Implantação", true),
        new(DocumentOrigin.Contract, true, true, true, true, true, ManualCancel.WhenSourceCancelled, ManualEditRule.AmountByContract, true, false, false, OriginListFilters.None, "Contrato", false),
        new(DocumentOrigin.Recurring, false, true, true, true, true, ManualCancel.Allowed, ManualEditRule.Free, true, false, false, OriginListFilters.None, "Recorrente", false),
        new(DocumentOrigin.Installer, false, true, true, true, true, ManualCancel.Allowed, ManualEditRule.Free, true, false, false, OriginListFilters.None, "Instalação", false),
        new(DocumentOrigin.Purchase, false, true, true, true, true, ManualCancel.Allowed, ManualEditRule.Free, true, false, false, OriginListFilters.None, "Pedido de compra", false),
        new(DocumentOrigin.Payroll, false, true, true, true, true, ManualCancel.Allowed, ManualEditRule.Free, true, false, false, OriginListFilters.None, "Folha", false),
        new(DocumentOrigin.Maintenance, false, true, true, true, true, ManualCancel.Allowed, ManualEditRule.Free, true, false, false, OriginListFilters.None, "Manutenção", false),
        new(DocumentOrigin.GoodsReceipt, false, true, true, true, true, ManualCancel.Allowed, ManualEditRule.Free, true, false, false, OriginListFilters.None, "Recebimento de compra", false),
        new(DocumentOrigin.PayrollForecast, false, true, true, true, true, ManualCancel.Allowed, ManualEditRule.Free, true, false, false, OriginListFilters.None, "Folha prevista", false),
        new(DocumentOrigin.IncomingInvoice, false, true, true, true, true, ManualCancel.Allowed, ManualEditRule.Free, true, false, false, OriginListFilters.None, "Nota de entrada", false),
        // VND-01: o recebível de venda entra pela venda (ISalesRevenue), não pelo título. O rótulo em inglês do PDF é o de antes (Pontos em aberto da MKT-00l0).
        new(DocumentOrigin.Sale, false, true, false, true, true, FromSales, ManualEditRule.Free, true, true, false, SalesOnly, "Sale", false),
        // CX-03: o título contra a adquirente fica fora do atraso e da visão padrão e se baixa pelo depósito.
        new(DocumentOrigin.CardSettlement, false, false, false, true, true, FromSales, ManualEditRule.Free, true, true, true, CardsList, "CardSettlement", false),
        // VND-02a: o pedido é cancelado pelo pedido; a receita entra pela venda que o pedido pago vira.
        new(DocumentOrigin.SalesOrder, false, true, false, true, true, FromSalesOrder, ManualEditRule.Free, true, false, false, SalesOnly, "SalesOrder", false),
        // REC-01b: a mensalidade entra no DRE no mês da competência (SubscriptionTitlesAsync).
        new(DocumentOrigin.Subscription, true, true, false, true, true, ManualCancel.Allowed, ManualEditRule.Free, true, false, false, OriginListFilters.None, "Assinatura", false),
        // INT-08a: a receita entra pelas partes do mapa; valor e vencimento mudam só pelo aplicativo.
        new(DocumentOrigin.PartnerApp, true, true, false, true, true, ManualCancel.Allowed, ManualEditRule.ByPartnerApp, false, false, false, OriginListFilters.None, "Aplicativo", false),
        // MKT-00l CA 15: o canal não é cliente inadimplente (fora da régua, do atraso, do aviso de vencidos e da pontualidade); a receita entra pela venda (A-9),
        // não pelo título; muda só pelo pedido do canal; aparece em "Vendas" e fica fora da visão padrão de clientes.
        new(DocumentOrigin.MarketplaceOrder, false, false, false, false, false, FromChannel, ManualEditRule.ByChannel, false, false, false, SalesOutOfDefaultView, "Pedido do canal", false),
    ];

    private static readonly FrozenDictionary<DocumentOrigin, ReceivableOriginTrait> ByOrigin = All.ToFrozenDictionary(t => t.Origin);

    /// <summary>A linha da origem. Sem linha é falha de programação (o teste exaustivo pega antes).</summary>
    public static ReceivableOriginTrait For(DocumentOrigin origin) =>
        ByOrigin.TryGetValue(origin, out var trait) ? trait : throw new InvalidOperationException(MissingMessage(origin.ToString()));

    /// <summary>Origens que atendem à característica, para as consultas EF (<c>lista.Contains(r.Origin)</c> vira <c>IN</c>).</summary>
    public static DocumentOrigin[] OriginsWhere(Func<ReceivableOriginTrait, bool> predicate) => All.Where(predicate).Select(t => t.Origin).ToArray();

    /// <summary>
    /// Origens que entram nos vencidos da Agenda, no "maior vencido" do resumo de recebíveis e na inadimplência do terceiro (MKT-00l, revisão M2): as que contam
    /// como atraso, mais as baixadas por depósito (o título contra a adquirente continua como antes nesses três lugares). Fica fora o título contra o canal.
    /// </summary>
    public static DocumentOrigin[] OverdueInSummaries { get; } = OriginsWhere(t => t.CountsAsOverdue || t.DepositSettlesMany);

    /// <summary>Os nomes de origem sem linha na tabela, com a mensagem do teste exaustivo (CA 7).</summary>
    public static IReadOnlyList<string> Gaps(IEnumerable<string> originNames)
    {
        ArgumentNullException.ThrowIfNull(originNames);
        var known = All.Select(t => t.Origin.ToString()).ToHashSet(StringComparer.Ordinal);
        return originNames.Where(n => !known.Contains(n)).Select(MissingMessage).ToList();
    }

    private static string MissingMessage(string origin) => $"A origem {origin} não tem características: preencha a linha em `ReceivableOriginTraits`";
}
