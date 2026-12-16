using System.Globalization;
using BemAqui.BuildingBlocks.Authorization;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Application.Queue;
using BemAqui.Marketplaces.Domain;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Marketplaces.Application.Listings;

/// <summary>Um campo do "O que muda no canal" (CA 1): o campo, o rótulo, se mudou, o texto e a trava do canal (com o motivo), quando há.</summary>
public sealed record ListingEditFieldDto(string Field, string Label, bool Changed, string Text, string? LockedReason);

/// <summary>
/// A edição do anúncio (MKT-06f CA 1, 2, 4 a 6 e 11). <c>Editable</c> falso no importado (P6-05): "Feito no canal: edite o conteúdo lá". <c>Changes</c>: o que
/// muda no canal (publicado × ficha); <c>ChannelChanges</c>: o que foi alterado no canal (publicado × canal). <c>Sending</c>: "Enviar alterações" confirmado e
/// sem resposta; com a conta parada, <c>WaitingAccount</c> ("Aguardando a conta"). Calculada na hora, sem gravar e sem chamar o canal.
/// </summary>
public sealed record ListingEditDto(
    Guid ListingId, Guid? DraftId, uint? Version, string Origin, bool Editable, string? NotEditableReason, string? ListingUrl, IReadOnlyList<ListingEditFieldDto> Changes,
    string? Summary, bool CanSend, string? Blocker, bool Sending, bool WaitingAccount, string? UpdateError, DateTimeOffset? UpdatedAt, bool ChangedInChannel,
    IReadOnlyList<ListingEditFieldDto> ChannelChanges, string? ChannelSummary, bool ProductChanged, string? ProductSummary, IReadOnlyList<string> ListingTypes,
    bool RulesRead, bool CanEdit, bool CanPublish);

/// <summary>
/// Editar o anúncio publicado pelo sistema (MKT-06f): ver o que muda no canal (<c>marketplaces.view</c>, sem gravar), "Enviar alterações" e "Reenviar a ficha"
/// (<c>marketplaces.publish</c>), "Trazer para a ficha", "Atualizar a ficha com o produto" e pedir a leitura do canal (<c>marketplaces.edit</c>). Anúncio de
/// outra conta ou empresa: 404 igual ao de inexistente (CA 12). Importado: 409 <c>not_published_by_system</c> (P6-05). Nada aqui chama o canal.
/// </summary>
public sealed class ListingEditService(
    IMarketplacesDb db, ListingPublishPlanner planner, ListingContentBaselineReader reader, ISyncQueue queue, ConnectorResolver connectors, IPermissionChecker permissions,
    ListingProductFingerprints fingerprints, ListingPublishNotices notices, TimeProvider clock)
{
    public const string NotPublishedBySystemCode = "not_published_by_system";
    public const string NothingToSendCode = "nothing_to_send";
    public const string EditBlockedCode = "edit_blocked";
    public const string NotChangedInChannelCode = "not_changed_in_channel";
    public const string ProductNotChangedCode = "product_not_changed";
    public const string ImportedMessage = "Feito no canal: edite o conteúdo lá.";

    public async Task<Result<ListingEditDto>> GetAsync(Guid accountId, Guid listingId, CancellationToken cancellationToken = default)
    {
        var found = await FindAsync(accountId, listingId, cancellationToken);
        return found.IsFailure ? found.Error! : await BuildAsync(found.Value, cancellationToken);
    }

    /// <summary>
    /// "Enviar alterações" (CA 2): confere de novo o que muda e as travas do canal; sem pendência, a ficha fica "enviando" e o <c>listing.update</c> entra na fila
    /// (coalescido por anúncio). Quem chama o canal é a fila.
    /// </summary>
    public async Task<Result<ListingEditDto>> SendAsync(Guid accountId, Guid listingId, uint version, CancellationToken cancellationToken = default)
    {
        var found = await EditableAsync(accountId, listingId, version, cancellationToken);
        if (found.IsFailure)
        {
            return found.Error!;
        }

        var target = found.Value;
        var view = await BuildAsync(target, cancellationToken);
        if (Refusal(view) is { } refused)
        {
            return refused;
        }

        return await EnqueueAsync(target, version, cancellationToken);
    }

    /// <summary>
    /// "Reenviar a ficha" (CA 5): o anúncio foi alterado no canal e a pessoa quer a ficha de volta lá ("Isto desfaz no canal as mudanças feitas lá"). O ponto de
    /// partida passa a ser o que o canal mostra, para só os campos diferentes irem; segue o "Enviar alterações".
    /// </summary>
    public async Task<Result<ListingEditDto>> ResendAsync(Guid accountId, Guid listingId, uint version, CancellationToken cancellationToken = default)
    {
        var found = await EditableAsync(accountId, listingId, version, cancellationToken);
        if (found.IsFailure)
        {
            return found.Error!;
        }

        var target = found.Value;
        var draft = target.Draft!;
        var channel = await ListingContentStore.ChannelAsync(db, draft.Id, cancellationToken);
        if (target.Listing.ChangedInChannelAt is null || channel is null)
        {
            return Error.Conflict(NotChangedInChannelCode, "O anúncio não foi alterado no canal.");
        }

        var published = await ListingContentStore.PublishedAsync(db, draft.Id, cancellationToken);
        var view = await BuildAsync(target with { Baseline = channel.Content }, cancellationToken);
        if (Refusal(view) is { } refused)
        {
            return refused;
        }

        await ListingContentStore.SavePublishedAsync(db, draft.Id, new PublishedContentData(channel.Content, [], published?.Product), clock.GetUtcNow(), cancellationToken);
        return await EnqueueAsync(target, version, cancellationToken);
    }

    /// <summary>
    /// "Trazer para a ficha" (CA 5): a ficha passa a ter o conteúdo do canal (título, descrição e ficha técnica; as fotos ficam "do canal", sem baixar imagem,
    /// R-02) e o conhecido no canal vira o lido. Nada vai ao canal. Auditado pela ficha e pelos valores da ficha técnica.
    /// </summary>
    public async Task<Result<ListingEditDto>> BringAsync(Guid accountId, Guid listingId, uint version, CancellationToken cancellationToken = default)
    {
        var found = await EditableAsync(accountId, listingId, version, cancellationToken);
        if (found.IsFailure)
        {
            return found.Error!;
        }

        var (account, listing, maybeDraft, _) = found.Value;
        var draft = maybeDraft!;
        var channel = await ListingContentStore.ChannelAsync(db, draft.Id, cancellationToken);
        if (listing.ChangedInChannelAt is null || channel is null)
        {
            return Error.Conflict(NotChangedInChannelCode, "O anúncio não foi alterado no canal.");
        }

        var now = clock.GetUtcNow();
        var taken = draft.TakeFromChannel(channel.Content.Title, channel.Content.Description, now);
        if (taken.IsFailure)
        {
            return taken.Error!;
        }

        var draftId = draft.Id;
        var values = await db.ListingDraftAttributes.Where(a => a.DraftId == draftId).ToDictionaryAsync(a => a.AttributeId, StringComparer.Ordinal, cancellationToken);
        foreach (var feature in channel.Content.Attributes)
        {
            if (values.TryGetValue(feature.AttributeId, out var row))
            {
                row.Set(feature.ValueId, feature.Value, row.Unit, now);
            }
            else
            {
                db.ListingDraftAttributes.Add(ListingDraftSpecValue.Create(draftId, feature.AttributeId, feature.ValueId, feature.Value, null, AttributeValueOrigin.Typed, now));
            }
        }

        db.Entry(draft).Property(d => d.Version).OriginalValue = version;
        listing.ContentKnown(connectors.ContentHashOf(account.Channel, channel.Content));
        await db.SaveChangesAsync(cancellationToken);
        var published = await ListingContentStore.PublishedAsync(db, draftId, cancellationToken);
        await ListingContentStore.SavePublishedAsync(db, draftId, new PublishedContentData(channel.Content, [], published?.Product), now, cancellationToken);
        await notices.ResolveChangedAsync(account.Id, draftId, cancellationToken);
        return await BuildAsync(found.Value, cancellationToken);
    }

    /// <summary>
    /// "Atualizar a ficha com o produto" (CA 6): o que mudou no produto entra na ficha (nome no título, descrição de venda, galeria) e a impressão digital do
    /// produto passa a ser a de agora. Nada é enviado: "Enviar alterações" mostra o que muda.
    /// </summary>
    public async Task<Result<ListingEditDto>> TakeFromProductAsync(Guid accountId, Guid listingId, uint version, CancellationToken cancellationToken = default)
    {
        var found = await EditableAsync(accountId, listingId, version, cancellationToken);
        if (found.IsFailure)
        {
            return found.Error!;
        }

        var draft = found.Value.Draft!;
        if (draft.ProductChangedAt is null)
        {
            return Error.Conflict(ProductNotChangedCode, "O produto não mudou desde a publicação.");
        }

        var product = await reader.ProductAsync(draft.ProductId, cancellationToken);
        var taken = draft.TakeFromProduct(product?.Description, product?.SaleDescription, clock.GetUtcNow());
        if (taken.IsFailure)
        {
            return taken.Error!;
        }

        db.Entry(draft).Property(d => d.Version).OriginalValue = version;
        await db.SaveChangesAsync(cancellationToken);
        if (await ListingContentStore.PublishedAsync(db, draft.Id, cancellationToken) is { } published)
        {
            await ListingContentStore.SavePublishedAsync(db, draft.Id, published with { Product = await fingerprints.OfAsync(draft.ProductId, cancellationToken) },
                clock.GetUtcNow(), cancellationToken);
        }

        return await BuildAsync(found.Value, cancellationToken);
    }

    /// <summary>Pede a leitura do anúncio no canal (o conteúdo e as travas), pela fila. Só leitura no canal.</summary>
    public async Task<Result> ReadChannelAsync(Guid accountId, Guid listingId, CancellationToken cancellationToken = default)
    {
        var found = await FindAsync(accountId, listingId, cancellationToken);
        if (found.IsFailure)
        {
            return found.Error!;
        }

        var (account, listing, _, _) = found.Value;
        if (account.Status == ChannelAccountStatus.Connected && connectors.IsChannelReleased(account.Channel) && listing.RemovedAt is null)
        {
            await queue.EnqueueAsync(new SyncEnqueueRequest(account.Id, ListingSyncKinds.Fetch, listing.ExternalId, SyncRequestOrigin.Manual), cancellationToken);
        }

        return Result.Success();
    }

    private static Error? Refusal(ListingEditDto view)
    {
        if (view.Blocker is { } blocker)
        {
            return Error.Conflict(EditBlockedCode, blocker);
        }

        var locked = view.Changes.Where(c => c.Changed && c.LockedReason is not null).ToList();
        if (locked.Count > 0)
        {
            return Error.Validation(Error.Codes.Validation, locked[0].LockedReason!, locked.ToDictionary(c => c.Field, c => new[] { c.LockedReason! }));
        }

        return view.Changes.Any(c => c.Changed) ? null : Error.Conflict(NothingToSendCode, "Nada mudou na ficha desde a última publicação.");
    }

    private async Task<Result<ListingEditDto>> EnqueueAsync(EditTarget target, uint version, CancellationToken cancellationToken)
    {
        var draft = target.Draft!;
        var requested = draft.RequestChannelUpdate(clock.GetUtcNow());
        if (requested.IsFailure)
        {
            return requested.Error!;
        }

        db.Entry(draft).Property(d => d.Version).OriginalValue = version;
        await db.SaveChangesAsync(cancellationToken);
        await queue.EnqueueAsync(new SyncEnqueueRequest(target.Account.Id, ListingEditSyncKinds.Update, target.Listing.Id.ToString(), SyncRequestOrigin.Manual), cancellationToken);
        return await BuildAsync(target with { Baseline = null }, cancellationToken);
    }

    private async Task<ListingEditDto> BuildAsync(EditTarget target, CancellationToken cancellationToken)
    {
        var (account, listing, draft, baselineOverride) = target;
        var canEdit = await permissions.HasPermissionAsync("marketplaces", "edit", cancellationToken);
        var canPublish = await permissions.HasPermissionAsync("marketplaces", "publish", cancellationToken);
        var url = ListingText.SafeLink(listing.Permalink, connectors.ChannelHostsOf(account.Channel));
        if (draft is null || listing.Origin != ListingOrigin.PublishedBySystem)
        {
            return new ListingEditDto(listing.Id, null, null, listing.Origin.ToString(), false, ImportedMessage, url, [], null, false, null, false, false, null, null, false, [], null,
                false, null, [], false, canEdit, canPublish);
        }

        var published = await ListingContentStore.PublishedAsync(db, draft.Id, cancellationToken);
        var channel = await ListingContentStore.ChannelAsync(db, draft.Id, cancellationToken);
        var plan = await planner.PlanAsync(account, draft, cancellationToken);
        var current = ListingContentStore.FromPlan(plan, draft, published);
        var baseline = baselineOverride ?? published?.Content ?? channel?.Content ?? new ListingContent(null, null, [], null, [], null);
        var rules = channel?.Rules;
        // A categoria do anúncio publicado não muda por aqui (a categoria migrada pelo canal é aviso, não divergência): fica fora do que vai.
        var diff = ListingContentRules.Diff(baseline, current).Where(c => c.Field != ListingContentFields.Category).ToList();
        var changes = diff.Select(c => new ListingEditFieldDto(c.Field, ListingContentFields.Label(c.Field), c.Changed, c.Text,
            c.Changed ? LockOf(c.Field, rules, current.ListingType) : null)).ToList();
        var channelChanges = listing.ChangedInChannelAt is not null && channel is not null && published is not null
            ? ListingContentRules.Diff(published.Content, channel.Content).Select(c => new ListingEditFieldDto(c.Field, ListingContentFields.Label(c.Field), c.Changed, c.Text, null))
                .ToList()
            : [];

        string? blocker = null;
        if (!connectors.SupportsEdit(account.Channel))
        {
            blocker = "Este canal ainda não recebe alterações pelo sistema.";
        }
        else if (!draft.IsPublishedEditable)
        {
            blocker = draft.Status == ListingDraftStatus.Closed ? "O anúncio está encerrado: crie outra ficha a partir desta."
                : "A ficha só envia alterações quando o anúncio está publicado.";
        }
        else if (listing.RemovedAt is not null || listing.Status is not (ListingStatus.Active or ListingStatus.Paused))
        {
            blocker = "Só o anúncio ativo ou pausado no canal recebe alterações.";
        }
        else if (string.IsNullOrWhiteSpace(current.Title))
        {
            blocker = "Falta o título.";
        }
        else if (!draft.PicturesFromChannel && plan.Media.Rules.UsesPictures && current.PictureIds.Count < plan.Media.Rules.MinPictures)
        {
            blocker = "Escolha ao menos " + plan.Media.Rules.MinPictures.ToString(CultureInfo.InvariantCulture) + " foto para o anúncio.";
        }
        else if (draft.ChannelUpdateAt is not null)
        {
            blocker = "As alterações anteriores ainda estão indo para o canal.";
        }

        var sending = draft.ChannelUpdateAt is not null;
        var waiting = sending && (account.Status != ChannelAccountStatus.Connected || !connectors.IsChannelReleased(account.Channel));
        var fields = (draft.ChangedFields ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries);
        var canSend = canPublish && blocker is null && changes.Any(c => c.Changed) && !changes.Any(c => c.Changed && c.LockedReason is not null);
        return new ListingEditDto(listing.Id, draft.Id, draft.Version, listing.Origin.ToString(), draft.IsPublishedEditable, null, url, changes,
            ListingContentRules.Summary(diff), canSend, blocker, sending, waiting, draft.ChannelUpdateError, draft.ChannelUpdatedAt,
            listing.ChangedInChannelAt is not null, channelChanges, listing.ChangedInChannelAt is not null && channel is not null && published is not null
                ? ListingContentRules.Summary(ListingContentRules.Diff(published.Content, channel.Content)) : null,
            draft.ProductChangedAt is not null, draft.ProductChangedAt is not null ? ProductFingerprint.Summary(fields) : null, rules?.ListingTypes ?? [], channel is not null,
            canEdit, canPublish);
    }

    /// <summary>
    /// A trava do canal do campo (CA 1, R-23): título com vendas, categoria que não muda e tipo de anúncio (troca uma vez, só para os tipos que o canal oferece ao
    /// anúncio). A categoria do anúncio publicado não muda por aqui.
    /// </summary>
    public static string? LockOf(string field, ListingEditRules? rules, string? listingType) => field switch
    {
        ListingContentFields.Title => rules?.TitleLockedReason,
        ListingContentFields.Category => rules?.CategoryLockedReason ?? "A categoria do anúncio publicado não muda por aqui.",
        ListingContentFields.ListingType => rules?.ListingTypeLockedReason
            ?? (rules is { ListingTypes.Count: > 0 } && (listingType is null || !rules.ListingTypes.Contains(listingType, StringComparer.Ordinal))
                ? "O canal não oferece este tipo de anúncio para este anúncio." : null),
        _ => null,
    };

    private async Task<Result<EditTarget>> EditableAsync(Guid accountId, Guid listingId, uint version, CancellationToken cancellationToken)
    {
        var found = await FindAsync(accountId, listingId, cancellationToken, tracked: true);
        if (found.IsFailure)
        {
            return found.Error!;
        }

        var target = found.Value;
        if (target.Listing.Origin != ListingOrigin.PublishedBySystem || target.Draft is null)
        {
            return Error.Conflict(NotPublishedBySystemCode, ImportedMessage);
        }

        if (target.Draft.Version != version)
        {
            return Error.Conflict(BemAqui.BuildingBlocks.Web.ConcurrencyExceptionHandler.Code, "A ficha mudou desde que você abriu. Recarregue.");
        }

        return target;
    }

    private async Task<Result<EditTarget>> FindAsync(Guid accountId, Guid listingId, CancellationToken cancellationToken, bool tracked = false)
    {
        var account = await db.ChannelAccounts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == accountId, cancellationToken);
        var listings = tracked ? db.Listings : db.Listings.AsNoTracking();
        var listing = account is null ? null : await listings.FirstOrDefaultAsync(l => l.Id == listingId && l.AccountId == accountId, cancellationToken);
        if (account is null || listing is null)
        {
            return Error.NotFound(Error.Codes.NotFound, "Anúncio não encontrado nesta conta.");
        }

        ListingDraft? draft = null;
        if (listing.Origin == ListingOrigin.PublishedBySystem && listing.DraftId is { } draftId)
        {
            var drafts = tracked ? db.ListingDrafts : db.ListingDrafts.AsNoTracking();
            draft = await drafts.FirstOrDefaultAsync(d => d.Id == draftId && d.AccountId == accountId && !d.IsDeleted, cancellationToken);
        }

        return new EditTarget(account, listing, draft, null);
    }

    private sealed record EditTarget(ChannelAccount Account, Listing Listing, ListingDraft? Draft, ListingContent? Baseline);
}

/// <summary>O produto pelo Catálogo para "Atualizar a ficha com o produto" (o nome e a descrição de venda de agora).</summary>
public sealed class ListingContentBaselineReader(ListingDraftProducts products)
{
    public Task<BemAqui.Catalog.Contracts.SellableProduct?> ProductAsync(Guid productId, CancellationToken cancellationToken = default) => products.FindAsync(productId, cancellationToken);
}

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
            : await db.Listings.AsNoTracking().FirstOrDefaultAsync(l => l.Id == listingId && l.AccountId == accountId && l.Origin == ListingOrigin.PublishedBySystem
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

        var plan = await Planner.PlanAsync(account, draft, cancellationToken);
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
            diff.Contains(ListingContentFields.Attributes) ? plan.Data.Attributes : null,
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
