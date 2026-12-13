namespace BemAqui.Catalog.Contracts;

/// <summary>
/// Foto pronta para canal (CAT-10b): limpa no antivírus, JPEG ou PNG, com as dimensões lidas pelo cabeçalho (nulas se não deu para ler). Posição na
/// ordem em que a variação (ou o produto) mostra; a primeira é a principal. A ficha do anúncio (MKT-06c) ainda confere o menor lado (500 px).
/// </summary>
public sealed record ChannelPhoto(Guid AttachmentId, string ContentType, int? Width, int? Height, int Position, bool TooSmall);

/// <summary>Galeria do produto para o módulo de canais (CAT-10b, ADR 0006): só leitura, sem URL; o arquivo sai pelo Catálogo.</summary>
public interface IProductPhotos
{
    /// <summary>
    /// Fotos do produto raiz (ou da variação, quando <paramref name="variationProductId"/> é uma variação dele) que um canal aceita: limpas, JPEG ou
    /// PNG, na ordem da variação (as marcadas com o valor dela primeiro, depois as sem marca). Produto inexistente ou variação de outro pai: vazia.
    /// </summary>
    Task<IReadOnlyList<ChannelPhoto>> PhotosForChannelAsync(Guid productId, Guid? variationProductId, CancellationToken cancellationToken = default);
}
