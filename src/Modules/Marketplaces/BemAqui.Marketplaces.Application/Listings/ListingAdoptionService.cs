using System.Text.Json;
using BemAqui.BuildingBlocks.Authorization;
using BemAqui.BuildingBlocks.Identity;
using BemAqui.Inventory.Contracts;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Application.Links;
using BemAqui.Marketplaces.Application.Queue;
using BemAqui.Marketplaces.Domain;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace BemAqui.Marketplaces.Application.Listings;

/// <summary>Tipo de pedido da adoção (MKT-06i) na fila do canal: só leitura, menor prioridade, chave = id do anúncio no ERP (R-17), coalescido por anúncio.</summary>
public static class ListingAdoptionSyncKinds
{
    public const string Adopt = "listing.adopt";
}

/// <summary>Os tetos da adoção (seção <c>Marketplaces:Adoption</c>, P6-14): por adoção em lote e por dia, por conta.</summary>
public sealed class ListingAdoptionOptions
{
    public const string Section = "Marketplaces:Adoption";

    public int PerBatchMax { get; set; } = ListingAdoptionRules.DefaultPerBatch;

    public int PerDayMax { get; set; } = ListingAdoptionRules.DefaultPerDay;
}

/// <summary>Um atributo da prévia (CA 2): o id, o nome do cache da categoria (ou o id) e o valor lido, com a origem "Do canal".</summary>
public sealed record AdoptionFeatureDto(string AttributeId, string Name, string Value, string Origin);

/// <summary>
/// A prévia do que foi lido do canal (CA 2): título (ou nome do grupo), categoria (com o nome do cache, quando conhecida), tipo de anúncio, condição, quantas
/// fotos (referência, sem imagem), a ficha técnica e a descrição, todo texto limpo e cortado; e as observações ("Não foi possível ler a descrição", "Confira a
/// categoria").
/// </summary>
public sealed record AdoptionPreviewDto(
    string? Title, bool GroupTitle, string? CategoryId, string? CategoryName, string? ListingType, string Condition, int Pictures, IReadOnlyList<AdoptionFeatureDto> Attributes,
    string? Description, IReadOnlyList<string> Notes);

/// <summary>Preço do anúncio para a adoção (CA 11 e 12): o do canal, o do sistema (alvo da tabela) e o aviso de mínimo. Nada muda no canal por adotar.</summary>
public sealed record AdoptionPriceDto(decimal? ChannelPrice, decimal? SystemPrice, decimal? Minimum, string? BelowMinimum);

/// <summary>
/// A adoção de um anúncio, para o detalhe (CA 1 e 2): pode adotar (e o motivo quando não pode; <c>NeedsLink</c> leva a "Vincular"), a situação da última
/// tentativa (<c>None</c>, <c>Reading</c>, <c>Ready</c>, <c>Adopted</c>, <c>NotAdopted</c>), a prévia lida, o preço e a confirmação.
/// </summary>
public sealed record ListingAdoptionDto(
    Guid ListingId, bool Supported, bool Eligible, string? Refusal, bool NeedsLink, string State, Guid? AdoptionId, uint? Version, string? Reason, AdoptionPreviewDto? Preview,
    AdoptionPriceDto? Price, Guid? DraftId, Guid? BatchId, bool CanEdit, string Confirm);

/// <summary>Um anúncio da prévia do lote que fica fora (CA 14), com o motivo.</summary>
public sealed record AdoptionSkipDto(Guid ListingId, string Title, string Reason);

/// <summary>
/// A prévia agrupada do lote (CA 14): quantos entram, quantos não são elegíveis (e por quê), quantos já estão abaixo do mínimo, se o lote fica retido e os tetos.
/// Calculada na hora, sem gravar e sem chamar o canal.
/// </summary>
public sealed record AdoptionBatchPreviewDto(
    int Selected, int Eligible, IReadOnlyList<AdoptionSkipDto> NotEligible, int BelowMinimum, bool Held, int PerBatchMax, int PerDayMax, int UsedToday, string Summary,
    string? Blocker);

/// <summary>Um anúncio no resultado do lote (CA 16): situação, motivo e a ficha criada.</summary>
public sealed record AdoptionBatchItemDto(Guid ListingId, string Title, string State, string? Reason, Guid? DraftId, bool CanUndo);

/// <summary>O lote de adoção (CA 14 a 16): situação, a prévia vista, "47 adotados · 2 não elegíveis · 1 com erro", os anúncios e o que dá para fazer.</summary>
public sealed record AdoptionBatchDto(
    Guid Id, string State, bool OneListing, string Preview, string Summary, int Adopted, int NotEligible, int Failed, int Pending, IReadOnlyList<AdoptionBatchItemDto> Items,
    Guid? RequestedBy, DateTimeOffset RequestedAt, uint Version, bool CanUndo, bool CanRetry, string? Message);

/// <summary>
/// Adotar anúncio importado (MKT-06i): a leitura do canal pela fila (só leitura, menor prioridade, com a cota), a prévia, a ficha criada a partir do lido (sem
/// nada no canal), o lote com tetos e retenção, "Desfazer adoção" e "Tentar de novo". <c>marketplaces.edit</c> adota; enviar ao canal continua com
/// <c>marketplaces.publish</c> (06f). Anúncio, conta ou lote de outra conta ou empresa: 404 igual ao de inexistente (R-06). Nada aqui chama o canal.
/// </summary>
public sealed class ListingAdoptionService(
    IMarketplacesDb db, ISyncQueue queue, ConnectorResolver connectors, ListingAdopter adopter, ListingSpecReader specs, ICurrentUser currentUser,
    IPermissionChecker permissions, IOptions<ListingAdoptionOptions> options, TimeProvider clock)
{
    /// <summary>Janela do teto por dia e do disjuntor de lote: 24 horas.</summary>
    public static readonly TimeSpan Window = TimeSpan.FromHours(24);

    private ListingAdoptionOptions Options => options.Value;

    public async Task<Result<ListingAdoptionDto>> GetAsync(Guid accountId, Guid listingId, CancellationToken cancellationToken = default)
    {
        var account = await db.ChannelAccounts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == accountId, cancellationToken);
        var listing = account is null ? null : await db.Listings.AsNoTracking().FirstOrDefaultAsync(l => l.Id == listingId && l.AccountId == accountId, cancellationToken);
        if (account is null || listing is null)
        {
            return NotFound();
        }

        return await ViewAsync(account, listing, cancellationToken);
    }

    /// <summary>"Adotar anúncio" (CA 2): confere a elegibilidade e pede a leitura do anúncio à fila; a prévia aparece quando a leitura chega.</summary>
    public async Task<Result<ListingAdoptionDto>> ReadAsync(Guid accountId, Guid listingId, CancellationToken cancellationToken = default)
    {
        var found = await EligibleAsync(accountId, listingId, cancellationToken);
        if (found.IsFailure)
        {
            return found.Error!;
        }

        var (account, listing, _) = found.Value;
        var now = clock.GetUtcNow();
        await ExpireHeldAsync(accountId, now, cancellationToken);
        // Revisão M4: a linha aberta (avulsa) é reaproveitada; a de um lote (lendo ou esperando aprovação) segura o anúncio.
        var open = (await db.ListingAdoptions.Where(a => a.AccountId == accountId && a.ListingId == listingId
                && (a.State == ListingAdoptionState.Waiting || a.State == ListingAdoptionState.Reading || a.State == ListingAdoptionState.Ready))
            .OrderByDescending(a => a.CreatedAt).ThenByDescending(a => a.Id).ToListAsync(cancellationToken)).FirstOrDefault(a => a.IsOpen);
        if (open is { BatchId: not null })
        {
            return Busy();
        }

        if (open is null)
        {
            db.ListingAdoptions.Add(ListingAdoption.Create(accountId, listingId, null, false, false, currentUser.UserId, now));
        }
        else
        {
            open.ReadAgain();
        }

        var saved = await SaveAndEnqueueAsync(accountId, [listingId], open is null ? 1 : 0, cancellationToken);
        if (saved.IsFailure)
        {
            return saved.Error!;
        }

        return await ViewAsync(account, listing, cancellationToken);
    }

    /// <summary>
    /// A confirmação (CA 2 e 3): com a prévia lida (e recente), a ficha nasce do conteúdo lido, em "Publicado" e ligada ao anúncio; nenhuma chamada sai ao canal e
    /// nada entra na fila. Vira um lote de um anúncio (para o "Desfazer adoção").
    /// </summary>
    public async Task<Result<ListingAdoptionDto>> AdoptAsync(Guid accountId, Guid listingId, Guid adoptionId, uint version, CancellationToken cancellationToken = default)
    {
        var found = await EligibleAsync(accountId, listingId, cancellationToken);
        if (found.IsFailure)
        {
            return found.Error!;
        }

        var (account, listing, _) = found.Value;
        var adoption = await db.ListingAdoptions.FirstOrDefaultAsync(a => a.Id == adoptionId && a.AccountId == accountId && a.ListingId == listingId, cancellationToken);
        if (adoption is null)
        {
            return NotFound();
        }

        if (adoption.Version != version)
        {
            return Error.Conflict(BemAqui.BuildingBlocks.Web.ConcurrencyExceptionHandler.Code, "A prévia mudou desde que você abriu. Recarregue.");
        }

        var now = clock.GetUtcNow();
        if (adoption.State != ListingAdoptionState.Ready || adoption.ReadAt is not { } readAt || now - readAt > ListingAdoptionRules.ReadValidFor)
        {
            return Error.Conflict(ListingAdoptionRules.NotReadyCode, "A prévia do anúncio não está pronta ou ficou velha: leia o anúncio de novo.");
        }

        var batch = ListingAdoptionBatch.Create(accountId, [listingId], true, false, "1 anúncio", currentUser.UserId, now);
        db.ListingAdoptionBatches.Add(batch);
        adoption.JoinBatch(batch.Id);
        db.Entry(adoption).Property(a => a.Version).OriginalValue = version;
        var adopted = await adopter.AdoptAsync(account, adoption, currentUser.UserId, cancellationToken);
        if (adopted.IsFailure)
        {
            db.ChangeTracker.Clear();
            return adopted.Error!;
        }

        var fresh = await db.Listings.AsNoTracking().FirstAsync(l => l.Id == listing.Id, cancellationToken);
        return await ViewAsync(account, fresh, cancellationToken);
    }

    /// <summary>"Adotar os selecionados" (CA 14), a prévia agrupada: sem gravar e sem chamar o canal.</summary>
    public async Task<Result<AdoptionBatchPreviewDto>> PreviewBatchAsync(Guid accountId, IReadOnlyCollection<Guid> listingIds, CancellationToken cancellationToken = default)
    {
        var built = await BuildBatchAsync(accountId, listingIds, cancellationToken);
        return built.IsFailure ? built.Error! : built.Value.Preview;
    }

    /// <summary>
    /// "Adotar os selecionados" confirmado (CA 14): o lote nasce com os elegíveis e os não elegíveis (com o motivo); acima do limite de lote da conta, quem não tem
    /// <c>marketplaces.approve</c> deixa o lote retido. Fora da retenção, as leituras entram na fila (menor prioridade) e cada anúncio é adotado quando chega.
    /// </summary>
    public async Task<Result<AdoptionBatchDto>> CreateBatchAsync(Guid accountId, IReadOnlyCollection<Guid> listingIds, CancellationToken cancellationToken = default)
    {
        // Revisão M3: o retido vencido expira aqui (os anúncios dele ficam livres); a prévia (GET) só o trata como livre, sem gravar.
        await ExpireHeldAsync(accountId, clock.GetUtcNow(), cancellationToken);
        var built = await BuildBatchAsync(accountId, listingIds, cancellationToken);
        if (built.IsFailure)
        {
            return built.Error!;
        }

        var (preview, eligible, skipped) = built.Value;
        if (preview.Blocker is { } blocker)
        {
            return Error.Conflict(ListingAdoptionRules.CapCode, blocker);
        }

        if (eligible.Count == 0)
        {
            return Error.Conflict(ListingAdoptionRules.NotEligibleCode, preview.NotEligible.Count > 0 ? preview.NotEligible[0].Reason : "Escolha ao menos um anúncio elegível.");
        }

        var now = clock.GetUtcNow();
        var by = currentUser.UserId;
        var batch = ListingAdoptionBatch.Create(accountId, eligible.Concat(skipped.Select(s => s.ListingId)).ToList(), false, preview.Held, preview.Summary, by, now);
        db.ListingAdoptionBatches.Add(batch);
        foreach (var id in eligible)
        {
            db.ListingAdoptions.Add(ListingAdoption.Create(accountId, id, batch.Id, true, preview.Held, by, now));
        }

        foreach (var skip in skipped)
        {
            db.ListingAdoptions.Add(ListingAdoption.Refused(accountId, skip.ListingId, batch.Id, skip.Reason, by, now));
        }

        // A prévia avulsa já lida (e não confirmada) dos elegíveis dá lugar ao lote (revisão M4: uma adoção aberta por anúncio).
        var single = await db.ListingAdoptions.Where(a => a.AccountId == accountId && eligible.Contains(a.ListingId) && a.BatchId == null
            && a.State == ListingAdoptionState.Ready).ToListAsync(cancellationToken);
        foreach (var item in single)
        {
            item.Close(ListingAdoptionRules.SupersededReason);
        }

        var saved = await SaveAndEnqueueAsync(accountId, preview.Held ? [] : eligible, preview.Held ? 0 : eligible.Count, cancellationToken);
        if (saved.IsFailure)
        {
            return saved.Error!;
        }

        var message = preview.Held
            ? $"Lote retido: somados às adoções das últimas 24 horas, os anúncios passam do limite de lote da conta ({await BatchLimitAsync(accountId, cancellationToken)}). Quem tem Aprovar confirma."
            : $"Adoção pedida para {eligible.Count} {(eligible.Count == 1 ? "anúncio" : "anúncios")}: o sistema lê cada um do canal, sem mudar nada lá.";
        return (await BatchDtoAsync(accountId, batch.Id, cancellationToken)).Value with { Message = message };
    }

    public Task<Result<AdoptionBatchDto>> GetBatchAsync(Guid accountId, Guid batchId, CancellationToken cancellationToken = default) =>
        BatchDtoAsync(accountId, batchId, cancellationToken);

    /// <summary>Os lotes da conta das últimas duas semanas (os retidos primeiro), para o resultado e a aprovação.</summary>
    public async Task<Result<IReadOnlyList<AdoptionBatchDto>>> ListBatchesAsync(Guid accountId, CancellationToken cancellationToken = default)
    {
        if (!await db.ChannelAccounts.AsNoTracking().AnyAsync(a => a.Id == accountId, cancellationToken))
        {
            return NotFound();
        }

        var since = clock.GetUtcNow() - ListingAdoptionBatch.ExpiresAfter - ListingAdoptionBatch.ExpiresAfter;
        var ids = await db.ListingAdoptionBatches.AsNoTracking().Where(b => b.AccountId == accountId && !b.OneListing && b.RequestedAt >= since)
            .OrderByDescending(b => b.State == ListingAdoptionBatchState.Held).ThenByDescending(b => b.RequestedAt).Select(b => b.Id).Take(20).ToListAsync(cancellationToken);
        var result = new List<AdoptionBatchDto>();
        foreach (var id in ids)
        {
            result.Add((await BatchDtoAsync(accountId, id, cancellationToken)).Value);
        }

        return result;
    }

    /// <summary>Aprovar ou recusar o lote retido (CA 14, <c>marketplaces.approve</c>): aprovado, as leituras entram na fila; recusado, nada é lido.</summary>
    public async Task<Result<AdoptionBatchDto>> DecideAsync(Guid accountId, Guid batchId, bool approve, uint version, CancellationToken cancellationToken = default)
    {
        var batch = await db.ListingAdoptionBatches.FirstOrDefaultAsync(b => b.Id == batchId && b.AccountId == accountId, cancellationToken);
        if (batch is null)
        {
            return NotFound();
        }

        if (batch.Version != version)
        {
            return Error.Conflict(BemAqui.BuildingBlocks.Web.ConcurrencyExceptionHandler.Code, "O lote mudou desde que você abriu. Recarregue.");
        }

        var now = clock.GetUtcNow();
        var decided = batch.Decide(approve, currentUser.UserId, now);
        db.Entry(batch).Property(b => b.Version).OriginalValue = version;
        var waiting = await db.ListingAdoptions.Where(a => a.BatchId == batchId && a.AccountId == accountId && a.State == ListingAdoptionState.Waiting).ToListAsync(cancellationToken);
        if (decided.IsFailure)
        {
            if (batch.State == ListingAdoptionBatchState.Expired)
            {
                // Revisão M3: o lote expirado solta os anúncios (não voltam pelo "Tentar de novo"; ficam livres para um lote novo).
                foreach (var item in waiting)
                {
                    item.Close(ListingAdoptionRules.ExpiredReason);
                }

                await db.SaveChangesAsync(cancellationToken);
            }

            return decided.Error!;
        }

        foreach (var item in waiting)
        {
            if (approve)
            {
                item.Release(now);
            }
            else
            {
                // Revisão B1: o recusado fica encerrado, fora do "Tentar de novo".
                item.Close(ListingAdoptionRules.RefusedReason);
            }
        }

        // Revisão M2: aprovar refaz o teto do dia (com a mesma trava); as linhas passam a contar no dia em que entram na fila.
        var saved = await SaveAndEnqueueAsync(accountId, approve ? waiting.Select(w => w.ListingId).ToList() : [], approve ? waiting.Count : 0, cancellationToken);
        if (saved.IsFailure)
        {
            return saved.Error!;
        }

        return (await BatchDtoAsync(accountId, batchId, cancellationToken)).Value with
        {
            Message = approve ? $"Lote aprovado: {waiting.Count} anúncios vão ser lidos do canal." : "Lote recusado: nenhum anúncio foi lido nem adotado.",
        };
    }

    /// <summary>"Tentar de novo" (CA 15): os anúncios do lote que não foram adotados por falha da leitura voltam à fila.</summary>
    public async Task<Result<AdoptionBatchDto>> RetryAsync(Guid accountId, Guid batchId, CancellationToken cancellationToken = default)
    {
        var batch = await db.ListingAdoptionBatches.AsNoTracking().FirstOrDefaultAsync(b => b.Id == batchId && b.AccountId == accountId, cancellationToken);
        if (batch is null)
        {
            return NotFound();
        }

        // Revisão B1: só o lote na fila ou aprovado tenta de novo; o recusado ou expirado não lê nada (nem contorna a aprovação).
        if (!batch.CanRetry)
        {
            return Error.Conflict(ListingAdoptionRules.NotReadyCode, ListingAdoptionRules.ClosedBatchMessage);
        }

        var failed = await db.ListingAdoptions.Where(a => a.BatchId == batchId && a.AccountId == accountId && a.State == ListingAdoptionState.NotAdopted && !a.Skipped
                && !a.Cancelled)
            .ToListAsync(cancellationToken);
        var retried = new List<Guid>();
        foreach (var item in failed)
        {
            if (item.Retry().IsSuccess)
            {
                retried.Add(item.ListingId);
            }
        }

        if (retried.Count == 0)
        {
            return Error.Conflict(ListingAdoptionRules.NotReadyCode, "Nenhum anúncio do lote está para tentar de novo.");
        }

        var saved = await SaveAndEnqueueAsync(accountId, retried, 0, cancellationToken);
        return saved.IsFailure ? saved.Error! : (await BatchDtoAsync(accountId, batchId, cancellationToken)).Value with { Message = "Leitura pedida de novo." };
    }

    /// <summary>
    /// "Desfazer adoção" (CA 16): enquanto a ficha não foi editada, a ficha adotada é apagada e o anúncio volta a importado, sem tocar o canal. A ficha editada fica
    /// (a ficha é encerrada pela 06f), com o motivo.
    /// </summary>
    public async Task<Result<AdoptionBatchDto>> UndoAsync(Guid accountId, Guid batchId, CancellationToken cancellationToken = default)
    {
        var batch = await db.ListingAdoptionBatches.AsNoTracking().FirstOrDefaultAsync(b => b.Id == batchId && b.AccountId == accountId, cancellationToken);
        if (batch is null)
        {
            return NotFound();
        }

        var items = await db.ListingAdoptions.Where(a => a.BatchId == batchId && a.AccountId == accountId && a.State == ListingAdoptionState.Adopted && a.DraftId != null)
            .ToListAsync(cancellationToken);
        var draftIds = items.Select(i => i.DraftId!.Value).ToArray();
        var drafts = await db.ListingDrafts.Where(d => draftIds.Contains(d.Id) && d.AccountId == accountId).ToDictionaryAsync(d => d.Id, cancellationToken);
        var listingIds = items.Select(i => i.ListingId).ToArray();
        var listings = await db.Listings.Where(l => listingIds.Contains(l.Id) && l.AccountId == accountId).ToDictionaryAsync(l => l.Id, cancellationToken);
        var now = clock.GetUtcNow();
        var undone = 0;
        foreach (var item in items)
        {
            if (!drafts.TryGetValue(item.DraftId!.Value, out var draft) || !listings.TryGetValue(item.ListingId, out var listing) || draft.UndoAdoption(now).IsFailure)
            {
                continue;
            }

            listing.Unadopt(draft.Id);
            item.Undone();
            undone++;
        }

        if (undone == 0)
        {
            return Error.Conflict(ListingDraft.UndoNotAllowedCode,
                "As fichas já foram editadas: não dá para desfazer a adoção. Para parar de editar por aqui, encerre o anúncio pela ficha.");
        }

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException ex)
        {
            db.ChangeTracker.Clear();
            return BemAqui.BuildingBlocks.Web.ConcurrencyExceptionHandler.ToError(ex);
        }

        return (await BatchDtoAsync(accountId, batchId, cancellationToken)).Value with
        {
            Message = undone == 1 ? "Adoção desfeita: o anúncio voltou a ser editado só no canal." : $"Adoção desfeita em {undone} anúncios.",
        };
    }

    // ---- apoio

    private async Task<Result<(ChannelAccount Account, Listing Listing, Guid ProductId)>> EligibleAsync(Guid accountId, Guid listingId, CancellationToken cancellationToken)
    {
        var account = await db.ChannelAccounts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == accountId, cancellationToken);
        var listing = account is null ? null : await db.Listings.AsNoTracking().FirstOrDefaultAsync(l => l.Id == listingId && l.AccountId == accountId, cancellationToken);
        if (account is null || listing is null)
        {
            return NotFound();
        }

        if (!connectors.IsChannelReleased(account.Channel))
        {
            return Error.Forbidden(Error.Codes.ModuleNotReleased, BemAqui.BuildingBlocks.Web.ModuleEndpoints.NotReleasedMessage);
        }

        if (!connectors.SupportsEdit(account.Channel))
        {
            return Error.Conflict(ListingAdoptionRules.NotSupportedCode, "Este canal ainda não recebe alterações pelo sistema: a adoção não vale para ele.");
        }

        if (account.Status != ChannelAccountStatus.Connected)
        {
            return Error.Conflict(ListingDraftService.AccountNotConnectedCode, "A conta precisa estar Conectada para adotar anúncios.");
        }

        var product = await ListingAdopter.LinkedProductAsync(db, accountId, listingId, cancellationToken);
        if (ListingAdoptionRules.Refusal(listing, product is not null) is { } refusal)
        {
            return Error.Conflict(ListingAdoptionRules.NotEligibleCode, refusal);
        }

        return (account, listing, product!.Value);
    }

    private async Task<ListingAdoptionDto> ViewAsync(ChannelAccount account, Listing listing, CancellationToken cancellationToken)
    {
        var canEdit = await permissions.HasPermissionAsync("marketplaces", "edit", cancellationToken);
        var supported = connectors.SupportsEdit(account.Channel);
        var product = await ListingAdopter.LinkedProductAsync(db, account.Id, listing.Id, cancellationToken);
        var refusal = ListingAdoptionRules.Refusal(listing, product is not null);
        var last = await db.ListingAdoptions.AsNoTracking().Where(a => a.AccountId == account.Id && a.ListingId == listing.Id).OrderByDescending(a => a.CreatedAt).ThenByDescending(a => a.Id)
            .FirstOrDefaultAsync(cancellationToken);
        AdoptionPreviewDto? preview = null;
        if (last?.Content is { } content && last.State is ListingAdoptionState.Ready && ListingAdopter.Parse(content) is { } read)
        {
            preview = await PreviewAsync(account, read, cancellationToken);
        }

        var price = product is null ? null : await PriceAsync(account.Id, listing, cancellationToken);
        var state = last is null || (last.State == ListingAdoptionState.Undone && listing.Origin == ListingOrigin.Imported) ? "None" : last.State.ToString();
        return new ListingAdoptionDto(listing.Id, supported, supported && refusal is null, refusal, refusal == ListingAdoptionRules.NoLinkMessage, state, last?.Id, last?.Version,
            last?.State == ListingAdoptionState.NotAdopted ? "Não adotado: " + last.Reason : null, preview, price,
            listing.Origin == ListingOrigin.Adopted ? listing.DraftId : null, last?.BatchId, canEdit, ListingAdoptionRules.ConfirmMessage);
    }

    /// <summary>A prévia (CA 2 e 6): nomes da categoria e dos atributos pelo cache da plataforma; o que o cache não conhece fica como lido, com "Confira a categoria".</summary>
    private async Task<AdoptionPreviewDto> PreviewAsync(ChannelAccount account, AdoptionRead read, CancellationToken cancellationToken)
    {
        var category = read.CategoryId is { } id ? (await specs.CategoriesAsync(account, [id], cancellationToken)).GetValueOrDefault(id) : null;
        var names = category?.Attributes.ToDictionary(a => a.Id, a => a.Name, StringComparer.Ordinal) ?? new Dictionary<string, string>(StringComparer.Ordinal);
        var notes = read.Unreadable.Where(AdoptionParts.IsKnown).Select(AdoptionParts.Note).ToList();
        if (read.CategoryId is not null && (category is null || read.Attributes.Any(a => !names.ContainsKey(a.AttributeId))))
        {
            notes.Add(ListingAdopter.CheckCategoryNote);
        }

        return new AdoptionPreviewDto(read.Title, read.GroupTitle, read.CategoryId, category?.Name, read.ListingType, ConditionLabel(read.Condition), read.PictureIds.Count,
            read.Attributes.Select(a => new AdoptionFeatureDto(a.AttributeId, names.GetValueOrDefault(a.AttributeId) ?? a.AttributeId, a.Value ?? a.ValueId ?? string.Empty,
                "Do canal")).ToList(),
            read.Description, notes);
    }

    private async Task<AdoptionPriceDto?> PriceAsync(Guid accountId, Listing listing, CancellationToken cancellationToken)
    {
        var listingId = listing.Id;
        var linkId = await db.ListingLinks.AsNoTracking().Where(k => k.AccountId == accountId && k.ListingId == listingId && k.VariationId == null && !k.IsDeleted
            && k.Status == ListingLinkStatus.Confirmed).Select(k => (Guid?)k.Id).FirstOrDefaultAsync(cancellationToken);
        var state = linkId is null ? null : await db.PublishedStates.AsNoTracking().Where(s => s.LinkId == linkId).Select(s => new { s.PriceTarget, s.PriceMinimum })
            .FirstOrDefaultAsync(cancellationToken);
        var refusal = (await ListingStatusService.PriceRefusalsAsync(db, accountId, [listingId], cancellationToken)).GetValueOrDefault(listingId);
        return new AdoptionPriceDto(listing.ChannelPrice, state?.PriceTarget, state?.PriceMinimum, refusal);
    }

    private static string ConditionLabel(ListingCondition? condition) => condition switch
    {
        ListingCondition.New => "Novo",
        ListingCondition.Used => "Usado",
        ListingCondition.Refurbished => "Recondicionado",
        _ => "Não informada (fica Novo)",
    };

    private async Task<Result<(AdoptionBatchPreviewDto Preview, List<Guid> Eligible, List<AdoptionSkipDto> Skipped)>> BuildBatchAsync(
        Guid accountId, IReadOnlyCollection<Guid> listingIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(listingIds);
        var ids = listingIds.Distinct().ToArray();
        var perBatch = Math.Max(1, Options.PerBatchMax);
        if (ids.Length == 0 || ids.Length > perBatch)
        {
            return Error.Validation(Error.Codes.Validation, $"Escolha de 1 a {perBatch} anúncios por adoção.",
                new Dictionary<string, string[]> { ["listingIds"] = [$"Escolha de 1 a {perBatch} anúncios por adoção."] });
        }

        var account = await db.ChannelAccounts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == accountId, cancellationToken);
        var listings = account is null ? [] : await db.Listings.AsNoTracking().Where(l => l.AccountId == accountId && ids.Contains(l.Id)).ToListAsync(cancellationToken);
        if (account is null || listings.Count != ids.Length)
        {
            return NotFound();
        }

        if (!connectors.IsChannelReleased(account.Channel))
        {
            return Error.Forbidden(Error.Codes.ModuleNotReleased, BemAqui.BuildingBlocks.Web.ModuleEndpoints.NotReleasedMessage);
        }

        if (!connectors.SupportsEdit(account.Channel))
        {
            return Error.Conflict(ListingAdoptionRules.NotSupportedCode, "Este canal ainda não recebe alterações pelo sistema: a adoção não vale para ele.");
        }

        var linked = await ListingAdopter.LinkedProductsAsync(db, accountId, ids, cancellationToken);
        var now = clock.GetUtcNow();
        // Revisão M3: o anúncio que espera num lote retido já vencido conta como livre (aqui só se calcula; a expiração é gravada nos POST e na decisão).
        var heldSince = now - ListingAdoptionBatch.ExpiresAfter;
        var busy = await db.ListingAdoptions.AsNoTracking().Where(a => a.AccountId == accountId && ids.Contains(a.ListingId)
            && (a.State == ListingAdoptionState.Reading
                || (a.State == ListingAdoptionState.Ready && a.BatchId != null)
                || (a.State == ListingAdoptionState.Waiting && db.ListingAdoptionBatches.Any(b => b.Id == a.BatchId && b.State == ListingAdoptionBatchState.Held
                    && b.RequestedAt >= heldSince))))
            .Select(a => a.ListingId).Distinct().ToListAsync(cancellationToken);
        var eligible = new List<Guid>();
        var skipped = new List<AdoptionSkipDto>();
        foreach (var listing in listings.OrderBy(l => l.Title, StringComparer.CurrentCulture))
        {
            var reason = (account.Status != ChannelAccountStatus.Connected ? "A conta precisa estar Conectada para adotar anúncios." : null)
                ?? ListingAdoptionRules.Refusal(listing, linked.ContainsKey(listing.Id))
                ?? (busy.Contains(listing.Id) ? "O anúncio já está sendo lido para a adoção." : null);
            if (reason is null)
            {
                eligible.Add(listing.Id);
            }
            else
            {
                skipped.Add(new AdoptionSkipDto(listing.Id, listing.Title, reason));
            }
        }

        var below = eligible.Count == 0 ? 0 : (await ListingStatusService.PriceRefusalsAsync(db, accountId, eligible, cancellationToken)).Count;
        var used = await UsedTodayAsync(accountId, now, cancellationToken);
        string? blocker = used + eligible.Count > Options.PerDayMax
            ? $"A conta já adotou {used} anúncios nas últimas 24 horas (teto por dia: {Options.PerDayMax}). Adote menos anúncios ou tente amanhã."
            : null;
        var held = eligible.Count > 0 && !await permissions.HasPermissionAsync("marketplaces", "approve", cancellationToken)
            && used + eligible.Count > account.PublishBatchLimit;
        var summary = string.Join(" · ", new[]
        {
            $"{eligible.Count} {(eligible.Count == 1 ? "elegível" : "elegíveis")}",
            skipped.Count > 0 ? $"{skipped.Count} {(skipped.Count == 1 ? "não elegível" : "não elegíveis")}" : null,
            below > 0 ? $"{below} abaixo do mínimo" : null,
        }.Where(p => p is not null));
        return (new AdoptionBatchPreviewDto(ids.Length, eligible.Count, skipped, below, held, perBatch, Options.PerDayMax, used, summary, blocker), eligible, skipped);
    }

    /// <summary>As leituras que entraram na fila nas últimas 24 horas (revisão M2: pela entrada na fila; o que espera aprovação ainda não conta).</summary>
    private Task<int> UsedTodayAsync(Guid accountId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var since = now - Window;
        return db.ListingAdoptions.AsNoTracking().CountAsync(a => a.AccountId == accountId && a.QueuedAt != null && a.QueuedAt >= since && !a.Skipped, cancellationToken);
    }

    /// <summary>
    /// Grava a expiração dos lotes retidos vencidos da conta (revisão M3): os anúncios que esperavam ficam "não adotado" (fora do "Tentar de novo") e livres para
    /// uma adoção nova. Vai junto com a próxima gravação do pedido.
    /// </summary>
    private async Task ExpireHeldAsync(Guid accountId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var since = now - ListingAdoptionBatch.ExpiresAfter;
        var stale = await db.ListingAdoptionBatches.Where(b => b.AccountId == accountId && b.State == ListingAdoptionBatchState.Held && b.RequestedAt < since)
            .ToListAsync(cancellationToken);
        var expired = stale.Where(b => b.Expire(now)).Select(b => (Guid?)b.Id).ToArray();
        if (expired.Length == 0)
        {
            return;
        }

        var waiting = await db.ListingAdoptions.Where(a => a.AccountId == accountId && expired.Contains(a.BatchId) && a.State == ListingAdoptionState.Waiting)
            .ToListAsync(cancellationToken);
        foreach (var item in waiting)
        {
            item.Close(ListingAdoptionRules.ExpiredReason);
        }
    }

    private Task<int> BatchLimitAsync(Guid accountId, CancellationToken cancellationToken) =>
        db.ChannelAccounts.AsNoTracking().Where(a => a.Id == accountId).Select(a => a.PublishBatchLimit).FirstAsync(cancellationToken);

    private async Task<Result<AdoptionBatchDto>> BatchDtoAsync(Guid accountId, Guid batchId, CancellationToken cancellationToken)
    {
        var batch = await db.ListingAdoptionBatches.AsNoTracking().FirstOrDefaultAsync(b => b.Id == batchId && b.AccountId == accountId, cancellationToken);
        if (batch is null)
        {
            return NotFound();
        }

        var items = await db.ListingAdoptions.AsNoTracking().Where(a => a.BatchId == batchId && a.AccountId == accountId).ToListAsync(cancellationToken);
        var listingIds = items.Select(i => i.ListingId).ToArray();
        var titles = await db.Listings.AsNoTracking().Where(l => listingIds.Contains(l.Id)).Select(l => new { l.Id, l.Title }).ToDictionaryAsync(l => l.Id, l => l.Title, cancellationToken);
        var draftIds = items.Where(i => i.DraftId != null).Select(i => i.DraftId!.Value).ToArray();
        var undoable = (await db.ListingDrafts.AsNoTracking().Where(d => draftIds.Contains(d.Id)).ToListAsync(cancellationToken)).Where(d => d.CanUndoAdoption)
            .Select(d => d.Id).ToHashSet();
        var now = clock.GetUtcNow();
        var adopted = items.Count(i => i.State == ListingAdoptionState.Adopted);
        var notEligible = items.Count(i => i.Skipped);
        var failed = items.Count(i => i.State == ListingAdoptionState.NotAdopted && !i.Skipped && !i.Cancelled);
        var pending = items.Count(i => i.IsOpen);
        var dtoItems = items.OrderBy(i => titles.GetValueOrDefault(i.ListingId) ?? string.Empty, StringComparer.CurrentCulture).Select(i => new AdoptionBatchItemDto(
            i.ListingId, titles.GetValueOrDefault(i.ListingId) ?? "—", i.State.ToString(), i.Reason is null ? null : (i.Skipped ? i.Reason : "Não adotado: " + i.Reason),
            i.State == ListingAdoptionState.Adopted ? i.DraftId : null, i.State == ListingAdoptionState.Adopted && i.DraftId is { } d && undoable.Contains(d))).ToList();
        return new AdoptionBatchDto(batch.Id, (batch.IsExpired(now) ? ListingAdoptionBatchState.Expired : batch.State).ToString(), batch.OneListing, batch.Preview,
            ListingAdoptionRules.Summary(adopted, notEligible, failed), adopted, notEligible, failed, pending, dtoItems, batch.RequestedBy, batch.RequestedAt, batch.Version,
            dtoItems.Any(i => i.CanUndo), failed > 0 && batch.CanRetry, null);
    }

    /// <summary>
    /// Grava e põe as leituras na fila na mesma transação (como a 06f): a fila que recusa desfaz tudo e a recusa volta com a mensagem dela. Com
    /// <paramref name="counted"/> leituras novas no teto do dia, trava a conta (pg_advisory_xact_lock, revisão M1) e reconta antes de gravar: dois pedidos ao mesmo
    /// tempo não passam do teto juntos. Segunda adoção aberta do mesmo anúncio (índice único, revisão M4): 409.
    /// </summary>
    private async Task<Result> SaveAndEnqueueAsync(Guid accountId, IReadOnlyCollection<Guid> listingIds, int counted, CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        if (counted > 0)
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtext({"adopt:" + accountId.ToString("N")}))", cancellationToken);
            var used = await UsedTodayAsync(accountId, clock.GetUtcNow(), cancellationToken);
            if (used + counted > Options.PerDayMax)
            {
                await transaction.RollbackAsync(cancellationToken);
                db.ChangeTracker.Clear();
                return Error.Conflict(ListingAdoptionRules.CapCode,
                    $"A conta já adotou {used} anúncios nas últimas 24 horas (teto por dia: {Options.PerDayMax}): mais {counted} passa do teto. Adote menos anúncios ou tente amanhã.");
            }
        }

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException ex)
        {
            await transaction.RollbackAsync(cancellationToken);
            db.ChangeTracker.Clear();
            return BemAqui.BuildingBlocks.Web.ConcurrencyExceptionHandler.ToError(ex);
        }
        catch (DbUpdateException ex) when (BemAqui.BuildingBlocks.Persistence.DbErrors.IsUniqueViolation(ex, ListingAdoption.OpenIndex))
        {
            await transaction.RollbackAsync(cancellationToken);
            db.ChangeTracker.Clear();
            return Busy();
        }

        foreach (var id in listingIds)
        {
            var queued = await queue.EnqueueAsync(
                new SyncEnqueueRequest(accountId, ListingAdoptionSyncKinds.Adopt, id.ToString(), SyncRequestOrigin.Manual, Priority: SyncPriority.Sweep), cancellationToken);
            if (queued.IsFailure)
            {
                await transaction.RollbackAsync(cancellationToken);
                db.ChangeTracker.Clear();
                return queued.Error!;
            }
        }

        await transaction.CommitAsync(cancellationToken);
        return Result.Success();
    }

    private static Error Busy() => Error.Conflict(ListingAdoptionRules.BusyCode, ListingAdoptionRules.BusyMessage);

    private static Error NotFound() => Error.NotFound(Error.Codes.NotFound, "Anúncio não encontrado nesta conta.");
}

/// <summary>
/// Cria a ficha a partir do conteúdo lido (MKT-06i CA 3, 6, 7, 8 e 13), numa transação: a ficha em "Publicado" (texto já limpo, fotos por referência, descrição
/// "Própria deste anúncio"), a ficha técnica marcada "Do canal", o conteúdo lido como o conhecido no canal (06f) e o anúncio ligado à ficha. O vínculo, o estoque
/// e o preço não mudam; <b>nada vai ao canal</b> e nada entra na fila. Já existe ficha aberta para o produto e o tipo: 409 <c>draft_exists</c> com o link.
/// </summary>
public sealed class ListingAdopter(
    IMarketplacesDb db, ListingDraftProducts products, LinkCatalog catalog, IItems items, ListingProductFingerprints fingerprints, TimeProvider clock)
{
    public const string CheckCategoryNote = "Confira a categoria: o canal mandou campos que o sistema ainda não conhece.";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>O que fica guardado na linha da adoção: o conteúdo lido e as travas do canal (06f), os dois já limpos.</summary>
    private sealed record Stored(AdoptionRead Read, ListingEditRules? Rules);

    public static string Serialize(AdoptionRead read, ListingEditRules? rules) => JsonSerializer.Serialize(new Stored(read, ListingContentStore.Clean(rules)), Json);

    /// <summary>As travas do canal guardadas com a leitura (limpas de novo).</summary>
    public static ListingEditRules? ParseRules(string? data) => Load(data) is { } stored ? ListingContentStore.Clean(stored.Rules) : null;

    /// <summary>Lê o conteúdo guardado e o limpa de novo (defesa: o que sai daqui é sempre o saneado).</summary>
    public static AdoptionRead? Parse(string? data)
    {
        if (string.IsNullOrWhiteSpace(data) || data.Length > ListingAdoption.ContentMax)
        {
            return null;
        }

        try
        {
            return Load(data)?.Read is { } read ? Clean(read) : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static Stored? Load(string? data)
    {
        if (string.IsNullOrWhiteSpace(data) || data.Length > ListingAdoption.ContentMax)
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<Stored>(data, Json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>O conteúdo do canal limpo e cortado pelos limites neutros da 06a (título 200, descrição 5.000, valor 255, sem caractere de controle).</summary>
    public static AdoptionRead Clean(AdoptionRead read)
    {
        ArgumentNullException.ThrowIfNull(read);
        var content = ListingContentStore.Clean(read.ToContent());
        return new AdoptionRead(content.Title, read.GroupTitle, content.Description, read.Condition is { } c && Enum.IsDefined(c) ? c : null, content.CategoryId,
            content.ListingType, content.PictureIds.Where(p => !ChannelPictureIds.IsPending(p)).ToList(), content.Attributes,
            (read.Unreadable ?? []).Where(AdoptionParts.IsKnown).Distinct(StringComparer.Ordinal).ToList());
    }

    /// <summary>O conteúdo lido pelo conector, no tipo da adoção: o título do conteúdo (ou o do anúncio), a descrição à parte, a condição e os trechos não lidos.</summary>
    public static AdoptionRead FromRead(ListingContentRead read)
    {
        ArgumentNullException.ThrowIfNull(read);
        var content = read.Listing.Content ?? new ListingContent(read.Listing.Title, null, [], null, [], null);
        return Clean(new AdoptionRead(content.Title ?? read.Listing.Title, read.GroupTitle, read.Description ?? content.Description, read.Condition, content.CategoryId,
            content.ListingType, content.PictureIds ?? [], content.Attributes ?? [], read.Unreadable ?? []));
    }

    /// <summary>O produto do vínculo confirmado do anúncio inteiro (sem variação), ou nulo.</summary>
    public static async Task<Guid?> LinkedProductAsync(IMarketplacesDb db, Guid accountId, Guid listingId, CancellationToken cancellationToken) =>
        (await LinkedProductsAsync(db, accountId, [listingId], cancellationToken)).TryGetValue(listingId, out var product) ? product : null;

    public static async Task<Dictionary<Guid, Guid>> LinkedProductsAsync(IMarketplacesDb db, Guid accountId, IReadOnlyCollection<Guid> listingIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        var rows = await db.ListingLinks.AsNoTracking().Where(k => k.AccountId == accountId && listingIds.Contains(k.ListingId) && k.VariationId == null && !k.IsDeleted
            && k.Status == ListingLinkStatus.Confirmed).Select(k => new { k.ListingId, k.ProductId }).ToListAsync(cancellationToken);
        return rows.GroupBy(r => r.ListingId).ToDictionary(g => g.Key, g => g.First().ProductId);
    }

    /// <summary>Adota o anúncio da linha (lida e pronta): confere de novo a elegibilidade e cria a ficha. A linha fica "adotado" ou "não adotado" com o motivo.</summary>
    public async Task<Result<Guid>> AdoptAsync(ChannelAccount account, ListingAdoption adoption, Guid? by, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(account);
        ArgumentNullException.ThrowIfNull(adoption);
        var accountId = account.Id;
        var listingId = adoption.ListingId;
        var listing = await db.Listings.FirstOrDefaultAsync(l => l.Id == listingId && l.AccountId == accountId, cancellationToken);
        var productId = await LinkedProductAsync(db, accountId, listingId, cancellationToken);
        if (listing is null)
        {
            return Error.NotFound(Error.Codes.NotFound, "Anúncio não encontrado nesta conta.");
        }

        if (ListingAdoptionRules.Refusal(listing, productId is not null) is { } refusal)
        {
            return Error.Conflict(ListingAdoptionRules.NotEligibleCode, refusal);
        }

        if (Parse(adoption.Content) is not { } read || adoption.ContentHash is not { } hash)
        {
            return Error.Conflict(ListingAdoptionRules.NotReadyCode, "A prévia do anúncio não está pronta: leia o anúncio de novo.");
        }

        var product = await products.FindAsync(productId!.Value, cancellationToken);
        if (product is null)
        {
            return Error.Conflict(ListingAdoptionRules.NotEligibleCode, "O produto vinculado não existe mais. Vincule o anúncio de novo.");
        }

        if (product.ParentProductId is not null)
        {
            return Error.Conflict(ListingAdoptionRules.NotEligibleCode, "O anúncio está vinculado a uma variação: a adoção vale para o produto inteiro.");
        }

        var type = ChannelValues.IsExternalId(read.ListingType) ? read.ListingType : null;
        var open = await db.ListingDrafts.AsNoTracking()
            .Where(d => d.AccountId == accountId && d.ProductId == product.ProductId && d.ListingType == type && !d.IsDeleted && d.Status != ListingDraftStatus.Closed)
            .Select(d => (Guid?)d.Id).FirstOrDefaultAsync(cancellationToken);
        if (open is { } existing)
        {
            return DraftExists(existing);
        }

        var code = (await catalog.FindAsync([product.ProductId], cancellationToken)).GetValueOrDefault(product.ProductId)?.Code ?? string.Empty;
        var found = await items.FindAsync([product.ItemId], cancellationToken);
        var item = found.Count > 0 ? found[0] : null;
        var now = clock.GetUtcNow();
        var draft = ListingDraft.FromAdoption(accountId, product.ProductId, product.ItemId, listingId, read, hash, code, item?.WarrantyMonths, product.ManufacturingDays,
            product.SaleDescription, by, now);
        db.ListingDrafts.Add(draft);
        foreach (var feature in read.Attributes)
        {
            db.ListingDraftAttributes.Add(ListingDraftSpecValue.Create(draft.Id, feature.AttributeId, feature.ValueId, feature.Value, null, AttributeValueOrigin.Channel, now));
        }

        var adopted = listing.Adopt(draft.Id, hash);
        if (adopted.IsFailure)
        {
            return adopted.Error!;
        }

        adoption.Adopted(draft.Id, by, now);
        var content = read.ToContent();
        var fingerprint = await fingerprints.OfAsync(product.ProductId, cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException e) when (e.InnerException?.Message.Contains(ListingDraft.OpenIndex, StringComparison.Ordinal) == true)
        {
            await transaction.RollbackAsync(cancellationToken);
            db.ChangeTracker.Clear();
            var other = await db.ListingDrafts.AsNoTracking()
                .Where(d => d.AccountId == accountId && d.ProductId == product.ProductId && d.ListingType == type && !d.IsDeleted && d.Status != ListingDraftStatus.Closed)
                .Select(d => d.Id).FirstOrDefaultAsync(cancellationToken);
            return DraftExists(other);
        }
        catch (DbUpdateConcurrencyException ex)
        {
            await transaction.RollbackAsync(cancellationToken);
            db.ChangeTracker.Clear();
            return BemAqui.BuildingBlocks.Web.ConcurrencyExceptionHandler.ToError(ex);
        }

        // O ponto de partida da 06f: o publicado e o lido do canal são o conteúdo adotado (fotos do canal, sem os hashes da galeria).
        await ListingContentStore.SavePublishedAsync(db, draft.Id, new PublishedContentData(content, [], fingerprint), now, cancellationToken);
        await ListingContentStore.SaveChannelAsync(db, draft.Id, new ChannelContentData(content, ParseRules(adoption.Content)), now, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return draft.Id;
    }

    private static Error DraftExists(Guid draftId) =>
        Error.Conflict(ListingDraftService.DraftExistsCode, "Já existe uma ficha deste produto e tipo de anúncio nesta conta. Abra a ficha existente.") with
        {
            Data = new Dictionary<string, object?> { ["draftId"] = draftId },
        };
}
