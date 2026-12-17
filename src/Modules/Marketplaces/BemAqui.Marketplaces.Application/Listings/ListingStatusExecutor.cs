using BemAqui.BuildingBlocks.Authorization;
using BemAqui.BuildingBlocks.Identity;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Application.Queue;
using BemAqui.Marketplaces.Domain;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Marketplaces.Application.Listings;

/// <summary>
/// <c>listing.status</c> (MKT-06f CA 7 a 9): pede ao canal a mudança guardada no anúncio (pausar, reativar ou encerrar). Aceita: a situação muda ("Pausado por
/// você"); encerrado, a ficha vai a "Encerrado" e o vínculo para de valer (estoque e preço param) e fica como histórico; pedidos já importados seguem a cadeia
/// de sempre. Recusa: o motivo fica no anúncio, sem nova tentativa. O anúncio que o canal diz não existir é marcado como removido. As chamadas que o conector declara.
/// </summary>
public sealed class ListingStatusExecutor(IMarketplacesDb db, IServiceProvider services, TimeProvider clock) : ISyncExecutor
{
    public string Kind => ListingEditSyncKinds.Status;

    public SyncPriority Priority => SyncPriority.Sweep;

    public IReadOnlyCollection<string> PayloadKeys => [];

    /// <summary>MKT-06h2: o que o conector declara (reativar relê o anúncio antes).</summary>
    public int CallCost(IMarketplaceConnector connector)
    {
        ArgumentNullException.ThrowIfNull(connector);
        return Math.Clamp(connector.SetListingStatusCalls, 1, 5);
    }

    public async Task<SyncExecution> ExecuteAsync(SyncContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var accountId = context.Call.Account.AccountId;
        if (!context.Connector.Capabilities.HasFlag(ConnectorCapabilities.ListingStatus) || !Guid.TryParse(context.Key, out var listingId))
        {
            return SyncExecution.NoCall;
        }

        var connected = await db.ChannelAccounts.AsNoTracking().AnyAsync(a => a.Id == accountId && a.Status == ChannelAccountStatus.Connected, cancellationToken);
        var listing = connected ? await db.Listings.FirstOrDefaultAsync(l => l.Id == listingId && l.AccountId == accountId && l.RemovedAt == null, cancellationToken) : null;
        if (listing?.RequestedStatus is not { } change)
        {
            return SyncExecution.NoCall;
        }

        // Revisão B2: reativar confere o mínimo de novo na execução (o mínimo ou o preço podem ter mudado desde o pedido ou a aprovação).
        var refusal = ListingStatusRules.Refusal(listing.Status, false, change)
            ?? (change == ListingStatusChange.Activate
                ? (await ListingStatusService.PriceRefusalsAsync(db, accountId, [listing.Id], cancellationToken)).GetValueOrDefault(listing.Id)
                : null);
        if (refusal is not null)
        {
            // A situação mudou no canal desde o pedido (a leitura chegou antes): o pedido sai com o motivo, sem chamar o canal.
            listing.StatusRejected(refusal);
            await db.SaveChangesAsync(cancellationToken);
            return SyncExecution.NoCall;
        }

        var result = await context.Connector.SetListingStatusAsync(context.Call, listing.ExternalId, change, cancellationToken);
        if (result is null || (result.IsSuccess && result.Value is null))
        {
            return SyncExecution.Fail(ConnectorError.Rejected(ConnectorGuard.InvalidValueCode, ConnectorGuard.InvalidValueMessage));
        }

        if (!result.IsSuccess)
        {
            var error = ConnectorGuard.CheckError(result.Error);
            switch (error)
            {
                case ConnectorError.RejectedError rejected:
                    listing.StatusRejected("O canal recusou " + ListingStatusRules.Verb(change) + ": "
                        + (ChannelText.Clean(rejected.SafeMessage, ListingStatusRules.NoteMax - 60) ?? "o canal não disse o motivo."));
                    await db.SaveChangesAsync(cancellationToken);
                    await services.GetRequiredService<IChannelHealth>().RecordAsync(accountId, HealthKinds.ListingStatusRejected, listing.ExternalId, HealthSeverity.Info,
                        "O canal recusou mudar a situação de um anúncio: confira o motivo na lista de anúncios.", cancellationToken);
                    return SyncExecution.Ok;
                case ConnectorError.NotFoundError:
                    listing.StatusRejected("O anúncio não existe mais no canal.");
                    await db.SaveChangesAsync(cancellationToken);
                    await services.GetRequiredService<ListingImporter>().MarkRemovedAsync(accountId, listing.ExternalId, cancellationToken);
                    return SyncExecution.Ok;
                default:
                    return SyncExecution.Fail(error);
            }
        }

        // Revisão B4: a situação aceita e o encerramento (ficha, vínculos e estado publicado) vão juntos; falhou no meio, nada fica gravado e a nova tentativa
        // repete tudo (pedir ao canal a situação em que o anúncio já está é inofensivo).
        var now = clock.GetUtcNow();
        await using (var transaction = await db.Database.BeginTransactionAsync(cancellationToken))
        {
            listing.StatusAccepted(change);
            await db.SaveChangesAsync(cancellationToken);
            if (change == ListingStatusChange.Close)
            {
                await CloseAsync(listing, now, cancellationToken);
            }

            await transaction.CommitAsync(cancellationToken);
        }

        await services.GetRequiredService<IChannelHealth>().ResolveAsync(accountId, HealthKinds.ListingStatusRejected, listing.ExternalId, cancellationToken);
        return SyncExecution.Ok;
    }

    /// <summary>Tentativas esgotadas: o pedido sai do anúncio com o motivo (nada mudou no canal, até onde o ERP sabe).</summary>
    public async Task OnDeadLetteredAsync(Guid accountId, string key, CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(key, out var listingId))
        {
            return;
        }

        var listing = await db.Listings.FirstOrDefaultAsync(l => l.Id == listingId && l.AccountId == accountId && l.RequestedStatus != null, cancellationToken);
        if (listing is not null)
        {
            listing.StatusRejected("O canal não respondeu depois de várias tentativas. Tente de novo em alguns minutos.");
            await db.SaveChangesAsync(cancellationToken);
        }
    }

    /// <summary>CA 9: encerrado, a ficha vai a "Encerrado" e os vínculos param de receber estoque e preço; ficam como histórico (o pedido importado segue).</summary>
    private async Task CloseAsync(Listing listing, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var listingId = listing.Id;
        var links = await db.ListingLinks.Where(k => k.ListingId == listingId && !k.IsDeleted).ToListAsync(cancellationToken);
        foreach (var link in links)
        {
            link.SetPublishStock(false, "Anúncio encerrado: o vínculo fica como histórico.");
        }

        if (listing.DraftId is { } draftId && await db.ListingDrafts.FirstOrDefaultAsync(d => d.Id == draftId && d.AccountId == listing.AccountId && !d.IsDeleted, cancellationToken)
                is { } draft)
        {
            draft.CloseByUser(now);
        }

        await db.SaveChangesAsync(cancellationToken);
        await Stock.PublishedStockService.ForgetLinksAsync(db, links.Select(k => k.Id).ToList(), now, cancellationToken);
    }
}
