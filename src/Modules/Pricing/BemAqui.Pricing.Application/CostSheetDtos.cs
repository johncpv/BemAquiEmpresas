using System.Text.Json.Serialization;
using BemAqui.Inventory.Contracts;
using BemAqui.Pricing.Contracts;
using BemAqui.Pricing.Domain;
using BemAqui.SharedKernel;

namespace BemAqui.Pricing.Application;

/// <summary>
/// Linha enviada pela tela (PRC-02 CA 4 e 5). <c>UnitCost</c>: valor nas linhas de instalação, frete, impostos e outros; no material e na mão de
/// obra, nulo = custo vivo da fonte e preenchido = custo fixado.
/// </summary>
public sealed record CostSheetLineInput(
    CostType CostType, string? Description, Guid? ItemId, Guid? WorkCenterId, Guid? PositionId, Guid? PartyId, decimal Quantity, decimal? UnitCost);

/// <summary>Ficha enviada pela tela (CA 8 e 10): linhas e exceções do item (nulo herda). <c>Version</c> é a versão lida (<c>xmin</c>); nula na 1ª gravação.</summary>
public sealed record CostSheetInput(
    IReadOnlyList<CostSheetLineInput> Lines, CostBasis? CostBasis = null, decimal? Pct = null, decimal? TaxPct = null, decimal? CommissionPct = null,
    decimal? ExpensesPct = null, decimal? MinMarginPct = null, decimal? MinPrice = null, uint? Version = null, bool UseStandardBom = false);

/// <summary>De onde veio o custo unitário da linha (CA 5 e 6).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<CostSource>))]
public enum CostSource
{
    /// <summary>Custo médio do estoque.</summary>
    AverageCost,

    /// <summary>Preço da última compra aprovada.</summary>
    LastPurchase,

    /// <summary>Base manual: só com custo fixado na linha.</summary>
    Manual,

    /// <summary>Custo de referência da ficha do componente.</summary>
    Sheet,

    /// <summary>Custo-hora do cargo.</summary>
    HourlyCost,

    /// <summary>Custo fixado à mão na linha.</summary>
    Fixed,

    /// <summary>Valor digitado (instalação, frete, impostos, outros).</summary>
    Value,

    /// <summary>Linha incompleta (sem item ou sem cargo).</summary>
    None,
}

/// <summary>
/// Linha como a tela vê: escolhas, custo fixado (com a data), custo unitário efetivo e total (nulos = "Sem custo") e a origem. <c>Self</c>: o próprio
/// item (base de custo). <c>SourceRevision</c>: revisão da ficha do componente.
/// </summary>
public sealed record CostSheetLineView(
    CostType CostType, string? Description, Guid? ItemId, string? ItemCode, string? ItemName, string? UnitCode, bool Self, Guid? WorkCenterId, string? WorkCenterName,
    Guid? PositionId, string? PositionName, Guid? PartyId, string? PartyName, decimal Quantity, decimal? FixedUnitCost, DateTimeOffset? FixedAt, decimal? UnitCost,
    decimal? Total, CostSource Source, int? SourceRevision, int? StandardBomRevision = null, bool FromKit = false);

/// <summary>Valores herdados pelo item (exceção da categoria por cima da política), com o nome da categoria quando ela tem exceção.</summary>
public sealed record CostSheetInherited(CostBasis CostBasis, decimal? Pct, decimal TaxPct, decimal CommissionPct, decimal ExpensesPct, decimal? MinMarginPct, string? CategoryRuleName);

/// <summary>
/// Ficha como a tela vê (CA 3 a 10). <c>Saved</c> falso: ficha proposta pelo tipo, nada gravado. Exceções do item (nulo herda), herdado, efetivo
/// (modo e arredondamento sempre da política), linhas e o resultado pelo motor único. <c>Id</c> leva ao histórico da ficha.
/// </summary>
public sealed record CostSheetView(
    Guid ItemId, string ItemCode, string ItemName, string UnitCode, ItemType ItemType, bool Saved, Guid? Id, int? Revision, DateTimeOffset? UpdatedAt, uint? Version,
    CostBasis? CostBasis, decimal? Pct, decimal? TaxPct, decimal? CommissionPct, decimal? ExpensesPct, decimal? MinMarginPct, decimal? MinPrice,
    CostSheetInherited Inherited, PricingPolicySnapshot Effective, IReadOnlyList<CostSheetLineView> Lines, int MissingCostLines, CostSheetResult Result,
    bool UseStandardBom = false, CostSheetStandardBom? StandardBom = null);

/// <summary>Estrutura padrão liberada vigente do item (ENG-03 CA 7), oferecida em "Usar a estrutura padrão (rev. N)"; nula sem estrutura liberada.</summary>
public sealed record CostSheetStandardBom(Guid Id, int Revision, DateTimeOffset ReleasedAt, int LineCount);

/// <summary>Item no seletor do material da ficha (sem custo: o custo vem na prévia).</summary>
public sealed record PricingItemOption(Guid Id, string Code, string Name, string UnitCode, ItemType Type);

/// <summary>Cargo ativo com o custo-hora (só para quem tem <c>pricing.view</c>).</summary>
public sealed record PricingPositionOption(Guid Id, string Name, Guid? DefaultWorkCenterId, decimal? HourlyCost);

public sealed record PricingWorkCenterOption(Guid Id, string Name);

public sealed record PricingPartyOption(Guid Id, string Name, string? Document);
