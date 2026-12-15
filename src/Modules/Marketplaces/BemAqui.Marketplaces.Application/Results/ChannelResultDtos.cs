using System.Text.Json.Serialization;

namespace BemAqui.Marketplaces.Application.Results;

/// <summary>
/// Seção <c>Marketplaces:Results</c> (MKT-00n): os parâmetros do Resultado do canal. Nenhum número de canal mora aqui: são tetos técnicos e limites de alerta.
/// </summary>
public sealed class ChannelResultOptions
{
    public const string Section = "Marketplaces:Results";

    /// <summary>Teto do período (CA 20), em dias.</summary>
    public int MaxPeriodDays { get; set; } = 92;

    /// <summary>Teto da plataforma para o "Imposto estimado sobre a venda (%)" (CA 11).</summary>
    public decimal MaxEstimatedTaxPercent { get; set; } = Domain.ChannelResultRules.DefaultMaxEstimatedTaxPercent;

    /// <summary>Alerta "N produtos vendem com sobra abaixo de X% neste canal" (CA 21): o limite X.</summary>
    public decimal AlertLeftoverPercent { get; set; } = 5m;

    /// <summary>Alerta "As tarifas do canal subiram de A% para B% da venda" (CA 21): a alta mínima, em pontos percentuais.</summary>
    public decimal AlertFeeRisePoints { get; set; } = 0.5m;
}

/// <summary>Uma tarifa por tipo neutro (CA 5): o previsto e o melhor conhecido (o do repasse quando houver, senão o previsto).</summary>
public sealed record ChannelResultFeeKind(string Kind, string Label, decimal Expected, decimal Best);

/// <summary>
/// Os números de um conjunto de pedidos (o período, uma conta). Sem <c>sales.view_cost</c>, os valores de resultado (custo, margem, tarifas, imposto, sobra e %)
/// vêm nulos e ficam fora do JSON (CA 19). <c>LeftoverBest</c>/<c>PctBest</c>/<c>FeesBest</c>: realizado quando houver, previsto quando não (<c>AllFinal</c> falso = leva o
/// chip "Previsto"). A composição (custo, tarifas, imposto, sobra e %) fecha sobre <c>ComposedRevenue</c>: só os pedidos com custo e com tarifas informadas (revisão M1
/// e M2). Fora dela: os sem custo (<c>NoCostOrders</c>, <c>NoCostRevenue</c>) e os com tarifas a confirmar (<c>FeesToConfirmOrders</c>, <c>FeesToConfirmRevenue</c>).
/// <c>Revenue</c> é a receita toda (bate com o <c>ISalesRevenue</c>).
/// </summary>
public sealed record ChannelResultTotals(
    int Orders,
    decimal Units,
    decimal Revenue,
    decimal Returns,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? Cost,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? Margin,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? FeesExpected,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? FeesBest,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? Tax,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? LeftoverExpected,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? LeftoverBest,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? PctExpected,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? PctBest,
    int? ConfirmedPercent,
    bool AllFinal,
    int NoCostOrders,
    int EstimatedTaxOrders,
    int MissingTaxOrders,
    int PayoutPendingOrders,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? ComposedRevenue = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? NoCostRevenue = null,
    int FeesToConfirmOrders = 0,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? FeesToConfirmRevenue = null);

/// <summary>Uma conta do canal no resultado: o nome do canal vem do conector; a comparação é com o período anterior de mesmo tamanho.</summary>
public sealed record ChannelResultAccountRow(Guid AccountId, string Channel, string ChannelName, string Name, ChannelResultTotals Totals, ChannelResultTotals Previous);

/// <summary>Um ponto do gráfico "Resultado por semana" (segunda-feira da semana).</summary>
public sealed record ChannelResultWeek(DateOnly WeekStart, decimal Revenue, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? LeftoverBest);

/// <summary>Alerta do topo (CA 21): o texto, a visão filtrada que ele abre (<c>products-low</c>, <c>accounts</c>, <c>orders-below-minimum</c>) e o valor que o ordena.</summary>
public sealed record ChannelResultAlert(string Code, string Text, string View, decimal Value);

/// <summary>
/// O cabeçalho da tela Resultado do canal (CA 5, 14, 15, 21 e 22): os totais do período e do anterior, a composição por tipo de tarifa, as semanas e até três alertas.
/// <c>CanSeeCost</c> falso: só pedidos, unidades e receita. <c>FinanceReleased</c> falso: "O repasse exige o Financeiro".
/// </summary>
public sealed record ChannelResultDto(
    DateOnly From, DateOnly To, Guid? AccountId, bool CanSeeCost, bool FinanceReleased, ChannelResultTotals Totals, ChannelResultTotals Previous,
    IReadOnlyList<ChannelResultFeeKind> FeesByKind, IReadOnlyList<ChannelResultWeek> Weeks, IReadOnlyList<ChannelResultAlert> Alerts, IReadOnlyList<ChannelResultAccountRow> Accounts,
    decimal AlertLeftoverPercent);

/// <summary>A visão geral (CA 14): "Este mês no {canal}: vendeu R$ X, sobrou R$ Y (Z%)", por conta, com o mês anterior para a comparação.</summary>
public sealed record ChannelResultMonthDto(DateOnly From, DateOnly To, bool CanSeeCost, bool FinanceReleased, IReadOnlyList<ChannelResultAccountRow> Accounts);

/// <summary>
/// Um pedido na visão Por pedido (CA 15). <c>Stage</c>: <c>Expected</c> ("Previsto") ou <c>Final</c> ("Realizado"); <c>FeesFinal</c>/<c>LeftoverFinal</c> só com o
/// repasse. <c>TaxState</c>: <c>Invoice</c>, <c>ExternalXml</c>, <c>Estimated</c> ou <c>Missing</c>; nulo na linha só de devolução. <c>PayoutPending</c>: "Repasse ainda não
/// conferido". <c>NoCost</c>: "Sem custo" (fora da margem). Nada do comprador.
/// </summary>
public sealed record ChannelResultOrderRow(
    Guid ChannelOrderId,
    Guid? SalesOrderId,
    Guid AccountId,
    string Number,
    DateOnly Date,
    decimal Revenue,
    decimal Units,
    decimal Returns,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? Cost,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? Margin,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? FeesExpected,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? FeesFinal,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? Tax,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? TaxState,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? LeftoverExpected,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? LeftoverFinal,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? PctExpected,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? PctFinal,
    string Stage,
    bool NoCost,
    bool PayoutPending,
    bool FeesToConfirm,
    bool ReturnOnly,
    bool BelowMinimum,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Guid? NoCostProductId);

/// <summary>Página da visão Por pedido.</summary>
public sealed record ChannelResultOrdersPage(IReadOnlyList<ChannelResultOrderRow> Items, int Page, int PageSize, int Total, bool CanSeeCost);

/// <summary>
/// Um produto na visão Por produto (CA 15): a receita e o custo das linhas como o Vendas os devolve; tarifas, imposto e devolução do pedido rateados pela receita
/// da linha (resto dos centavos na maior). <c>NoCost</c>: alguma venda dele sem custo (a sobra deixa essas de fora).
/// </summary>
public sealed record ChannelResultProductRow(
    Guid ProductId,
    string Name,
    int Orders,
    decimal Units,
    decimal Revenue,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? Cost,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? FeesExpected,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? FeesBest,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? Tax,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? LeftoverExpected,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? LeftoverBest,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? PctExpected,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? PctBest,
    bool NoCost,
    bool AllFinal);

/// <summary>Página da visão Por produto.</summary>
public sealed record ChannelResultProductsPage(IReadOnlyList<ChannelResultProductRow> Items, int Page, int PageSize, int Total, bool CanSeeCost);

/// <summary>
/// "Quanto sobrou" no pedido do canal (CA 5 a 13). <c>HasSale</c> falso: o pedido ainda não virou venda. Com o pedido e as tarifas por tipo (as previstas e as do
/// repasse); o percentual estimado da conta com quando e quem o informou, para a dica.
/// </summary>
public sealed record ChannelOrderResultDto(
    Guid ChannelOrderId,
    Guid AccountId,
    bool HasSale,
    bool CanSeeCost,
    bool FinanceReleased,
    ChannelResultOrderRow? Row,
    IReadOnlyList<ChannelResultFeeKind> FeesByKind,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? EstimatedTaxPercent,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateTimeOffset? EstimatedTaxPercentAt,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? EstimatedTaxPercentBy);

/// <summary>"Imposto estimado sobre a venda (%)" da conta (CA 11): o valor, quando e quem informou, o teto e se a pessoa pode editar.</summary>
public sealed record ChannelEstimatedTaxDto(Guid AccountId, decimal? Percent, DateTimeOffset? At, string? By, decimal Max, bool CanEdit, uint Version);

public sealed record ChannelEstimatedTaxInput(decimal? Percent, uint Version);

/// <summary>Filtro das visões: período (padrão: o mês corrente), conta do canal e produto.</summary>
public sealed record ChannelResultFilter(DateOnly? From, DateOnly? To, Guid? AccountId, Guid? ProductId = null, string? Only = null);
