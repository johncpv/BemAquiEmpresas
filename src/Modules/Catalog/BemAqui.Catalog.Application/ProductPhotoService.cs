using System.Security.Cryptography;
using System.Text;
using BemAqui.BuildingBlocks.Attachments;
using BemAqui.BuildingBlocks.Messaging;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Catalog.Contracts;
using BemAqui.Catalog.Domain;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BemAqui.Catalog.Application;

/// <summary>Parâmetro da galeria (seção <c>Catalog:Photos</c>): fotos por produto, padrão 20, teto 30.</summary>
public sealed class ProductPhotoOptions
{
    public const string Section = "Catalog:Photos";

    public int MaxPhotos { get; set; } = ProductPhotoRules.DefaultMaxPhotos;
}

/// <summary>Foto da galeria na tela (CAT-10b CA 14): estado do antivírus, chips de canal e a marca de variação.</summary>
public sealed record ProductPhotoView(
    Guid Id,
    Guid AttachmentId,
    int Position,
    bool IsPrincipal,
    string FileName,
    string ContentType,
    int? Width,
    int? Height,
    bool Pending,
    bool TooSmallForChannels,
    bool FormatNotAcceptedByChannels,
    string? VariantAttribute,
    string? VariantValue,
    bool VariantValueMissing);

/// <summary>Atributo da grade e os valores que existem nas variações (para "Esta foto é de").</summary>
public sealed record GalleryAttributeView(string Name, IReadOnlyList<string> Values);

/// <summary>
/// Galeria (CAT-10b): produto raiz, se a leitura veio pela variação (<c>FromParent</c>, só leitura; a lista é a que a variação mostra), a versão
/// (muda a cada envio, ordem, marca ou exclusão; o "salvar ordem" manda a que leu), o teto, quantos envios ainda cabem nesta hora e os atributos da grade.
/// </summary>
public sealed record ProductGalleryView(
    Guid ProductId,
    bool FromParent,
    string Version,
    int MaxPhotos,
    int? UploadsLeftThisHour,
    IReadOnlyList<ProductPhotoView> Photos,
    IReadOnlyList<GalleryAttributeView> Attributes);

/// <summary>Foto enviada; <c>SavedOnParent</c>: veio pela variação e foi gravada no pai, marcada com o valor dela (CA 9).</summary>
public sealed record ProductPhotoUploaded(ProductPhotoView Photo, bool SavedOnParent, string Message);

/// <summary>Ordem inteira da galeria (a primeira vira a principal) e a versão lida.</summary>
public sealed record GalleryOrderInput(IReadOnlyList<Guid>? PhotoIds, string? Version);

/// <summary>Marca de variação da foto: atributo e valor juntos, ou os dois vazios para tirar a marca.</summary>
public sealed record PhotoVariantInput(string? Attribute, string? Value);

/// <summary>
/// Galeria de fotos do produto (CAT-10b; antes, uma foto por produto, CAT-01 CA 16). Um dono só, <c>ProductPhoto</c>: o arquivo passa pelo
/// <see cref="AttachmentService"/> (tipo pelo conteúdo, SVG recusado, limite de pixels e bytes, metadados regravados antes do hash e do armazenamento,
/// antivírus, limite de envios por hora); aqui ficam a ordem, a principal (a primeira) e a marca de variação, sempre no produto raiz. A variação usa as
/// fotos do pai: enviar pela variação grava no pai, já marcada. Escrita com <c>catalog.edit</c>, leitura com <c>catalog.view</c>, só pela rota do
/// produto: foto de outro produto responde 404 igual ao de inexistente. Mudanças na galeria travam a linha do produto (<c>FOR UPDATE</c>), sem mudar a
/// versão dele (a ficha aberta não ganha 409 por causa das fotos). Foto cujo anexo saiu (infectada na nova varredura ou com o conteúdo removido) não
/// aparece, não conta no teto nem na versão e sai da galeria na próxima mudança (revisão de segurança M2).
/// </summary>
public sealed partial class ProductPhotoService(
    ICatalogDb db, AttachmentService attachments, ITenantContext tenant, IEventPublisher events, IOptions<ProductPhotoOptions> options,
    ILogger<ProductPhotoService> logger) : IProductPhotos
{
    public const string Owner = "ProductPhoto";

    /// <summary>Tamanho máximo da foto (o mesmo do dono); a rota recusa antes de ler o arquivo.</summary>
    public const long MaxBytes = 5 * 1024 * 1024;

    /// <summary>Teto do corpo do envio: a foto e o envelope do formulário.</summary>
    public const long MaxRequestBytes = MaxBytes + (1024 * 1024);

    /// <summary>Nome que fica no anexo excluído (a linha fica para o limite por hora e a auditoria; o arquivo sai).</summary>
    public const string DeletedMarker = "Foto excluída";

    private const int HeaderBytes = 64 * 1024;

    /// <summary>Teto da galeria: o parâmetro, entre 1 e 30.</summary>
    public int MaxPhotos => Math.Clamp(options.Value.MaxPhotos, 1, ProductPhotoRules.MaxPhotosCeiling);

    public async Task<Result<ProductGalleryView>> GalleryAsync(Guid id, CancellationToken cancellationToken = default)
    {
        if (await TargetAsync(id, cancellationToken) is not { } target)
        {
            return NotFound();
        }

        return await ViewAsync(target, cancellationToken);
    }

    /// <summary>
    /// Envio de uma foto (CA 2): entra no fim da galeria. A trava do produto vem antes do envio e o anexo grava na mesma transação da galeria (revisão
    /// B2): acima do teto, 422 sem gravar nada; se a transação falhar depois do envio, o arquivo é apagado.
    /// </summary>
    public async Task<Result<ProductPhotoUploaded>> UploadAsync(Guid id, string fileName, Stream content, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        if (await TargetAsync(id, cancellationToken) is not { } target)
        {
            return NotFound();
        }

        var max = MaxPhotos;
        await using var buffer = new MemoryStream();
        await content.CopyToAsync(buffer, cancellationToken);
        if (buffer.Length > MaxBytes)
        {
            return TooBig();
        }

        var size = ImageInfo.TryGetSize(buffer.GetBuffer().AsSpan(0, (int)Math.Min(buffer.Length, HeaderBytes)));
        buffer.Position = 0;
        var mark = target.Attributes?.FirstOrDefault();
        Attachment? attachment = null;
        ProductPhoto photo;
        await using (var transaction = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(cancellationToken) : null)
        {
            try
            {
                await LockAsync(target.Root, cancellationToken);
                var live = await LiveAsync(target.Root, track: true, cancellationToken);
                if (live.Count >= max)
                {
                    return Full(max);
                }

                var uploaded = await attachments.UploadCheckedAsync(Owner, target.Root, fileName, buffer, (tenant.Tenant?.Id ?? Guid.Empty).ToString("N"), cancellationToken);
                if (uploaded.IsFailure)
                {
                    return uploaded.Error!;
                }

                attachment = (await attachments.FindAsync(uploaded.Value.Id, cancellationToken))!;
                photo = new ProductPhoto
                {
                    ProductId = target.Root, AttachmentId = attachment.Id, Position = live.Count, ContentType = attachment.ContentType,
                    Width = size?.Width, Height = size?.Height, FileName = attachment.FileName, Sha256 = attachment.Sha256, CreatedAt = attachment.CreatedAt,
                    VariantAttribute = target.IsVariant ? mark?.Key : null, VariantValue = target.IsVariant ? mark?.Value : null,
                };
                db.ProductPhotos.Add(photo);
                await PublishChangedAsync(target.Root, cancellationToken);
                await db.SaveChangesAsync(cancellationToken);
                if (transaction is not null)
                {
                    await transaction.CommitAsync(cancellationToken);
                }
            }
            catch when (attachment is not null)
            {
                await DeleteFileQuietlyAsync(() => attachments.DiscardUncommittedAsync(attachment, CancellationToken.None), attachment.Id);
                throw;
            }
        }

        var view = ToView(photo, photo.Position == 0, attachment!.ScanStatus == ScanStatus.Clean, await VariantValuesAsync(target.Root, cancellationToken));
        var message = target.IsVariant
            ? "Foto gravada no produto pai" + (photo.VariantAttribute is null ? "." : $", marcada como {photo.VariantAttribute}: {photo.VariantValue}.")
            : "Foto enviada.";
        return new ProductPhotoUploaded(view, target.IsVariant, message);
    }

    /// <summary>Ordem inteira numa chamada (CA 3), com a versão lida: outra pessoa mudou a galeria, 409. Tornar principal é pôr a foto em primeiro.</summary>
    public async Task<Result<ProductGalleryView>> ReorderAsync(Guid id, GalleryOrderInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (await TargetAsync(id, cancellationToken) is not { } target)
        {
            return NotFound();
        }

        var order = input.PhotoIds ?? [];
        await using var transaction = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(cancellationToken) : null;
        await LockAsync(target.Root, cancellationToken);
        var photos = await LiveAsync(target.Root, track: true, cancellationToken);
        if (!string.Equals(Version(photos), input.Version, StringComparison.Ordinal))
        {
            return Error.Conflict("photo_gallery_changed", "As fotos deste produto mudaram enquanto você editava. Recarregue e tente de novo.");
        }

        if (order.Count != photos.Count || order.Distinct().Count() != order.Count || !order.All(o => photos.Any(p => p.Id == o)))
        {
            return Error.Validation("photo_order_incomplete", "Envie a ordem com todas as fotos do produto, uma vez cada.");
        }

        Renumber(order.Select(o => photos.Single(p => p.Id == o)));
        await PublishChangedAsync(target.Root, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        if (transaction is not null)
        {
            await transaction.CommitAsync(cancellationToken);
        }

        return await ViewAsync(target, cancellationToken);
    }

    /// <summary>
    /// Marca de variação (CA 8): um atributo e um valor que existem nas variações do produto (um atributo por foto); os dois vazios tiram a marca. Valor
    /// que depois sai da grade fica guardado e aparece com o chip "Valor não existe mais na grade".
    /// </summary>
    public async Task<Result<ProductGalleryView>> SetVariantAsync(Guid id, Guid photoId, PhotoVariantInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (await TargetAsync(id, cancellationToken) is not { } target)
        {
            return NotFound();
        }

        var photo = (await LiveAsync(target.Root, track: true, cancellationToken)).FirstOrDefault(p => p.Id == photoId);
        if (photo is null)
        {
            return PhotoNotFound();
        }

        var attribute = string.IsNullOrWhiteSpace(input.Attribute) ? null : input.Attribute.Trim();
        var value = string.IsNullOrWhiteSpace(input.Value) ? null : input.Value.Trim();
        if ((attribute is null) != (value is null))
        {
            return Error.Validation("photo_variant_incomplete", "Escolha o atributo e o valor da variação, ou deixe os dois vazios.");
        }

        if (attribute is not null && !(await VariantValuesAsync(target.Root, cancellationToken)).Any(a => a.Name == attribute && a.Values.Contains(value!)))
        {
            return Error.Validation("photo_variant_value_unknown", "Escolha um valor que exista nas variações deste produto.");
        }

        photo.VariantAttribute = attribute;
        photo.VariantValue = value;
        await PublishChangedAsync(target.Root, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        return await ViewAsync(target, cancellationToken);
    }

    /// <summary>
    /// Exclusão (CA 4): a foto sai da galeria e o arquivo é apagado (depois do commit; falha ao apagar vira log, a exclusão vale); a linha do anexo fica
    /// marcada, para o envio continuar contando no limite por hora. A ordem fecha o buraco (a seguinte vira a principal). A auditoria da foto guarda quem,
    /// quando, o nome e o hash, nunca a imagem.
    /// </summary>
    public async Task<Result> DeleteAsync(Guid id, Guid photoId, CancellationToken cancellationToken = default)
    {
        if (await TargetAsync(id, cancellationToken) is not { } target)
        {
            return NotFound();
        }

        Func<CancellationToken, Task>? removeFile;
        Guid attachmentId;
        await using (var transaction = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(cancellationToken) : null)
        {
            await LockAsync(target.Root, cancellationToken);
            var photos = await LiveAsync(target.Root, track: true, cancellationToken);
            if (photos.FirstOrDefault(p => p.Id == photoId) is not { } photo)
            {
                return PhotoNotFound();
            }

            db.ProductPhotos.Remove(photo);
            Renumber(photos.Where(p => p.Id != photoId));
            attachmentId = photo.AttachmentId;
            removeFile = await attachments.RemoveCheckedAsync(Owner, target.Root, photo.AttachmentId, DeletedMarker, cancellationToken);
            await PublishChangedAsync(target.Root, cancellationToken);
            await db.SaveChangesAsync(cancellationToken);
            if (transaction is not null)
            {
                await transaction.CommitAsync(cancellationToken);
            }
        }

        if (removeFile is not null)
        {
            await DeleteFileQuietlyAsync(() => removeFile(CancellationToken.None), attachmentId);
        }

        return Result.Success();
    }

    /// <summary>Arquivo da foto, só se o anexo está na galeria do produto (ou do pai da variação) e limpo.</summary>
    public async Task<Result<AttachmentContent>> DownloadAsync(Guid id, Guid attachmentId, CancellationToken cancellationToken = default)
    {
        if (await RootAsync(id, cancellationToken) is not { } root || !await db.ProductPhotos.AnyAsync(p => p.ProductId == root && p.AttachmentId == attachmentId, cancellationToken))
        {
            return NotFound();
        }

        return await attachments.DownloadCheckedAsync(Owner, root, attachmentId, cancellationToken);
    }

    /// <summary>
    /// A foto de cada produto (CAT-10b: a principal, não mais a mais recente): a primeira limpa na ordem da galeria; na variação, a primeira limpa
    /// marcada com um valor dela, senão a primeira limpa sem marca, senão nenhuma (a foto marcada com outro valor nunca aparece nela, revisão B4).
    /// </summary>
    public async Task<IReadOnlyDictionary<Guid, Guid>> PhotosAsync(IReadOnlyCollection<(Guid ProductId, Guid? ParentId)> products, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(products);
        var roots = products.Select(p => p.ParentId ?? p.ProductId).Distinct().ToArray();
        if (roots.Length == 0)
        {
            return new Dictionary<Guid, Guid>();
        }

        var rows = await db.ProductPhotos.AsNoTracking().Where(p => roots.Contains(p.ProductId))
            .Select(p => new { p.ProductId, p.AttachmentId, p.Position, p.VariantAttribute, p.VariantValue }).ToListAsync(cancellationToken);
        var clean = await attachments.ScanStatesAsync(Owner, rows.Select(r => r.AttachmentId).ToArray(), cancellationToken);
        var usable = rows.Where(r => clean.GetValueOrDefault(r.AttachmentId)).ToList();
        var variantIds = products.Where(p => p.ParentId is not null).Select(p => p.ProductId).Distinct().ToArray();
        var attributes = variantIds.Length == 0
            ? []
            : (await db.Products.AsNoTracking().Where(p => variantIds.Contains(p.Id)).Select(p => new { p.Id, p.VariantAttributes }).ToListAsync(cancellationToken))
                .ToDictionary(p => p.Id, p => p.VariantAttributes);
        var result = new Dictionary<Guid, Guid>();
        foreach (var (productId, parentId) in products)
        {
            var mine = usable.Where(r => r.ProductId == (parentId ?? productId));
            var ordered = ProductPhotoRules.ForVariant(mine, r => (r.Position, r.VariantAttribute, r.VariantValue), attributes.GetValueOrDefault(productId));
            if (ordered.Count > 0)
            {
                result[productId] = ordered[0].AttachmentId;
            }
        }

        return result;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<ChannelPhoto>> PhotosForChannelAsync(Guid productId, Guid? variationProductId, CancellationToken cancellationToken = default)
    {
        if (await TargetAsync(productId, cancellationToken) is not { } target)
        {
            return [];
        }

        // Variação pedida direto (revisão B5): a ordem é a dela.
        var attributes = target.IsVariant ? target.Attributes : null;
        if (variationProductId is { } variation)
        {
            if (await TargetAsync(variation, cancellationToken) is not { IsVariant: true } v || v.Root != target.Root)
            {
                return [];
            }

            attributes = v.Attributes;
        }

        var photos = await db.ProductPhotos.AsNoTracking().Where(p => p.ProductId == target.Root).ToListAsync(cancellationToken);
        var clean = await attachments.ScanStatesAsync(Owner, photos.Select(p => p.AttachmentId).ToArray(), cancellationToken);
        var ordered = ProductPhotoRules.ForVariant(photos.Where(p => clean.GetValueOrDefault(p.AttachmentId) && ProductPhotoRules.ChannelFormat(p.ContentType)),
            p => (p.Position, p.VariantAttribute, p.VariantValue), attributes);
        var result = new List<ChannelPhoto>();
        foreach (var photo in ordered)
        {
            var (width, height) = await SizeAsync(photo, cancellationToken);
            result.Add(new ChannelPhoto(photo.AttachmentId, photo.ContentType, width, height, result.Count, ProductPhotoRules.TooSmall(width, height)));
        }

        return result;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<GalleryPhotoForChannel>> GalleryForChannelAsync(Guid productId, CancellationToken cancellationToken = default)
    {
        if (await RootAsync(productId, cancellationToken) is not { } root)
        {
            return [];
        }

        var photos = await db.ProductPhotos.AsNoTracking().Where(p => p.ProductId == root).OrderBy(p => p.Position).ToListAsync(cancellationToken);
        var hashes = await attachments.HashesAsync(Owner, photos.Select(p => p.AttachmentId).ToArray(), cancellationToken);
        var result = new List<GalleryPhotoForChannel>();
        foreach (var photo in photos)
        {
            if (!hashes.TryGetValue(photo.AttachmentId, out var file))
            {
                continue; // infectada na nova varredura ou com o conteúdo removido: não existe para o canal
            }

            var (width, height) = file.Clean ? await SizeAsync(photo, cancellationToken) : (photo.Width, photo.Height);
            result.Add(new GalleryPhotoForChannel(photo.AttachmentId, photo.ContentType, width, height, result.Count, file.Sha256, !file.Clean,
                ProductPhotoRules.ChannelFormat(photo.ContentType)));
        }

        return result;
    }

    /// <inheritdoc />
    public async Task<ChannelPhotoFile?> ReadForChannelAsync(Guid productId, Guid attachmentId, long maxBytes, CancellationToken cancellationToken = default)
    {
        if (maxBytes <= 0 || await RootAsync(productId, cancellationToken) is not { } root)
        {
            return null;
        }

        // Só foto da galeria deste produto, em formato de canal; o anexo precisa ser do dono "foto do produto" deste produto e estar limpo (DownloadChecked).
        var photo = await db.ProductPhotos.AsNoTracking().FirstOrDefaultAsync(p => p.ProductId == root && p.AttachmentId == attachmentId, cancellationToken);
        if (photo is null || !ProductPhotoRules.ChannelFormat(photo.ContentType))
        {
            return null;
        }

        var hashes = await attachments.HashesAsync(Owner, [attachmentId], cancellationToken);
        if (!hashes.TryGetValue(attachmentId, out var stored) || !stored.Clean || stored.Size <= 0 || stored.Size > maxBytes)
        {
            return null; // grande demais para o canal: nem começa a ler
        }

        try
        {
            var content = await attachments.DownloadCheckedAsync(Owner, root, attachmentId, cancellationToken);
            if (content.IsFailure)
            {
                return null;
            }

            // Lê direto num vetor do tamanho gravado do anexo (achado B4 da 06c): uma cópia só em memória. Arquivo maior ou menor que o gravado: fora.
            await using var stream = content.Value.Content;
            var bytes = new byte[stored.Size];
            var total = 0;
            int read;
            while (total < bytes.Length && (read = await stream.ReadAsync(bytes.AsMemory(total), cancellationToken)) > 0)
            {
                total += read;
            }

            if (total != bytes.Length || await stream.ReadAsync(new byte[1], cancellationToken) > 0)
            {
                return null;
            }

            // O arquivo no armazenamento precisa ser o que passou pelo antivírus (o hash gravado no envio).
            var hash = Convert.ToHexStringLower(SHA256.HashData(bytes));
            return string.Equals(hash, stored.Sha256, StringComparison.OrdinalIgnoreCase) ? new ChannelPhotoFile(bytes, photo.ContentType, hash) : null;
        }
        catch (IOException)
        {
            return null; // arquivo fora do armazenamento
        }
    }

    private async Task<ProductGalleryView> ViewAsync(Target target, CancellationToken ct)
    {
        var photos = await LiveAsync(target.Root, track: false, ct);
        var states = await attachments.ScanStatesAsync(Owner, photos.Select(p => p.AttachmentId).ToArray(), ct);
        var version = Version(photos);
        var values = await VariantValuesAsync(target.Root, ct);
        IReadOnlyList<ProductPhoto> shown = target.IsVariant
            ? ProductPhotoRules.ForVariant(photos, p => (p.Position, p.VariantAttribute, p.VariantValue), target.Attributes)
            : photos;
        var views = new List<ProductPhotoView>();
        foreach (var photo in shown)
        {
            var clean = states.GetValueOrDefault(photo.AttachmentId);
            if (photo.Width is null && clean)
            {
                (photo.Width, photo.Height) = await SizeAsync(photo, ct);
            }

            views.Add(ToView(photo, views.Count == 0, clean, values));
        }

        return new ProductGalleryView(target.Root, target.IsVariant, version, MaxPhotos, await attachments.RemainingUploadsAsync(ct), views, values);
    }

    /// <summary>
    /// As fotos da galeria em ordem, só as com anexo vivo (limpo ou ainda na varredura). Rastreada (antes de uma mudança, sob a trava): as linhas de anexo
    /// infectado na nova varredura ou com o conteúdo removido saem da galeria e as que ficam são renumeradas.
    /// </summary>
    private async Task<List<ProductPhoto>> LiveAsync(Guid root, bool track, CancellationToken ct)
    {
        var query = db.ProductPhotos.Where(p => p.ProductId == root);
        var photos = await (track ? query : query.AsNoTracking()).OrderBy(p => p.Position).ToListAsync(ct);
        var states = await attachments.ScanStatesAsync(Owner, photos.Select(p => p.AttachmentId).ToArray(), ct);
        var live = photos.Where(p => states.ContainsKey(p.AttachmentId)).ToList();
        if (track && live.Count != photos.Count)
        {
            db.ProductPhotos.RemoveRange(photos.Where(p => !states.ContainsKey(p.AttachmentId)));
            Renumber(live);
        }

        return live;
    }

    /// <summary>Posições contíguas a partir de 0, na ordem dada (só grava o que mudou).</summary>
    private static void Renumber(IEnumerable<ProductPhoto> ordered)
    {
        var position = 0;
        foreach (var photo in ordered)
        {
            if (photo.Position != position)
            {
                photo.Position = position;
            }

            position++;
        }
    }

    private static ProductPhotoView ToView(ProductPhoto p, bool principal, bool clean, IReadOnlyList<GalleryAttributeView> values) => new(
        p.Id, p.AttachmentId, p.Position, principal, p.FileName, p.ContentType, p.Width, p.Height, !clean, ProductPhotoRules.TooSmall(p.Width, p.Height),
        !ProductPhotoRules.ChannelFormat(p.ContentType), p.VariantAttribute, p.VariantValue,
        p.VariantAttribute is { } a && !values.Any(v => v.Name == a && v.Values.Contains(p.VariantValue ?? string.Empty)));

    /// <summary>Apagar o arquivo depois do commit não desfaz a operação (revisão B6): a falha vai para o log, com o anexo, e a resposta segue.</summary>
    private async Task DeleteFileQuietlyAsync(Func<Task> delete, Guid attachmentId)
    {
        try
        {
            await delete();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            LogFileNotDeleted(logger, attachmentId, e);
        }
    }

    /// <summary>Dimensões guardadas ou, na foto de antes da galeria, lidas do cabeçalho do arquivo limpo (sem decodificar e sem gravar).</summary>
    private async Task<(int? Width, int? Height)> SizeAsync(ProductPhoto photo, CancellationToken ct)
    {
        if (photo.Width is not null)
        {
            return (photo.Width, photo.Height);
        }

        try
        {
            var content = await attachments.DownloadCheckedAsync(Owner, photo.ProductId, photo.AttachmentId, ct);
            if (content.IsFailure)
            {
                return (null, null);
            }

            await using var stream = content.Value.Content;
            var head = new byte[HeaderBytes];
            var read = await stream.ReadAtLeastAsync(head, HeaderBytes, throwOnEndOfStream: false, ct);
            return ImageInfo.TryGetSize(head.AsSpan(0, read)) is { } size ? (size.Width, size.Height) : (null, null);
        }
        catch (IOException)
        {
            return (null, null); // arquivo fora do armazenamento: a tela mostra sem as dimensões, sem quebrar a galeria
        }
    }

    /// <summary>Atributos e valores que existem nas variações não excluídas (lidos na memória: o jsonb não é filtrado no SQL).</summary>
    private async Task<IReadOnlyList<GalleryAttributeView>> VariantValuesAsync(Guid root, CancellationToken ct)
    {
        var variants = await db.Products.AsNoTracking().Where(p => p.VariantOfProductId == root).Select(p => p.VariantAttributes).ToListAsync(ct);
        return variants.Where(v => v is not null).SelectMany(v => v!)
            .GroupBy(kv => kv.Key, StringComparer.Ordinal)
            .Select(g => new GalleryAttributeView(g.Key, g.Select(kv => kv.Value).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList()))
            .ToList();
    }

    /// <summary>
    /// Versão da galeria: resumo da ordem das fotos vivas e das marcas (muda a cada envio, ordem, marca ou exclusão; não muda quando uma foto recusada
    /// sai e as posições são refeitas), sem tocar na versão do produto.
    /// </summary>
    private static string Version(IEnumerable<ProductPhoto> photos)
    {
        var text = new StringBuilder();
        foreach (var p in photos)
        {
            text.Append(p.Id.ToString("N")).Append(':').Append(p.VariantAttribute).Append('=').Append(p.VariantValue).Append(';');
        }

        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())))[..16];
    }

    private async Task PublishChangedAsync(Guid root, CancellationToken ct)
    {
        events.Publish(new ProductChanged(root));
        foreach (var variant in await db.Products.Where(v => v.VariantOfProductId == root).Select(v => v.Id).ToListAsync(ct))
        {
            events.Publish(new ProductChanged(variant));
        }
    }

    /// <summary>Trava a linha do produto raiz: envios, ordem e exclusão da mesma galeria passam um de cada vez (teto e posições sem corrida).</summary>
    private async Task LockAsync(Guid root, CancellationToken ct) =>
        await db.Products.FromSql($"SELECT * FROM catalog_products.products WHERE id = {root} FOR UPDATE").IgnoreQueryFilters().AsNoTracking().Select(p => p.Id).ToListAsync(ct);

    private sealed record Target(Guid Root, bool IsVariant, IReadOnlyDictionary<string, string>? Attributes);

    private async Task<Target?> TargetAsync(Guid id, CancellationToken ct)
    {
        var product = await db.Products.AsNoTracking().Where(p => p.Id == id).Select(p => new { p.Id, p.VariantOfProductId, p.VariantAttributes }).FirstOrDefaultAsync(ct);
        return product is null ? null : new Target(product.VariantOfProductId ?? product.Id, product.VariantOfProductId is not null, product.VariantOfProductId is null ? null : product.VariantAttributes);
    }

    private async Task<Guid?> RootAsync(Guid id, CancellationToken ct) =>
        await db.Products.Where(p => p.Id == id).Select(p => (Guid?)(p.VariantOfProductId ?? p.Id)).FirstOrDefaultAsync(ct);

    private static Error NotFound() => Error.NotFound("product_not_found", "Produto não encontrado.");

    private static Error PhotoNotFound() => Error.NotFound("photo_not_found", "Foto não encontrada.");

    private static Error Full(int max) => Error.Validation("photo_gallery_full", $"A galeria aceita até {max} fotos.");

    /// <summary>O mesmo código e texto do limite do dono.</summary>
    public static Error TooBig() => Error.Validation("attachment.size", "O arquivo precisa ter até 5 MB.");

    [LoggerMessage(Level = LogLevel.Warning, Message = "Não foi possível apagar o arquivo do anexo {AttachmentId} da galeria; a linha já está marcada.")]
    private static partial void LogFileNotDeleted(ILogger logger, Guid attachmentId, Exception exception);
}
