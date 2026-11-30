using System.Text.Json.Serialization;
using BemAqui.SharedKernel;

namespace BemAqui.Pricing.Domain;

/// <summary>Por que o preço do item entrou em "Preços a revisar" (PRC-05 CA 7), do mais grave para o menos grave.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<PriceReviewReason>))]
public enum PriceReviewReason
{
    BelowMinimum,
    BelowTarget,
    SuggestedChanged,
}

/// <summary>Situação da revisão: aberta, aplicada (o sugerido foi para a tabela), mantida (decisão de não mudar) ou resolvida sozinha.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<PriceReviewStatus>))]
public enum PriceReviewStatus
{
    Open,
    Applied,
    Kept,
    Resolved,
}

/// <summary>
/// "Preço a revisar" (<c>pricing.price_reviews</c>, PRC-05): uma aberta por item do Estoque (só o id, ADR 0006), com o que o recálculo viu (preço da
/// tabela padrão, sugerido anterior e novo, mínimo, custo de referência) e, depois da decisão, quem e quando. Nunca muda preço sozinha.
/// </summary>
[DocumentName("Preço a revisar")]
public sealed class PriceReview : Entity, IAuditable, IConcurrencyVersioned
{
    public Guid ItemId { get; init; }

    public PriceReviewReason Reason { get; set; }

    public PriceReviewStatus Status { get; set; } = PriceReviewStatus.Open;

    /// <summary>Preço na tabela padrão quando o recálculo viu (nulo = sem produto ou sem preço).</summary>
    public decimal? ListPrice { get; set; }

    public decimal? PreviousSuggestedPrice { get; set; }

    public decimal? SuggestedPrice { get; set; }

    public decimal? MinimumPrice { get; set; }

    public decimal? ReferenceCost { get; set; }

    /// <summary>Despesas "por dentro" efetivas (impostos + comissão + despesas), para a margem de qualquer preço.</summary>
    public decimal VariablePct { get; set; }

    /// <summary>Preço gravado na tabela ao aplicar.</summary>
    public decimal? AppliedPrice { get; set; }

    public DateTimeOffset OpenedAt { get; init; }

    public DateTimeOffset UpdatedAt { get; set; }

    public DateTimeOffset? DecidedAt { get; set; }

    public Guid? DecidedBy { get; set; }

    public uint Version { get; set; }
}

/// <summary>Item na fila de recálculo (<c>pricing.price_recalc_queue</c>): uma linha por item; o job apaga quando recalcula.</summary>
public sealed class PriceRecalcRequest
{
    public Guid ItemId { get; init; }

    public DateTimeOffset RequestedAt { get; init; }
}

/// <summary>
/// Até quando já há um job de recálculo agendado no tenant (<c>pricing.price_recalc_schedule</c>, uma linha): os gatilhos que chegam antes
/// disso vão no mesmo job; depois, outro é agendado.
/// </summary>
public sealed class PriceRecalcSchedule
{
    public const int SingletonId = 1;

    public int Id { get; init; } = SingletonId;

    public DateTimeOffset ScheduledFor { get; set; }
}

/// <summary>O que o recálculo viu de um item (PRC-05), para as regras decidirem a revisão.</summary>
public sealed record PriceReviewInput(
    decimal? ListPrice, decimal? PreviousSuggestedPrice, decimal? SuggestedPrice, decimal? MinimumPrice, decimal CostAlertPct);

/// <summary>A última decisão (aplicada ou mantida) do item: o sugerido de então e o motivo.</summary>
public sealed record PriceReviewDecision(decimal? SuggestedPrice, PriceReviewReason Reason);

/// <summary>Regras de "Preços a revisar" (PRC-05 CA 7 e 8), puras.</summary>
public static class PriceReviewRules
{
    /// <summary>Lote máximo de aplicar ou manter por chamada.</summary>
    public const int MaxBatch = 500;

    public const int MaxPageSize = 200;

    /// <summary>Motivo mais grave, ou nulo quando nada pede revisão.</summary>
    public static PriceReviewReason? ReasonOf(PriceReviewInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (input.ListPrice is { } price)
        {
            if (input.MinimumPrice is { } min && price < min)
            {
                return PriceReviewReason.BelowMinimum;
            }

            if (input.SuggestedPrice is { } suggested && price < suggested)
            {
                return PriceReviewReason.BelowTarget;
            }
        }

        return ChangedBeyond(input.PreviousSuggestedPrice, input.SuggestedPrice, input.CostAlertPct) ? PriceReviewReason.SuggestedChanged : null;
    }

    /// <summary>
    /// Motivo de uma revisão já aberta (revisão de segurança M1): o "sugerido mudou" compara com o sugerido de quando a revisão abriu
    /// (<paramref name="openingSuggested"/>), não com o do recálculo anterior, para não fechar sozinha no recálculo seguinte sem mudança. Ela só
    /// resolve quando o preço da tabela alcança o sugerido (diferença dentro do limite) ou quando o sugerido volta para perto do da abertura.
    /// </summary>
    public static PriceReviewReason? ReasonOfOpen(PriceReviewInput input, decimal? openingSuggested)
    {
        ArgumentNullException.ThrowIfNull(input);
        var reason = ReasonOf(input with { PreviousSuggestedPrice = openingSuggested });
        if (reason == PriceReviewReason.SuggestedChanged && input.ListPrice is { } list && input.SuggestedPrice is { } suggested
            && !ChangedBeyond(suggested, list, input.CostAlertPct))
        {
            return null;
        }

        return reason;
    }

    /// <summary>O sugerido mudou mais que o limite (%) em relação ao anterior; sem anterior ou sem novo, não.</summary>
    public static bool ChangedBeyond(decimal? previous, decimal? current, decimal limitPct) =>
        previous is { } p && p > 0m && current is { } c && Math.Abs(c - p) / p * 100m > limitPct;

    /// <summary>
    /// Depois de aplicar ou manter (CA 8), o item só volta se o sugerido mudou além do limite em relação ao da decisão, ou se ficou abaixo do
    /// mínimo sem estar antes.
    /// </summary>
    public static bool Reopens(PriceReviewReason reason, PriceReviewDecision? last, decimal? suggested, decimal limitPct) =>
        last is null
        || ChangedBeyond(last.SuggestedPrice, suggested, limitPct)
        || (reason == PriceReviewReason.BelowMinimum && last.Reason != PriceReviewReason.BelowMinimum);
}
