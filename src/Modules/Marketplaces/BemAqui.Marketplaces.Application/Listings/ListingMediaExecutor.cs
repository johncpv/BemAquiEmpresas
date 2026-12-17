using BemAqui.Catalog.Contracts;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Application.Queue;
using BemAqui.Marketplaces.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Marketplaces.Application.Listings;

/// <summary>
/// Tipos de pedido de fotos e descrição (MKT-06c) na fila do canal: prioridade de publicação (a mais baixa, não compete com pedido, estoque nem preço), uma
/// chamada por pedido, só ids no pedido (R-17).
/// </summary>
public static class ListingMediaSyncKinds
{
    /// <summary>Enviar uma foto ao canal pelos bytes (CA 4): um pedido por foto, chave <c>picture:&lt;conta&gt;:&lt;hash&gt;</c>, a ficha no <c>payload</c>.</summary>
    public const string Picture = "listing.picture";

    /// <summary>Enviar a descrição de um anúncio já criado (CA 10): chave = id da ficha.</summary>
    public const string Description = "listing.description";

    public const string DraftPayloadKey = "draft";

    public static string PictureKey(Guid accountId, string sha256) => "picture:" + accountId.ToString("D") + ":" + sha256;

    /// <summary>Lê a chave do pedido de foto: a conta e o hash (64 hexadecimais minúsculos). Fora da forma: nulo.</summary>
    public static (Guid Account, string Sha256)? ParsePictureKey(string? key)
    {
        var parts = key?.Split(':');
        return parts is { Length: 3 } && parts[0] == "picture" && Guid.TryParseExact(parts[1], "D", out var account) && ListingMediaLimits.IsSha256(parts[2])
            ? (account, parts[2])
            : null;
    }
}

/// <summary>
/// <c>listing.picture</c> (MKT-06c CA 4 a 6, R-01, R-02): lê o arquivo <b>pelo contrato do Catálogo</b> (só limpo, só da galeria do produto da ficha, hash
/// conferido) e envia os <b>bytes</b> ao canal; guarda o id devolvido por conta e hash. O arquivo fica só em memória, nunca em disco nem em log. A mesma foto
/// (mesmo hash) já enviada ou recusada nesta conta não sobe de novo (o custo volta ao orçamento). Recusa do canal: "Recusada pelo canal: {motivo}", sem nova
/// tentativa; falha passageira: a nova tentativa da fila.
/// </summary>
public sealed class ListingPictureExecutor(IMarketplacesDb db, ListingMediaReader media, IProductPhotos photos, IServiceProvider services, TimeProvider clock)
    : ISyncExecutor
{
    public string Kind => ListingMediaSyncKinds.Picture;

    public SyncPriority Priority => SyncPriority.Sweep;

    public IReadOnlyCollection<string> PayloadKeys => [ListingMediaSyncKinds.DraftPayloadKey];

    public const string InvalidIdReason = "o canal não devolveu um identificador válido para a foto.";

    public async Task<SyncExecution> ExecuteAsync(SyncContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var accountId = context.Call.Account.AccountId;
        if (!context.Connector.Capabilities.HasFlag(ConnectorCapabilities.PictureUpload) || ListingMediaSyncKinds.ParsePictureKey(context.Key) is not { } key
            || key.Account != accountId || !Guid.TryParse(context.Payload.GetValueOrDefault(ListingMediaSyncKinds.DraftPayloadKey), out var draftId))
        {
            return SyncExecution.NoCall;
        }

        // CA 5: a foto (por hash) já está no canal desta conta, ou foi recusada há menos de 7 dias: não sobe de novo. A recusa vencida sai antes do envio (B1).
        var known = await db.ChannelPictures.FirstOrDefaultAsync(c => c.AccountId == accountId && c.Sha256 == key.Sha256, cancellationToken);
        if (known is not null && known.IsLive(clock.GetUtcNow()))
        {
            return SyncExecution.NoCall;
        }

        var account = await db.ChannelAccounts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == accountId && a.Status == ChannelAccountStatus.Connected, cancellationToken);
        var draft = account is null ? null
            : await db.ListingDrafts.FirstOrDefaultAsync(d => d.Id == draftId && d.AccountId == accountId && !d.IsDeleted
                && (d.Status == ListingDraftStatus.Ready || d.Status == ListingDraftStatus.Publishing), cancellationToken);
        if (account is null || draft is null)
        {
            return SyncExecution.NoCall;
        }

        var state = await media.LoadAsync(account, draft, cancellationToken);
        var photo = state.Selection.Selected.FirstOrDefault(p => p.Sha256 == key.Sha256);
        if (photo is null || !state.Rules.UsesPictures)
        {
            return SyncExecution.NoCall; // a foto saiu da ficha antes do envio
        }

        var file = await photos.ReadForChannelAsync(draft.ProductId, photo.AttachmentId, state.Rules.MaxPictureBytes, cancellationToken);
        if (file is null || file.Sha256 != key.Sha256 || !state.Rules.ContentTypes.Contains(file.ContentType, StringComparer.Ordinal))
        {
            return SyncExecution.NoCall; // não é mais a foto limpa da galeria (trocada, removida, grande demais): nada vai ao canal
        }

        var result = await context.Connector.UploadPictureAsync(context.Call, file.Content, file.ContentType, cancellationToken);
        var now = clock.GetUtcNow();
        if (result is null)
        {
            return SyncExecution.Fail(ConnectorError.Rejected(ConnectorGuard.InvalidValueCode, ConnectorGuard.InvalidValueMessage));
        }

        if (result.IsSuccess)
        {
            if (result.Value is null || !ChannelValues.IsExternalId(result.Value.PictureId))
            {
                // B2: o canal disse que recebeu, mas o id veio fora da forma. Fica registrada como recusada (vale 7 dias), para não reenviar a cada salvar.
                await SaveAsync(known, ChannelPicture.Rejected(accountId, key.Sha256, InvalidIdReason, now), cancellationToken);
                await services.GetRequiredService<ListingDraftIssueCalculator>().RecalculateAsync([draft], cancellationToken);
                return SyncExecution.Ok;
            }

            await SaveAsync(known, ChannelPicture.Sent(accountId, key.Sha256, result.Value.PictureId, now), cancellationToken);
            return SyncExecution.Ok;
        }

        if (result.Error is ConnectorError.RejectedError rejected)
        {
            // CA 6: recusada pelo canal (formato, tamanho, conteúdo): fica registrada, sem nova tentativa, e a ficha volta a ter pendência.
            var reason = ChannelText.Clean(rejected.SafeMessage, ListingMediaLimits.ReasonMax) ?? "o canal não disse o motivo.";
            await SaveAsync(known, ChannelPicture.Rejected(accountId, key.Sha256, reason, now), cancellationToken);
            await services.GetRequiredService<ListingDraftIssueCalculator>().RecalculateAsync([draft], cancellationToken);
            return SyncExecution.Ok;
        }

        return SyncExecution.Fail(ConnectorGuard.CheckError(result.Error));
    }

    private async Task SaveAsync(ChannelPicture? expired, ChannelPicture picture, CancellationToken cancellationToken)
    {
        if (expired is not null)
        {
            db.ChannelPictures.Remove(expired); // a recusa vencida dá lugar ao resultado novo (B1)
        }

        db.ChannelPictures.Add(picture);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException e) when (e.InnerException?.Message.Contains(ChannelPicture.AccountHashIndex, StringComparison.Ordinal) == true)
        {
            db.Entry(picture).State = EntityState.Detached; // outra execução guardou a mesma foto: vale a primeira
            if (expired is not null)
            {
                db.Entry(expired).State = EntityState.Detached;
            }
        }
    }
}

/// <summary>
/// <c>listing.description</c> (MKT-06c CA 10): a descrição do anúncio já criado pelo sistema (a própria ou a do produto, texto simples, limpa e cortada no limite
/// do conector), com nova tentativa própria da fila. Recusa: o anúncio continua publicado com "Descrição não enviada: {motivo}" e a ação "Reenviar descrição".
/// </summary>
public sealed class ListingDescriptionExecutor(IMarketplacesDb db, ListingMediaReader media, TimeProvider clock) : ISyncExecutor
{
    public string Kind => ListingMediaSyncKinds.Description;

    public SyncPriority Priority => SyncPriority.Sweep;

    public IReadOnlyCollection<string> PayloadKeys => [];

    /// <summary>O que o conector declara (MKT-06h1); o que não for usado volta ao orçamento.</summary>
    public int CallCost(IMarketplaceConnector connector) => Math.Max(1, connector?.SetDescriptionCalls ?? 1);

    public async Task<SyncExecution> ExecuteAsync(SyncContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var accountId = context.Call.Account.AccountId;
        if (!context.Connector.Capabilities.HasFlag(ConnectorCapabilities.ListingPublish) || !Guid.TryParse(context.Key, out var draftId))
        {
            return SyncExecution.NoCall;
        }

        var account = await db.ChannelAccounts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == accountId && a.Status == ChannelAccountStatus.Connected, cancellationToken);
        var draft = account is null ? null
            : await db.ListingDrafts.FirstOrDefaultAsync(d => d.Id == draftId && d.AccountId == accountId && !d.IsDeleted, cancellationToken);
        var listing = draft is null ? null : await ListingDescriptionTarget.FindAsync(db, accountId, draftId, cancellationToken);
        if (account is null || draft is null || listing is null)
        {
            return SyncExecution.NoCall;
        }

        // MKT-06i CA 12 (revisão L3): a ficha adotada abaixo do mínimo (ou sem mínimo) não manda descrição ao canal, como o envio de alterações.
        if (listing.Origin == ListingOrigin.Adopted
            && (await ListingStatusService.PriceRefusalsAsync(db, accountId, [listing.Id], cancellationToken)).GetValueOrDefault(listing.Id) is { } belowMinimum)
        {
            draft.DescriptionRejected(belowMinimum, clock.GetUtcNow());
            await db.SaveChangesAsync(cancellationToken);
            return SyncExecution.NoCall;
        }

        var state = await media.LoadAsync(account, draft, cancellationToken);
        if (ChannelText.Multiline(state.Description, state.Rules.DescriptionLimit) is not { } text)
        {
            return SyncExecution.NoCall;
        }

        // MKT-06h1: o conector conta cada chamada (criar e, se já existe, trocar); a fila devolve o declarado e não feito, também na falha.
        var meter = new ChannelCallMeter();
        var cost = CallCost(context.Connector);
        var result = await context.Connector.SetDescriptionAsync(context.Call, listing.ExternalId, text, meter, cancellationToken);
        SyncExecution Charged(SyncExecution execution) => meter.Made > cost
            ? execution with { CallsExtra = meter.Made - cost }
            : execution with { CallsUnused = cost - meter.Made };

        if (result is null || (result.IsSuccess && result.Value is null))
        {
            return Charged(SyncExecution.Fail(ConnectorError.Rejected(ConnectorGuard.InvalidValueCode, ConnectorGuard.InvalidValueMessage)));
        }

        if (result.IsSuccess)
        {
            draft.DescriptionSent(clock.GetUtcNow());
            await db.SaveChangesAsync(cancellationToken);
            return Charged(SyncExecution.Ok);
        }

        if (result.Error is ConnectorError.RejectedError rejected)
        {
            draft.DescriptionRejected(ChannelText.Clean(rejected.SafeMessage, ListingMediaLimits.ReasonMax) ?? "o canal não disse o motivo.", clock.GetUtcNow());
            await db.SaveChangesAsync(cancellationToken);
            return Charged(SyncExecution.Ok);
        }

        return Charged(SyncExecution.Fail(ConnectorGuard.CheckError(result.Error)));
    }
}

/// <summary>O anúncio que a ficha publicou (06d): da mesma conta, de origem "publicado pelo sistema" e ainda no canal.</summary>
public static class ListingDescriptionTarget
{
    public static Task<Listing?> FindAsync(IMarketplacesDb db, Guid accountId, Guid draftId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        return db.Listings.AsNoTracking().Where(l => l.AccountId == accountId && l.DraftId == draftId
            && (l.Origin == ListingOrigin.PublishedBySystem || l.Origin == ListingOrigin.Adopted) && l.RemovedAt == null)
            .FirstOrDefaultAsync(cancellationToken);
    }
}
