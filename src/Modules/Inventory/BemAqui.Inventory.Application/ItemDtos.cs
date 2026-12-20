using System.Text.Json.Serialization;
using BemAqui.Inventory.Contracts;

namespace BemAqui.Inventory.Application;

public sealed record UnitInput(string Code, string Name);

public sealed record UnitDetail(Guid Id, string Code, string Name, bool IsActive, string? SeedKey, int ItemCount);

public sealed record CategoryInput(string Name, Guid? ParentId);

/// <summary>Categoria plana; a tela monta a árvore pelo <c>ParentId</c> (CA 3).</summary>
public sealed record CategoryDetail(Guid Id, string Name, Guid? ParentId, bool IsActive, int ItemCount, int ChildCount, string? ImportSource = null);

public sealed record WarrantyDefaultDetail(Guid Id, ItemType ItemType, int? Months);

public sealed record WarrantyDefaultInput(int? Months);

/// <summary>
/// Criação e edição do item (CA 6 a 12). Custo médio não entra (CA 13): membro desconhecido no corpo responde 400.
/// No Serviço, estoque mínimo, lote e série são ignorados (CA 9).
/// </summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ItemInput(
    ItemType Type,
    string Code,
    string Name,
    Guid UnitId,
    Guid? CategoryId,
    string? Ncm,
    string? Cest,
    int Origin,
    decimal MinStock,
    bool TracksLot,
    bool TracksSerial,
    int? WarrantyMonths,
    SupplyMode? SupplyMode = null);

public sealed record ItemDetail(
    Guid Id,
    ItemType Type,
    string Code,
    string Name,
    Guid UnitId,
    string UnitCode,
    Guid? CategoryId,
    string? CategoryName,
    string? Ncm,
    string? Cest,
    int Origin,
    decimal MinStock,
    bool TracksLot,
    bool TracksSerial,
    int? WarrantyMonths,
    decimal AverageCost,
    bool IsActive,
    string? ImportSource,
    DateTimeOffset CreatedAt,
    bool IsRecurring = false,
    SupplyMode SupplyMode = SupplyMode.Buy,
    string? Notice = null,
    Guid? CatalogProductId = null,
    IReadOnlyList<string>? Barcodes = null);

/// <summary>"Cobrança recorrente (assinatura)" do item de Serviço (REC-01a CA 1).</summary>
public sealed record ItemRecurringInput(bool IsRecurring);

public sealed record ItemListItem(
    Guid Id, string Code, string Name, ItemType Type, string? CategoryName, string UnitCode, string? Ncm, bool TracksLot, bool TracksSerial, decimal MinStock, bool IsActive,
    SupplyMode SupplyMode = SupplyMode.Buy, string? Barcode = null, int BarcodeCount = 0);

public sealed record ItemListQuery(string? Q, ItemType? Type, Guid? CategoryId, bool IncludeInactive, SupplyMode? SupplyMode = null);

/// <summary>"Marcar como fabricado / comprado" em lote (CFG-05a CA 3 e 12): até <see cref="ItemService.MaxSupplyModeBatch"/> itens por vez.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SupplyModeBatchInput(IReadOnlyList<Guid> ItemIds, SupplyMode SupplyMode);

/// <summary>Uma linha de solicitação de compra automática aberta afetada pela mudança (CA 3).</summary>
public sealed record SupplyModeImpactDetail(Guid ItemId, string ItemCode, Guid RequestId, string RequestNumber, bool WillLeave);

/// <summary>
/// Prévia do lote (CA 3): quantos itens mudam de verdade, quantos já estão no valor pedido, as linhas de compra automática que saem
/// (<c>WillLeave</c>) ou ficam para a pessoa decidir (editadas à mão ou já cotadas) e as solicitações envolvidas.
/// </summary>
public sealed record SupplyModeBatchPreview(
    SupplyMode SupplyMode, int Total, int WillChange, int AlreadyThere, int LinesLeaving, int LinesStaying, IReadOnlyList<string> RequestNumbers,
    IReadOnlyList<SupplyModeImpactDetail> Lines);

public sealed record SupplyModeBatchResult(SupplyMode SupplyMode, int Changed, int Unchanged);

/// <summary>Resultado da busca da topbar (CA 20).</summary>
public sealed record ItemSearchHit(Guid Id, string Code, string Name, ItemType Type);
