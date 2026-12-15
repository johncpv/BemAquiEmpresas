namespace BemAqui.Catalog.Contracts;

/// <summary>
/// Foto pronta para canal (CAT-10b): limpa no antivírus, JPEG ou PNG, com as dimensões lidas pelo cabeçalho (nulas se não deu para ler). Posição na
/// ordem em que a variação (ou o produto) mostra; a primeira é a principal. A ficha do anúncio (MKT-06c) ainda confere o menor lado (500 px).
/// </summary>
public sealed record ChannelPhoto(Guid AttachmentId, string ContentType, int? Width, int? Height, int Position, bool TooSmall);

/// <summary>
/// Foto da galeria do produto raiz como a ficha do anúncio a mostra (MKT-06c CA 1): todas as vivas, na ordem da galeria, com o hash do arquivo guardado, as
/// dimensões, se ainda está no antivírus (<see cref="Pending"/>) e se o formato é dos que um canal aceita (<see cref="ChannelFormat"/>). Sem URL nem conteúdo.
/// </summary>
public sealed record GalleryPhotoForChannel(Guid AttachmentId, string ContentType, int? Width, int? Height, int Position, string Sha256, bool Pending, bool ChannelFormat);

/// <summary>
/// O arquivo de uma foto limpa para o envio direto ao canal (MKT-06c CA 4, R-02): os bytes ficam só em memória, no job, e o hash confere com o guardado. A
/// representação nunca leva o conteúdo (nada de bytes em log).
/// </summary>
public sealed record ChannelPhotoFile(byte[] Content, string ContentType, string Sha256)
{
    public override string ToString() => $"ChannelPhotoFile({ContentType}, {Content.Length} bytes)";
}

/// <summary>Galeria do produto para o módulo de canais (CAT-10b, ADR 0006): só leitura, sem URL; o arquivo sai pelo Catálogo.</summary>
public interface IProductPhotos
{
    /// <summary>
    /// Fotos do produto raiz (ou da variação, quando <paramref name="variationProductId"/> é uma variação dele) que um canal aceita: limpas, JPEG ou
    /// PNG, na ordem da variação (as marcadas com o valor dela primeiro, depois as sem marca). Produto inexistente ou variação de outro pai: vazia.
    /// </summary>
    Task<IReadOnlyList<ChannelPhoto>> PhotosForChannelAsync(Guid productId, Guid? variationProductId, CancellationToken cancellationToken = default);

    /// <summary>
    /// A galeria do produto raiz para a ficha do anúncio (MKT-06c CA 1): limpas e ainda no antivírus (infectada nunca aparece), na ordem da galeria. Produto
    /// inexistente: vazia.
    /// </summary>
    Task<IReadOnlyList<GalleryPhotoForChannel>> GalleryForChannelAsync(Guid productId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Lê o arquivo de uma foto <b>deste produto</b> para o envio direto ao canal (MKT-06c CA 4): só da galeria do produto raiz dado, só limpa, só JPEG ou PNG,
    /// até <paramref name="maxBytes"/> e com o hash igual ao guardado. Qualquer outra coisa (de outro produto, pendente, infectada, removida, grande demais, hash
    /// diferente): nulo. O arquivo é lido para a memória; nada vai a disco temporário.
    /// </summary>
    Task<ChannelPhotoFile?> ReadForChannelAsync(Guid productId, Guid attachmentId, long maxBytes, CancellationToken cancellationToken = default);
}
