using BemAqui.Catalog.Contracts;
using BemAqui.Inventory.Contracts;
using BemAqui.Marketplaces.Application.Links;
using BemAqui.Marketplaces.Application.Queue;
using BemAqui.Marketplaces.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Marketplaces.Application.Stock;

/// <summary>Tipos de pedido e marcas do envio de estoque (MKT-00g2).</summary>
public static class StockSyncKinds
{
    /// <summary>Enviar o estoque de um vínculo (CA 4 a 6): chave <c>stock:&lt;vínculo&gt;</c>, um pendente por vínculo (a junção é a coalescência).</summary>
    public const string Publish = "stock.publish";

    /// <summary>Conferência do estoque da conta (CA 9 a 14): uma por conta, chave fixa.</summary>
    public const string Sweep = "stock.sweep";

    public const string SweepKey = "all";

    /// <summary>Marca da conta que pede a conferência completa antes de qualquer envio por evento (CA 14): conta que volta a "Conectada" ou chave ligada.</summary>
    public const string GateCursor = "stock.gate";

    /// <summary>Andamento da conferência (fora da linha auditada da conta, A-10): a fase e o último vínculo relido no canal (janela com cursor, S-9).</summary>
    public const string SweepCursor = "stock.sweep";

    public const string CauseKey = "cause";
    public const string SinceKey = "since";
    public const string VerifyKey = "verify";

    public static string KeyOf(Guid linkId) => "stock:" + linkId.ToString("N");

    public static Guid? LinkOf(string key) =>
        key.StartsWith("stock:", StringComparison.Ordinal) && Guid.TryParseExact(key.AsSpan(6), "N", out var id) ? id : null;
}

/// <summary>
/// O que muda o interesse e o envio de estoque de uma conta (MKT-00g2 CA 3 e 14): recompõe o índice de item para vínculo (<c>link_stock_items</c>), pede ao Estoque
/// a invalidação do cache de interesse (depois de gravar) e, com "Enviar estoque" ligada, enfileira a conferência da conta com a causa. Conta que volta a
/// "Conectada" ou chave que liga ganha a marca de conferência completa: nenhum envio por evento sai antes dela. A fila é resolvida na hora (ela depende do
/// catálogo de executores, que depende do envio): nada de ciclo na construção.
/// </summary>
public sealed class StockSignals(IMarketplacesDb db, LinkCatalog catalog, IKits kits, IStockAvailabilityInterestCache interest, IServiceProvider services, TimeProvider clock)
{
    /// <summary>Recompõe o índice da conta: o item de cada vínculo confirmado, ou os componentes de estoque do kit. Só acrescenta e tira o que mudou.</summary>
    public async Task RebuildIndexAsync(Guid accountId, CancellationToken cancellationToken = default)
    {
        var links = await db.ListingLinks.AsNoTracking().Where(k => k.AccountId == accountId && k.Status == ListingLinkStatus.Confirmed)
            .Select(k => new LinkRef(k.Id, k.ProductId)).ToListAsync(cancellationToken);
        var wanted = await WantedAsync(links, cancellationToken);
        var existing = await db.LinkStockItems.Where(x => x.AccountId == accountId).ToListAsync(cancellationToken);
        var have = existing.Select(x => (x.LinkId, x.ItemId)).ToHashSet();
        foreach (var row in existing.Where(x => !wanted.Contains((x.LinkId, x.ItemId))))
        {
            db.LinkStockItems.Remove(row);
        }

        foreach (var (linkId, itemId) in wanted.Where(w => !have.Contains(w)))
        {
            db.LinkStockItems.Add(LinkStockItem.Of(linkId, itemId, accountId));
        }

        await db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>
    /// O item (ou os componentes de estoque do kit) destes vínculos mudou em relação ao índice gravado? Usado pelo aviso de produto mudado (revisão B2): nome,
    /// preço ou descrição não recompõem nada nem pedem conferência.
    /// </summary>
    public async Task<bool> ItemsChangedAsync(IReadOnlyCollection<(Guid LinkId, Guid ProductId)> links, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(links);
        if (links.Count == 0)
        {
            return false;
        }

        var wanted = await WantedAsync(links.Select(k => new LinkRef(k.LinkId, k.ProductId)).ToList(), cancellationToken);
        var ids = links.Select(k => k.LinkId).Distinct().ToList();
        var have = (await db.LinkStockItems.AsNoTracking().Where(x => ids.Contains(x.LinkId)).Select(x => new { x.LinkId, x.ItemId }).ToListAsync(cancellationToken))
            .Select(x => (x.LinkId, x.ItemId)).ToHashSet();
        return !have.SetEquals(wanted);
    }

    private sealed record LinkRef(Guid Id, Guid ProductId);

    private async Task<HashSet<(Guid LinkId, Guid ItemId)>> WantedAsync(IReadOnlyCollection<LinkRef> links, CancellationToken cancellationToken)
    {
        var products = links.Count == 0 ? new Dictionary<Guid, LinkProduct>() : await catalog.FindAsync(links.Select(k => k.ProductId).Distinct().ToList(), cancellationToken);
        var kitItems = products.Values.Where(p => p.IsKit).Select(p => p.ItemId).Distinct().ToList();
        var compositions = kitItems.Count == 0 ? new Dictionary<Guid, KitComposition>() : await kits.ForItemsAsync(kitItems, cancellationToken);
        var wanted = new HashSet<(Guid LinkId, Guid ItemId)>();
        foreach (var link in links)
        {
            if (!products.TryGetValue(link.ProductId, out var product))
            {
                continue;
            }

            if (product.IsKit)
            {
                if (compositions.TryGetValue(product.ItemId, out var composition))
                {
                    foreach (var component in composition.Components.Where(c => c.Stock))
                    {
                        wanted.Add((link.Id, component.ItemId));
                    }
                }
            }
            else
            {
                wanted.Add((link.Id, product.ItemId));
            }
        }

        return wanted;
    }

    /// <summary>
    /// A conta mudou (vínculos, chave, parâmetros, situação). Chame depois de gravar a mudança. <paramref name="fullSweep"/>: a conferência completa vem antes de
    /// qualquer envio por evento (CA 14).
    /// </summary>
    public async Task AccountChangedAsync(Guid accountId, string cause, bool fullSweep = false, CancellationToken cancellationToken = default)
    {
        await RebuildIndexAsync(accountId, cancellationToken);
        interest.Invalidate();
        var account = await db.ChannelAccounts.AsNoTracking().Where(a => a.Id == accountId).Select(a => new { a.Status, a.PublishStockEnabled }).FirstOrDefaultAsync(cancellationToken);
        if (account is null || !account.PublishStockEnabled || account.Status == ChannelAccountStatus.Disconnected)
        {
            return;
        }

        if (fullSweep)
        {
            await GateAsync(accountId, cancellationToken);
        }

        await EnqueueSweepAsync(accountId, cause, cancellationToken);
    }

    /// <summary>Marca a conta para a conferência completa antes do envio por evento (CA 14).</summary>
    public async Task GateAsync(Guid accountId, CancellationToken cancellationToken = default)
    {
        var now = clock.GetUtcNow();
        await db.Database.ExecuteSqlAsync(
            $@"INSERT INTO marketplaces.sync_cursors (id, account_id, kind, cursor, last_run_at) VALUES ({Guid.CreateVersion7()}, {accountId}, {StockSyncKinds.GateCursor}, NULL, {now})
               ON CONFLICT (account_id, kind) DO UPDATE SET last_run_at = {now}", cancellationToken);
    }

    public Task EnqueueSweepAsync(Guid accountId, string cause, CancellationToken cancellationToken = default) =>
        services.GetRequiredService<ISyncQueue>().EnqueueAsync(new SyncEnqueueRequest(accountId, StockSyncKinds.Sweep, StockSyncKinds.SweepKey, SyncRequestOrigin.System,
            new Dictionary<string, string> { [StockSyncKinds.CauseKey] = StockCauses.IsKnown(cause) ? cause : StockCauses.Sweep }), cancellationToken);
}
