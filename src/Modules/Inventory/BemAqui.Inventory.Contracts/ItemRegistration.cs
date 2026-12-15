using BemAqui.SharedKernel;

namespace BemAqui.Inventory.Contracts;

/// <summary>
/// Item novo pedido por outro módulo (CAT-01 CA 3): o Catálogo cria a mercadoria no mesmo formulário do produto. <c>Code</c> nulo = o Estoque
/// gera o próximo <c>MER-000001</c>. Passa pelas mesmas regras da tela de itens (CAD-02a).
/// </summary>
public sealed record NewItemData(ItemType Type, string? Code, string Name, Guid UnitId, string? Ncm);

/// <summary>Unidade de estoque ativa para o seletor de quem cria item (CAT-01).</summary>
public sealed record UnitChoice(Guid Id, string Code, string Name);

/// <summary>
/// Cadastro de item por outro módulo (CAT-01, ADR 0006): o Estoque segue dono de unidade, NCM, custo e saldo. Roda no DbContext e na
/// transação de quem chama (como o <see cref="IStockMovements"/>): se o produto não for salvo, o item volta.
/// </summary>
public interface IItemRegistration
{
    Task<IReadOnlyList<UnitChoice>> UnitsAsync(CancellationToken cancellationToken = default);

    /// <summary>Cria o item e devolve o id; erro de validação (422) ou código repetido (409) como a tela de itens.</summary>
    Task<Result<Guid>> CreateAsync(NewItemData data, CancellationToken cancellationToken = default);

    /// <summary>
    /// Marca ou desmarca o item como item de kit (CAT-09), na transação de quem chama: marcado, o motor recusa movimento dele. Marcar exige item
    /// ativo, de estoque (sem Serviço), sem lote nem série e sem saldo nem movimento (409 <c>kit_item_has_stock</c>). Exige transação aberta: trava
    /// (<c>SELECT … FOR UPDATE</c>, a mesma trava do motor) a linha do item e a dos componentes, em ordem crescente de id, antes de ler e conferir;
    /// componente que já é item de kit dá 422 (kit dentro de kit, mesmo em corrida). As travas valem até o fim da transação de quem chama.
    /// </summary>
    Task<Result> SetKitAsync(Guid itemId, bool isKit, IReadOnlyCollection<Guid> componentItemIds, CancellationToken cancellationToken = default);
}
