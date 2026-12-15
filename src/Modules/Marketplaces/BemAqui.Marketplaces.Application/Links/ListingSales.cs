namespace BemAqui.Marketplaces.Application.Links;

/// <summary>Vendas dos últimos 30 dias de um anúncio: unidades e valor. Sem dado = o anúncio não aparece no dicionário.</summary>
public sealed record ListingSales(decimal Units, decimal Amount);

/// <summary>
/// De onde vêm as vendas dos últimos 30 dias para ordenar "Sem vínculo" e calcular o peso dos sem vínculo (CA 17). Na entrega M1 não há pedido importado (os pedidos
/// chegam na M2) e o conector ainda não informa a venda do anúncio, então a implementação padrão não tem dado: a aba cai na ordem alfabética e a frase do peso não
/// aparece. A MKT-01c (conector) e a M2 (pedidos do ERP) trocam esta implementação; o resto da tela não muda.
/// </summary>
public interface IListingSalesSource
{
    /// <summary>Vendas por anúncio da conta (chave: id do anúncio no ERP). Vazio = conta sem dado de venda.</summary>
    Task<IReadOnlyDictionary<Guid, ListingSales>> Last30DaysAsync(Guid accountId, CancellationToken cancellationToken = default);
}

/// <summary>Sem fonte de venda (M1): nenhuma conta tem dado.</summary>
public sealed class NoListingSales : IListingSalesSource
{
    public Task<IReadOnlyDictionary<Guid, ListingSales>> Last30DaysAsync(Guid accountId, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyDictionary<Guid, ListingSales>>(new Dictionary<Guid, ListingSales>());
}
