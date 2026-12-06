using System.Text.Json;
using BemAqui.BuildingBlocks.Paging;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Application.Queue;
using BemAqui.Marketplaces.Domain;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Marketplaces.Application.Listings;

/// <summary>
/// Anúncios da conta (MKT-00e1): a lista, o detalhe e "Importar anúncios". A conta vem do id da URL, no banco do tenant: de outra empresa ou inexistente é 404, e o
/// anúncio só vale na conta dele (outra conta da mesma empresa também é 404, IDOR). O módulo do canal desligado fecha a importação (403) e a lista continua em leitura.
/// Importar não chama o canal: só enfileira o pedido <c>listings.import</c> (um por conta).
/// </summary>
public sealed class ListingService(IMarketplacesDb db, ConnectorResolver connectors, SyncQueueService queue)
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

        if (!string.IsNullOrWhiteSpace(filter.Status) && Enum.TryParse<ListingStatus>(filter.Status, ignoreCase: true, out var status) && Enum.IsDefined(status))
        {
            query = query.Where(l => l.Status == status);
        }

        if (ListingText.Clean(filter.Search, SearchMax) is { } search)
        {
            var like = "%" + search.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("%", "\\%", StringComparison.Ordinal).Replace("_", "\\_", StringComparison.Ordinal) + "%";
            query = query.Where(l => EF.Functions.ILike(l.Title, like) || (l.SellerSku != null && EF.Functions.ILike(l.SellerSku, like))
                || l.Variations.Any(v => v.SellerSku != null && EF.Functions.ILike(v.SellerSku, like)));
        }

        var request = page.Normalize();
        var total = await query.CountAsync(cancellationToken);
        var rows = await query.OrderByDescending(l => l.IsNew && l.RemovedAt == null).ThenBy(l => l.Title).ThenBy(l => l.Id)
            .Skip(request.Skip).Take(request.PageSize).Include(l => l.Variations).AsSplitQuery().ToListAsync(cancellationToken);
        var hosts = connectors.ChannelHostsOf(account.Channel);
        return new ListingsPageDto(rows.Select(l => ToDto(l, hosts)).ToList(), request.Page, request.PageSize, total, await HeaderAsync(account, cancellationToken));
    }

    public async Task<Result<ListingDto>> GetAsync(Guid accountId, Guid listingId, CancellationToken cancellationToken = default)
    {
        var account = await db.ChannelAccounts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == accountId, cancellationToken);
        var listing = account is null ? null : await db.Listings.AsNoTracking().Include(l => l.Variations).FirstOrDefaultAsync(l => l.Id == listingId && l.AccountId == accountId, cancellationToken);
        return listing is null || account is null ? Error.NotFound(Error.Codes.NotFound, "Anúncio não encontrado.") : ToDto(listing, connectors.ChannelHostsOf(account.Channel));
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

    private async Task<ListingsHeader> HeaderAsync(ChannelAccount account, CancellationToken cancellationToken)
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
        return new ListingsHeader(
            account.Id, connectors.NameOf(account.Channel), account.DisplayName, account.Status.ToString(), released, completed, importing, seen, newCount, active,
            connectors.CreateListingUrlOf(account.Channel), BlockedReason(account, released));
    }

    private static ListingDto ToDto(Listing l, IReadOnlyCollection<string> hosts) => new(
        l.Id, l.ExternalId, l.Title, l.SellerSku, l.Barcode, l.Status.ToString(), l.Fulfillment.ToString(), l.IsCatalog, l.HasVariations, l.ChannelPrice, l.ChannelQuantity,
        ListingText.SafeLink(l.Permalink, hosts), l.IsNew && l.RemovedAt is null, l.RemovedAt is not null, l.RemovedAt,
        l.Variations.OrderBy(v => v.ExternalId, StringComparer.Ordinal).Select(v => new ListingVariationDto(
            v.Id, v.ExternalId, v.SellerSku, v.Barcode, ReadAttributes(v.Attributes), v.ChannelPrice, v.ChannelQuantity, v.RemovedAt is not null)).ToList());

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
