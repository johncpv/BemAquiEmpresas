using System.Globalization;
using BemAqui.BuildingBlocks.Authorization;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Application.Queue;
using BemAqui.Marketplaces.Domain;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Marketplaces.Application.Listings;

/// <summary>
/// <c>listing.update</c> (MKT-06f CA 2): envia ao canal <b>só os campos que mudaram</b> entre o publicado e a ficha de agora (o último conteúdo: o pedido é
/// coalescido por anúncio). As fotos novas sobem antes, pela fila (06c), com teto de espera. Aceito: o publicado passa a ser o enviado ("Alterações enviadas").
/// Recusa: "Alteração recusada pelo canal: {motivo}", sem nova tentativa, e o publicado continua o de antes. Passageira, limite e acesso: a fila de sempre.
/// O custo declarado é o do conector (<see cref="IMarketplaceConnector.UpdateListingCalls"/>); o que não foi usado volta ao orçamento.
/// </summary>
public sealed class ListingUpdateExecutor(IMarketplacesDb db, IServiceProvider services, TimeProvider clock) : ISyncExecutor
{
    private ListingPublishPlanner Planner => services.GetRequiredService<ListingPublishPlanner>();

    private ListingPictureUploads Pictures => services.GetRequiredService<ListingPictureUploads>();

    private ListingContentBaseline Baseline => services.GetRequiredService<ListingContentBaseline>();

    private ListingPublishNotices Notices => services.GetRequiredService<ListingPublishNotices>();

    private ISyncQueue Queue => services.GetRequiredService<ISyncQueue>();

    public string Kind => ListingEditSyncKinds.Update;

    public SyncPriority Priority => SyncPriority.Sweep;

    public IReadOnlyCollection<string> PayloadKeys => [];

    public int CallCost(IMarketplaceConnector connector)
    {
        ArgumentNullException.ThrowIfNull(connector);
        return Math.Clamp(connector.UpdateListingCalls, 1, 5);
    }

    public async Task<SyncExecution> ExecuteAsync(SyncContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var connector = context.Connector;
        var cost = CallCost(connector);
        var accountId = context.Call.Account.AccountId;
        if (!connector.Capabilities.HasFlag(ConnectorCapabilities.ListingEdit) || !Guid.TryParse(context.Key, out var listingId))
        {
            return SyncExecution.NoCall;
        }

        var account = await db.ChannelAccounts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == accountId && a.Status == ChannelAccountStatus.Connected, cancellationToken);
        var listing = account is null ? null
            : await db.Listings.AsNoTracking().FirstOrDefaultAsync(l => l.Id == listingId && l.AccountId == accountId
                && (l.Origin == ListingOrigin.PublishedBySystem || l.Origin == ListingOrigin.Adopted)
                && l.RemovedAt == null, cancellationToken);
        var draft = listing?.DraftId is { } draftId
            ? await db.ListingDrafts.FirstOrDefaultAsync(d => d.Id == draftId && d.AccountId == accountId && !d.IsDeleted, cancellationToken)
            : null;
        if (account is null || listing is null || draft is null || draft.ChannelUpdateAt is not { } requestedAt || !draft.IsPublishedEditable)
        {
            return SyncExecution.NoCall;
        }

        var now = clock.GetUtcNow();
        if (listing.Status is not (ListingStatus.Active or ListingStatus.Paused))
        {
            await RejectAsync(account, draft, "o anúncio não está ativo nem pausado no canal.", cancellationToken);
            return SyncExecution.NoCall;
        }

        // MKT-06i CA 12: o anúncio adotado abaixo do mínimo (ou sem mínimo) não recebe alterações; o preço do canal não muda por isso.
        if (listing.Origin == ListingOrigin.Adopted
            && (await ListingStatusService.PriceRefusalsAsync(db, account.Id, [listing.Id], cancellationToken)).GetValueOrDefault(listing.Id) is { } belowMinimum)
        {
            await RejectAsync(account, draft, belowMinimum, cancellationToken);
            return SyncExecution.NoCall;
        }

        var plan = await Planner.PlanAsync(account, draft, cancellationToken);
        if (!draft.IsConfirmedContent(ConfirmedFingerprint(plan, draft)))
        {
            // Revisão M2: a ficha mudou depois que quem tem marketplaces.publish confirmou (quem só edita não manda conteúdo ao canal). Nada vai; a pessoa confere
            // e envia de novo.
            draft.ChannelUpdateCancelled(ListingDraft.ChangedAfterConfirmationMessage);
            await db.SaveChangesAsync(cancellationToken);
            return SyncExecution.NoCall;
        }

        if (!draft.PicturesFromChannel && plan.MissingPictures.Count > 0)
        {
            if (now - requestedAt > ListingPublishRules.PicturesWait)
            {
                await RejectAsync(account, draft, "as fotos não chegaram ao canal a tempo. Confira as fotos e envie de novo.", cancellationToken);
                return SyncExecution.NoCall;
            }

            await Pictures.QueueAsync(account, draft, cancellationToken);
            await Queue.EnqueueAsync(new SyncEnqueueRequest(account.Id, Kind, listing.Id.ToString(), SyncRequestOrigin.System, NotBefore: now + TimeSpan.FromMinutes(1)),
                cancellationToken);
            return SyncExecution.NoCall;
        }

        var published = await ListingContentStore.PublishedAsync(db, draft.Id, cancellationToken);
        var channel = await ListingContentStore.ChannelAsync(db, draft.Id, cancellationToken);
        var current = ListingContentStore.FromPlan(plan, draft, published);
        var baseline = published?.Content ?? new ListingContent(null, null, [], null, [], null);
        var diff = ListingContentRules.Diff(baseline, current).Where(c => c.Changed && c.Field != ListingContentFields.Category).Select(c => c.Field).ToHashSet(StringComparer.Ordinal);
        // A trava do canal vale também na execução (a ficha pode ter mudado depois da confirmação): o campo travado não vai, e a recusa diz por quê.
        if (diff.Select(f => ListingEditService.LockOf(f, channel?.Rules, current.ListingType)).FirstOrDefault(r => r is not null) is { } locked)
        {
            await RejectAsync(account, draft, locked, cancellationToken);
            return SyncExecution.NoCall;
        }

        var changes = new ListingChanges(
            diff.Contains(ListingContentFields.Title) ? current.Title : null,
            diff.Contains(ListingContentFields.Description) ? current.Description ?? string.Empty : null,
            diff.Contains(ListingContentFields.Pictures) && !draft.PicturesFromChannel ? current.PictureIds : null,
            diff.Contains(ListingContentFields.Attributes)
                ? draft.AdoptedAt is null ? plan.Data.Attributes : current.Attributes.Select(a => new ListingDraftFeature(a.AttributeId, a.ValueId, a.Value)).ToList()
                : null,
            diff.Contains(ListingContentFields.ListingType) ? current.ListingType : null);
        if (changes.IsEmpty)
        {
            await AcceptAsync(account, draft, listing.Id, plan, published, current, cancellationToken);
            return SyncExecution.NoCall;
        }

        var meter = new ChannelCallMeter();
        var result = await connector.UpdateListingAsync(context.Call, listing.ExternalId, changes, meter, cancellationToken);
        var unused = Math.Max(0, cost - meter.Made);
        var error = result is null || (result.IsSuccess && result.Value is null)
            ? ConnectorError.Rejected(ConnectorGuard.InvalidValueCode, ConnectorGuard.InvalidValueMessage)
            : result.IsSuccess ? null : ConnectorGuard.CheckError(result.Error);
        if (error is ConnectorError.RejectedError rejected)
        {
            await RejectAsync(account, draft, ChannelText.Clean(rejected.SafeMessage, ListingDraftRules.MessageMax - 40) ?? "o canal não disse o motivo.", cancellationToken);
            return SyncExecution.Unused(unused);
        }

        if (error is not null)
        {
            return SyncExecution.Fail(error, unused);
        }

        await AcceptAsync(account, draft, listing.Id, plan, published, current, cancellationToken);
        return SyncExecution.Unused(unused);
    }

    /// <summary>Tentativas esgotadas (o canal não respondeu): a ficha sai de "enviando" com o motivo; o publicado continua o de antes.</summary>
    /// <summary>
    /// A impressão digital do que "Enviar alterações" confirma (revisão M2): a base do plano (fotos escolhidas, descrição, SKU, ficha técnica e, na grade, o
    /// formato; sem preço, quantidade e ids no canal, que mudam sozinhos) e a
    /// da ficha (título, nome do grupo, tipo de anúncio, condição, garantia e prazo), que vale também no canal sem categoria. Fora os ids das fotos no canal, que
    /// mudam quando a foto termina de subir.
    /// </summary>
    internal static string ConfirmedFingerprint(PublishPlan plan, ListingDraft draft) =>
        ListingPublishRules.ContentHash([plan.BaseFingerprint, ListingSpecReader.Fingerprint(draft, null)]);

    public async Task OnDeadLetteredAsync(Guid accountId, string key, CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(key, out var listingId))
        {
            return;
        }

        var account = await db.ChannelAccounts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == accountId, cancellationToken);
        var draftId = await db.Listings.AsNoTracking().Where(l => l.Id == listingId && l.AccountId == accountId).Select(l => l.DraftId).FirstOrDefaultAsync(cancellationToken);
        var draft = draftId is { } id ? await db.ListingDrafts.FirstOrDefaultAsync(d => d.Id == id && d.AccountId == accountId && d.ChannelUpdateAt != null, cancellationToken) : null;
        if (account is not null && draft is not null)
        {
            await RejectAsync(account, draft, "o canal não respondeu depois de várias tentativas. Envie de novo em alguns minutos.", cancellationToken);
        }
    }

    private async Task AcceptAsync(
        ChannelAccount account, ListingDraft draft, Guid listingId, PublishPlan plan, PublishedContentData? published, ListingContent current, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        // Fotos "do canal" (trazidas para a ficha) continuam as do canal.
        var sent = draft.PicturesFromChannel && published is not null ? current with { PictureIds = published.Content.PictureIds } : current;
        draft.ChannelUpdateAccepted(plan.ContentFingerprint, now);
        await db.SaveChangesAsync(cancellationToken);
        await Baseline.RecordAsync(account, draft, listingId, sent, draft.PicturesFromChannel ? published?.PictureShas ?? [] : ListingContentStore.PictureShas(plan), cancellationToken);
        await Notices.ResolveChangedAsync(account.Id, draft.Id, cancellationToken);
        await services.GetRequiredService<IChannelHealth>().ResolveAsync(account.Id, HealthKinds.ListingUpdateRejected, draft.Id.ToString(), cancellationToken);
    }

    private async Task RejectAsync(ChannelAccount account, ListingDraft draft, string reason, CancellationToken cancellationToken)
    {
        draft.ChannelUpdateRejected(reason);
        await db.SaveChangesAsync(cancellationToken);
        await Notices.RecordAsync(account.Id, draft.Id, HealthKinds.ListingUpdateRejected, HealthSeverity.Info, "O canal recusou as alterações do anúncio: confira o motivo na ficha.",
            cancellationToken);
        await Notices.NotifyAsync(draft, "Alteração recusada pelo canal: veja o motivo na ficha", "update-rejected:" + clock.GetUtcNow().UtcTicks.ToString(CultureInfo.InvariantCulture),
            cancellationToken);
    }
}
