using System.Globalization;
using System.Text.Json;
using BemAqui.Catalog.Contracts;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Application.Queue;
using BemAqui.Marketplaces.Domain;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Marketplaces.Application.Listings;

/// <summary>Tipos de pedido da edição e da situação do anúncio (MKT-06f) na fila do canal: chave = id do anúncio no ERP, só ids (R-17).</summary>
public static class ListingEditSyncKinds
{
    /// <summary>"Enviar alterações" (CA 2): coalescido por anúncio; a execução lê o conteúdo de agora, então só o último vai.</summary>
    public const string Update = "listing.update";

    /// <summary>Pausar, reativar ou encerrar (CA 7 a 9): a mudança pedida fica no anúncio; o pedido repetido só troca a mudança.</summary>
    public const string Status = "listing.status";

    public const string NotificationType = "marketplaces.listing_edit";
}

/// <summary>O que o ERP publicou (CA 1): o conteúdo neutro, os hashes das fotos da ficha e a impressão digital do produto na publicação.</summary>
public sealed record PublishedContentData(ListingContent Content, IReadOnlyList<string> PictureShas, ProductFingerprint? Product);

/// <summary>O que o canal mostra (CA 4): o conteúdo neutro, já limpo, e as travas do anúncio.</summary>
public sealed record ChannelContentData(ListingContent Content, ListingEditRules? Rules);

/// <summary>
/// Leitura e gravação do conteúdo publicado e do conteúdo do canal (uma linha por ficha e tipo em <c>listing_draft_channel_reads</c>), com o saneamento do texto
/// do canal (R-03): sem HTML nem link, cortado nos limites neutros; ids só na forma de id.
/// </summary>
public static class ListingContentStore
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public const int MaxPictures = 60;
    public const int MaxFeatures = 300;

    public static async Task<PublishedContentData?> PublishedAsync(IMarketplacesDb db, Guid draftId, CancellationToken cancellationToken) =>
        Parse<PublishedContentData>(await DataAsync(db, draftId, ListingDraftReadKind.Published, cancellationToken)) is { } read
            ? read with { Content = Clean(read.Content), PictureShas = (read.PictureShas ?? []).Where(ChannelPictureIds.IsSha).Take(MaxPictures).ToList() }
            : null;

    public static async Task<ChannelContentData?> ChannelAsync(IMarketplacesDb db, Guid draftId, CancellationToken cancellationToken) =>
        Parse<ChannelContentData>(await DataAsync(db, draftId, ListingDraftReadKind.ChannelContent, cancellationToken)) is { } read
            ? read with { Content = Clean(read.Content), Rules = Clean(read.Rules) }
            : null;

    public static Task SavePublishedAsync(IMarketplacesDb db, Guid draftId, PublishedContentData data, DateTimeOffset now, CancellationToken cancellationToken) =>
        ListingPublishFlow.SaveReadAsync(db, draftId, ListingDraftReadKind.Published, "published", JsonSerializer.Serialize(data, Json), now, cancellationToken);

    public static Task SaveChannelAsync(IMarketplacesDb db, Guid draftId, ChannelContentData data, DateTimeOffset now, CancellationToken cancellationToken) =>
        ListingPublishFlow.SaveReadAsync(db, draftId, ListingDraftReadKind.ChannelContent, "channel", JsonSerializer.Serialize(data, Json), now, cancellationToken);

    /// <summary>Saneia o conteúdo vindo do canal (ou guardado): título e valores limpos, descrição em texto simples, ids na forma de id, tetos de quantidade.</summary>
    public static ListingContent Clean(ListingContent? content) => content is null
        ? new ListingContent(null, null, [], null, [], null)
        : new ListingContent(
            ChannelText.Clean(content.Title, ListingDraftLimits.TitleMax),
            ChannelText.Multiline(content.Description, ListingDraftLimits.DescriptionMax),
            (content.PictureIds ?? []).Where(id => ChannelValues.IsExternalId(id) || ChannelPictureIds.IsPending(id)).Distinct(StringComparer.Ordinal).Take(MaxPictures).ToList(),
            ChannelValues.IsExternalId(content.CategoryId) ? content.CategoryId : null,
            (content.Attributes ?? []).Where(a => a is not null && ChannelValues.IsExternalId(a.AttributeId))
                .Select(a => new ListingContentFeature(a.AttributeId, ChannelValues.IsExternalId(a.ValueId) ? a.ValueId : null,
                    ChannelText.Clean(a.Value, ListingDraftLimits.AttributeValueMax)))
                .Where(a => a.ValueId is not null || a.Value is not null).DistinctBy(a => a.AttributeId, StringComparer.Ordinal).Take(MaxFeatures).ToList(),
            ChannelValues.IsExternalId(content.ListingType) ? content.ListingType : null);

    public static ListingEditRules? Clean(ListingEditRules? rules) => rules is null ? null
        : new ListingEditRules(ChannelText.Clean(rules.TitleLockedReason, ListingDraftRules.MessageMax), ChannelText.Clean(rules.CategoryLockedReason, ListingDraftRules.MessageMax),
            ChannelText.Clean(rules.ListingTypeLockedReason, ListingDraftRules.MessageMax),
            (rules.ListingTypes ?? []).Where(ChannelValues.IsExternalId).Distinct(StringComparer.Ordinal).Take(ListingPublishRules.MaxListingTypes).ToList());

    /// <summary>
    /// O conteúdo da ficha de agora em tipo neutro (CA 1): o do plano, com as fotos que ainda vão subir marcadas como novas; fotos "do canal" (trazidas para a
    /// ficha) ficam como as publicadas.
    /// </summary>
    public static ListingContent FromPlan(PublishPlan plan, ListingDraft draft, PublishedContentData? published)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(draft);
        var pictures = draft.PicturesFromChannel && published is not null
            ? published.Content.PictureIds
            : [.. plan.Data.PictureIds, .. plan.MissingPictures.Select(ChannelPictureIds.Pending)];
        return new ListingContent(plan.Data.Title ?? plan.Data.GroupName, plan.Description, pictures, plan.Data.CategoryId, Attributes(plan, draft, published),
            plan.Data.ListingType);
    }

    /// <summary>
    /// A ficha técnica de agora (CA 1). MKT-06i CA 6: na ficha adotada, o atributo lido do canal que a ficha técnica do sistema não mostra (o cache não conhece,
    /// o canal infere ou a categoria ainda não chegou) fica como lido: continua no conteúdo e nunca é apagado do canal por omissão. Só sai o que a pessoa limpou.
    /// </summary>
    public static List<ListingContentFeature> Attributes(PublishPlan plan, ListingDraft draft, PublishedContentData? published)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(draft);
        var attributes = plan.Data.Attributes.Select(a => new ListingContentFeature(a.AttributeId, a.ValueId, a.Value)).ToList();
        if (draft.AdoptedAt is null || published is null)
        {
            return attributes;
        }

        var fields = plan.Specs.Sheet?.Fields.GroupBy(f => f.Attribute.Id, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        var current = attributes.Select(a => a.AttributeId).ToHashSet(StringComparer.Ordinal);
        foreach (var kept in published.Content.Attributes.Where(a => !current.Contains(a.AttributeId)))
        {
            if (fields is not null && fields.TryGetValue(kept.AttributeId, out var field) && !field.Locked && !field.Filled)
            {
                continue;
            }

            attributes.Add(kept);
        }

        return attributes;
    }

    /// <summary>Os hashes das fotos da ficha de agora (para comparar a galeria escolhida com a publicada).</summary>
    public static IReadOnlyList<string> PictureShas(PublishPlan plan) => plan.Media.Selection.Selected.Select(p => p.Sha256).ToList();

    private static async Task<string?> DataAsync(IMarketplacesDb db, Guid draftId, ListingDraftReadKind kind, CancellationToken cancellationToken) =>
        await db.ListingDraftChannelReads.AsNoTracking().Where(r => r.DraftId == draftId && r.Kind == kind).Select(r => r.Data).FirstOrDefaultAsync(cancellationToken);

    private static T? Parse<T>(string? data)
        where T : class
    {
        if (string.IsNullOrWhiteSpace(data) || data.Length > ListingDraftChannelRead.DataMax)
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<T>(data, Json);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

/// <summary>Ids de foto no conteúdo: o id do canal, ou a marca da foto da ficha que ainda vai subir (<c>+</c> e o hash), só para comparar.</summary>
public static class ChannelPictureIds
{
    public static string Pending(string sha) => "+" + sha;

    public static bool IsPending(string? id) => id is { Length: 65 } && id[0] == '+' && IsSha(id[1..]);

    public static bool IsSha(string? value) => value is { Length: 64 } && value.All(c => c is (>= '0' and <= '9') or (>= 'a' and <= 'f'));
}

/// <summary>
/// A impressão digital do produto que a ficha usa (MKT-06f CA 6): nome, descrição de venda, galeria (os hashes, na ordem), marca e embalagem, pelo Catálogo.
/// Produto que não existe mais: nulo.
/// </summary>
public sealed class ListingProductFingerprints(ListingDraftProducts products, IProductPhotos photos)
{
    public async Task<ProductFingerprint?> OfAsync(Guid productId, CancellationToken cancellationToken = default)
    {
        var product = await products.FindAsync(productId, cancellationToken);
        if (product is null)
        {
            return null;
        }

        var gallery = (await photos.GalleryForChannelAsync(productId, cancellationToken)).OrderBy(p => p.Position).Select(p => p.Sha256);
        var package = product.Package is { } p
            ? string.Join('|', p.WeightG.ToString(CultureInfo.InvariantCulture), p.HeightCm.ToString(CultureInfo.InvariantCulture), p.WidthCm.ToString(CultureInfo.InvariantCulture),
                p.LengthCm.ToString(CultureInfo.InvariantCulture))
            : null;
        return ProductFingerprint.Of(product.Description, product.SaleDescription, gallery, product.Brand, product.BrandNone, package);
    }
}

/// <summary>
/// O ponto de partida da comparação (MKT-06f): grava o conteúdo publicado (com as fotos e a impressão digital do produto) e marca o anúncio com o conteúdo
/// conhecido no canal. Chamado quando a publicação termina e quando as alterações são aceitas.
/// </summary>
public sealed class ListingContentBaseline(IMarketplacesDb db, ListingProductFingerprints fingerprints, ConnectorResolver connectors, TimeProvider clock)
{
    public async Task RecordAsync(
        ChannelAccount account, ListingDraft draft, Guid listingId, ListingContent content, IReadOnlyList<string> pictureShas, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(account);
        ArgumentNullException.ThrowIfNull(draft);
        var now = clock.GetUtcNow();
        var clean = ListingContentStore.Clean(content);
        var product = await fingerprints.OfAsync(draft.ProductId, cancellationToken);
        await ListingContentStore.SavePublishedAsync(db, draft.Id, new PublishedContentData(clean, pictureShas, product), now, cancellationToken);
        var listing = await db.Listings.FirstOrDefaultAsync(l => l.Id == listingId && l.AccountId == account.Id, cancellationToken);
        if (listing is not null)
        {
            listing.ContentKnown(connectors.ContentHashOf(account.Channel, clean));
            await db.SaveChangesAsync(cancellationToken);
        }
    }
}

/// <summary>
/// O conteúdo lido do canal (MKT-06f CA 4, R-22): a importação e a reconsulta por aviso trazem o conteúdo do anúncio publicado pelo sistema; o conteúdo e as
/// travas ficam guardados para a ficha; impressão digital diferente da conhecida vira "Alterado no canal" (aviso a quem publicou e evento informativo na Saúde).
/// <b>Nada é enviado</b>: a pessoa escolhe "Trazer para a ficha" ou "Reenviar a ficha". Com alterações a caminho (enviadas pelo ERP), a diferença não conta.
/// </summary>
public sealed class ListingContentWatcher(IMarketplacesDb db, ListingPublishNotices notices, TimeProvider clock)
{
    public async Task ObserveAsync(Func<ListingContent, string> contentHash, Guid accountId, IReadOnlyCollection<ListingData?> items, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(contentHash);
        ArgumentNullException.ThrowIfNull(items);
        var read = items.Where(i => i?.Content is not null && ChannelValues.IsExternalId(i.ExternalId)).Select(i => i!)
            .DistinctBy(i => i.ExternalId, StringComparer.Ordinal).ToDictionary(i => i.ExternalId, StringComparer.Ordinal);
        if (read.Count == 0)
        {
            return;
        }

        var ids = read.Keys.ToArray();
        var listings = await db.Listings.Where(l => l.AccountId == accountId && ids.Contains(l.ExternalId)
            && (l.Origin == ListingOrigin.PublishedBySystem || l.Origin == ListingOrigin.Adopted) && l.DraftId != null
            && l.RemovedAt == null).ToListAsync(cancellationToken);
        foreach (var listing in listings)
        {
            var data = read[listing.ExternalId];
            var draftId = listing.DraftId!.Value;
            var draft = await db.ListingDrafts.AsNoTracking().FirstOrDefaultAsync(d => d.Id == draftId && d.AccountId == accountId && !d.IsDeleted, cancellationToken);
            if (draft is null)
            {
                continue;
            }

            var now = clock.GetUtcNow();
            var content = ListingContentStore.Clean(data.Content);
            await ListingContentStore.SaveChannelAsync(db, draftId, new ChannelContentData(content, ListingContentStore.Clean(data.EditRules)), now, cancellationToken);
            var hash = contentHash(content);
            if (listing.ChannelContentHash is null)
            {
                // Publicado antes desta história (ou o ponto de partida não foi gravado): o que o canal mostra agora é o conhecido.
                if (await ListingContentStore.PublishedAsync(db, draftId, cancellationToken) is null)
                {
                    await ListingContentStore.SavePublishedAsync(db, draftId, new PublishedContentData(content, [], null), now, cancellationToken);
                }

                listing.ContentKnown(hash);
                await db.SaveChangesAsync(cancellationToken);
                continue;
            }

            if (string.Equals(hash, listing.ChannelContentHash, StringComparison.Ordinal))
            {
                if (listing.ChangedInChannelAt is not null)
                {
                    listing.ContentKnown(hash);
                    await db.SaveChangesAsync(cancellationToken);
                    await notices.ResolveChangedAsync(accountId, draftId, cancellationToken);
                }

                continue;
            }

            if (draft.ChannelUpdateAt is not null || !listing.MarkChangedInChannel(now))
            {
                continue;
            }

            await db.SaveChangesAsync(cancellationToken);
            await notices.RecordAsync(accountId, draftId, HealthKinds.ListingChangedInChannel, HealthSeverity.Info,
                "O anúncio foi alterado direto no canal: escolha na ficha entre trazer para a ficha ou reenviar a ficha.", cancellationToken);
            await notices.NotifyAsync(draft, "Anúncio alterado no canal: confira na ficha", "changed:" + now.UtcTicks.ToString(CultureInfo.InvariantCulture), cancellationToken);
        }
    }
}

/// <summary>
/// O produto da ficha publicada mudou (MKT-06f CA 6, R-21): os campos que a ficha usa (nome, descrição de venda, galeria, marca, embalagem) são comparados com a
/// impressão digital da publicação; diferente, a ficha ganha "O produto mudou" com os campos. Nada é enviado; estoque e preço seguem pelas chaves.
/// </summary>
public sealed class ListingProductWatcher(IMarketplacesDb db, ListingProductFingerprints fingerprints, TimeProvider clock)
{
    public async Task CheckAsync(Guid productId, CancellationToken cancellationToken = default)
    {
        var drafts = await db.ListingDrafts.Where(d => d.ProductId == productId && !d.IsDeleted
            && (d.Status == ListingDraftStatus.Published || d.Status == ListingDraftStatus.UnderReview)).ToListAsync(cancellationToken);
        if (drafts.Count == 0)
        {
            return;
        }

        var current = await fingerprints.OfAsync(productId, cancellationToken);
        if (current is null)
        {
            return;
        }

        var changed = false;
        foreach (var draft in drafts)
        {
            if ((await ListingContentStore.PublishedAsync(db, draft.Id, cancellationToken))?.Product is not { } baseline)
            {
                continue;
            }

            var fields = current.ChangedFrom(baseline);
            if (fields.Count > 0)
            {
                changed |= draft.MarkProductChanged(fields, clock.GetUtcNow());
            }
            else if (draft.ProductChangedAt is not null)
            {
                draft.ClearProductChanged();
                changed = true;
            }
        }

        if (changed)
        {
            try
            {
                await db.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateConcurrencyException)
            {
                // A ficha mudou no meio (a pessoa salvou): o próximo aviso do produto confere de novo.
                db.ChangeTracker.Clear();
            }
        }
    }
}
