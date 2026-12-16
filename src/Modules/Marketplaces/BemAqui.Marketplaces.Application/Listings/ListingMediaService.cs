using BemAqui.Catalog.Contracts;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Application.Queue;
using BemAqui.Marketplaces.Domain;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Marketplaces.Application.Listings;

/// <summary>
/// Uma foto da galeria na seção "Fotos e descrição" (MKT-06c CA 1 e 12): o anexo (a miniatura é servida pelo ERP, nunca pelo canal), a posição na galeria, se
/// está escolhida (e a posição no anúncio), se é a principal, as dimensões, o motivo de não servir e o chip ("small", "format", "pending", "unreadable",
/// "rejected", "sent"). Sem hash nem id do canal (CA 11).
/// </summary>
public sealed record DraftPictureDto(
    Guid AttachmentId, int GalleryPosition, bool Selected, int? Position, bool Principal, int? Width, int? Height, string? Problem, string? Chip, string? ChipLabel,
    string? ChannelReason);

/// <summary>
/// A descrição do anúncio (CA 8 e 10): o texto (o próprio ou o do produto), se é "Própria deste anúncio", o texto do produto (para "Voltar à do produto"), o
/// limite do conector, o tamanho, se é obrigatória, quando foi enviada ao canal, o motivo da recusa e se pode ser reenviada.
/// </summary>
public sealed record DraftDescriptionDto(string? Text, bool Own, string? ProductText, int Max, int Length, bool Required, DateTimeOffset? SentAt, string? Error, bool CanResend);

/// <summary>Um aviso que não bloqueia (CA 9): o campo (<c>title</c> ou <c>description</c>), o código e a mensagem.</summary>
public sealed record ContentWarningDto(string Field, string Code, string Message);

/// <summary>
/// A seção "Fotos e descrição" da ficha (MKT-06c CA 1 a 12). <c>UsesPictures</c> falso: o canal não recebe foto pelo sistema. <c>NextStep</c>: "Ver a prévia"
/// quando a seção está completa.
/// </summary>
public sealed record ListingDraftMediaDto(
    Guid DraftId, Guid ProductId, uint Version, bool Editable, bool UsesPictures, int MinPictures, int MaxPictures, int MinSidePx, int SelectedCount, bool GalleryChanged,
    IReadOnlyList<DraftPictureDto> Pictures, DraftDescriptionDto Description, IReadOnlyList<ContentWarningDto> Warnings, IReadOnlyList<ListingDraftIssueDto> Issues,
    string NextStep);

/// <summary>Salvar as fotos (CA 1): os anexos na ordem do anúncio (o primeiro é a principal) e a versão lida.</summary>
public sealed record SaveDraftPicturesInput(IReadOnlyList<Guid> AttachmentIds, uint Version);

/// <summary>Salvar a descrição (CA 8): o texto ("Própria deste anúncio") ou <c>UseProduct</c> ("Voltar à do produto"), e a versão lida.</summary>
public sealed record SaveDraftDescriptionInput(string? Text, bool UseProduct, uint Version);

/// <summary>
/// Pede o envio das fotos da ficha ao canal (MKT-06c CA 4 e 5): um pedido <c>listing.picture</c> por foto escolhida que ainda não está no canal desta conta (nem
/// foi recusada). Só com a ficha "Pronta" ou "Publicando", a conta Conectada e o canal com <c>PictureUpload</c>. A 06d chama antes de publicar.
/// </summary>
public sealed class ListingPictureUploads(IMarketplacesDb db, ListingMediaReader media, ISyncQueue queue, ConnectorResolver connectors, TimeProvider clock)
{
    public async Task<int> QueueAsync(ChannelAccount account, ListingDraft draft, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(account);
        ArgumentNullException.ThrowIfNull(draft);
        if (draft.IsDeleted || draft.Status is not (ListingDraftStatus.Ready or ListingDraftStatus.Publishing) || account.Status != ChannelAccountStatus.Connected
            || !connectors.IsChannelReleased(account.Channel))
        {
            return 0;
        }

        var state = await media.LoadAsync(account, draft, cancellationToken);
        if (!state.Rules.UsesPictures)
        {
            return 0;
        }

        var hashes = state.Selection.Selected.Select(p => p.Sha256).Distinct(StringComparer.Ordinal).ToArray();
        var accountId = account.Id;
        var now = clock.GetUtcNow();
        var known = (await db.ChannelPictures.AsNoTracking().Where(c => c.AccountId == accountId && hashes.Contains(c.Sha256)).ToListAsync(cancellationToken))
            .Where(c => c.IsLive(now)).Select(c => c.Sha256).ToList();
        var queued = 0;
        foreach (var hash in hashes.Except(known, StringComparer.Ordinal))
        {
            var request = new SyncEnqueueRequest(account.Id, ListingMediaSyncKinds.Picture, ListingMediaSyncKinds.PictureKey(account.Id, hash), SyncRequestOrigin.System,
                new Dictionary<string, string> { [ListingMediaSyncKinds.DraftPayloadKey] = draft.Id.ToString() });
            if ((await queue.EnqueueAsync(request, cancellationToken)).IsSuccess)
            {
                queued++;
            }
        }

        return queued;
    }
}

/// <summary>
/// Fotos e descrição da ficha (MKT-06c): ler a seção (sem gravar), escolher e ordenar as fotos, salvar a descrição ("Própria deste anúncio" ou "Voltar à do
/// produto"), reenviar a descrição recusada (com <c>marketplaces.publish</c>) e tirar da ficha a foto que saiu da galeria. A conta e a ficha vêm do id da URL,
/// no banco do tenant: de outra conta ou empresa, 404; foto que não é da galeria do produto da ficha, 404 igual ao de inexistente (CA 11). Nada aqui chama o
/// canal: o envio é pela fila.
/// </summary>
public sealed class ListingMediaService(
    IMarketplacesDb db, ListingMediaReader media, IProductPhotos photos, ListingDraftIssueCalculator issues, ListingPictureUploads pictureQueue, ISyncQueue queue,
    ConnectorResolver connectors, TimeProvider clock)
{
    public const string PictureNotUsableCode = "picture_not_usable";
    public const string NotPublishedCode = "listing_not_published";
    public const string NextStepDone = "Ver a prévia";
    public const string ResendNotNeededCode = "description_already_sent";
    public const string ResendWaitCode = "description_resend_wait";
    public const string PictureRetryWaitCode = "picture_retry_wait";

    /// <summary>
    /// "Tentar de novo" nas fotos recusadas pelo canal (achado B1 da 06c, <c>marketplaces.publish</c>): as recusas das fotos escolhidas saem e as fotos voltam
    /// à fila. Só depois de 15 minutos da recusa; antes disso, 409.
    /// </summary>
    public async Task<Result<ListingDraftMediaDto>> RetryPicturesAsync(Guid accountId, Guid draftId, uint version, CancellationToken cancellationToken = default)
    {
        var found = await FindAsync(accountId, draftId, tracked: true, cancellationToken);
        if (found.IsFailure)
        {
            return found.Error!;
        }

        var (account, draft) = found.Value;
        if (draft.Version != version)
        {
            return Changed();
        }

        var state = await media.LoadAsync(account, draft, cancellationToken);
        var hashes = state.Selection.Selected.Select(p => p.Sha256).Distinct(StringComparer.Ordinal).ToArray();
        var rejected = await db.ChannelPictures.Where(c => c.AccountId == accountId && hashes.Contains(c.Sha256) && c.Status == ChannelPictureStatus.Rejected)
            .ToListAsync(cancellationToken);
        var now = clock.GetUtcNow();
        var ready = rejected.Where(c => c.CanRetry(now)).ToList();
        if (ready.Count == 0)
        {
            return rejected.Count == 0 ? Error.Conflict(PictureRetryWaitCode, "Nenhuma foto desta ficha está recusada pelo canal.")
                : Error.Conflict(PictureRetryWaitCode, "O canal recusou há pouco. Tente de novo em alguns minutos.");
        }

        db.ChannelPictures.RemoveRange(ready);
        await db.SaveChangesAsync(cancellationToken);
        await AfterChangeAsync(account, draft, cancellationToken);
        return await DtoAsync(account, draft, cancellationToken);
    }

    public async Task<Result<ListingDraftMediaDto>> GetAsync(Guid accountId, Guid draftId, CancellationToken cancellationToken = default)
    {
        var found = await FindAsync(accountId, draftId, tracked: false, cancellationToken);
        return found.IsFailure ? found.Error! : await DtoAsync(found.Value.Account, found.Value.Draft, cancellationToken);
    }

    public async Task<Result<ListingDraftMediaDto>> SavePicturesAsync(Guid accountId, Guid draftId, SaveDraftPicturesInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var found = await FindAsync(accountId, draftId, tracked: true, cancellationToken);
        if (found.IsFailure)
        {
            return found.Error!;
        }

        var (account, draft) = found.Value;
        if (draft.Version != input.Version)
        {
            return Changed();
        }

        var ids = input.AttachmentIds ?? [];
        if (ids.Count > ListingMediaLimits.MaxPicturesCeiling || ids.Distinct().Count() != ids.Count)
        {
            return Error.Validation(Error.Codes.Validation, "Escolha cada foto uma vez só.",
                new Dictionary<string, string[]> { ["attachmentIds"] = [$"Escolha até {ListingMediaLimits.MaxPicturesCeiling} fotos, cada uma uma vez só."] });
        }

        var rules = media.RulesOf(account);
        if (!rules.UsesPictures && ids.Count > 0)
        {
            return Error.Conflict(PublishSupport.NotSupportedCode, "Este canal não recebe fotos pelo sistema.");
        }

        // CA 11: só foto da galeria do produto desta ficha; de outro produto ou de outra empresa é igual a inexistente.
        var gallery = (await photos.GalleryForChannelAsync(draft.ProductId, cancellationToken)).ToDictionary(p => p.AttachmentId);
        var rows = new List<ListingDraftPicture>();
        var now = clock.GetUtcNow();
        foreach (var id in ids)
        {
            if (!gallery.TryGetValue(id, out var photo) || !ListingMediaLimits.IsSha256(photo.Sha256))
            {
                return Error.NotFound(Error.Codes.NotFound, "Foto não encontrada neste produto.");
            }

            var problem = ListingPictureChoice.Problem(new MediaPhoto(photo.AttachmentId, photo.ContentType, photo.Width, photo.Height, photo.Sha256, photo.Pending, photo.ChannelFormat), rules);
            if (problem is not null)
            {
                return Error.Validation(PictureNotUsableCode, "Esta foto não serve para o canal: " + problem.Message,
                    new Dictionary<string, string[]> { ["attachmentIds"] = [problem.Message] });
            }

            rows.Add(ListingDraftPicture.Create(draft.Id, id, photo.Sha256, rows.Count, now));
        }

        var chosen = draft.ChoosePictures(now);
        if (chosen.IsFailure)
        {
            return chosen.Error!;
        }

        db.ListingDraftPictures.RemoveRange(await db.ListingDraftPictures.Where(p => p.DraftId == draft.Id).ToListAsync(cancellationToken));
        db.ListingDraftPictures.AddRange(rows);
        db.Entry(draft).Property(d => d.Version).OriginalValue = input.Version;
        await db.SaveChangesAsync(cancellationToken);
        await AfterChangeAsync(account, draft, cancellationToken);
        return await DtoAsync(account, draft, cancellationToken);
    }

    public async Task<Result<ListingDraftMediaDto>> SaveDescriptionAsync(Guid accountId, Guid draftId, SaveDraftDescriptionInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var found = await FindAsync(accountId, draftId, tracked: true, cancellationToken);
        if (found.IsFailure)
        {
            return found.Error!;
        }

        var (account, draft) = found.Value;
        if (draft.Version != input.Version)
        {
            return Changed();
        }

        var state = await media.LoadAsync(account, draft, cancellationToken);
        var set = SetDescription(draft, input.UseProduct ? null : input.Text ?? string.Empty, input.UseProduct, state.ProductDescription);
        if (set.IsFailure)
        {
            return set.Error!;
        }

        if (set.Value)
        {
            db.Entry(draft).Property(d => d.Version).OriginalValue = input.Version;
            await db.SaveChangesAsync(cancellationToken);
            await AfterChangeAsync(account, draft, cancellationToken);
        }

        return await DtoAsync(account, draft, cancellationToken);
    }

    /// <summary>
    /// A descrição salva pela ficha (06a) ou pela seção (CA 8): texto igual ao do produto continua "do produto"; diferente vira "Própria deste anúncio".
    /// <paramref name="useProduct"/> volta à do produto.
    /// </summary>
    public Result<bool> SetDescription(ListingDraft draft, string? text, bool useProduct, string? productText)
    {
        ArgumentNullException.ThrowIfNull(draft);
        if (useProduct)
        {
            return draft.SetDescription(productText, own: false, clock.GetUtcNow());
        }

        var clean = ListingDraftText.Multiline(text, ListingDraftLimits.DescriptionMax);
        var own = !string.Equals(clean, ListingDraftText.Multiline(productText, ListingDraftLimits.DescriptionMax), StringComparison.Ordinal);
        return draft.SetDescription(clean, own, clock.GetUtcNow());
    }

    /// <summary>"Reenviar descrição" (CA 10, <c>marketplaces.publish</c>): só da ficha que já publicou o anúncio; o envio é pela fila.</summary>
    public async Task<Result<ListingDraftMediaDto>> ResendDescriptionAsync(Guid accountId, Guid draftId, uint version, CancellationToken cancellationToken = default)
    {
        var found = await FindAsync(accountId, draftId, tracked: false, cancellationToken);
        if (found.IsFailure)
        {
            return found.Error!;
        }

        var (account, draft) = found.Value;
        if (draft.Version != version)
        {
            return Changed();
        }

        if (await ListingDescriptionTarget.FindAsync(db, accountId, draftId, cancellationToken) is null)
        {
            return Error.Conflict(NotPublishedCode, "A descrição só é enviada depois que o anúncio for publicado.");
        }

        // B3: só a descrição recusada volta ao canal, e com espera desde a última resposta (o botão não vira envio em rajada).
        if (draft.DescriptionError is null)
        {
            return Error.Conflict(ResendNotNeededCode, "A descrição já está no canal.");
        }

        if (!draft.CanResendDescription(clock.GetUtcNow()))
        {
            return Error.Conflict(ResendWaitCode, "O canal respondeu há pouco. Tente de novo em alguns minutos.");
        }

        var queued = await queue.EnqueueAsync(new SyncEnqueueRequest(account.Id, ListingMediaSyncKinds.Description, draft.Id.ToString(), SyncRequestOrigin.Manual), cancellationToken);
        return queued.IsFailure ? queued.Error! : await DtoAsync(account, draft, cancellationToken);
    }

    /// <summary>
    /// A galeria do produto mudou (CA 3, chamado pelo consumidor de <c>ProductChanged</c>): a foto escolhida que saiu (excluída, infectada) ou foi trocada (outro
    /// arquivo) sai da ficha, e a ficha ganha "A galeria do produto mudou: confira as fotos". Nada mudou: nada é gravado.
    /// </summary>
    public async Task ReconcileGalleryAsync(Guid productId, CancellationToken cancellationToken = default)
    {
        var drafts = await db.ListingDrafts
            .Where(d => d.ProductId == productId && d.PicturesChosen && !d.IsDeleted && (d.Status == ListingDraftStatus.Draft || d.Status == ListingDraftStatus.Ready))
            .OrderBy(d => d.Id).Take(ListingDraftIssueCalculator.MaxPerRun).ToListAsync(cancellationToken);
        if (drafts.Count == 0)
        {
            return;
        }

        var gallery = (await photos.GalleryForChannelAsync(productId, cancellationToken)).ToDictionary(p => p.AttachmentId, p => p.Sha256);
        var draftIds = drafts.Select(d => d.Id).ToArray();
        var rows = await db.ListingDraftPictures.Where(p => draftIds.Contains(p.DraftId)).ToListAsync(cancellationToken);
        var now = clock.GetUtcNow();
        var changed = false;
        foreach (var row in rows.Where(r => !gallery.TryGetValue(r.AttachmentId, out var sha) || sha != r.Sha256))
        {
            db.ListingDraftPictures.Remove(row);
            drafts.First(d => d.Id == row.DraftId).MarkGalleryChanged(now);
            changed = true;
        }

        if (changed)
        {
            await db.SaveChangesAsync(cancellationToken);
        }
    }

    private async Task AfterChangeAsync(ChannelAccount account, ListingDraft draft, CancellationToken cancellationToken)
    {
        await issues.RecalculateAsync([draft], cancellationToken);
        await pictureQueue.QueueAsync(account, draft, cancellationToken);
    }

    private async Task<Result<(ChannelAccount Account, ListingDraft Draft)>> FindAsync(Guid accountId, Guid draftId, bool tracked, CancellationToken cancellationToken)
    {
        var account = await db.ChannelAccounts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == accountId, cancellationToken);
        if (account is null)
        {
            return Error.NotFound(Error.Codes.NotFound, "Conta não encontrada.");
        }

        var query = db.ListingDrafts.Where(d => d.Id == draftId && d.AccountId == accountId && !d.IsDeleted);
        var draft = await (tracked ? query : query.AsNoTracking()).FirstOrDefaultAsync(cancellationToken);
        return draft is null ? Error.NotFound(Error.Codes.NotFound, "Ficha do anúncio não encontrada nesta conta.") : (account, draft);
    }

    private async Task<ListingDraftMediaDto> DtoAsync(ChannelAccount account, ListingDraft draft, CancellationToken cancellationToken)
    {
        var state = await media.LoadAsync(account, draft, cancellationToken);
        var rules = state.Rules;
        var pictures = state.Selection.Gallery.Select((view, index) =>
        {
            var channel = state.ChannelPictures.GetValueOrDefault(view.Photo.Sha256);
            var selected = view.SelectedPosition is not null;
            var (chip, label) = view.Problem is { } problem ? (problem.Code, problem.Code switch
                {
                    "pending" => "Em verificação",
                    "format" => "Formato não aceito",
                    "small" => "Pequena",
                    _ => "Tamanho ilegível",
                })
                : selected && channel?.Status == ChannelPictureStatus.Rejected ? ("rejected", "Recusada pelo canal")
                : selected && channel?.Status == ChannelPictureStatus.Sent ? ("sent", "Enviada")
                : ((string?)null, (string?)null);
            return new DraftPictureDto(view.Photo.AttachmentId, index, selected, view.SelectedPosition, view.SelectedPosition == 0, view.Photo.Width, view.Photo.Height,
                view.Problem?.Message, chip, label, selected && channel?.Status == ChannelPictureStatus.Rejected ? channel.Reason : null);
        }).ToList();
        var published = !draft.IsEditable && await ListingDescriptionTarget.FindAsync(db, account.Id, draft.Id, cancellationToken) is not null;
        var description = new DraftDescriptionDto(state.Description, draft.DescriptionOwn, state.ProductDescription, rules.DescriptionLimit, state.Description?.Length ?? 0,
            rules.DescriptionRequired, draft.DescriptionSentAt, draft.DescriptionError, published && connectors.SupportsPublish(account.Channel) && draft.DescriptionError is not null);
        var mediaIssues = draft.IsEditable
            ? state.Issues.Select(i => new ListingDraftIssueDto(i.Field, ListingDraftRules.SectionOf(i.Field), i.Code, i.Message, i.Action, i.ActionLabel)).ToList()
            : [];
        return new ListingDraftMediaDto(draft.Id, draft.ProductId, draft.Version, draft.CanEditContent, rules.UsesPictures, rules.MinPictures, state.Selection.MaxPictures,
            rules.MinSidePx, state.Selection.Selected.Count, draft.PicturesChosen && draft.PicturesReview, pictures, description,
            state.Warnings.Select(w => new ContentWarningDto(w.Field, w.Code, w.Message)).ToList(), mediaIssues,
            mediaIssues.Count == 0 ? NextStepDone : mediaIssues[0].ActionLabel);
    }

    private static Error Changed() => Error.Conflict(BemAqui.BuildingBlocks.Web.ConcurrencyExceptionHandler.Code, "A ficha mudou desde que você abriu. Recarregue.");
}
