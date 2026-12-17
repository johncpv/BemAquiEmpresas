namespace BemAqui.Catalog.Contracts;

/// <summary>Um valor da grade de uma variação (CAT-01): o nome do atributo (Cor, Tamanho) e o valor (Azul, M).</summary>
public sealed record GradeValue(string Name, string Value);

/// <summary>
/// Uma variação da grade (CAT-01) para o módulo de canais (MKT-06e): o produto vendável da variação (com item, código de barras, embalagem já resolvida e
/// <c>IsActive</c>), o código do item (o SKU do anúncio) e os valores na ordem gravada.
/// </summary>
public sealed record GradeVariant(SellableProduct Product, string Code, IReadOnlyList<GradeValue> Values);

/// <summary>
/// O produto pai de uma grade (CAT-01) com as variações não excluídas (ativas e inativas), para a ficha do anúncio com variações (MKT-06e). O pai vem no mesmo
/// tipo do produto vendável (sem preço de venda próprio: vende-se a variação), com o código do item dele. <see cref="AttributeNames"/>: os nomes da grade, na
/// ordem da primeira variação.
/// </summary>
public sealed record ProductGrade(SellableProduct Parent, string Code, IReadOnlyList<string> AttributeNames, IReadOnlyList<GradeVariant> Variants);

/// <summary>Leitura das grades do Catálogo (CAT-01, ADR 0006) para o módulo de canais: só leitura, só pais de grade.</summary>
public interface IProductGrades
{
    /// <summary>
    /// Os pais de grade pelos ids (inclusive inativos e excluídos, com <c>IsActive</c> falso). Id que não é pai de grade (produto simples, variação, inexistente)
    /// fica fora do resultado.
    /// </summary>
    Task<IReadOnlyDictionary<Guid, ProductGrade>> GradesAsync(IReadOnlyCollection<Guid> parentIds, CancellationToken cancellationToken = default);
}
