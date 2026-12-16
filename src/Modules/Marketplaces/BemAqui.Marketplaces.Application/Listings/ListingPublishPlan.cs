using System.Text.Json;
using BemAqui.BuildingBlocks.Notifications;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Application.Queue;
using BemAqui.Marketplaces.Application.Stock;
using BemAqui.Marketplaces.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace BemAqui.Marketplaces.Application.Listings;

/// <summary>Tipos de pedido de publicar (MKT-06d) na fila do canal: todos com a prioridade de publicação (a mais baixa, R-08), chave = id da ficha, só ids (R-17).</summary>
public static class ListingPublishSyncKinds
{
    /// <summary>Publicar a ficha (CA 4): relê, sobe as fotos que faltam, valida, cria e envia a descrição. Nunca repete a criação às cegas (R-05).</summary>
    public const string Publish = "listing.publish";

    /// <summary>"Conferindo no canal" (CA 7): procura o anúncio pelo SKU e pela chave da tentativa, em 1, 5, 15 e 60 minutos.</summary>
    public const string Check = "listing.check";

    /// <summary>A revisão do canal (CA 10 e 11): situação, motivo e como corrigir.</summary>
    public const string Moderation = "listing.moderation";

    /// <summary>A tarifa estimada por tipo de anúncio para a prévia (CA 2).</summary>
    public const string Fees = "listing.fees";

    /// <summary>A rodada da conferência (1 a 4) no <c>payload</c> do <see cref="Check"/>.</summary>
    public const string RoundPayloadKey = "round";

    public const string NotificationType = "marketplaces.listing_publish";
}

/// <summary>Parâmetros de publicar (seção <c>Marketplaces:Publish</c>).</summary>
public sealed class ListingPublishOptions
{
    public const string Section = "Marketplaces:Publish";

    /// <summary>
    /// Publicar (e "Tentar de novo") pede o código do autenticador no ato. Padrão desligado: a recomendação do PO é publicar sem 2FA e pedir 2FA só para encerrar
    /// (06f); <b>depende da confirmação do PO</b>. Ligar é só esta chave (<c>Marketplaces:Publish:RequireTwoFactor=true</c>): a tela já pede o código quando a
    /// prévia diz <c>twoFactorRequired</c>.
    /// </summary>
    public bool RequireTwoFactor { get; set; }
}

/// <summary>
/// O que vai ao canal numa publicação, calculado na hora (MKT-06d CA 2, 4a e 6, R-11): as pendências de agora, o preço da tabela da conta (2 casas) e o mínimo, a
/// quantidade (o estoque publicado, inteiro, nunca negativo), o disponível, os ids das fotos já no canal (e as que faltam), a descrição e o anúncio em tipo
/// neutro. Nunca grava e nunca chama o canal.
/// </summary>
public sealed record PublishPlan(
    ListingDraftData Data, decimal? Price, decimal? Minimum, int Quantity, decimal? Available, IReadOnlyList<DraftIssue> Issues, DraftSpecState Specs, DraftMediaState Media,
    IReadOnlyList<string> MissingPictures, string? Description, string ContentFingerprint)
{
    /// <summary>MKT-06e: a ficha é de pai de grade (o que vai ao canal são as variações marcadas).</summary>
    public bool Grade { get; init; }

    /// <summary>
    /// MKT-06f (revisão M2): a impressão digital só do conteúdo da ficha (ficha técnica, fotos escolhidas, descrição, SKU e, na grade, o formato), <b>sem</b> preço, quantidade e ids das fotos no canal, que mudam sozinhos. É a que "Enviar alterações" confirma.
    /// </summary>
    public string BaseFingerprint { get; init; } = string.Empty;

    /// <summary>MKT-06e: as variações marcadas, cada uma com o que vai ao canal (no formato família, um anúncio por variação).</summary>
    public IReadOnlyList<PlannedVariant> Variants { get; init; } = [];

    /// <summary>MKT-06e: o formato da conta no cálculo (o perfil gravado).</summary>
    public VariationShape? Shape { get; init; }

    /// <summary>
    /// Tudo certo para chamar o canal: sem pendência, com preço e mínimo, preço não abaixo do mínimo e estoque publicado de 1 ou mais (P6-08). MKT-06e: com grade,
    /// toda variação marcada passa na mesma regra (preço, mínimo e estoque <b>dela</b>).
    /// </summary>
    public bool Publishable => Issues.Count == 0 && Price is > 0m && Minimum is { } min && !BemAqui.SharedKernel.PriceFloor.IsBelow(Price.Value, min) && Quantity >= 1
        && (!Grade || (Variants.Count > 0 && Variants.All(v => v.View.Publishable && v.View.Facts.Minimum is { } own
            && !BemAqui.SharedKernel.PriceFloor.IsBelow(v.View.Price!.Value, own))));
}

/// <summary>Uma variação marcada no plano (MKT-06e CA 4): a leitura, o que vai ao canal (anúncio com variações) e o anúncio dela (formato família).</summary>
public sealed record PlannedVariant(VariantView View, ListingDraftVariationData Data, ListingDraftData Listing, string Fingerprint);

/// <summary>Monta o <see cref="PublishPlan"/> de uma ficha, só pelos contratos e pelo que a ficha já sabe (pendências, ficha técnica, fotos e descrição).</summary>
public sealed class ListingPublishPlanner(
    ListingDraftIssueCalculator issues, ListingSpecReader specs, ListingMediaReader media, ListingVariationReader variations, BemAqui.Catalog.Contracts.IProductPhotos photos)
{
    /// <summary>Teto de segurança da quantidade enviada (não é número de canal): nunca estoura o inteiro do contrato.</summary>
    public const int MaxQuantity = 999_999;

    public async Task<PublishPlan> PlanAsync(ChannelAccount account, ListingDraft draft, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(account);
        ArgumentNullException.ThrowIfNull(draft);
        var current = await issues.CurrentAsync(account, draft, cancellationToken);
        var facts = (await issues.FactsAsync(account, [draft], cancellationToken))[draft.Id];
        var spec = await specs.LoadAsync(account, draft, cancellationToken);
        var mediaState = await media.LoadAsync(account, draft, cancellationToken);

        // Valores conferidos contra os tetos antes de qualquer conta: preço até o teto do canal, quantidade inteira e limitada.
        decimal? price = facts.Price is { } p && p > 0m && p <= PublishedPriceMath.ChannelPriceMax ? PublishedPriceMath.Target(p, 1) : null;
        var quantity = facts.PublishedStock is { } stock && stock > 0m ? (int)Math.Min(Math.Floor(stock), MaxQuantity) : 0;
        var pictureIds = new List<string>();
        var missing = new List<string>();
        var selected = mediaState.Rules.UsesPictures ? mediaState.Selection.Selected : Array.Empty<MediaPhoto>();
        foreach (var photo in selected)
        {
            if (mediaState.ChannelPictures.TryGetValue(photo.Sha256, out var sent) && sent.Status == ChannelPictureStatus.Sent && sent.ExternalId is { } id)
            {
                pictureIds.Add(id);
            }
            else if (sent is null)
            {
                missing.Add(photo.Sha256);
            }
        }

        var description = ChannelText.Multiline(mediaState.Description, mediaState.Rules.DescriptionLimit);
        var data = new ListingDraftData(draft.Title, draft.GroupName, draft.CategoryId, ListingSpecReader.Features(spec.Sheet), draft.Condition, draft.WarrantyMonths,
            draft.ManufacturingDays, draft.ListingType, pictureIds, draft.Sku, price ?? 0m, quantity, []);
        var fingerprint = ListingPublishRules.ContentHash(
            [spec.Fingerprint, string.Join(',', mediaState.Selection.Selected.Select(s => s.Sha256)), description, draft.Sku]);
        if (!draft.HasGrade)
        {
            return new PublishPlan(data, price, facts.Minimum, quantity, facts.Available, current, spec, mediaState, missing, description, fingerprint)
            {
                BaseFingerprint = fingerprint,
            };
        }

        // MKT-06e: o pai de grade publica as variações marcadas; cada uma com preço, mínimo e estoque próprios, nunca escolhidos pelo ERP (R-11).
        var state = (await variations.LoadAsync(account, [draft], new Dictionary<Guid, SpecCategory?> { [draft.Id] = spec.Category }, cancellationToken))
            .GetValueOrDefault(draft.Id);
        var planned = state is null ? [] : await VariantsAsync(draft, state, data, mediaState, pictureIds, cancellationToken);
        var shown = planned.Where(v => v.View.Price is not null).ToList();
        var gradePrice = shown.Count == 0 ? (decimal?)null : shown.Min(v => v.View.Price!.Value);
        var minima = planned.Where(v => v.View.Facts.Minimum is not null).Select(v => v.View.Facts.Minimum!.Value).ToList();
        var gradeMinimum = minima.Count == planned.Count && minima.Count > 0 ? minima.Min() : (decimal?)null;
        var gradeQuantity = (int)Math.Min(planned.Sum(v => (long)v.View.Quantity), MaxQuantity);
        var gradeFingerprint = ListingPublishRules.ContentHash([fingerprint, state?.Shape?.ToString() ?? "-", .. planned.Select(v => v.Fingerprint)]);
        var gradeData = data with { Price = gradePrice ?? 0m, Quantity = gradeQuantity, Variations = planned.Select(v => v.Data).ToList() };
        return new PublishPlan(gradeData, gradePrice, gradeMinimum, gradeQuantity, null, current, spec, mediaState, missing, description, gradeFingerprint)
        {
            Grade = true, Variants = planned, Shape = state?.Shape,
            // As variações não vão no "Enviar alterações" (CA 3 adiado), e a marcada por padrão depende do estoque: ficam fora da base.
            BaseFingerprint = ListingPublishRules.ContentHash([fingerprint, state?.Shape?.ToString() ?? "-"]),
        };
    }

    /// <summary>
    /// O que vai ao canal por variação marcada (CA 4): SKU = código da variação, código de barras e embalagem dela (sem embalagem, a do pai), os atributos
    /// ligados, as fotos (as marcadas com o valor dela primeiro, só as escolhidas na ficha, até o teto por variação) e, no formato família, o anúncio dela com a
    /// ficha técnica do pai mais os atributos da variação.
    /// </summary>
    private async Task<List<PlannedVariant>> VariantsAsync(
        ListingDraft draft, DraftVariationState state, ListingDraftData parent, DraftMediaState mediaState, IReadOnlyList<string> parentPictures, CancellationToken cancellationToken)
    {
        var chosen = (mediaState.Rules.UsesPictures ? mediaState.Selection.Selected : []).GroupBy(p => p.AttachmentId).ToDictionary(g => g.Key, g => g.First().Sha256);
        var parentPackage = state.Grade.Parent.Package;
        var result = new List<PlannedVariant>();
        foreach (var view in state.Variants.Where(v => v.Selected))
        {
            var product = view.Variant.Product;
            var order = chosen.Count == 0 ? []
                : (await photos.PhotosForChannelAsync(draft.ProductId, product.ProductId, cancellationToken)).Select(p => p.AttachmentId).ToList();
            var pictureIds = ListingVariationRules.Pictures(order, chosen, state.MaxPictures)
                .Select(sha => mediaState.ChannelPictures.TryGetValue(sha, out var sent) && sent.Status == ChannelPictureStatus.Sent ? sent.ExternalId : null)
                .Where(id => id is not null).Select(id => id!).ToList();
            var attributes = view.Values.Where(v => v.ChannelValue is not null || v.ValueId is not null)
                .Select(v => new ListingDraftFeature(v.AttributeId ?? ListingDraftText.Line(v.Name, ListingVariationRules.NameMax) ?? v.Name, v.ValueId, v.ChannelValue)).ToList();
            var package = (product.Package ?? parentPackage) is { } p ? new ListingDraftPackage(p.WeightG, p.HeightCm, p.WidthCm, p.LengthCm) : null;
            var barcode = ChannelValues.IsExternalId(product.Gtin) ? product.Gtin : null;
            var sku = ListingDraftText.Line(view.Variant.Code, ListingDraftLimits.SkuMax) ?? string.Empty;
            var data = new ListingDraftVariationData(sku, attributes, pictureIds, view.Price ?? 0m, view.Quantity) { Barcode = barcode, Package = package };
            var listing = parent with
            {
                Attributes = [.. parent.Attributes, .. attributes], PictureIds = pictureIds.Count > 0 ? pictureIds : parentPictures, Sku = sku,
                Price = view.Price ?? 0m, Quantity = view.Quantity, Variations = [], Barcode = barcode, Package = package,
            };
            var fingerprint = string.Join('|', sku, (view.Price ?? 0m).ToString(System.Globalization.CultureInfo.InvariantCulture),
                view.Quantity.ToString(System.Globalization.CultureInfo.InvariantCulture), string.Join(',', attributes.Select(a => a.AttributeId + "=" + (a.ValueId ?? a.Value))),
                string.Join(',', pictureIds));
            result.Add(new PlannedVariant(view, data, listing, fingerprint));
        }

        return result;
    }
}

/// <summary>
/// O anúncio criado (ou achado pela conferência) entra no ERP numa transação (MKT-06d CA 5): o anúncio com origem "publicado pelo sistema" e a ficha, o vínculo
/// confirmado com a fonte <c>Published</c> e 1 por unidade vendida, o estado publicado de estoque e preço, e a ficha com a situação lida do canal e a impressão
/// digital do conteúdo. O estado publicado (revisão M3) grava como publicado <b>o que o canal mostra</b> e como alvo o plano de agora (com o mínimo): diferente,
/// fica "Aguardando envio" para o envio de preço e de estoque, nunca "Em dia" com valor que o canal não tem. <b>Nenhum lançamento</b> financeiro, fiscal nem de estoque nasce aqui (CA 6). Depois: a descrição vai pela fila.
/// </summary>
public sealed class ListingPublishAdopter(
    IMarketplacesDb db, PublishedStateStore states, IOptions<ListingImportOptions> options, ISyncQueue queue, ListingPublishNotices notices, TimeProvider clock)
{
    /// <summary>Devolve falso quando o anúncio do canal não passa no saneamento (id, vendedor, link): nada é gravado.</summary>
    public async Task<bool> AdoptAsync(
        ChannelAccount account, ListingDraft draft, ListingData data, IReadOnlyCollection<string> channelHosts, decimal price, decimal? minimum, int quantity, string contentHash,
        IReadOnlyList<PlannedVariant>? variants = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(account);
        ArgumentNullException.ThrowIfNull(draft);
        var sanitized = ListingSanitizer.Sanitize(data, account.SellerId, channelHosts, options.Value);
        if (sanitized.Snapshot is not { } snapshot)
        {
            return false;
        }

        var now = clock.GetUtcNow();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var listing = await db.Listings.FirstOrDefaultAsync(l => l.AccountId == account.Id && l.ExternalId == snapshot.ExternalId, cancellationToken);
        if (listing is null)
        {
            listing = Listing.Create(account.Id, snapshot, snapshot.Hash(), false, now);
            db.Listings.Add(listing);
        }

        if (!listing.MarkPublishedBy(draft.Id))
        {
            return false; // o anúncio já é de outra ficha: resposta fora do esperado
        }

        await db.SaveChangesAsync(cancellationToken);
        var listingId = listing.Id;
        var by = draft.PublishedBy ?? Guid.Empty;
        if (draft.HasGrade)
        {
            // MKT-06e CA 6: o pai de grade não é vendido; cada variação do canal entra vinculada ao produto da variação, pelo SKU (o código da variação).
            await LinkVariationsAsync(account, draft, listingId, variants ?? [], by, now, cancellationToken);
            return await FinishAsync(account, draft, snapshot.Status == ListingStatus.UnderReview, contentHash, now, transaction, cancellationToken);
        }

        var link = await db.ListingLinks.FirstOrDefaultAsync(k => k.ListingId == listingId && k.VariationId == null && !k.IsDeleted, cancellationToken);
        if (link is null)
        {
            link = ListingLink.Confirm(account.Id, listingId, null, draft.ProductId, 1, ListingLinkSource.Published, by, now);
            db.ListingLinks.Add(link);
        }
        else if (!link.IsConfirmed || link.ProductId != draft.ProductId || link.UnitsPerSale != 1)
        {
            link.SetConfirmed(draft.ProductId, 1, ListingLinkSource.Published, by, now);
        }

        await db.SaveChangesAsync(cancellationToken);
        var state = await states.EnsureAsync(link.Id, cancellationToken);
        ApplyPublished(state, snapshot.ChannelPrice, snapshot.ChannelQuantity, price, minimum, quantity, now);
        await states.SaveAsync(cancellationToken);

        return await FinishAsync(account, draft, snapshot.Status == ListingStatus.UnderReview, contentHash, now, transaction, cancellationToken);
    }

    private async Task<bool> FinishAsync(
        ChannelAccount account, ListingDraft draft, bool underReview, string contentHash, DateTimeOffset now,
        Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction transaction, CancellationToken cancellationToken)
    {
        var moved = draft.MarkCreated(underReview, contentHash, now);
        if (moved.IsFailure)
        {
            return false;
        }

        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        // Depois de gravado: a descrição vai junto com a publicação (06c CA 10), e a revisão em andamento é lida em alguns minutos.
        await queue.EnqueueAsync(new SyncEnqueueRequest(account.Id, ListingMediaSyncKinds.Description, draft.Id.ToString(), SyncRequestOrigin.System), cancellationToken);
        if (draft.Status == ListingDraftStatus.UnderReview)
        {
            await queue.EnqueueAsync(new SyncEnqueueRequest(account.Id, ListingPublishSyncKinds.Moderation, draft.Id.ToString(), SyncRequestOrigin.System,
                NotBefore: now + TimeSpan.FromMinutes(5)), cancellationToken);
        }

        await notices.ResolveAsync(account.Id, draft.Id, cancellationToken);
        return true;
    }

    /// <summary>
    /// MKT-06e CA 7: um anúncio da família (uma variação) entra no ERP numa transação: o anúncio com origem "publicado pelo sistema" e a ficha, o vínculo
    /// confirmado (fonte <c>Published</c>) com o produto da variação, o estado publicado (o que o canal mostra; alvo = o plano) e a linha da variação "Publicada".
    /// A ficha só sai de "Publicando" quando a família termina. Devolve falso quando o anúncio não passa no saneamento ou já é de outra ficha.
    /// </summary>
    public async Task<bool> AdoptVariationAsync(
        ChannelAccount account, ListingDraft draft, ListingDraftVariation row, PlannedVariant planned, ListingData data, IReadOnlyCollection<string> channelHosts,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(account);
        ArgumentNullException.ThrowIfNull(draft);
        ArgumentNullException.ThrowIfNull(row);
        ArgumentNullException.ThrowIfNull(planned);
        var sanitized = ListingSanitizer.Sanitize(data, account.SellerId, channelHosts, options.Value);
        if (sanitized.Snapshot is not { } snapshot)
        {
            return false;
        }

        var now = clock.GetUtcNow();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var listing = await db.Listings.FirstOrDefaultAsync(l => l.AccountId == account.Id && l.ExternalId == snapshot.ExternalId, cancellationToken);
        var productId = planned.View.Variant.Product.ProductId;
        if (listing is null)
        {
            listing = Listing.Create(account.Id, snapshot, snapshot.Hash(), false, now);
            db.Listings.Add(listing);
        }
        else
        {
            // Revisão M2: o anúncio já ligado (confirmado) a outro produto nunca é religado a esta variação (SKU repetido ou procura que achou o da irmã).
            var existingId = listing.Id;
            if (await db.ListingLinks.AnyAsync(k => k.ListingId == existingId && k.VariationId == null && !k.IsDeleted && k.Status == ListingLinkStatus.Confirmed
                    && k.ProductId != productId, cancellationToken))
            {
                return false;
            }
        }

        if (!listing.MarkPublishedBy(draft.Id))
        {
            return false;
        }

        await db.SaveChangesAsync(cancellationToken);
        var listingId = listing.Id;
        var by = draft.PublishedBy ?? Guid.Empty;
        var link = await db.ListingLinks.FirstOrDefaultAsync(k => k.ListingId == listingId && k.VariationId == null && !k.IsDeleted, cancellationToken);
        if (link is null)
        {
            link = ListingLink.Confirm(account.Id, listingId, null, productId, 1, ListingLinkSource.Published, by, now);
            db.ListingLinks.Add(link);
        }
        else if (!link.IsConfirmed || link.ProductId != productId || link.UnitsPerSale != 1)
        {
            link.SetConfirmed(productId, 1, ListingLinkSource.Published, by, now);
        }

        await db.SaveChangesAsync(cancellationToken);
        var state = await states.EnsureAsync(link.Id, cancellationToken);
        ApplyPublished(state, snapshot.ChannelPrice, snapshot.ChannelQuantity, planned.View.Price ?? 0m, planned.View.Facts.Minimum, planned.View.Quantity, now);
        await states.SaveAsync(cancellationToken);
        row.MarkPublished(snapshot.ExternalId, now);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    /// <summary>
    /// MKT-06e CA 6: as variações do anúncio criado ganham o vínculo confirmado (fonte <c>Published</c>) com o produto da variação, achadas pelo SKU, e o estado
    /// publicado por variação. Variação marcada que o canal não devolveu fica "Não publicada" com o motivo; a do canal sem par fica sem vínculo (a sugestão de
    /// vínculo de sempre cuida dela).
    /// </summary>
    private async Task LinkVariationsAsync(
        ChannelAccount account, ListingDraft draft, Guid listingId, IReadOnlyList<PlannedVariant> variants, Guid by, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var draftId = draft.Id;
        var rows = await db.ListingDraftVariations.Where(v => v.DraftId == draftId).ToDictionaryAsync(v => v.ProductId, cancellationToken);
        var channel = await db.ListingVariations.Where(v => v.ListingId == listingId && v.RemovedAt == null).ToListAsync(cancellationToken);
        var links = await db.ListingLinks.Where(k => k.ListingId == listingId && k.VariationId != null && !k.IsDeleted).ToListAsync(cancellationToken);
        var groups = variants.GroupBy(v => v.Data.Sku.Trim(), StringComparer.OrdinalIgnoreCase).ToList();
        var bySku = groups.Where(g => g.Key.Length > 0 && g.Count() == 1).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        // Revisão M2: SKU vazio ou repetido não acha o par no canal; a variação fica "Não publicada" com o motivo, nunca "Na fila" para sempre.
        foreach (var clash in groups.Where(g => g.Key.Length == 0 || g.Count() > 1).SelectMany(g => g))
        {
            rows.GetValueOrDefault(clash.View.Variant.Product.ProductId)?.MarkFailed(ListingVariationRules.SkuClashNote, now);
        }
        var done = new List<(ListingLink Link, PlannedVariant Planned, ListingVariation Variation)>();
        foreach (var variation in channel)
        {
            if (variation.SellerSku?.Trim() is not { Length: > 0 } sku || !bySku.Remove(sku, out var planned))
            {
                continue;
            }

            var productId = planned.View.Variant.Product.ProductId;
            var link = links.FirstOrDefault(k => k.VariationId == variation.Id);
            if (link is null)
            {
                link = ListingLink.Confirm(account.Id, listingId, variation.Id, productId, 1, ListingLinkSource.Published, by, now);
                db.ListingLinks.Add(link);
            }
            else if (!link.IsConfirmed || link.ProductId != productId || link.UnitsPerSale != 1)
            {
                link.SetConfirmed(productId, 1, ListingLinkSource.Published, by, now);
            }

            rows.GetValueOrDefault(productId)?.MarkPublished(variation.ExternalId, now);
            done.Add((link, planned, variation));
        }

        foreach (var missing in bySku.Values)
        {
            rows.GetValueOrDefault(missing.View.Variant.Product.ProductId)?.MarkFailed("O canal não devolveu esta variação no anúncio.", now);
        }

        await db.SaveChangesAsync(cancellationToken);
        foreach (var (link, planned, variation) in done)
        {
            var state = await states.EnsureAsync(link.Id, cancellationToken);
            ApplyPublished(state, variation.ChannelPrice, variation.ChannelQuantity, planned.View.Price ?? 0m, planned.View.Facts.Minimum, planned.View.Quantity, now);
        }

        await states.SaveAsync(cancellationToken);
    }

    /// <summary>
    /// M3: publicado = o que o canal mostra (valor lido e na forma; fora da forma, nada é dado como publicado); alvo = o plano. Preço sem mínimo fica fora do envio;
    /// alvo abaixo do mínimo, "Abaixo do mínimo"; publicado diferente do alvo, "Aguardando envio". Estoque igual: "Em dia"; diferente ou não lido: "Aguardando envio".
    /// </summary>
    public static void ApplyPublished(PublishedState state, decimal? channelPrice, decimal? channelQuantity, decimal price, decimal? minimum, int quantity, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(state);
        state.Recalculated(quantity, now);
        decimal? shown = channelQuantity is { } q && q >= 0m && q <= ListingPublishPlanner.MaxQuantity && decimal.Truncate(q) == q ? q : null;
        if (shown is { } value)
        {
            state.Published(value, now);
        }

        if (shown != quantity)
        {
            state.Resend();
        }

        state.PriceCalculated(price, minimum, null, now);
        if (PublishedPriceMath.IsReadable(channelPrice))
        {
            state.PricePublishedAs(channelPrice!.Value, now);
        }

        if (minimum is not { } min)
        {
            state.PriceSkip(PriceSkipReasons.NoMinimumPrice);
        }
        else if (BemAqui.SharedKernel.PriceFloor.IsBelow(price, min))
        {
            state.PriceBelowMinimum();
        }
        else
        {
            state.PricePending();
        }
    }
}

/// <summary>Os avisos da publicação: a Saúde da integração (referência = a ficha) e o aviso a quem publicou, uma vez por ficha e assunto.</summary>
public sealed class ListingPublishNotices(IChannelHealth health, INotificationService notifications)
{
    public Task RecordAsync(Guid accountId, Guid draftId, string kind, HealthSeverity severity, string message, CancellationToken cancellationToken = default) =>
        health.RecordAsync(accountId, kind, draftId.ToString(), severity, message, cancellationToken);

    /// <summary>A publicação terminou bem: os alertas de conferência e de dobro da ficha fecham.</summary>
    public async Task ResolveAsync(Guid accountId, Guid draftId, CancellationToken cancellationToken = default)
    {
        await health.ResolveAsync(accountId, HealthKinds.ListingPublishChecking, draftId.ToString(), cancellationToken);
        await health.ResolveAsync(accountId, HealthKinds.ListingPossibleDuplicate, draftId.ToString(), cancellationToken);
        await health.ResolveAsync(accountId, HealthKinds.ListingChannelRejected, draftId.ToString(), cancellationToken);
    }

    /// <summary>MKT-06f: o anúncio voltou ao conteúdo conhecido (trazido, reenviado ou igual de novo): o alerta "Alterado no canal" fecha.</summary>
    public Task ResolveChangedAsync(Guid accountId, Guid draftId, CancellationToken cancellationToken = default) =>
        health.ResolveAsync(accountId, HealthKinds.ListingChangedInChannel, draftId.ToString(), cancellationToken);

    /// <summary>Aviso a quem publicou (CA 10), uma vez por ficha e assunto (<paramref name="subject"/>).</summary>
    public async Task NotifyAsync(ListingDraft draft, string title, string subject, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(draft);
        if (draft.PublishedBy is not { } user || user == Guid.Empty)
        {
            return;
        }

        var link = "/app/canais/fichas/" + draft.Id + "?conta=" + draft.AccountId;
        await notifications.NotifyOnceAsync(user, ListingPublishSyncKinds.NotificationType, title, link, "mkt-publish:" + draft.Id.ToString("N") + ":" + subject, cancellationToken);
    }
}

/// <summary>A leitura de tarifas guardada para a prévia (CA 2): se o canal informa e, por tipo, a tarifa por unidade.</summary>
public sealed record FeeReadData(bool Supported, IReadOnlyList<FeeReadItem> Fees)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public string Serialize() => JsonSerializer.Serialize(this, Json);

    public static FeeReadData? Parse(string? data)
    {
        if (string.IsNullOrWhiteSpace(data) || data.Length > ListingDraftChannelRead.DataMax)
        {
            return null;
        }

        try
        {
            var read = JsonSerializer.Deserialize<FeeReadData>(data, Json);
            return read is null ? null : read with { Fees = (read.Fees ?? []).Where(f => f is not null && ChannelValues.IsExternalId(f.ListingType) && f.Fee >= 0m)
                .Take(ListingPublishRules.MaxListingTypes).ToList() };
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

public sealed record FeeReadItem(string ListingType, decimal Fee);

/// <summary>Os anúncios que podem estar em dobro (CA 7): id no canal e o link (só https no host do canal, conferido no saneamento).</summary>
public sealed record MatchReadItem(string ExternalId, string? Permalink);
