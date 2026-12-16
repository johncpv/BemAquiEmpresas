using BemAqui.Catalog.Contracts;
using BemAqui.Marketplaces.Application.Links;
using BemAqui.Marketplaces.Application.Stock;
using BemAqui.Marketplaces.Domain;
using BemAqui.Pricing.Contracts;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Marketplaces.Application.Price;

/// <summary>Tipos de pedido do envio de preço (MKT-00h), na mesma fila do estoque (MKT-00d1): um pendente por vínculo, prioridade depois do estoque.</summary>
public static class PriceSyncKinds
{
    /// <summary>Enviar o preço de um vínculo (CA 9 a 14): chave <c>price:&lt;vínculo&gt;</c>; a junção da fila é a coalescência.</summary>
    public const string Publish = "price.publish";

    /// <summary>Conferência do preço da conta (CA 14, 15 e 17): uma por conta, chave fixa.</summary>
    public const string Sweep = "price.sweep";

    public const string SweepKey = "all";

    public const string CauseKey = "cause";

    public static string KeyOf(Guid linkId) => "price:" + linkId.ToString("N");

    public static Guid? LinkOf(string key) =>
        key.StartsWith("price:", StringComparison.Ordinal) && Guid.TryParseExact(key.AsSpan(6), "N", out var id) ? id : null;
}

/// <summary>O que o cálculo concluiu para um vínculo: entra no envio (<c>Send</c>), abaixo do mínimo, ou fora com o motivo.</summary>
public enum PriceLineOutcome
{
    Send,
    BelowMinimum,
    Skipped,
}

/// <summary>
/// O preço de um vínculo calculado agora (MKT-00h CA 9 a 12): o alvo (preço resolvido × quantidade por unidade, 2 casas), o mínimo (mínimo do item × quantidade,
/// sem arredondar: a comparação é exata), a tabela e a versão usadas, o preço que o canal mostrava na última leitura e a impressão do anúncio. <b>Sem custo e sem
/// margem</b> (o contrato do mínimo não os traz, CA 20).
/// </summary>
public sealed record PriceTargetLine(
    Guid LinkId, Guid ListingId, Guid? VariationId, string ListingExternalId, string? VariationExternalId, string Title, string? Variation, Guid ProductId,
    string? ProductCode, string? ProductName, int UnitsPerSale, decimal? ChannelPrice, string ListingHash, decimal? Target, decimal? Minimum, Guid? PriceListId,
    string? PriceListName, long? PriceListVersion, PriceLineOutcome Outcome, string? SkipReason, bool FromPromotion = false)
{
    /// <summary>O preço que o canal mostra hoje, só se for número válido (CA 20); fora da forma é tratado como não lido.</summary>
    public decimal? ChannelPriceRead => PublishedPriceMath.IsReadable(ChannelPrice) ? ChannelPrice : null;
}

/// <summary>
/// Calcula o preço publicado (MKT-00h) pelos contratos do Catálogo (<see cref="IPriceResolver"/> com <c>Channel = Marketplace</c> e a tabela da conta) e da
/// Precificação (<see cref="IMinimumPrices"/>): nunca abaixo do mínimo, nunca sem mínimo (S-4). Só leitura; quem grava e decide o envio é o executor da fila.
/// </summary>
public sealed class PublishedPriceCalculator(
    IMarketplacesDb db, LinkCatalog catalog, IPriceResolver resolver, IMinimumPrices minimums, IPriceLists priceLists, TimeProvider clock)
{
    /// <summary>
    /// A tabela está ativa e vigente hoje? (revisão A3) Conferida pelo contrato do Catálogo; inexistente, inativa ou fora da vigência = não. Sem tabela, não.
    /// </summary>
    public async Task<bool> IsListAvailableAsync(Guid? priceListId, CancellationToken cancellationToken = default)
    {
        if (priceListId is not { } id)
        {
            return false;
        }

        var found = await priceLists.FindAsync([id], cancellationToken);
        return found.Count > 0 && found[0].IsCurrentOn(BemAqui.BuildingBlocks.Time.BusinessTime.Today(clock)) && (found[0].IsDefault || found[0].IsMarketplace);
    }

    /// <summary>
    /// O preço de cada vínculo confirmado da conta (ou só dos <paramref name="linkIds"/>), com a tabela <paramref name="priceListId"/> (nula = a da conta). Anúncio
    /// removido fica fora.
    /// </summary>
    public async Task<IReadOnlyList<PriceTargetLine>> TargetsAsync(
        ChannelAccount account, IReadOnlyCollection<Guid>? linkIds, Guid? priceListId = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(account);
        var query = db.ListingLinks.AsNoTracking().Where(k => k.AccountId == account.Id && k.Status == ListingLinkStatus.Confirmed);
        if (linkIds is not null)
        {
            var ids = linkIds.Distinct().ToList();
            query = query.Where(k => ids.Contains(k.Id));
        }

        var links = await query.ToListAsync(cancellationToken);
        if (links.Count == 0)
        {
            return [];
        }

        var listingIds = links.Select(k => k.ListingId).Distinct().ToList();
        // MKT-06f CA 9: anúncio encerrado não recebe preço (o vínculo fica como histórico).
        var listings = await db.Listings.AsNoTracking().Where(l => listingIds.Contains(l.Id) && l.AccountId == account.Id && l.RemovedAt == null && l.Status != ListingStatus.Closed)
            .Include(l => l.Variations).AsSplitQuery().ToDictionaryAsync(l => l.Id, cancellationToken);
        var linkIdList = links.Select(k => k.Id).ToList();
        var issues = (await db.ListingLinkIssues.AsNoTracking().Where(i => linkIdList.Contains(i.LinkId) && i.ResolvedAt == null).Select(i => i.LinkId)
            .ToListAsync(cancellationToken)).ToHashSet();
        var productIds = links.Select(k => k.ProductId).Distinct().ToList();
        var products = await catalog.FindAsync(productIds, cancellationToken);
        var listId = priceListId ?? account.PriceListId;
        // Revisão A3: tabela da conta inativa, fora da vigência ou ausente: nenhum preço (nunca a padrão no lugar). Sem tabela (chave desligada), só o mínimo vale (M4).
        var available = await IsListAvailableAsync(listId, cancellationToken);
        var prices = available
            ? await resolver.ResolveAsync(productIds, new PriceContext(SalesChannel.Marketplace, StoreId: account.StoreId, ChannelPriceListId: listId), cancellationToken)
            : new Dictionary<Guid, ResolvedPrice>() as IReadOnlyDictionary<Guid, ResolvedPrice>;
        var itemIds = products.Values.Select(p => p.ItemId).Distinct().ToList();
        var floor = itemIds.Count == 0 ? new Dictionary<Guid, decimal>() : await minimums.ForItemsAsync(itemIds, cancellationToken);

        var lines = new List<PriceTargetLine>(links.Count);
        foreach (var link in links.OrderBy(k => k.Id))
        {
            if (!listings.TryGetValue(link.ListingId, out var listing))
            {
                continue;
            }

            var variation = link.VariationId is { } vid ? listing.Variations.FirstOrDefault(v => v.Id == vid && v.RemovedAt == null) : null;
            if (link.VariationId is not null && variation is null)
            {
                continue;
            }

            var product = products.GetValueOrDefault(link.ProductId);
            var resolved = prices.GetValueOrDefault(link.ProductId);
            decimal? target = resolved is null ? null : PublishedPriceMath.Target(resolved.Price, link.UnitsPerSale);
            decimal? minimum = product is not null && floor.TryGetValue(product.ItemId, out var min) ? PublishedPriceMath.Minimum(min, link.UnitsPerSale) : null;
            var (outcome, reason) = listId is not null && !available
                ? (PriceLineOutcome.Skipped, PriceSkipReasons.PriceListUnavailable)
                : Classify(product is null || !product.IsActive || issues.Contains(link.Id), target, minimum);
            lines.Add(new PriceTargetLine(link.Id, listing.Id, variation?.Id, listing.ExternalId, variation?.ExternalId, listing.Title,
                variation is null ? null : PublishedStockService.VariationLabel(variation.Attributes, variation.ExternalId), link.ProductId, product?.Code, product?.Name,
                link.UnitsPerSale, variation is null ? listing.ChannelPrice : variation.ChannelPrice, listing.RawHash, target, minimum, resolved?.PriceListId,
                resolved?.PriceListName, resolved?.PriceListVersion, outcome, reason, resolved?.Origin == PriceOrigin.Promotion));
        }

        return lines;
    }

    /// <summary>
    /// A regra do envio (S-4): vínculo com pendência fica fora; sem preço em tabela alguma, fora (CA 12); sem mínimo, fora (CA 11); abaixo do mínimo, o canal não é
    /// chamado (CA 10, <see cref="PriceFloor.IsBelow"/>: igual ao mínimo publica).
    /// </summary>
    public static (PriceLineOutcome Outcome, string? Reason) Classify(bool linkIssue, decimal? target, decimal? minimum)
    {
        if (linkIssue)
        {
            return (PriceLineOutcome.Skipped, PriceSkipReasons.LinkIssue);
        }

        if (target is null)
        {
            return (PriceLineOutcome.Skipped, PriceSkipReasons.NoPrice);
        }

        if (minimum is null)
        {
            return (PriceLineOutcome.Skipped, PriceSkipReasons.NoMinimumPrice);
        }

        return PriceFloor.IsBelow(target.Value, minimum) ? (PriceLineOutcome.BelowMinimum, null) : (PriceLineOutcome.Send, null);
    }
}
