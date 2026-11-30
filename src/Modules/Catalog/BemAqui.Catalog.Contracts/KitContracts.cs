namespace BemAqui.Catalog.Contracts;

/// <summary>
/// Componente de um kit (CAT-09): item, quantidade por kit (unidade de estoque, <c>numeric(18,4)</c>) e se é de estoque (<c>Stock</c> falso =
/// Serviço: entra no custo, não baixa nem limita o disponível).
/// </summary>
public sealed record KitComponentInfo(Guid ItemId, decimal Quantity, bool Stock);

/// <summary>Composição de um produto Kit: o produto, o item dele (sem estoque próprio), o nome de venda e os componentes na ordem do cadastro.</summary>
public sealed record KitComposition(Guid ProductId, Guid ItemId, string Name, IReadOnlyList<KitComponentInfo> Components);

/// <summary>Disponível do kit (kits inteiros) e o componente que limita (nulo sem componente de estoque).</summary>
public sealed record KitAvailability(decimal Available, Guid? LimitingItemId);

/// <summary>
/// Kits do Catálogo para os outros módulos (CAT-09, ADR 0006): a venda (baixa, reserva e devolução), a Precificação (ficha pelos componentes), o
/// caixa e a API de integração (disponível derivado). CAT-05 (combos) e CAT-06 (ficha técnica) reusam esta composição.
/// </summary>
public interface IKits
{
    /// <summary>Composição de cada item que é de um kit (produto não excluído); item que não é de kit fica fora. Uma consulta para todos.</summary>
    Task<IReadOnlyDictionary<Guid, KitComposition>> ForItemsAsync(IReadOnlyCollection<Guid> itemIds, CancellationToken cancellationToken = default);

    /// <summary>Kits (não excluídos) que usam algum dos itens como componente (o delta do saldo do caixa).</summary>
    Task<IReadOnlyList<KitComposition>> UsingComponentsAsync(IReadOnlyCollection<Guid> componentItemIds, CancellationToken cancellationToken = default);

    /// <summary>
    /// Disponível de cada kit (chave: item do kit) pelo disponível dos componentes (físico − reservado) no local; sem local, soma dos locais. Uma
    /// consulta de saldos para todos os componentes.
    /// </summary>
    Task<IReadOnlyDictionary<Guid, KitAvailability>> AvailableAsync(IReadOnlyCollection<KitComposition> kits, Guid? locationId, CancellationToken cancellationToken = default);
}

/// <summary>Contas puras do kit (CAT-09), as mesmas em todos os módulos.</summary>
public static class KitStock
{
    /// <summary>
    /// Kits inteiros que o disponível dos componentes cobre: o menor, entre os componentes de estoque, de (disponível ÷ quantidade por kit), para
    /// baixo, nunca negativo. Sem componente de estoque: 0 e nenhum limitante.
    /// </summary>
    public static KitAvailability Available(IEnumerable<KitComponentInfo> components, Func<Guid, decimal> available)
    {
        ArgumentNullException.ThrowIfNull(components);
        ArgumentNullException.ThrowIfNull(available);
        decimal? best = null;
        Guid? limiting = null;
        foreach (var component in components.Where(c => c.Stock && c.Quantity > 0m))
        {
            var units = Math.Floor(Math.Max(0m, available(component.ItemId)) / component.Quantity);
            if (best is null || units < best)
            {
                best = units;
                limiting = component.ItemId;
            }
        }

        return new KitAvailability(best ?? 0m, limiting);
    }

    /// <summary>Quantidade de cada componente de estoque para <paramref name="kits"/> kits (4 casas), na ordem da composição.</summary>
    public static IReadOnlyList<(Guid ItemId, decimal Quantity)> Explode(decimal kits, IEnumerable<KitComponentInfo> components)
    {
        ArgumentNullException.ThrowIfNull(components);
        return components.Where(c => c.Stock).Select(c => (c.ItemId, Math.Round(kits * c.Quantity, 4, MidpointRounding.AwayFromZero))).ToList();
    }
}

/// <summary>
/// Pedidos abertos com o kit (CAT-09, revisão M3): o pedido de venda reserva os componentes pela composição do momento, e a venda do pedido baixa
/// por ela. Implementado pela Venda (o Catálogo não lê tabela de outro módulo, ADR 0006); sem implementação, a resposta é "não".
/// </summary>
public interface IKitOpenOrders
{
    /// <summary>Se algum pedido de venda tem reserva ativa por uma linha deste item de kit.</summary>
    Task<bool> HasActiveReservationsAsync(Guid kitItemId, CancellationToken cancellationToken = default);
}
