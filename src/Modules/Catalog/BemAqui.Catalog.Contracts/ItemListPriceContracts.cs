using BemAqui.SharedKernel;

namespace BemAqui.Catalog.Contracts;

/// <summary>
/// Preço do item na tabela padrão (PRC-05): o produto vendável ligado ao item (o primeiro criado, se houver mais de um), a tabela padrão e o
/// preço efetivo nela (<c>numeric(18,2)</c>; nulo = o produto ainda não tem preço). Item sem produto ativo fica fora do resultado.
/// </summary>
public sealed record ItemListPrice(Guid ItemId, Guid ProductId, string ProductName, Guid PriceListId, string PriceListName, decimal? Price);

/// <summary>Um preço a gravar na tabela padrão (PRC-05): o preço que a pessoa viu (<c>ExpectedPrice</c>; nulo = sem preço) e o novo.</summary>
public sealed record ListPriceUpdate(Guid ProductId, decimal? ExpectedPrice, decimal NewPrice);

/// <summary>
/// Tabela padrão para a Precificação ("Preços a revisar", PRC-05, ADR 0006): o Catálogo continua o único a gravar preço, pelo mesmo caminho da
/// tela (versão, histórico por produto e evento). A leitura nunca cria a tabela "Balcão". Só leitura: <see cref="IItemListPriceReader"/>; a
/// gravação (<see cref="IItemListPrices"/>) só pode ser injetada pelo <c>PriceReviewService</c> (teste de arquitetura, revisão de segurança M5).
/// </summary>
public interface IItemListPriceReader
{
    /// <summary>Preço na tabela padrão por item; sem tabela padrão ou sem produto, o item fica fora.</summary>
    Task<IReadOnlyDictionary<Guid, ItemListPrice>> DefaultListPricesAsync(IReadOnlyCollection<Guid> itemIds, CancellationToken cancellationToken = default);
}

/// <summary>Leitura e gravação da tabela padrão (PRC-05). Ver <see cref="IItemListPriceReader"/>.</summary>
public interface IItemListPrices : IItemListPriceReader
{
    /// <summary>
    /// Grava os preços na tabela padrão, dentro da transação de quem chama, numa versão só. O preço atual de cada produto é conferido sob a trava da
    /// tabela: se algum mudou, nada é gravado e o sucesso traz os produtos que mudaram (lista vazia = gravado). Com usuário no escopo, confere
    /// <c>catalog.edit_price</c> de novo (403, M5); quem chama também confere.
    /// </summary>
    Task<Result<IReadOnlyList<Guid>>> ApplyToDefaultAsync(IReadOnlyList<ListPriceUpdate> updates, CancellationToken cancellationToken = default);
}
