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
    bool RulesRead, bool CanEdit, bool CanPublish)
{
    /// <summary>MKT-06i: o anúncio foi adotado (chip "Adotado").</summary>
    public bool Adopted { get; init; }

    /// <summary>MKT-06i CA 16: o lote da adoção, para "Desfazer adoção" enquanto a ficha não foi editada.</summary>
    public Guid? AdoptionBatchId { get; init; }

    public bool CanUndoAdoption { get; init; }

    /// <summary>MKT-06i CA 12: o preço está abaixo do mínimo (ou a conta não tem mínimo): chip "Abaixo do mínimo" e o envio parado, sem mudar o canal.</summary>
    public string? BelowMinimum { get; init; }

    /// <summary>MKT-06i CA 11: "Preço no canal: R$ X · Pelo sistema: R$ Y" (informação; nada é corrigido sozinho).</summary>
    public decimal? ChannelPrice { get; init; }

    public decimal? SystemPrice { get; init; }

    /// <summary>MKT-06i CA 7: quantas fotos estão "do canal" (referência pelo id, sem imagem); zero quando a ficha usa a galeria do produto.</summary>
    public int ChannelPictures { get; init; }
}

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
    public const string ChangedInChannelCode = "changed_in_channel";
    public const string ChangedInChannelMessage = "O anúncio foi alterado no canal: escolha antes \"Trazer para a ficha\" ou \"Reenviar a ficha\".";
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
        // Revisão M1: com "Alterado no canal", enviar sobrescreveria calado o que foi feito lá (R-22): só "Trazer para a ficha" ou "Reenviar a ficha" resolvem.
        if (target.Listing.ChangedInChannelAt is not null)
        {
            return Error.Conflict(ChangedInChannelCode, ChangedInChannelMessage);
        }

        var view = await BuildAsync(target, cancellationToken);
        if (Refusal(view) is { } refused)
        {
            return refused;
        }

        return await EnqueueAsync(target, version, null, cancellationToken);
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

        // Revisão B1: o novo ponto de partida (o que o canal mostra) é gravado na mesma transação do pedido à fila; a fila recusou, nada muda.
        return await EnqueueAsync(target, version, new PublishedContentData(channel.Content, [], published?.Product), cancellationToken);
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

    /// <summary>
    /// A ficha fica "enviando" com a impressão digital do conteúdo confirmado (revisão M2: a fila só envia esse conteúdo) e o <c>listing.update</c> entra na fila,
    /// tudo na mesma transação (revisão M3): a fila que recusa (cheia, 429; conta desconectada, 404) desfaz e a recusa volta com a mensagem dela, sem ficha presa
    /// em "enviando". <paramref name=publishedFirst/>: o novo ponto de partida do "Reenviar a ficha" (revisão B1), gravado junto.
    /// </summary>
    private async Task<Result<ListingEditDto>> EnqueueAsync(EditTarget target, uint version, PublishedContentData? publishedFirst, CancellationToken cancellationToken)
    {
        var draft = target.Draft!;
        var now = clock.GetUtcNow();
        var plan = await planner.PlanAsync(target.Account, draft, cancellationToken);
        var requested = draft.RequestChannelUpdate(now, ListingUpdateExecutor.ConfirmedFingerprint(plan, draft));
        if (requested.IsFailure)
        {
            return requested.Error!;
        }

        db.Entry(draft).Property(d => d.Version).OriginalValue = version;
        await using (var transaction = await db.Database.BeginTransactionAsync(cancellationToken))
        {
            if (publishedFirst is not null)
            {
                await ListingContentStore.SavePublishedAsync(db, draft.Id, publishedFirst, now, cancellationToken);
            }

            await db.SaveChangesAsync(cancellationToken);
            var queued = await queue.EnqueueAsync(new SyncEnqueueRequest(target.Account.Id, ListingEditSyncKinds.Update, target.Listing.Id.ToString(), SyncRequestOrigin.Manual),
                cancellationToken);
            if (queued.IsFailure)
            {
                await transaction.RollbackAsync(cancellationToken);
                db.ChangeTracker.Clear();
                return queued.Error!;
            }

            await transaction.CommitAsync(cancellationToken);
        }

        return await BuildAsync(target with { Baseline = null }, cancellationToken);
    }

    private async Task<ListingEditDto> BuildAsync(EditTarget target, CancellationToken cancellationToken)
    {
        var (account, listing, draft, baselineOverride) = target;
        var canEdit = await permissions.HasPermissionAsync("marketplaces", "edit", cancellationToken);
        var canPublish = await permissions.HasPermissionAsync("marketplaces", "publish", cancellationToken);
        var url = ListingText.SafeLink(listing.Permalink, connectors.ChannelHostsOf(account.Channel));
        if (draft is null || !ListingOrigins.IsSystemManaged(listing.Origin))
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

        // MKT-06i CA 12: o adotado abaixo do mínimo (ou sem mínimo) não envia alterações (a mesma regra de publicar); o preço do canal não muda por isso.
        var adopted = listing.Origin == ListingOrigin.Adopted;
        var belowMinimum = adopted
            ? (await ListingStatusService.PriceRefusalsAsync(db, account.Id, [listing.Id], cancellationToken)).GetValueOrDefault(listing.Id)
            : null;
        string? blocker = null;
        if (belowMinimum is not null)
        {
            blocker = belowMinimum;
        }
        else if (!connectors.SupportsEdit(account.Channel))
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
        else if (baselineOverride is null && listing.ChangedInChannelAt is not null)
        {
            // Revisão M1: "Enviar alterações" fica parado com o motivo; "Reenviar a ficha" (que parte do que o canal mostra) continua valendo.
            blocker = ChangedInChannelMessage;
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
            canEdit, canPublish)
        {
            Adopted = adopted,
            AdoptionBatchId = adopted ? await AdoptionBatchAsync(account.Id, listing.Id, draft.Id, cancellationToken) : null,
            CanUndoAdoption = adopted && canEdit && draft.CanUndoAdoption,
            BelowMinimum = belowMinimum,
            ChannelPrice = adopted ? listing.ChannelPrice : null,
            SystemPrice = adopted ? plan.Price : null,
            ChannelPictures = draft.PicturesFromChannel ? published?.Content.PictureIds.Count ?? 0 : 0,
        };
    }

    private Task<Guid?> AdoptionBatchAsync(Guid accountId, Guid listingId, Guid draftId, CancellationToken cancellationToken) =>
        db.ListingAdoptions.AsNoTracking().Where(a => a.AccountId == accountId && a.ListingId == listingId && a.DraftId == draftId && a.State == ListingAdoptionState.Adopted)
            .OrderByDescending(a => a.AdoptedAt).Select(a => a.BatchId).FirstOrDefaultAsync(cancellationToken);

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
        if (!ListingOrigins.IsSystemManaged(target.Listing.Origin) || target.Draft is null)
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
        if (ListingOrigins.IsSystemManaged(listing.Origin) && listing.DraftId is { } draftId)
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
