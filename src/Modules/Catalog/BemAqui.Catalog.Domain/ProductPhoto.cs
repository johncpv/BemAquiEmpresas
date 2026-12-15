using BemAqui.SharedKernel;

namespace BemAqui.Catalog.Domain;

/// <summary>
/// Foto da galeria do produto (<c>catalog_products.product_photos</c>, CAT-10b): sempre no produto raiz, apontando para um anexo do dono
/// <c>ProductPhoto</c> (o arquivo passa pelo caminho seguro dos anexos; aqui só a ordem, a marca de variação e o que a tela e os canais leem). A
/// posição 0 é a principal. A marca de variação é um atributo da grade e um valor (Cor = Azul). O hash e o nome ficam aqui para a auditoria da
/// exclusão, que guarda quem, quando e o hash, nunca a imagem.
/// </summary>
[DocumentName("Foto do produto")]
public sealed class ProductPhoto : Entity, IAuditable
{
    public Guid ProductId { get; init; }

    public Guid AttachmentId { get; init; }

    public int Position { get; set; }

    public string? VariantAttribute { get; set; }

    public string? VariantValue { get; set; }

    public string ContentType { get; init; } = string.Empty;

    /// <summary>Largura e altura pelo cabeçalho, sem decodificar; nulas na foto migrada de antes da galeria (lidas sob demanda).</summary>
    public int? Width { get; set; }

    public int? Height { get; set; }

    public string FileName { get; init; } = string.Empty;

    public string Sha256 { get; init; } = string.Empty;

    public DateTimeOffset CreatedAt { get; init; }
}

/// <summary>Regras da galeria (CAT-10b).</summary>
public static class ProductPhotoRules
{
    /// <summary>Fotos por produto, padrão (parâmetro <c>Catalog:Photos:MaxPhotos</c>).</summary>
    public const int DefaultMaxPhotos = 20;

    /// <summary>Teto do parâmetro.</summary>
    public const int MaxPhotosCeiling = 30;

    /// <summary>Menor lado aceito pelos canais (o Mercado Livre pede 500 px ou mais).</summary>
    public const int ChannelMinSide = 500;

    public const int AttributeMax = 50;

    public const int ValueMax = 100;

    /// <summary>Tipos que os canais aceitam (JPEG e PNG); o WebP fica para o caixa e a tela.</summary>
    public static bool ChannelFormat(string contentType) => contentType is "image/jpeg" or "image/png";

    /// <summary>Menor lado abaixo do mínimo dos canais; sem dimensões, não marca.</summary>
    public static bool TooSmall(int? width, int? height) => width is { } w && height is { } h && Math.Min(w, h) < ChannelMinSide;

    /// <summary>
    /// Ordem em que uma variação vê a galeria (CA 8): primeiro as fotos marcadas com um valor da variação, depois as sem marca, cada grupo na ordem da
    /// galeria; foto marcada com outro valor fica de fora. No produto sem variação (atributos nulos), a galeria inteira na ordem.
    /// </summary>
    public static IReadOnlyList<T> ForVariant<T>(IEnumerable<T> photos, Func<T, (int Position, string? Attribute, string? Value)> key, IReadOnlyDictionary<string, string>? attributes)
    {
        ArgumentNullException.ThrowIfNull(photos);
        ArgumentNullException.ThrowIfNull(key);
        var ordered = photos.OrderBy(p => key(p).Position).ToList();
        if (attributes is null || attributes.Count == 0)
        {
            return ordered;
        }

        bool Matches(T p) => key(p) is { Attribute: { } a, Value: { } v } && attributes.TryGetValue(a, out var mine) && string.Equals(mine, v, StringComparison.Ordinal);
        return [.. ordered.Where(Matches), .. ordered.Where(p => key(p).Attribute is null)];
    }
}
