using BemAqui.BuildingBlocks.Messaging;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Catalog.Contracts;
using BemAqui.Inventory.Contracts;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Application.Listings;
using BemAqui.Marketplaces.Application.Queue;
using BemAqui.Marketplaces.Contracts;
using BemAqui.Marketplaces.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Marketplaces.Application.Stock;

/// <summary>
/// Interesse no aviso de disponível (MKT-00g2 CA 3, A-2): devolve só os itens que estão em <c>link_stock_items</c> de vínculo confirmado, com o envio de estoque
/// ligado, em conta "Conectada" com "Enviar estoque" ligada. Sem o módulo <c>marketplaces</c> liberado, lista vazia (CA 1): o Estoque não publica nada.
/// </summary>
public sealed class MarketplacesStockInterest(IMarketplacesDb db, IServiceProvider services, TenantContextHolder tenant) : IStockAvailabilityInterest
{
    public async Task<IReadOnlyCollection<Guid>> WantsAsync(IReadOnlyCollection<Guid> itemIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(itemIds);
        if (itemIds.Count == 0 || tenant.Resolved?.IsReleased(ConnectorResolver.BaseModule) != true)
        {
            return [];
        }

        var ids = itemIds.Distinct().ToList();
        var linked = await (from i in db.LinkStockItems.AsNoTracking()
                      join k in db.ListingLinks.AsNoTracking() on i.LinkId equals k.Id
                      join a in db.ChannelAccounts.AsNoTracking() on k.AccountId equals a.Id
                      where ids.Contains(i.ItemId) && k.Status == ListingLinkStatus.Confirmed && k.PublishStock
                            && a.Status == ChannelAccountStatus.Connected && a.PublishStockEnabled
                      select i.ItemId).Distinct().ToListAsync(cancellationToken);
        // MKT-06a CA 8: o item de uma ficha em Rascunho ou Pronta também quer o aviso, para a pendência "Sem estoque para publicar" andar sozinha; o kit não tem
        // estoque próprio, então o componente de um kit com ficha aberta também quer.
        // IKits resolvido na hora: o Estoque monta este interessado, e o contrato de kits lê saldos do Estoque (sem ciclo no grafo de DI).
        var usedBy = await services.GetRequiredService<IKits>().UsingComponentsAsync(ids, cancellationToken);
        var kitItems = usedBy.Select(k => k.ItemId).Distinct().ToArray();
        var candidates = ids.Concat(kitItems).Distinct().ToArray();
        var drafted = await db.ListingDrafts.AsNoTracking()
            .Where(d => candidates.Contains(d.ItemId) && !d.IsDeleted && (d.Status == ListingDraftStatus.Draft || d.Status == ListingDraftStatus.Ready))
            .Select(d => d.ItemId).Distinct().ToListAsync(cancellationToken);
        var draftedComponents = usedBy.Where(k => drafted.Contains(k.ItemId)).SelectMany(k => k.Components).Select(c => c.ItemId).Where(ids.Contains);
        return linked.Union(drafted.Where(ids.Contains)).Union(draftedComponents).ToList();
    }
}

/// <summary>
/// Consumidor do aviso de disponível (MKT-00g2 CA 4): acha os vínculos do item (direto ou como componente de kit) nas contas daquele local e enfileira
/// <c>stock.publish</c> com a chave <c>stock:&lt;vínculo&gt;</c>. <b>Não calcula nem chama o canal.</b> O "muitos saldos do local mudaram" enfileira <b>uma</b>
/// conferência por conta do local, que passa pelo disjuntor de lote. Sem o módulo liberado, nada.
/// </summary>
public sealed class StockAvailabilityConsumer(
    IMarketplacesDb db, ISyncQueue queue, ListingDraftIssueCalculator drafts, TenantContextHolder tenant, TimeProvider clock)
    : IIntegrationEventConsumer<StockAvailabilityChanged>, IIntegrationEventConsumer<StockAvailabilityBulkChanged>
{
    public async Task HandleAsync(StockAvailabilityChanged integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        if (tenant.Resolved?.IsReleased(ConnectorResolver.BaseModule) != true)
        {
            return;
        }

        var links = await (from i in db.LinkStockItems.AsNoTracking()
                           join k in db.ListingLinks.AsNoTracking() on i.LinkId equals k.Id
                           join a in db.ChannelAccounts.AsNoTracking() on k.AccountId equals a.Id
                           where i.ItemId == integrationEvent.ItemId && k.Status == ListingLinkStatus.Confirmed && k.PublishStock
                                 && a.StockLocationId == integrationEvent.LocationId && a.PublishStockEnabled && a.Status != ChannelAccountStatus.Disconnected
                           select new { k.Id, k.AccountId }).Distinct().ToListAsync(cancellationToken);
        // O instante do aviso vai no pedido (só dígitos) para medir o tempo do movimento à chamada (CA 8); a junção guarda o do pedido mais antigo.
        var since = clock.GetUtcNow().ToUnixTimeMilliseconds().ToString(System.Globalization.CultureInfo.InvariantCulture);
        foreach (var link in links)
        {
            await queue.EnqueueAsync(new SyncEnqueueRequest(link.AccountId, StockSyncKinds.Publish, StockSyncKinds.KeyOf(link.Id), SyncRequestOrigin.System,
                new Dictionary<string, string> { [StockSyncKinds.CauseKey] = StockCauses.Event, [StockSyncKinds.SinceKey] = since }), cancellationToken);
        }

        // MKT-06a CA 8: as pendências das fichas do item (e dos kits que o usam) andam pelo mesmo aviso, sem chamar o canal.
        await drafts.RecalculateForItemAsync(integrationEvent.ItemId, cancellationToken);
    }

    public async Task HandleAsync(StockAvailabilityBulkChanged integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        if (tenant.Resolved?.IsReleased(ConnectorResolver.BaseModule) != true)
        {
            return;
        }

        var accounts = await db.ChannelAccounts.AsNoTracking()
            .Where(a => a.StockLocationId == integrationEvent.LocationId && a.PublishStockEnabled && a.Status != ChannelAccountStatus.Disconnected)
            .Select(a => a.Id).ToListAsync(cancellationToken);
        foreach (var account in accounts)
        {
            await queue.EnqueueAsync(new SyncEnqueueRequest(account, StockSyncKinds.Sweep, StockSyncKinds.SweepKey, SyncRequestOrigin.System,
                new Dictionary<string, string> { [StockSyncKinds.CauseKey] = StockCauses.Bulk }), cancellationToken);
        }
    }
}

/// <summary>
/// A situação da conta mudou (MKT-00g2 CA 3 e 14): o interesse é invalidado e, de volta a "Conectada" (retomar, reautorizar) com "Enviar estoque" ligada, a
/// conferência completa roda antes de qualquer envio por evento.
/// </summary>
public sealed class StockOnStatusConsumer(StockSignals signals, TenantContextHolder tenant) : IIntegrationEventConsumer<ChannelAccountStatusChanged>
{
    public async Task HandleAsync(ChannelAccountStatusChanged integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        if (tenant.Resolved?.IsReleased(ConnectorResolver.BaseModule) != true)
        {
            return;
        }

        var connected = integrationEvent.Status == nameof(ChannelAccountStatus.Connected);
        await signals.AccountChangedAsync(integrationEvent.AccountId, StockCauses.Sweep, fullSweep: connected, cancellationToken);
    }
}

/// <summary>
/// Pedido do canal importado (revisão M3 da MKT-00g2): as altas que esperavam a importação dos pedidos ("Aguardando importar os pedidos") voltam à fila, uma por
/// vínculo, junto com os demais pedidos de envio (a junção da fila evita repetição). Se os pedidos ainda estiverem em falta, o executor só marca a espera de novo,
/// sem chamada; a conferência de 15 minutos é a outra porta de retomada.
/// </summary>
public sealed class StockOrdersImportedConsumer(IMarketplacesDb db, ISyncQueue queue, TenantContextHolder tenant) : IIntegrationEventConsumer<ChannelOrderImported>
{
    /// <summary>Teto por aviso: o resto fica para a conferência.</summary>
    public const int MaxPerEvent = 500;

    public async Task HandleAsync(ChannelOrderImported integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        if (tenant.Resolved?.IsReleased(ConnectorResolver.BaseModule) != true)
        {
            return;
        }

        var accountId = integrationEvent.AccountId;
        if (!await db.ChannelAccounts.AsNoTracking().AnyAsync(a => a.Id == accountId && a.PublishStockEnabled && a.Status != ChannelAccountStatus.Disconnected, cancellationToken))
        {
            return;
        }

        var links = db.ListingLinks.Where(k => k.AccountId == accountId).Select(k => k.Id);
        var waiting = await db.PublishedStates.AsNoTracking()
            .Where(s => links.Contains(s.LinkId) && s.StockStatus == PublishedStockStatus.Pending && s.StockMessage == StockSendSupport.WaitingOrders)
            .OrderBy(s => s.LinkId).Select(s => s.LinkId).Take(MaxPerEvent).ToListAsync(cancellationToken);
        foreach (var linkId in waiting)
        {
            var queued = await queue.EnqueueAsync(new SyncEnqueueRequest(accountId, StockSyncKinds.Publish, StockSyncKinds.KeyOf(linkId), SyncRequestOrigin.System,
                new Dictionary<string, string> { [StockSyncKinds.CauseKey] = StockCauses.Event }), cancellationToken);
            if (!queued.IsSuccess)
            {
                break;
            }
        }
    }
}
