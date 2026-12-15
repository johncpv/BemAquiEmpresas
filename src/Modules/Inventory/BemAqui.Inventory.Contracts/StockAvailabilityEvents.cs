using BemAqui.SharedKernel;

namespace BemAqui.Inventory.Contracts;

/// <summary>
/// O disponível (físico − reservado) do item no local mudou (MKT-00f): o motor de estoque publica no outbox, na mesma transação do movimento ou da
/// reserva, <b>um</b> aviso por item e local por transação, e só para o item que tem interessado (<see cref="IStockAvailabilityInterest"/>). Só os
/// ids: quem consome relê o disponível pelo <see cref="IStockBalances"/>, então aviso repetido, atrasado ou fora de ordem não muda o resultado.
/// </summary>
public sealed record StockAvailabilityChanged(Guid ItemId, Guid LocationId) : IIntegrationEvent;

/// <summary>
/// Muitas posições com interessado mudaram no mesmo local na mesma transação (MKT-00f CA 9: inventário, carga inicial, importação): em vez de um
/// <see cref="StockAvailabilityChanged"/> por posição, sai um "releia o local". Só o id do local.
/// </summary>
public sealed record StockAvailabilityBulkChanged(Guid LocationId) : IIntegrationEvent;

/// <summary>
/// Interesse no aviso de disponível (MKT-00f, A-2), por item: cada módulo interessado registra uma implementação (<c>TryAddEnumerable</c>) e
/// devolve, para a empresa corrente, o subconjunto dos itens que quer acompanhar. Sem implementação, ou todas devolvendo vazio, o Estoque não
/// publica nada. Módulo não liberado na empresa devolve vazio. Falha conta como "nenhum item" e não derruba o movimento. Roda dentro da
/// transação do movimento, no escopo do tenant dela.
/// </summary>
public interface IStockAvailabilityInterest
{
    Task<IReadOnlyCollection<Guid>> WantsAsync(IReadOnlyCollection<Guid> itemIds, CancellationToken cancellationToken = default);
}

/// <summary>
/// Cache da resposta de interesse por empresa (MKT-00f CA 8): quem implementa <see cref="IStockAvailabilityInterest"/> chama
/// <see cref="Invalidate"/> quando o próprio conjunto de itens muda (vínculo novo ou desfeito), para a empresa corrente.
/// <list type="bullet">
/// <item><b>Depois do commit</b> da transação que mudou o vínculo (num <c>IAfterCommit</c>), nunca antes: invalidado antes, uma transação de
/// estoque concorrente pode reler o interesse antigo e guardá-lo de novo até a validade.</item>
/// <item><b>O cache é por processo.</b> A invalidação só limpa o processo que a chama; com mais de um processo, os outros enxergam a mudança em
/// até a validade (<c>Inventory:AvailabilityInterestCacheSeconds</c>, 60 s). A varredura de conferência do interessado (MKT-00g2) cobre o que
/// ficar para trás nessa janela.</item>
/// </list>
/// </summary>
public interface IStockAvailabilityInterestCache
{
    void Invalidate();
}
