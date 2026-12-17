using System.Text.Json;
using BemAqui.BuildingBlocks.Paging;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Application.Links;
using BemAqui.Marketplaces.Application.Queue;
using BemAqui.Marketplaces.Domain;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace BemAqui.Marketplaces.Application.Listings;

/// <summary>
/// Anúncios da conta (MKT-00e1): a lista, o detalhe e "Importar anúncios". A conta vem do id da URL, no banco do tenant: de outra empresa ou inexistente é 404, e o
/// anúncio só vale na conta dele (outra conta da mesma empresa também é 404, IDOR). O módulo do canal desligado fecha a importação (403) e a lista continua em leitura.
/// Importar não chama o canal: só enfileira o pedido <c>listings.import</c> (um por conta).
/// </summary>
public sealed class ListingService(
    IMarketplacesDb db, ConnectorResolver connectors, SyncQueueService queue, LinkCatalog catalog, IListingSalesSource sales, IOptions<ListingLinkOptions> linkOptions,
    Stock.PublishedStockService stock, Price.PublishedPriceService price)
{
    public const int SearchMax = 80;

    public async Task<Result<ListingsPageDto>> ListAsync(Guid accountId, ListingFilter filter, PageRequest page, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(filter);
        var account = await db.ChannelAccounts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == accountId, cancellationToken);
        if (account is null)
        {
            return AccountNotFound();
        }

        var query = db.Listings.AsNoTracking().Where(l => l.AccountId == accountId);
        if (!filter.IncludeRemoved)
        {
            query = query.Where(l => l.RemovedAt == null);
        }

        if (filter.OnlyNew)
        {
            query = query.Where(l => l.IsNew && l.RemovedAt == null);
        }

        if (filter.OnlyAdoptable)
        {
            var adoptLinks = db.ListingLinks;
            query = query.Where(l => l.Origin == ListingOrigin.Imported && l.DraftId == null && l.RemovedAt == null && l.Status != ListingStatus.Closed && !l.IsCatalog
                && !l.HasVariations && adoptLinks.Any(k => k.ListingId == l.Id && k.AccountId == accountId && k.VariationId == null && !k.IsDeleted
                    && k.Status == ListingLinkStatus.Confirmed));
        }

        if (!string.IsNullOrWhiteSpace(filter.Status) && Enum.TryParse<ListingStatus>(filter.Status, ignoreCase: true, out var status) && Enum.IsDefined(status))
        {
            query = query.Where(l => l.Status == status);
        }

        if (ListingText.Clean(filter.Search, SearchMax) is { } search)
        {
            var like = "%" + search.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("%", "\\%", StringComparison.Ordinal).Replace("_", "\\_", StringComparison.Ordinal) + "%";
            // MKT-00e2 CA 20: a busca aceita também o código do produto vinculado (ou sugerido), exato, pelo contrato do Estoque.
            var byCode = await catalog.ByCodesAsync([search], cancellationToken);
            var productIds = byCode.TryGetValue(search, out var found) ? found.Select(p => p.ProductId).ToList() : [];
            var links = db.ListingLinks;
            query = query.Where(l => EF.Functions.ILike(l.Title, like) || (l.SellerSku != null && EF.Functions.ILike(l.SellerSku, like))
                || l.Variations.Any(v => v.SellerSku != null && EF.Functions.ILike(v.SellerSku, like))
                || links.Any(k => k.ListingId == l.Id && productIds.Contains(k.ProductId)));
        }

        var tab = LinkTabs.IsKnown(filter.Tab) ? filter.Tab! : null;
        if (tab is not null)
        {
            query = query.InTab(db, tab);
        }

        var request = page.Normalize();
        var total = await query.CountAsync(cancellationToken);
        var soldBy = await sales.Last30DaysAsync(accountId, cancellationToken);
        List<Listing> rows;
        if (tab == LinkTabs.Unlinked && soldBy.Count > 0)
        {
            // CA 17: "Sem vínculo" pelas vendas dos últimos 30 dias, do maior para o menor; empate e sem venda pelo título. A ordem é feita em memória (teto configurado).
            var keys = await query.OrderBy(l => l.Title).ThenBy(l => l.Id).Select(l => new { l.Id, l.Title }).Take(linkOptions.Value.MaxSalesOrdering).ToListAsync(cancellationToken);
            var pageIds = keys.OrderByDescending(k => soldBy.TryGetValue(k.Id, out var s) ? s.Units : 0m).ThenBy(k => k.Title, StringComparer.CurrentCulture).ThenBy(k => k.Id)
                .Skip(request.Skip).Take(request.PageSize).Select(k => k.Id).ToList();
            var loaded = await db.Listings.AsNoTracking().Where(l => pageIds.Contains(l.Id)).Include(l => l.Variations).AsSplitQuery().ToListAsync(cancellationToken);
            rows = pageIds.Select(id => loaded.First(l => l.Id == id)).ToList();
        }
        else
        {
            var ordered = tab is null ? query.OrderByDescending(l => l.IsNew && l.RemovedAt == null).ThenBy(l => l.Title).ThenBy(l => l.Id) : query.OrderBy(l => l.Title).ThenBy(l => l.Id);
            rows = await ordered.Skip(request.Skip).Take(request.PageSize).Include(l => l.Variations).AsSplitQuery().ToListAsync(cancellationToken);
        }

        var hosts = connectors.ChannelHostsOf(account.Channel);
        var statusSupported = connectors.SupportsStatus(account.Channel);
        var rowIds = rows.Select(l => l.Id).ToList();
        var pageLinks = await db.ListingLinks.AsNoTracking().Where(k => k.AccountId == accountId && rowIds.Contains(k.ListingId)).ToListAsync(cancellationToken);
        var described = await ListingLinkService.DescribeAsync(db, catalog, pageLinks, cancellationToken);
        var linkOf = pageLinks.GroupBy(k => (k.ListingId, k.VariationId)).ToDictionary(g => g.Key, g => described[g.First().Id]);
        var stockOf = await stock.LinesAsync(account, rows, cancellationToken);
        var priceOf = await PricesAsync(account, pageLinks, cancellationToken);
        return new ListingsPageDto(
            rows.Select(l => ToDto(l, hosts, linkOf, soldBy.TryGetValue(l.Id, out var s) ? s : null, stockOf, priceOf, statusSupported)).ToList(), request.Page, request.PageSize, total,
            await HeaderAsync(account, soldBy, cancellationToken));
    }

    public async Task<Result<ListingDto>> GetAsync(Guid accountId, Guid listingId, CancellationToken cancellationToken = default)
    {
        var account = await db.ChannelAccounts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == accountId, cancellationToken);
        var listing = account is null ? null : await db.Listings.AsNoTracking().Include(l => l.Variations).FirstOrDefaultAsync(l => l.Id == listingId && l.AccountId == accountId, cancellationToken);
        if (listing is null || account is null)
        {
            return Error.NotFound(Error.Codes.NotFound, "Anúncio não encontrado.");
        }

        var links = await db.ListingLinks.AsNoTracking().Where(k => k.AccountId == accountId && k.ListingId == listingId).ToListAsync(cancellationToken);
        var described = await ListingLinkService.DescribeAsync(db, catalog, links, cancellationToken);
        var linkOf = links.GroupBy(k => (k.ListingId, k.VariationId)).ToDictionary(g => g.Key, g => described[g.First().Id]);
        var sold = (await sales.Last30DaysAsync(accountId, cancellationToken)).GetValueOrDefault(listingId);
        return ToDto(listing, connectors.ChannelHostsOf(account.Channel), linkOf, sold, await stock.LinesAsync(account, [listing], cancellationToken),
            await PricesAsync(account, links, cancellationToken), connectors.SupportsStatus(account.Channel));
    }

    /// <summary>"Importar anúncios" (<c>marketplaces.edit</c>): só com a conta conectada e o canal liberado; o pedido é um por conta e a fila faz o resto.</summary>
    public async Task<Result<ImportRequestedDto>> ImportAsync(Guid accountId, CancellationToken cancellationToken = default)
    {
        var account = await db.ChannelAccounts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == accountId, cancellationToken);
        if (account is null)
        {
            return AccountNotFound();
        }

        if (!connectors.IsChannelReleased(account.Channel))
        {
            return Error.Forbidden(Error.Codes.ModuleNotReleased, BemAqui.BuildingBlocks.Web.ModuleEndpoints.NotReleasedMessage);
        }

        if (BlockedReason(account, true) is { } reason)
        {
            return Error.Conflict("account_not_connected", reason);
        }

        var queued = await queue.EnqueueAsync(new SyncEnqueueRequest(accountId, ListingSyncKinds.Import, ListingSyncKinds.ImportKey, SyncRequestOrigin.Manual), cancellationToken);
        if (queued.IsFailure)
        {
            return queued.Error!;
        }

        // Acorda a conta já, sem esperar a próxima varredura da fila (o ritmo, o lote e o orçamento continuam mandando).
        await queue.RunNowAsync(accountId, cancellationToken);
        return new ImportRequestedDto(queued.Value.ToString());
    }

    /// <summary>
    /// Pede a releitura de um anúncio (aviso de anúncio alterado): enfileira <c>listings.fetch</c>, um por (conta, anúncio). O id do aviso vem de fora e só vale como id.
    /// Sem o módulo ligado, a fila responde 403 e nada nasce.
    /// </summary>
    public async Task<Result<SyncEnqueueOutcome>> RequestFetchAsync(Guid accountId, string externalListingId, SyncRequestOrigin origin = SyncRequestOrigin.Webhook, CancellationToken cancellationToken = default)
    {
        if (!ChannelValues.IsExternalId(externalListingId))
        {
            return Error.Validation(Error.Codes.Validation, "Código de anúncio inválido.");
        }

        return await queue.EnqueueAsync(new SyncEnqueueRequest(accountId, ListingSyncKinds.Fetch, externalListingId, origin, Subject: ListingSyncKinds.Subject), cancellationToken);
    }

    /// <summary>Por que "Importar anúncios de novo" fica indisponível (CA 13); nulo = pode importar. A conta desconectada guarda os anúncios.</summary>
    public static string? BlockedReason(ChannelAccount account, bool released) => !released
        ? BemAqui.BuildingBlocks.Web.ModuleEndpoints.NotReleasedMessage
        : account.Status switch
        {
            ChannelAccountStatus.Connected => null,
            ChannelAccountStatus.Paused => "A conta está pausada. Retome a conta para importar os anúncios.",
            ChannelAccountStatus.AccessExpired => "O acesso da conta venceu. Reautorize a conta para importar os anúncios.",
            _ => "A conta está desconectada. Os anúncios continuam guardados, só para consulta.",
        };

    private async Task<ListingsHeader> HeaderAsync(ChannelAccount account, IReadOnlyDictionary<Guid, ListingSales> soldBy, CancellationToken cancellationToken)
    {
        var released = connectors.IsChannelReleased(account.Channel);
        var cursors = await db.SyncCursors.AsNoTracking().Where(c => c.AccountId == account.Id && (c.Kind == ListingCursorKinds.Completed || c.Kind == ListingCursorKinds.Run))
            .Select(c => new { c.Kind, c.LastRunAt }).ToListAsync(cancellationToken);
        var run = cursors.FirstOrDefault(c => c.Kind == ListingCursorKinds.Run)?.LastRunAt;
        var completed = cursors.FirstOrDefault(c => c.Kind == ListingCursorKinds.Completed)?.LastRunAt;
        var waiting = await db.SyncRequests.AsNoTracking().AnyAsync(
            r => r.AccountId == account.Id && r.Kind == ListingSyncKinds.Import && (r.Status == SyncRequestStatus.Pending || r.Status == SyncRequestStatus.Running), cancellationToken);
        var importing = released && account.Status == ChannelAccountStatus.Connected && (waiting || run is not null);
        var seen = importing && run is { } started ? await db.Listings.AsNoTracking().CountAsync(l => l.AccountId == account.Id && l.LastSeenAt >= started, cancellationToken) : 0;
        var newCount = await db.Listings.AsNoTracking().CountAsync(l => l.AccountId == account.Id && l.IsNew && l.RemovedAt == null, cancellationToken);
        var active = await db.Listings.AsNoTracking().CountAsync(l => l.AccountId == account.Id && l.RemovedAt == null, cancellationToken);
        var counts = await ListingLinkQueries.CountsAsync(db, account.Id, cancellationToken);
        var weight = soldBy.Count == 0 ? null : await WeightAsync(db, account.Id, soldBy, cancellationToken);
        return new ListingsHeader(
            account.Id, connectors.NameOf(account.Channel), account.DisplayName, account.Status.ToString(), released, completed, importing, seen, newCount, active,
            connectors.CreateListingUrlOf(account.Channel), BlockedReason(account, released), counts, weight, ListingLinkService.ReadOnlyReason(account, released));
    }

    /// <summary>O peso dos sem vínculo da conta (CA 17), com as vendas já lidas.</summary>
    internal static async Task<UnlinkedWeight?> WeightAsync(IMarketplacesDb db, Guid accountId, IReadOnlyDictionary<Guid, ListingSales> soldBy, CancellationToken cancellationToken)
    {
        var activeQuery = db.Listings.AsNoTracking().Where(l => l.AccountId == accountId && l.RemovedAt == null);
        var activeIds = await activeQuery.Select(l => l.Id).ToListAsync(cancellationToken);
        var unlinked = await activeQuery.InTab(db, LinkTabs.Unlinked).Select(l => l.Id).ToListAsync(cancellationToken);
        return ListingLinkQueries.Weight(soldBy, activeIds, unlinked);
    }

    private static ListingDto ToDto(
        Listing l, IReadOnlyCollection<string> hosts, IReadOnlyDictionary<(Guid, Guid?), ListingLinkDto> links, ListingSales? sold,
        IReadOnlyDictionary<(Guid ListingId, Guid? VariationId), Stock.PublishedStockLineDto> stockOf,
        IReadOnlyDictionary<(Guid ListingId, Guid? VariationId), Price.PublishedPriceChipDto> priceOf, bool statusSupported) => new(
        l.Id, l.ExternalId, l.Title, l.SellerSku, l.Barcode, l.Status.ToString(), l.Fulfillment.ToString(), l.IsCatalog, l.HasVariations, l.ChannelPrice, l.ChannelQuantity,
        ListingText.SafeLink(l.Permalink, hosts), l.IsNew && l.RemovedAt is null, l.RemovedAt is not null, l.RemovedAt,
        l.Variations.OrderBy(v => v.ExternalId, StringComparer.Ordinal).Select(v => new ListingVariationDto(
            v.Id, v.ExternalId, v.SellerSku, v.Barcode, ReadAttributes(v.Attributes), v.ChannelPrice, v.ChannelQuantity, v.RemovedAt is not null,
            links.GetValueOrDefault((l.Id, v.Id)), stockOf.GetValueOrDefault((l.Id, v.Id)), priceOf.GetValueOrDefault((l.Id, v.Id)))).ToList(),
        links.GetValueOrDefault((l.Id, null)), sold?.Units, sold?.Amount, ListingConnectorDataKeys.IsStockByOrigin(l.ConnectorData),
        l.HasVariations ? null : stockOf.GetValueOrDefault((l.Id, null)), l.HasVariations ? null : priceOf.GetValueOrDefault((l.Id, null)))
    {
        // MKT-06f CA 7 a 9: a situação para a pessoa e as ações de agora (nenhuma com pedido a caminho ou sem suporte do canal).
        Origin = l.Origin.ToString(),
        DraftId = l.DraftId,
        StatusLabel = ListingStatusRules.Label(l.Status, l.PausedByUser),
        Actions = statusSupported && l.RequestedStatus is null ? ListingStatusRules.Actions(l.Status, l.RemovedAt is not null).Select(a => a.ToString()).ToList() : [],
        RequestedStatus = l.RequestedStatus?.ToString(),
        StatusNote = l.StatusNote,
        ChangedInChannel = l.ChangedInChannelAt is not null,
        Adoptable = ListingAdoptionRules.Refusal(l, links.GetValueOrDefault((l.Id, null)) is { Status: nameof(ListingLinkStatus.Confirmed) }) is null,
    };


    /// <summary>O chip do preço publicado por anúncio ou variação (MKT-00h CA 21), do estado gravado dos vínculos confirmados.</summary>
    private async Task<IReadOnlyDictionary<(Guid ListingId, Guid? VariationId), Price.PublishedPriceChipDto>> PricesAsync(
        ChannelAccount account, IReadOnlyCollection<ListingLink> links, CancellationToken cancellationToken)
    {
        var confirmed = links.Where(k => k.Status == ListingLinkStatus.Confirmed).ToList();
        var chips = await price.ChipsAsync(account, confirmed.Select(k => k.Id).ToList(), cancellationToken);
        return confirmed.Where(k => chips.ContainsKey(k.Id)).GroupBy(k => (k.ListingId, k.VariationId)).ToDictionary(g => g.Key, g => chips[g.First().Id]);
    }
    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);

    private static List<ListingAttributeDto> ReadAttributes(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<List<ListingAttributeDto>>(json, WebJson) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static Error AccountNotFound() => Error.NotFound(Error.Codes.NotFound, "Conta do canal não encontrada.");
}
