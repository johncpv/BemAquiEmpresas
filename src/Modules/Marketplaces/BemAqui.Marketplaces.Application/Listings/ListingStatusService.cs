using BemAqui.BuildingBlocks.Authorization;
using BemAqui.BuildingBlocks.Identity;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Application.Queue;
using BemAqui.Marketplaces.Domain;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Marketplaces.Application.Listings;

/// <summary>Um anúncio que ficou fora do pedido (CA 10): o id e o motivo ("Só o anúncio ativo pode ser pausado").</summary>
public sealed record ListingStatusSkipDto(Guid ListingId, string Reason);

/// <summary>
/// O resultado de pausar, reativar ou encerrar (CA 7 a 10): o pedido, a situação (<c>Queued</c> na fila, <c>Held</c> retido para aprovar), a mensagem com o
/// mesmo verbo ("Anúncio pausado"), quantos entraram, os que ficaram fora e os avisos ("O anúncio fica pausado sem estoque até entrar estoque").
/// </summary>
public sealed record ListingStatusResultDto(Guid RequestId, string State, string Message, int Accepted, IReadOnlyList<ListingStatusSkipDto> Skipped, IReadOnlyList<string> Warnings);

/// <summary>Um anúncio do pedido retido (CA 10): id, id no canal e título (texto do canal, mostrado como texto).</summary>
public sealed record ListingStatusRequestItemDto(Guid ListingId, string ExternalId, string Title);

/// <summary>Um pedido retido para aprovação (CA 10), com a lista, quem pediu e se a aprovação pede o código (encerrar).</summary>
public sealed record ListingStatusRequestDto(
    Guid Id, string Action, string ActionLabel, string State, int Count, Guid? RequestedBy, DateTimeOffset RequestedAt, IReadOnlyList<ListingStatusRequestItemDto> Listings,
    bool TwoFactorRequired, uint Version);

/// <summary>
/// Pausar, reativar e encerrar anúncio da conta (MKT-06f CA 7 a 10 e 12), publicado pelo sistema <b>ou importado</b> (P6-05), com <c>marketplaces.publish</c>
/// (encerrar com 2FA no ato, P6-12, na rota). Um ou vários: acima do limite de lote da conta (MKT-00g2), quem não tem <c>marketplaces.approve</c> deixa o pedido
/// <b>retido</b> até alguém com a ação confirmar (R-04). A mudança fica no anúncio e a fila chama o canal. Anúncio de outra conta ou empresa: 404.
/// </summary>
public sealed class ListingStatusService(
    IMarketplacesDb db, ISyncQueue queue, ConnectorResolver connectors, ICurrentUser currentUser, IPermissionChecker permissions, TimeProvider clock)
{
    public const string NotSupportedCode = "status_not_supported";
    public const string NoStockWarning = "O anúncio fica pausado sem estoque até entrar estoque.";
    public const string NoMinimumMessage = "Sem preço mínimo: o anúncio não é reativado sem mínimo (a mesma regra de publicar). Defina o mínimo do produto.";
    public const string BelowMinimumMessage = "O preço está abaixo do mínimo: o anúncio não é reativado (a mesma regra de publicar). Confira a tabela da conta.";

    public async Task<Result<ListingStatusResultDto>> RequestAsync(
        Guid accountId, ListingStatusChange change, IReadOnlyCollection<Guid> listingIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(listingIds);
        var ids = listingIds.Distinct().ToArray();
        if (!Enum.IsDefined(change) || ids.Length == 0 || ids.Length > ListingStatusRules.BatchMax)
        {
            return Error.Validation(Error.Codes.Validation, $"Escolha de 1 a {ListingStatusRules.BatchMax} anúncios.",
                new Dictionary<string, string[]> { ["listingIds"] = [$"Escolha de 1 a {ListingStatusRules.BatchMax} anúncios."] });
        }

        var account = await db.ChannelAccounts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == accountId, cancellationToken);
        var listings = account is null ? [] : await db.Listings.Where(l => l.AccountId == accountId && ids.Contains(l.Id)).ToListAsync(cancellationToken);
        if (account is null || listings.Count != ids.Length)
        {
            return Error.NotFound(Error.Codes.NotFound, "Anúncio não encontrado nesta conta.");
        }

        if (!connectors.SupportsStatus(account.Channel))
        {
            return Error.Conflict(NotSupportedCode, "Este canal ainda não pausa, reativa nem encerra anúncio pelo sistema.");
        }

        var (valid, skipped) = await CheckAsync(accountId, listings, change, cancellationToken);
        if (valid.Count == 0)
        {
            return Error.Conflict(ListingStatusRules.InvalidCode, skipped[0].Reason);
        }

        var warnings = change == ListingStatusChange.Activate && await WithoutStockAsync(accountId, valid.Select(l => l.Id).ToList(), cancellationToken) ? [NoStockWarning] : new List<string>();
        var now = clock.GetUtcNow();
        var held = valid.Count > account.PublishBatchLimit && !await permissions.HasPermissionAsync("marketplaces", "approve", cancellationToken);
        var request = ListingStatusRequest.Create(accountId, change, valid.Select(l => l.Id).ToList(), held, currentUser.UserId, now);
        db.ListingStatusRequests.Add(request);
        if (!held)
        {
            foreach (var listing in valid)
            {
                listing.RequestStatus(change, now);
            }
        }

        await db.SaveChangesAsync(cancellationToken);
        if (!held)
        {
            await EnqueueAsync(accountId, valid, cancellationToken);
        }

        var message = held
            ? $"Pedido retido: {valid.Count} anúncios passam do limite de lote da conta ({account.PublishBatchLimit}). Quem tem Aprovar confirma."
            : valid.Count == 1 ? "Pedido enviado: " + ListingStatusRules.Done(change).ToLowerInvariant() + " assim que o canal confirmar."
            : $"Pedido enviado para {valid.Count} anúncios.";
        return new ListingStatusResultDto(request.Id, request.State.ToString(), message, valid.Count, skipped, warnings);
    }

    /// <summary>Os pedidos retidos da conta (CA 10), do mais antigo ao mais novo, com a lista de anúncios.</summary>
    public async Task<Result<IReadOnlyList<ListingStatusRequestDto>>> HeldAsync(Guid accountId, CancellationToken cancellationToken = default)
    {
        if (!await db.ChannelAccounts.AsNoTracking().AnyAsync(a => a.Id == accountId, cancellationToken))
        {
            return Error.NotFound(Error.Codes.NotFound, "Conta não encontrada.");
        }

        var requests = await db.ListingStatusRequests.AsNoTracking().Where(r => r.AccountId == accountId && r.State == ListingStatusRequestState.Held)
            .OrderBy(r => r.RequestedAt).Take(50).ToListAsync(cancellationToken);
        var ids = requests.SelectMany(r => r.ListingIds).Distinct().ToArray();
        var listings = await db.Listings.AsNoTracking().Where(l => l.AccountId == accountId && ids.Contains(l.Id))
            .Select(l => new ListingStatusRequestItemDto(l.Id, l.ExternalId, l.Title)).ToDictionaryAsync(l => l.ListingId, cancellationToken);
        return requests.Select(r => new ListingStatusRequestDto(r.Id, r.Action.ToString(), Capitalize(ListingStatusRules.Verb(r.Action)), r.State.ToString(), r.ListingIds.Length,
            r.RequestedBy, r.RequestedAt, r.ListingIds.Where(listings.ContainsKey).Select(id => listings[id]).ToList(), r.Action == ListingStatusChange.Close, r.Version)).ToList();
    }

    /// <summary>
    /// Aprovar ou recusar o pedido retido (CA 10, <c>marketplaces.approve</c>; encerrar pede o 2FA de quem aprova, na rota). Aprovado: os anúncios que ainda
    /// aceitam a mudança entram na fila; os outros ficam fora com o motivo.
    /// </summary>
    public async Task<Result<ListingStatusResultDto>> DecideAsync(Guid accountId, Guid requestId, bool approve, uint version, CancellationToken cancellationToken = default)
    {
        var request = await db.ListingStatusRequests.FirstOrDefaultAsync(r => r.Id == requestId && r.AccountId == accountId, cancellationToken);
        if (request is null)
        {
            return Error.NotFound(Error.Codes.NotFound, "Pedido não encontrado nesta conta.");
        }

        if (request.Version != version)
        {
            return Error.Conflict(BemAqui.BuildingBlocks.Web.ConcurrencyExceptionHandler.Code, "O pedido mudou desde que você abriu. Recarregue.");
        }

        var now = clock.GetUtcNow();
        var decided = request.Decide(approve, currentUser.UserId, now);
        if (decided.IsFailure)
        {
            return decided.Error!;
        }

        db.Entry(request).Property(r => r.Version).OriginalValue = version;
        if (!approve)
        {
            await db.SaveChangesAsync(cancellationToken);
            return new ListingStatusResultDto(request.Id, request.State.ToString(), "Pedido recusado: nada foi enviado ao canal.", 0, [], []);
        }

        var ids = request.ListingIds;
        var listings = await db.Listings.Where(l => l.AccountId == accountId && ids.Contains(l.Id)).ToListAsync(cancellationToken);
        var (valid, skipped) = await CheckAsync(accountId, listings, request.Action, cancellationToken);
        foreach (var listing in valid)
        {
            listing.RequestStatus(request.Action, now);
        }

        await db.SaveChangesAsync(cancellationToken);
        await EnqueueAsync(accountId, valid, cancellationToken);
        return new ListingStatusResultDto(request.Id, request.State.ToString(), $"Pedido aprovado: {valid.Count} anúncios vão para o canal.", valid.Count, skipped, []);
    }

    /// <summary>A ação do pedido retido da conta (para a rota pedir o 2FA de quem aprova o encerramento); nulo quando não existe.</summary>
    public Task<ListingStatusChange?> ActionOfAsync(Guid accountId, Guid requestId, CancellationToken cancellationToken = default) =>
        db.ListingStatusRequests.AsNoTracking().Where(r => r.Id == requestId && r.AccountId == accountId).Select(r => (ListingStatusChange?)r.Action)
            .FirstOrDefaultAsync(cancellationToken);

    private async Task EnqueueAsync(Guid accountId, IReadOnlyList<Listing> listings, CancellationToken cancellationToken)
    {
        foreach (var listing in listings)
        {
            await queue.EnqueueAsync(new SyncEnqueueRequest(accountId, ListingEditSyncKinds.Status, listing.Id.ToString(), SyncRequestOrigin.Manual), cancellationToken);
        }
    }

    /// <summary>Quem aceita a mudança e quem fica fora, com o motivo; reativar segue a regra de publicar (sem mínimo ou abaixo dele, não reativa).</summary>
    private async Task<(List<Listing> Valid, List<ListingStatusSkipDto> Skipped)> CheckAsync(
        Guid accountId, IReadOnlyList<Listing> listings, ListingStatusChange change, CancellationToken cancellationToken)
    {
        var price = change == ListingStatusChange.Activate ? await PriceRefusalsAsync(accountId, listings.Select(l => l.Id).ToList(), cancellationToken) : [];
        var valid = new List<Listing>();
        var skipped = new List<ListingStatusSkipDto>();
        foreach (var listing in listings)
        {
            var reason = (listing.RequestedStatus is not null ? "O pedido anterior deste anúncio ainda está indo para o canal." : null)
                ?? ListingStatusRules.Refusal(listing.Status, listing.RemovedAt is not null, change) ?? price.GetValueOrDefault(listing.Id);
            if (reason is null)
            {
                valid.Add(listing);
            }
            else
            {
                skipped.Add(new ListingStatusSkipDto(listing.Id, reason));
            }
        }

        return (valid, skipped);
    }

    /// <summary>
    /// CA 8: o anúncio vinculado é reativado só com preço mínimo e preço não abaixo dele (o estado publicado do vínculo). Anúncio sem vínculo confirmado não tem
    /// preço do ERP e não passa por esta regra.
    /// </summary>
    private async Task<Dictionary<Guid, string>> PriceRefusalsAsync(Guid accountId, IReadOnlyCollection<Guid> listingIds, CancellationToken cancellationToken)
    {
        var links = await db.ListingLinks.AsNoTracking().Where(k => k.AccountId == accountId && listingIds.Contains(k.ListingId) && !k.IsDeleted
            && k.Status == ListingLinkStatus.Confirmed).Select(k => new { k.Id, k.ListingId }).ToListAsync(cancellationToken);
        var linkIds = links.Select(k => k.Id).ToArray();
        var states = await db.PublishedStates.AsNoTracking().Where(s => linkIds.Contains(s.LinkId)).Select(s => new { s.LinkId, s.PriceMinimum, s.PriceTarget })
            .ToDictionaryAsync(s => s.LinkId, cancellationToken);
        var result = new Dictionary<Guid, string>();
        foreach (var link in links)
        {
            var state = states.GetValueOrDefault(link.Id);
            if (state?.PriceMinimum is not { } minimum)
            {
                result.TryAdd(link.ListingId, NoMinimumMessage);
            }
            else if (state.PriceTarget is { } target && PriceFloor.IsBelow(target, minimum))
            {
                result.TryAdd(link.ListingId, BelowMinimumMessage);
            }
        }

        return result;
    }

    /// <summary>CA 8: nenhum vínculo do anúncio tem estoque para publicar (o canal deixa o anúncio pausado sem estoque até entrar estoque).</summary>
    private async Task<bool> WithoutStockAsync(Guid accountId, IReadOnlyCollection<Guid> listingIds, CancellationToken cancellationToken)
    {
        var linkIds = db.ListingLinks.Where(k => k.AccountId == accountId && listingIds.Contains(k.ListingId) && !k.IsDeleted && k.Status == ListingLinkStatus.Confirmed)
            .Select(k => k.Id);
        var states = await db.PublishedStates.AsNoTracking().Where(s => linkIds.Contains(s.LinkId)).Select(s => s.StockTarget).ToListAsync(cancellationToken);
        return states.Count > 0 && states.All(t => t is not > 0m);
    }

    private static string Capitalize(string verb) => char.ToUpperInvariant(verb[0]) + verb[1..];
}

/// <summary>
/// <c>listing.status</c> (MKT-06f CA 7 a 9): pede ao canal a mudança guardada no anúncio (pausar, reativar ou encerrar). Aceita: a situação muda ("Pausado por
/// você"); encerrado, a ficha vai a "Encerrado" e o vínculo para de valer (estoque e preço param) e fica como histórico; pedidos já importados seguem a cadeia
/// de sempre. Recusa: o motivo fica no anúncio, sem nova tentativa. O anúncio que o canal diz não existir é marcado como removido. Uma chamada.
/// </summary>
public sealed class ListingStatusExecutor(IMarketplacesDb db, IServiceProvider services, TimeProvider clock) : ISyncExecutor
{
    public string Kind => ListingEditSyncKinds.Status;

    public SyncPriority Priority => SyncPriority.Sweep;

    public IReadOnlyCollection<string> PayloadKeys => [];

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

        if (ListingStatusRules.Refusal(listing.Status, false, change) is { } refusal)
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

        var now = clock.GetUtcNow();
        listing.StatusAccepted(change);
        await db.SaveChangesAsync(cancellationToken);
        if (change == ListingStatusChange.Close)
        {
            await CloseAsync(listing, now, cancellationToken);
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
