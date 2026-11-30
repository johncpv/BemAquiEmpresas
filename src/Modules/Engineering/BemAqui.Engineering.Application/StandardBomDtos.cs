using System.Text.Json.Serialization;
using BemAqui.Engineering.Domain;
using BemAqui.Inventory.Contracts;

namespace BemAqui.Engineering.Application;

/// <summary>"Nova estrutura padrão" (ENG-03 CA 2): o produto acabado e, opcional, a BOM liberada de uma OS dele para partir.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record StandardBomCreateInput(Guid ItemId, Guid? CopyFromBomId);

/// <summary>"Salvar estrutura" com a versão aberta (CA 3); as linhas têm o mesmo formato das da BOM da OS.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record StandardBomUpdate(IReadOnlyList<BomLineInput> Lines, uint Version);

/// <summary>Linha da estrutura na tela (CA 3): quantidade por unidade na unidade da linha e, na unidade de estoque e com a perda, a que vai à ficha.</summary>
public sealed record StandardBomLineView(
    Guid Id,
    int Sequence,
    Guid ItemId,
    string ItemCode,
    string ItemName,
    ItemType ItemType,
    bool ItemActive,
    decimal Quantity,
    Guid UnitId,
    string UnitCode,
    decimal ScrapPct,
    string? Notes,
    decimal QuantityPerUnit,
    Guid StockUnitId,
    string StockUnitCode,
    IReadOnlyList<ItemUnitOption> Units);

/// <summary>Uma revisão da estrutura com as linhas, quem liberou e a BOM de OS de onde partiu.</summary>
public sealed record StandardBomDetail(
    Guid Id,
    Guid ItemId,
    int Revision,
    BomStatus Status,
    DateTimeOffset? ReleasedAt,
    string? ReleasedByName,
    Guid? CopiedFromBomId,
    string? CopiedFromOrderNumber,
    IReadOnlyList<StandardBomLineView> Lines,
    uint Version,
    DateTimeOffset CreatedAt);

/// <summary>Revisão na lista "Revisões" da estrutura.</summary>
public sealed record StandardBomRevisionSummary(Guid Id, int Revision, BomStatus Status, int LineCount, DateTimeOffset CreatedAt, DateTimeOffset? ReleasedAt, string? ReleasedByName);

/// <summary>BOM liberada de uma OS do mesmo produto, sugerida como ponto de partida da primeira revisão (CA 2, propositivo).</summary>
public sealed record StandardBomSuggestion(Guid BomId, string OrderNumber, int Revision, int LineCount, DateTimeOffset ReleasedAt);

/// <summary>
/// Tela da estrutura do produto (CA 2 a 4): o produto, a liberada vigente, o rascunho, as revisões e a sugestão de partida (só sem estrutura).
/// </summary>
public sealed record StandardBomItemView(
    Guid ItemId,
    string ItemCode,
    string ItemName,
    string UnitCode,
    bool ItemActive,
    StandardBomDetail? Released,
    StandardBomDetail? Draft,
    IReadOnlyList<StandardBomRevisionSummary> Revisions,
    StandardBomSuggestion? Suggestion);

/// <summary>Linha da lista de estruturas (CA 1): o produto, a liberada vigente e o rascunho, se houver.</summary>
public sealed record StandardBomSummary(
    Guid ItemId,
    string ItemCode,
    string ItemName,
    bool ItemActive,
    int? ReleasedRevision,
    DateTimeOffset? ReleasedAt,
    int ReleasedLineCount,
    int? DraftRevision,
    DateTimeOffset UpdatedAt);

/// <summary>Produto acabado no "Nova estrutura padrão" (CA 2): <c>HasStandard</c> leva à estrutura que já existe.</summary>
public sealed record StandardBomProductOption(Guid Id, string Code, string Name, string UnitCode, bool HasStandard);

/// <summary>Estrutura padrão liberada vigente do produto da OS, oferecida na aba BOM (ENG-03 CA 5); nula sem estrutura liberada.</summary>
public sealed record StandardBomReference(Guid Id, int Revision, DateTimeOffset ReleasedAt, int LineCount);

/// <summary>"Copiar da estrutura padrão" para dentro do rascunho da BOM da OS (CA 5): só a revisão liberada vigente do produto da OS.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record BomCopyStandardInput(Guid StandardBomId, uint Version);
