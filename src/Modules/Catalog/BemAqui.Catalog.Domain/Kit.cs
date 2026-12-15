using BemAqui.SharedKernel;

namespace BemAqui.Catalog.Domain;

/// <summary>
/// Componente de um produto Kit (<c>catalog_products.kit_components</c>, CAT-09): item do Estoque (só o id, ADR 0006) e a quantidade por kit, na
/// unidade de estoque do componente (<c>numeric(18,4)</c>). Um por produto e item. A venda grava a composição que usou na linha, então mudar aqui
/// não muda venda feita.
/// </summary>
[DocumentName("Componente do kit")]
public sealed class KitComponent : Entity, IAuditable
{
    public Guid ProductId { get; init; }

    public Guid ItemId { get; init; }

    public decimal Quantity { get; init; }

    public int SortOrder { get; init; }

    public DateTimeOffset CreatedAt { get; init; }
}

/// <summary>Regras do kit (CAT-09): limites da composição.</summary>
public static class KitRules
{
    /// <summary>Componentes por kit.</summary>
    public const int MaxComponents = 30;

    public const decimal MaxQuantity = 999_999.9999m;

    /// <summary>Quantidade por kit: maior que zero, até 4 casas.</summary>
    public static bool IsValidQuantity(decimal quantity) => quantity > 0m && quantity <= MaxQuantity && decimal.Round(quantity, 4) == quantity;
}
