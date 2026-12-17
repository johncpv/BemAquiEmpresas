using BemAqui.BuildingBlocks.Identity;
using BemAqui.Catalog.Contracts;
using BemAqui.Inventory.Contracts;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Application.Links;
using BemAqui.Marketplaces.Application.Queue;
using BemAqui.Marketplaces.Domain;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Marketplaces.Application.Listings;

/// <summary>Pendência como a tela mostra (CA 7 e 15): o campo, a seção da ficha, o código, a mensagem e a ação.</summary>
public sealed record ListingDraftIssueDto(string Field, string Section, string Code, string Message, string Action, string ActionLabel);

/// <summary>Linha da aba "A publicar" (CA 15).</summary>
public sealed record ListingDraftSummaryDto(
    Guid Id, Guid AccountId, Guid ProductId, string ProductCode, string ProductName, string? Title, string? ListingType, string Status, string StatusLabel, int IssueCount,
    DateTimeOffset UpdatedAt);

/// <summary>Embalagem para envio do produto (CAT-10a): peso em gramas e medidas em cm.</summary>
public sealed record ListingDraftPackageDto(int WeightG, decimal HeightCm, decimal WidthCm, decimal LengthCm);

/// <summary>O produto da ficha como o Catálogo diz agora: código, nome de venda, ativo, marca e embalagem (lidos, não copiados).</summary>
public sealed record ListingDraftProductDto(Guid Id, string Code, string Name, bool IsActive, bool IsKit, string? Brand, bool BrandNone, ListingDraftPackageDto? Package);

/// <summary>Perfil de publicação da conta (CA 10): o formato das variações, se o canal monta o título, o teto do título, quando foi lido e se está velho (24 h).</summary>
public sealed record ListingDraftProfileDto(string VariationShape, bool ChannelAssignsTitle, int? MaxTitleLength, DateTimeOffset ReadAt, bool Stale);

/// <summary>
/// A ficha do anúncio (CA 3 a 15). <b>Sem preço nem quantidade</b> (R-11). <c>Profile</c> nulo = o perfil da conta ainda não foi lido (a leitura está na fila).
/// <c>NextStep</c>: o próximo passo sugerido ("Escolher a categoria").
/// </summary>
public sealed record ListingDraftDto(
    Guid Id, Guid AccountId, string AccountName, string ChannelName, string Status, string StatusLabel, string? Title, string? GroupName, string Condition,
    int? WarrantyMonths, int? ManufacturingDays, string Sku, string? Description, string? ListingType, string? CategoryId, bool Editable, bool CanDelete, uint Version,
    DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt, ListingDraftProductDto Product, ListingDraftProfileDto? Profile, IReadOnlyList<ListingDraftIssueDto> Issues,
    string NextStep)
{
    /// <summary>MKT-06e: a ficha é de um pai de grade (a tela mostra a seção "Variações").</summary>
    public bool HasGrade { get; init; }

    /// <summary>MKT-06f: o anúncio que a ficha publicou (não família), para a seção "O que muda no canal"; nulo antes de publicar.</summary>
    public Guid? ListingId { get; init; }
}

/// <summary>
/// "Publicar este produto" ou "Novo anúncio" (CA 3 a 5): o produto (simples ou kit; variação sozinha não), o tipo de anúncio (vazio até a 06b) e as duas
/// confirmações explícitas: publicar também noutro tipo (P6-04) e publicar outro mesmo com o produto já vinculado a anúncio importado (CA 5).
/// </summary>
public sealed record CreateListingDraftInput(Guid ProductId, string? ListingType, bool ConfirmOtherType, bool ConfirmDespiteLinked);

/// <summary>Salvar a ficha (CA 7): os campos e a versão lida pela tela.</summary>
public sealed record SaveListingDraftInput(
    string? Title, string? GroupName, string? Condition, int? WarrantyMonths, int? ManufacturingDays, string? ListingType, string? Description, uint Version);

/// <summary>
/// A ficha do anúncio (MKT-06a): criar a partir do produto, ler, salvar, excluir o rascunho e listar as da conta. A conta vem do id da URL, no banco do tenant: de
/// outra empresa ou inexistente é 404; a ficha só vale na conta da rota (outra conta da mesma empresa também é 404, IDOR, CA 12). O produto é conferido pelo
/// contrato do Catálogo, nunca pelo id enviado. Nada aqui chama o canal: o perfil da conta é lido pela fila (<c>listing.profile</c>), só com ids no pedido (R-17).
/// O texto da ficha nunca vai a log.
/// </summary>
public sealed class ListingDraftService(
    IMarketplacesDb db, ConnectorResolver connectors, ISellableProducts sellable, LinkCatalog catalog, IItems items, ISyncQueue queue, ListingDraftIssueCalculator issues,
    ListingSpecService specs, ListingDraftProducts draftProducts, ICurrentUser currentUser, TimeProvider clock)
{
    public const string DraftExistsCode = "draft_exists";
    public const string OtherTypeExistsCode = "other_type_exists";
    public const string AlreadyLinkedCode = "already_linked";
    public const string AccountNotConnectedCode = "account_not_connected";
    public const string VariationNotAllowedCode = "variation_not_allowed";
    public const string ProductInactiveCode = "product_inactive";
    public const string DraftPublishedCode = "draft_published";
    public const string FirstNextStep = "Escolher a categoria";

    public async Task<Result<IReadOnlyList<ListingDraftSummaryDto>>> ListAsync(Guid accountId, CancellationToken cancellationToken = default)
    {
        if (!await db.ChannelAccounts.AsNoTracking().AnyAsync(a => a.Id == accountId, cancellationToken))
        {
            return AccountNotFound();
        }

        var drafts = await db.ListingDrafts.AsNoTracking().Where(d => d.AccountId == accountId && !d.IsDeleted).OrderByDescending(d => d.UpdatedAt).Take(500)
            .ToListAsync(cancellationToken);
        var ids = drafts.Select(d => d.Id).ToArray();
        var counts = await db.ListingDraftIssues.AsNoTracking().Where(i => ids.Contains(i.DraftId)).GroupBy(i => i.DraftId)
            .Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.Count, cancellationToken);
        var products = await draftProducts.DescribeAsync(drafts.Select(d => d.ProductId).Distinct().ToArray(), cancellationToken);
        return drafts.Select(d =>
        {
            var product = products.GetValueOrDefault(d.ProductId);
            return new ListingDraftSummaryDto(d.Id, d.AccountId, d.ProductId, product?.Code ?? "—", product?.Name ?? "Produto excluído", d.Title, d.ListingType,
                d.Status.ToString(), ListingDraftTransitions.Label(d.Status), d.IsEditable ? counts.GetValueOrDefault(d.Id) : 0, d.UpdatedAt);
        }).ToList();
    }

    public Task<Result<ListingDraftDto>> CreateAsync(Guid accountId, CreateListingDraftInput input, CancellationToken cancellationToken = default) =>
        CreateAsync(accountId, input, currentUser.UserId, null, cancellationToken);

    /// <summary>MKT-06g: o job do lote cria a ficha em nome de quem criou o lote, já marcada com o lote (as mesmas conferências da ficha feita uma a uma).</summary>
    internal async Task<Result<ListingDraftDto>> CreateAsync(Guid accountId, CreateListingDraftInput input, Guid? by, Guid? batchId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        var account = await db.ChannelAccounts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == accountId, cancellationToken);
        if (account is null)
        {
            return AccountNotFound();
        }

        var resolved = connectors.Resolve(account.Channel);
        if (resolved.IsFailure)
        {
            return resolved.Error!;
        }

        if (!connectors.SupportsPublish(account.Channel))
        {
            return Error.Conflict(PublishSupport.NotSupportedCode, PublishSupport.NotSupportedMessage);
        }

        if (account.Status != ChannelAccountStatus.Connected)
        {
            return Error.Conflict(AccountNotConnectedCode, "A conta precisa estar Conectada para criar a ficha do anúncio.");
        }

        // CA 12: o produto vem do Catálogo pelo contrato (existe e é desta empresa). MKT-06e: o pai de grade entra (publica as variações escolhidas).
        var product = await sellable.FindAsync(input.ProductId, cancellationToken);
        var grade = product is null ? (await draftProducts.GradesAsync([input.ProductId], cancellationToken)).GetValueOrDefault(input.ProductId) : null;
        product ??= grade?.Parent;
        if (product is null)
        {
            return ProductNotFound();
        }

        if (product.ParentProductId is not null)
        {
            return Error.Validation(VariationNotAllowedCode, "Publique o produto inteiro, não uma variação sozinha.");
        }

        // Revisão M1: grade só em canal que declara anúncio com variações.
        if (grade is not null && !connectors.SupportsVariations(account.Channel))
        {
            return Error.Conflict(VariationsNotSupportedCode, ListingVariationRules.NotSupportedNote);
        }

        if (!product.IsActive)
        {
            return Error.Validation(ProductInactiveCode, "O produto está inativo. Reative o produto para publicar.");
        }

        var listingType = ListingDraftText.Line(input.ListingType, ListingDraftLimits.ListingTypeMax);
        if (listingType is not null && !ChannelValues.IsExternalId(listingType))
        {
            return Error.Validation(Error.Codes.Validation, "Escolha um tipo de anúncio da lista.",
                new Dictionary<string, string[]> { ["listingType"] = ["Escolha um tipo de anúncio da lista."] });
        }

        var open = await db.ListingDrafts.AsNoTracking()
            .Where(d => d.AccountId == accountId && d.ProductId == product.ProductId && !d.IsDeleted && d.Status != ListingDraftStatus.Closed)
            .Select(d => new { d.Id, d.ListingType }).ToListAsync(cancellationToken);
        if (open.FirstOrDefault(d => d.ListingType == listingType) is { } same)
        {
            return DraftExists(same.Id);
        }

        if (open.Count > 0 && !input.ConfirmOtherType)
        {
            var other = open[0];
            return Error.Conflict(OtherTypeExistsCode, "Já existe um anúncio deste produto nesta conta. Publicar também em outro tipo de anúncio?") with
            {
                Data = new Dictionary<string, object?> { ["draftId"] = other.Id, ["listingType"] = other.ListingType },
            };
        }

        // CA 5: o produto já vinculado a anúncio importado na mesma conta pede a confirmação "Publicar outro mesmo assim".
        if (!input.ConfirmDespiteLinked)
        {
            // MKT-06e: no pai de grade, vale o vínculo de qualquer variação dele.
            var linkedIds = grade is null ? [product.ProductId] : grade.Variants.Select(v => v.Product.ProductId).Append(product.ProductId).ToArray();
            var linked = await (from k in db.ListingLinks.AsNoTracking()
                                join l in db.Listings.AsNoTracking() on k.ListingId equals l.Id
                                where k.AccountId == accountId && linkedIds.Contains(k.ProductId) && k.Status == ListingLinkStatus.Confirmed && !k.IsDeleted
                                      && l.AccountId == accountId && l.RemovedAt == null
                                orderby l.Title
                                select new { l.Id, l.Title }).FirstOrDefaultAsync(cancellationToken);
            if (linked is not null)
            {
                return Error.Conflict(AlreadyLinkedCode, "Este produto já tem anúncio nesta conta: " + linked.Title + " (vinculado)") with
                {
                    Data = new Dictionary<string, object?> { ["listingId"] = linked.Id, ["listingTitle"] = linked.Title },
                };
            }
        }

        var code = grade?.Code ?? (await catalog.FindAsync([product.ProductId], cancellationToken)).GetValueOrDefault(product.ProductId)?.Code ?? string.Empty;
        var found = await items.FindAsync([product.ItemId], cancellationToken);
        var item = found.Count > 0 ? found[0] : null;
        var now = clock.GetUtcNow();
        var draft = ListingDraft.Create(accountId, product.ProductId, product.ItemId, listingType, product.Description, product.ManufacturingDays, product.SaleDescription,
            item?.WarrantyMonths, code, by, now, grade is not null);
        if (batchId is { } batch)
        {
            draft.JoinBatch(batch);
        }

        db.ListingDrafts.Add(draft);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException e) when (e.InnerException?.Message.Contains(ListingDraft.OpenIndex, StringComparison.Ordinal) == true)
        {
            // Duas criações ao mesmo tempo: o índice único decide; a segunda recebe a mesma resposta da ficha existente.
            db.ChangeTracker.Clear();
            var existing = await db.ListingDrafts.AsNoTracking()
                .Where(d => d.AccountId == accountId && d.ProductId == product.ProductId && d.ListingType == listingType && !d.IsDeleted && d.Status != ListingDraftStatus.Closed)
                .Select(d => d.Id).FirstOrDefaultAsync(cancellationToken);
            return DraftExists(existing);
        }

        await issues.RecalculateAsync([draft], cancellationToken);
        await EnsureProfileAsync(account, cancellationToken);
        return await DtoAsync(account, draft, cancellationToken);
    }

    public async Task<Result<ListingDraftDto>> GetAsync(Guid accountId, Guid draftId, CancellationToken cancellationToken = default)
    {
        var account = await db.ChannelAccounts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == accountId, cancellationToken);
        if (account is null)
        {
            return AccountNotFound();
        }

        var draft = await db.ListingDrafts.AsNoTracking().FirstOrDefaultAsync(d => d.Id == draftId && d.AccountId == accountId && !d.IsDeleted, cancellationToken);
        if (draft is null)
        {
            return DraftNotFound();
        }

        // CA 7: a lista "O que falta" é conferida de novo ao abrir, em memória: a leitura (marketplaces.view) não grava a ficha. Quem grava são os consumidores
        // de evento, a conferência de hora em hora e o salvar.
        var preview = await issues.PreviewAsync(account, draft, cancellationToken);

        // CA 10: a ficha abre e o perfil da conta é lido pela fila, se não houver ou tiver mais de 24 h (só o pedido na fila; a ficha não é gravada).
        await EnsureProfileAsync(account, cancellationToken);
        return await DtoAsync(account, draft, cancellationToken, preview);
    }

    public async Task<Result<ListingDraftDto>> SaveAsync(Guid accountId, Guid draftId, SaveListingDraftInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var account = await db.ChannelAccounts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == accountId, cancellationToken);
        if (account is null)
        {
            return AccountNotFound();
        }

        var draft = await db.ListingDrafts.FirstOrDefaultAsync(d => d.Id == draftId && d.AccountId == accountId && !d.IsDeleted, cancellationToken);
        if (draft is null)
        {
            return DraftNotFound();
        }

        if (draft.Version != input.Version)
        {
            return Changed();
        }

        if (!Enum.TryParse<ListingCondition>(input.Condition ?? nameof(ListingCondition.New), false, out var condition) || !Enum.IsDefined(condition))
        {
            return Error.Validation(Error.Codes.Validation, "Confira os campos da ficha.", new Dictionary<string, string[]> { ["condition"] = ["Escolha a condição."] });
        }

        var edited = draft.Edit(input.Title, input.GroupName, condition, input.WarrantyMonths, input.ManufacturingDays, input.ListingType, input.Description, clock.GetUtcNow());
        if (edited.IsFailure)
        {
            return edited.Error!;
        }

        if (input.Description is not null)
        {
            // MKT-06c CA 8: texto diferente do de venda do produto vira "Própria deste anúncio"; igual, continua o do produto.
            var productText = ListingDraftText.Multiline((await draftProducts.FindAsync(draft.ProductId, cancellationToken))?.SaleDescription, ListingDraftLimits.DescriptionMax);
            var clean = ListingDraftText.Multiline(input.Description, ListingDraftLimits.DescriptionMax);
            draft.SetDescription(clean, !string.Equals(clean, productText, StringComparison.Ordinal), clock.GetUtcNow());
        }

        var type = draft.ListingType;
        if (await db.ListingDrafts.AsNoTracking().AnyAsync(
                d => d.Id != draft.Id && d.AccountId == accountId && d.ProductId == draft.ProductId && d.ListingType == type && !d.IsDeleted && d.Status != ListingDraftStatus.Closed,
                cancellationToken))
        {
            var other = await db.ListingDrafts.AsNoTracking()
                .Where(d => d.Id != draft.Id && d.AccountId == accountId && d.ProductId == draft.ProductId && d.ListingType == type && !d.IsDeleted && d.Status != ListingDraftStatus.Closed)
                .Select(d => d.Id).FirstAsync(cancellationToken);
            return DraftExists(other);
        }

        db.Entry(draft).Property(d => d.Version).OriginalValue = input.Version;
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException e) when (e.InnerException?.Message.Contains(ListingDraft.OpenIndex, StringComparison.Ordinal) == true)
        {
            // Duas fichas trocando para o mesmo tipo ao mesmo tempo: o índice único decide, como na criação.
            db.ChangeTracker.Clear();
            var existing = await db.ListingDrafts.AsNoTracking()
                .Where(d => d.Id != draftId && d.AccountId == accountId && d.ProductId == draft.ProductId && d.ListingType == type && !d.IsDeleted && d.Status != ListingDraftStatus.Closed)
                .Select(d => d.Id).FirstOrDefaultAsync(cancellationToken);
            return DraftExists(existing);
        }

        // MKT-06b CA 12: recalcula e, se a ficha foi a "Pronta", pede a conferência com o canal.
        await specs.AfterSaveAsync(account, draft, cancellationToken);
        return await DtoAsync(account, draft, cancellationToken);
    }

    /// <summary>"Excluir rascunho" (CA 14): exclusão lógica auditada; a ficha que já passou por "Publicando" não é excluída, só encerrada (06f).</summary>
    public async Task<Result> DeleteAsync(Guid accountId, Guid draftId, uint version, CancellationToken cancellationToken = default)
    {
        var draft = await db.ListingDrafts.FirstOrDefaultAsync(d => d.Id == draftId && d.AccountId == accountId && !d.IsDeleted, cancellationToken);
        if (draft is null)
        {
            return DraftNotFound();
        }

        if (draft.Version != version)
        {
            return Changed();
        }

        if (!draft.CanDelete || (draft.HasGrade && await AnySentAsync(draftId, cancellationToken)))
        {
            return Error.Conflict(DraftPublishedCode, "Ficha que já foi publicada não é excluída: encerre o anúncio.");
        }

        db.Entry(draft).Property(d => d.Version).OriginalValue = version;
        db.ListingDrafts.Remove(draft);
        await db.SaveChangesAsync(cancellationToken);
        return Result.Success();
    }

    /// <summary>
    /// "Corrigir" (M3): ficha Reprovada pelo canal ou Não publicada por erro volta a Rascunho e as pendências são recalculadas. Com <c>marketplaces.edit</c>.
    /// </summary>
    public async Task<Result<ListingDraftDto>> ReopenAsync(Guid accountId, Guid draftId, uint version, CancellationToken cancellationToken = default) =>
        await MoveAsync(accountId, draftId, version, d => d.Reopen(clock.GetUtcNow()), recalculate: true, SentGuard.AnySent, cancellationToken);

    /// <summary>
    /// "Encerrar" (M3) a ficha Reprovada pelo canal ou Não publicada por erro: vai para Encerrado, sem chamar o canal (nada ficou no ar), e libera o produto para
    /// uma ficha nova. Encerrar anúncio publicado é a 06f, com <c>marketplaces.publish</c>.
    /// </summary>
    public async Task<Result<ListingDraftDto>> CloseAsync(Guid accountId, Guid draftId, uint version, CancellationToken cancellationToken = default) =>
        await MoveAsync(accountId, draftId, version, d => d.IsStuck ? d.TransitionTo(ListingDraftStatus.Closed, clock.GetUtcNow())
            : Error.Conflict(ListingDraft.InvalidTransitionCode, "Só a ficha reprovada pelo canal ou com erro ao publicar é encerrada aqui."), recalculate: false, SentGuard.AnyLive,
            cancellationToken);

    /// <summary>MKT-06e (revisão A1): a família com variação já enviada ao canal não volta a Rascunho, não é encerrada aqui nem excluída.</summary>
    public const string VariationsSentCode = "variations_sent";

    /// <summary>Revisão M1: produto com grade num canal sem a capability <c>Variations</c>.</summary>
    public const string VariationsNotSupportedCode = "variations_not_supported";

    private Task<bool> AnySentAsync(Guid draftId, CancellationToken cancellationToken) =>
        db.ListingDraftVariations.AnyAsync(v => v.DraftId == draftId
            && (v.FirstSentAt != null || v.CreateSentAt != null || v.Status == DraftVariationStatus.Checking || v.Status == DraftVariationStatus.Published), cancellationToken);

    /// <summary>Encerrar só trava com variação publicada ou ainda conferindo: com tudo falho, a ficha encerra (revisão 2).</summary>
    private Task<bool> AnyLiveAsync(Guid draftId, CancellationToken cancellationToken) =>
        db.ListingDraftVariations.AnyAsync(v => v.DraftId == draftId && (v.Status == DraftVariationStatus.Checking || v.Status == DraftVariationStatus.Published),
            cancellationToken);

    private enum SentGuard
    {
        AnySent,
        AnyLive,
    }

    private async Task<Result<ListingDraftDto>> MoveAsync(
        Guid accountId, Guid draftId, uint version, Func<ListingDraft, Result> move, bool recalculate, SentGuard guard, CancellationToken cancellationToken)
    {
        var account = await db.ChannelAccounts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == accountId, cancellationToken);
        if (account is null)
        {
            return AccountNotFound();
        }

        var draft = await db.ListingDrafts.FirstOrDefaultAsync(d => d.Id == draftId && d.AccountId == accountId && !d.IsDeleted, cancellationToken);
        if (draft is null)
        {
            return DraftNotFound();
        }

        if (draft.Version != version)
        {
            return Changed();
        }

        // Revisão A1: conferido depois de achar a ficha nesta conta (a de outra conta é 404, nunca 409).
        if (draft.HasGrade && (guard == SentGuard.AnySent ? await AnySentAsync(draftId, cancellationToken) : await AnyLiveAsync(draftId, cancellationToken)))
        {
            return Error.Conflict(VariationsSentCode, ListingVariationRules.SentNote);
        }

        var moved = move(draft);
        if (moved.IsFailure)
        {
            return moved.Error!;
        }

        db.Entry(draft).Property(d => d.Version).OriginalValue = version;
        await db.SaveChangesAsync(cancellationToken);
        if (recalculate)
        {
            await issues.RecalculateAsync([draft], cancellationToken);
        }

        return await DtoAsync(account, draft, cancellationToken);
    }

    /// <summary>Pede a leitura do perfil da conta (só ids no pedido) quando não há perfil ou ele tem mais de 24 h (R-19). Conta não conectada: nada.</summary>
    private async Task EnsureProfileAsync(ChannelAccount account, CancellationToken cancellationToken)
    {
        if (account.Status != ChannelAccountStatus.Connected || !connectors.SupportsPublish(account.Channel) || !connectors.IsChannelReleased(account.Channel)
            || !PublishProfile.IsStale(account.PublishProfileReadAt, clock.GetUtcNow()))
        {
            return;
        }

        await queue.EnqueueAsync(new SyncEnqueueRequest(account.Id, ListingDraftSyncKinds.Profile, ListingDraftSyncKinds.ProfileKey, SyncRequestOrigin.System), cancellationToken);
    }

    private async Task<ListingDraftDto> DtoAsync(ChannelAccount account, ListingDraft draft, CancellationToken cancellationToken, IReadOnlyList<DraftIssue>? preview = null)
    {
        var sellableProduct = await draftProducts.FindAsync(draft.ProductId, cancellationToken);
        var described = (await draftProducts.DescribeAsync([draft.ProductId], cancellationToken)).GetValueOrDefault(draft.ProductId);
        var package = sellableProduct?.Package is { } p ? new ListingDraftPackageDto(p.WeightG, p.HeightCm, p.WidthCm, p.LengthCm) : null;
        var product = new ListingDraftProductDto(draft.ProductId, described?.Code ?? "—", described?.Name ?? sellableProduct?.Description ?? "Produto excluído",
            sellableProduct?.IsActive == true, described?.IsKit == true, sellableProduct?.Brand, sellableProduct?.BrandNone == true, package);
        var profile = account.ReadPublishProfile() is { } read && account.PublishProfileReadAt is { } readAt
            ? new ListingDraftProfileDto(read.VariationShape.ToString(), read.ChannelAssignsTitle, read.MaxTitleLength, readAt, PublishProfile.IsStale(readAt, clock.GetUtcNow()))
            : null;
        var draftIssues = !draft.IsEditable ? []
            : preview is not null
            ? preview.OrderBy(i => i.Field, StringComparer.Ordinal).ThenBy(i => i.Code, StringComparer.Ordinal)
                .Select(i => new ListingDraftIssueDto(i.Field, ListingDraftRules.SectionOf(i.Field), i.Code, i.Message, i.Action, i.ActionLabel)).ToList()
            : await db.ListingDraftIssues.AsNoTracking().Where(i => i.DraftId == draft.Id).OrderBy(i => i.Field).ThenBy(i => i.Code)
                .Select(i => new ListingDraftIssueDto(i.Field, ListingDraftRules.SectionOf(i.Field), i.Code, i.Message, i.Action, i.ActionLabel)).ToListAsync(cancellationToken);
        var status = preview is not null ? draft.ComputedStatus(preview.Count) : draft.Status;
        return new ListingDraftDto(draft.Id, account.Id, account.DisplayName, connectors.NameOf(account.Channel), status.ToString(),
            ListingDraftTransitions.Label(status), draft.Title, draft.GroupName, draft.Condition.ToString(), draft.WarrantyMonths, draft.ManufacturingDays, draft.Sku,
            draft.Description, draft.ListingType, draft.CategoryId, draft.CanEditContent, draft.CanDelete, draft.Version, draft.CreatedAt, draft.UpdatedAt, product, profile,
            draftIssues, FirstNextStep)
        {
            HasGrade = draft.HasGrade,
            ListingId = await PublishedListingAsync(account.Id, draft.Id, cancellationToken),
        };
    }

    private async Task<Guid?> PublishedListingAsync(Guid accountId, Guid draftId, CancellationToken cancellationToken)
    {
        var ids = await db.Listings.AsNoTracking()
            .Where(l => l.AccountId == accountId && l.DraftId == draftId && (l.Origin == ListingOrigin.PublishedBySystem || l.Origin == ListingOrigin.Adopted))
            .Select(l => l.Id).Take(2).ToListAsync(cancellationToken);
        return ids.Count == 1 ? ids[0] : null;
    }

    private static Error AccountNotFound() => Error.NotFound(Error.Codes.NotFound, "Conta não encontrada.");

    private static Error DraftNotFound() => Error.NotFound(Error.Codes.NotFound, "Ficha do anúncio não encontrada nesta conta.");

    private static Error ProductNotFound() => Error.NotFound(Error.Codes.NotFound, "Produto não encontrado.");

    private static Error Changed() => Error.Conflict(BemAqui.BuildingBlocks.Web.ConcurrencyExceptionHandler.Code, "A ficha mudou desde que você abriu. Recarregue.");

    private static Error DraftExists(Guid draftId) =>
        Error.Conflict(DraftExistsCode, "Já existe uma ficha deste produto com este tipo de anúncio nesta conta.") with
        {
            Data = new Dictionary<string, object?> { ["draftId"] = draftId },
        };
}
