namespace BemAqui.Catalog.Contracts;

/// <summary>
/// Filtro da seleção de produtos para publicar em lote (MKT-06g CA 1): categoria do ERP, marca, trecho do nome ou do código e "com fotos". Nulo = sem filtro.
/// </summary>
public sealed record ProductSelectionFilter(Guid? CategoryId, Guid? BrandId, string? Term, bool WithPhotos);

/// <summary>
/// Um produto da seleção (MKT-06g CA 1): o produto raiz ativo (o pai de grade entra inteiro; a variação, não), o código do item, o nome de venda, a categoria do
/// ERP, a marca e se tem foto na galeria. Sem preço, custo nem margem.
/// </summary>
public sealed record ProductSelectionRow(Guid ProductId, Guid ItemId, string Code, string Name, Guid CategoryId, string? CategoryName, string? BrandName, bool HasPhotos, bool IsGrade);

/// <summary>Uma opção dos filtros da seleção (categoria ou marca): id e nome.</summary>
public sealed record ProductSelectionOption(Guid Id, string Name);

/// <summary>As opções dos filtros (MKT-06g CA 1): categorias e marcas ativas do Catálogo, por nome.</summary>
public sealed record ProductSelectionOptions(IReadOnlyList<ProductSelectionOption> Categories, IReadOnlyList<ProductSelectionOption> Brands);

/// <summary>Seleção de produtos do Catálogo para o lote de publicação do módulo de canais (MKT-06g). Só leitura.</summary>
public interface IProductSelection
{
    /// <summary>Os produtos raiz ativos que passam no filtro, por nome, até <paramref name="take"/> (o lote tem teto próprio).</summary>
    Task<IReadOnlyList<ProductSelectionRow>> SelectAsync(ProductSelectionFilter filter, int take, CancellationToken cancellationToken = default);

    /// <summary>Os produtos raiz ativos pedidos pelo id (os outros ficam de fora: a seleção confere que todos existem nesta empresa).</summary>
    Task<IReadOnlyList<ProductSelectionRow>> FindAsync(IReadOnlyCollection<Guid> productIds, CancellationToken cancellationToken = default);

    Task<ProductSelectionOptions> OptionsAsync(CancellationToken cancellationToken = default);
}
