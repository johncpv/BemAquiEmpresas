using BemAqui.SharedKernel;

namespace BemAqui.Engineering.Contracts;

/// <summary>
/// Componente da estrutura padrão liberada (ENG-03): o item e a quantidade <b>por unidade do produto</b> já na unidade de estoque do componente e
/// com a perda (6 casas), para a ficha de custo não converter unidade nem aplicar perda.
/// </summary>
public sealed record StandardBomComponent(Guid ItemId, decimal QuantityPerUnit);

/// <summary>Revisão liberada vigente da estrutura padrão de um produto acabado (ENG-03 CA 7), com os componentes na ordem da lista.</summary>
public sealed record ReleasedStandardBom(Guid StandardBomId, Guid ItemId, int Revision, DateTimeOffset ReleasedAt, IReadOnlyList<StandardBomComponent> Components);

/// <summary>
/// Estrutura padrão do produto para os outros módulos (ENG-03, ADR 0006): a Precificação lê o material da ficha daqui, sem copiar. Só a revisão
/// liberada vigente (uma por item); rascunho e substituída nunca saem.
/// </summary>
public interface IStandardBoms
{
    /// <summary>A revisão liberada vigente de cada item que tem uma (item sem estrutura liberada fica fora do dicionário).</summary>
    Task<IReadOnlyDictionary<Guid, ReleasedStandardBom>> ReleasedForItemsAsync(IReadOnlyCollection<Guid> itemIds, CancellationToken cancellationToken = default);
}

/// <summary>
/// Revisão da estrutura padrão liberada (ENG-03 CA 4), no outbox na mesma transação; <c>PreviousStandardBomId</c> é a que ficou substituída. Sem
/// consumidor nesta story: a PRC-05 recalcula o <c>item_prices</c> das fichas que usam a estrutura (lendo a fonte, <see cref="IStandardBoms"/>).
/// </summary>
public sealed record StandardBomReleased(Guid StandardBomId, Guid ItemId, int Revision, Guid? PreviousStandardBomId) : IIntegrationEvent;
