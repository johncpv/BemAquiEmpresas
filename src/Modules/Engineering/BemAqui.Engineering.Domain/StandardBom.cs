using BemAqui.SharedKernel;

namespace BemAqui.Engineering.Domain;

/// <summary>
/// Estrutura padrão do produto acabado (<c>engineering.standard_boms</c>, ENG-03): BOM-modelo por item, uma linha por revisão, com o número
/// crescente por item. Mesmo ciclo da BOM da OS (<see cref="BomStatus"/>): o rascunho é editável; a liberada nunca muda, só é revisada; uma
/// liberada e um rascunho por item (índices únicos parciais). O item é só o id, validado pelo <c>IItems</c> (ADR 0006).
/// </summary>
[DocumentName("A estrutura padrão")]
public sealed class StandardBom : Entity, IAuditable, IConcurrencyVersioned
{
    public Guid ItemId { get; init; }

    /// <summary>Revisão: 0 na primeira, + 1 a cada "Revisar estrutura" (único por item).</summary>
    public int Revision { get; init; }

    public BomStatus Status { get; private set; } = BomStatus.Draft;

    public DateTimeOffset? ReleasedAt { get; private set; }

    public Guid? ReleasedBy { get; private set; }

    /// <summary>BOM de OS de onde a primeira revisão partiu (CA 2), quando houve.</summary>
    public Guid? CopiedFromBomId { get; init; }

    public DateTimeOffset CreatedAt { get; init; }

    public Guid? CreatedBy { get; init; }

    public uint Version { get; set; }

    public bool IsDraft => Status == BomStatus.Draft;

    /// <summary>Libera o rascunho (CA 4); só o rascunho é liberado.</summary>
    public void Release(DateTimeOffset at, Guid? by)
    {
        if (Status != BomStatus.Draft)
        {
            throw new InvalidOperationException("Só o rascunho da estrutura padrão é liberado.");
        }

        Status = BomStatus.Released;
        ReleasedAt = at;
        ReleasedBy = by;
    }

    /// <summary>A revisão liberada depois desta passa a valer (CA 4).</summary>
    public void Supersede()
    {
        if (Status != BomStatus.Released)
        {
            throw new InvalidOperationException("Só a estrutura padrão liberada é substituída.");
        }

        Status = BomStatus.Superseded;
    }
}

/// <summary>
/// Linha da estrutura padrão (<c>engineering.standard_bom_lines</c>): item, quantidade <b>por unidade do produto</b> na unidade escolhida, perda %
/// e observação, como na BOM da OS. <see cref="QuantityPerUnit"/> é a quantidade por unidade já na unidade de estoque e com a perda (6 casas),
/// recalculada a cada gravação e na liberação: é o que o <c>IStandardBoms</c> entrega à ficha de custo.
/// </summary>
public sealed class StandardBomLine : Entity, IAuditable
{
    public Guid StandardBomId { get; init; }

    public int Sequence { get; set; }

    public Guid ItemId { get; set; }

    public decimal Quantity { get; set; }

    public Guid UnitId { get; set; }

    public decimal ScrapPct { get; set; }

    public string? Notes { get; set; }

    public decimal QuantityPerUnit { get; set; }
}
