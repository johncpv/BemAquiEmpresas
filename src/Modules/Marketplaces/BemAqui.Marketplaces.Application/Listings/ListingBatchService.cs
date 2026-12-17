using System.Globalization;
using System.Text.Json;
using BemAqui.BuildingBlocks.Authorization;
using BemAqui.BuildingBlocks.Identity;
using BemAqui.BuildingBlocks.Persistence;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Catalog.Contracts;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Application.Queue;
using BemAqui.Marketplaces.Application.Stock;
using BemAqui.Marketplaces.Domain;
using BemAqui.Platform.Contracts;
using BemAqui.Pricing.Contracts;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace BemAqui.Marketplaces.Application.Listings;

/// <summary>Parâmetros do lote de publicação (MKT-06g, P6-07): o teto de produtos por lote e os tetos de configuração dos parâmetros da conta.</summary>
public sealed class ListingBatchOptions
{
    public const string Section = "Marketplaces:Batch";

    /// <summary>CA 1: até quantos produtos num lote (padrão 200).</summary>
    public int MaxProducts { get; set; } = 200;

    /// <summary>CA 5: o maior teto por envio que a conta pode escolher.</summary>
    public int PerSendCeiling { get; set; } = 200;

    /// <summary>CA 5: o maior teto por dia que a conta pode escolher.</summary>
    public int PerDayCeiling { get; set; } = 1000;
}

/// <summary>Um produto da seleção (CA 1), com o motivo quando ele não entra ("Já tem ficha aberta nesta conta").</summary>
public sealed record ListingBatchCandidateDto(
    Guid ProductId, string Code, string Name, string? CategoryName, string? BrandName, bool HasPhotos, bool IsGrade, decimal? PublishedStock, string? Reason);

/// <summary>A seleção (CA 1): os produtos (até 500 na tela), o total que passa nos filtros, o teto do lote e as opções dos filtros.</summary>
public sealed record ListingBatchSelectionDto(
    IReadOnlyList<ListingBatchCandidateDto> Items, int Total, int MaxProducts, IReadOnlyList<ProductSelectionOption> Categories, IReadOnlyList<ProductSelectionOption> Brands);

/// <summary>Os filtros da seleção (CA 1): "sem anúncio nesta conta" marcado por padrão.</summary>
public sealed record ListingBatchFilterInput(Guid? CategoryId, Guid? BrandId, string? Term, bool WithoutListing = true, bool WithStock = false, bool WithPhotos = false);

/// <summary>"Criar fichas de 120 produtos" (CA 1): os produtos marcados, o tipo de anúncio de todas e os filtros usados (para o histórico).</summary>
public sealed record CreateListingBatchInput(IReadOnlyList<Guid> ProductIds, string? ListingType, ListingBatchFilterInput? Filters);

/// <summary>Uma linha da grade (CA 3): produto, categoria com o chip, pendências, preço, quanto sobra (só com custo), situação e aba.</summary>
public sealed record ListingBatchRowDto(
    Guid DraftId, Guid ProductId, string Code, string Name, string? Title, string? CategoryId, string? CategoryName, string? CategoryChip, int Issues, decimal? Price,
    decimal? LeftoverPercent, string? ListingType, string Condition, string Status, string StatusLabel, string Tab, string? Reason, Guid? ListingId, uint Version);

/// <summary>Uma aba da grade com a contagem (CA 3).</summary>
public sealed record ListingBatchTabDto(string Tab, string Label, int Count);

/// <summary>Um envio do lote no histórico (CA 10): quem confirmou, quando, a prévia vista, a situação, quem aprovou ou descartou e quantos foram para a fila.</summary>
public sealed record ListingBatchSendDto(
    Guid Id, string State, int Count, int Sent, string Preview, string? RequestedBy, DateTimeOffset RequestedAt, string? DecidedBy, DateTimeOffset? DecidedAt);

/// <summary>Um produto que ficou fora (CA 1) com o motivo.</summary>
public sealed record ListingBatchSkipDto(Guid ProductId, string Code, string Name, string Reason);

/// <summary>Os tetos de publicação da conta e o que já foi publicado nas últimas 24 h (CA 5).</summary>
public sealed record ListingPublishCapsDto(int PerSendMax, int PerDayMax, int SentInWindow, int BatchLimit, int PerSendCeiling, int PerDayCeiling, uint Version);

/// <summary>O resultado (CA 8): "34 publicados · 2 em revisão no canal · 1 reprovado".</summary>
public sealed record ListingBatchResultDto(int Published, int UnderReview, int Rejected, int Failed, int Sending, string Text, IReadOnlyList<string> NextSteps);

/// <summary>
/// O lote (CA 1, 3, 8 e 10): situação, andamento ("Criando fichas: 80 de 120"), quem criou, os pulados, a grade, as abas, os envios, o resultado e os tetos.
/// </summary>
public sealed record ListingBatchDto(
    Guid Id, Guid AccountId, string State, int Total, int Processed, int Created, string? ListingType, string? CreatedBy, DateTimeOffset CreatedAt, bool Stalled,
    IReadOnlyList<ListingBatchSkipDto> Skipped, IReadOnlyList<ListingBatchRowDto> Rows, IReadOnlyList<ListingBatchTabDto> Tabs, IReadOnlyList<ListingBatchSendDto> Sends,
    ListingBatchResultDto Result, ListingPublishCapsDto Caps, bool CanSeeCost, bool CanPublish, bool CanApprove, bool CanEdit, uint Version);

/// <summary>Um lote na lista da conta.</summary>
public sealed record ListingBatchSummaryDto(Guid Id, string State, int Total, int Created, string? CreatedBy, DateTimeOffset CreatedAt);

/// <summary>A prévia agrupada de publicar (CA 5): a frase, os números, o texto do botão, quantos vão agora e depois, a versão e as fichas que não estão prontas.</summary>
public sealed record ListingBatchPreviewDto(
    string Text, int Count, decimal? AveragePrice, int? LowLeftover, int Units, string ButtonLabel, int Now, int Later, bool DayCapReached, string PreviewVersion,
    IReadOnlyList<Guid> NotReady, bool TwoFactorRequired, string Effect);

/// <summary>A edição comum (CA 3): aceitar as sugeridas, o tipo de anúncio, a condição ou um atributo da mesma categoria, para as selecionadas.</summary>
public sealed record ListingBatchBulkInput(
    IReadOnlyList<Guid> DraftIds, bool AcceptSuggested, string? ListingType, ListingCondition? Condition, DraftAttributeInput? Attribute);

/// <summary>O resultado da edição comum: quantas mudaram e as que ficaram fora com o motivo.</summary>
public sealed record ListingBatchBulkResultDto(int Changed, IReadOnlyList<ListingStatusSkipDto> Skipped);

/// <summary>"Publicar 37 prontos" (CA 5): as fichas marcadas, a versão da prévia agrupada vista e o código do autenticador quando a publicação pede 2FA.</summary>
public sealed record PublishListingBatchInput(IReadOnlyList<Guid> DraftIds, string PreviewVersion, string? Code);

/// <summary>O resultado de publicar ou aprovar (CA 5 e 6): o envio, a situação (<c>Queued</c>, <c>Held</c>, <c>Approved</c>, <c>Refused</c>), a mensagem e os números.</summary>
public sealed record ListingBatchSendResultDto(Guid SendId, string State, string Message, int Sent, int Later, int NotReady);

/// <summary>Um envio retido (CA 6): a prévia que quem pediu viu e a de agora (refeita), a versão para aprovar e quem pediu.</summary>
public sealed record ListingBatchHeldDto(
    Guid Id, Guid BatchId, string State, int Count, string? RequestedBy, DateTimeOffset RequestedAt, string SeenPreview, string CurrentPreview, int CurrentReady,
    string CurrentPreviewVersion, uint Version);

/// <summary>
/// O teto do dia e o limite de lote da janela de 24 h (MKT-06g, P6-07, revisão A1 da 06f): contam as fichas da conta enviadas ao canal nas últimas 24 h, pelo lote
/// <b>e</b> uma a uma, para que fatiar o lote ou usar a rota individual não contorne nada.
/// </summary>
public sealed class ListingPublishCaps(IMarketplacesDb db, IPermissionChecker permissions)
{
    /// <summary>
    /// Os <b>anúncios</b> da conta com tentativa de publicar nas últimas 24 h (revisão M2): cada ficha conta 1, menos a de grade no formato um anúncio por variação,
    /// que conta cada variação pela sua tentativa (<see cref="ListingDraftVariation.AttemptAt"/>). Fora da conta: a ficha <paramref name="exceptDraft"/> e as
    /// variações <paramref name="exceptVariations"/>, que vão de novo agora e já contam como as que vão.
    /// </summary>
    public async Task<int> SentInWindowAsync(
        Guid accountId, Guid? exceptDraft, IReadOnlyCollection<Guid>? exceptVariations, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        var since = now - ListingBatchRules.Window;
        var skip = (exceptVariations ?? []).ToArray();
        var drafts = db.ListingDrafts.IgnoreQueryFilters().AsNoTracking().Where(d => d.AccountId == accountId && (exceptDraft == null || d.Id != exceptDraft));
        var single = await drafts.CountAsync(d => d.PublishAttemptAt >= since && !(d.HasGrade && d.PreviewShape == VariationShape.ListingPerVariation), cancellationToken);
        var perVariation = await (from v in db.ListingDraftVariations.IgnoreQueryFilters().AsNoTracking()
                                  join d in drafts on v.DraftId equals d.Id
                                  where d.HasGrade && d.PreviewShape == VariationShape.ListingPerVariation && v.AttemptAt >= since && !skip.Contains(v.Id)
                                  select v.Id).CountAsync(cancellationToken);
        return single + perVariation;
    }

    /// <summary>
    /// A publicação de uma ficha (Publicar, Tentar de novo, só as que faltam) com o seu peso em anúncios (<paramref name="weight"/>; revisão M2): acima do teto do
    /// dia, 409 <c>publish_day_cap</c>; somada à janela acima do limite de lote, quem não tem <c>marketplaces.approve</c> recebe 409 <c>publish_over_batch</c> e usa
    /// "Publicar vários" (o lote fica retido para aprovar).
    /// </summary>
    public async Task<Error?> CheckSingleAsync(
        ChannelAccount account, Guid? exceptDraft, IReadOnlyCollection<Guid>? exceptVariations, int weight, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(account);
        weight = Math.Max(1, weight);
        var sent = await SentInWindowAsync(account.Id, exceptDraft, exceptVariations, now, cancellationToken);
        if (sent + weight > account.PublishPerDayMax)
        {
            return DayCap(account, sent);
        }

        if (sent + weight > account.PublishBatchLimit && !await permissions.HasPermissionAsync("marketplaces", "approve", cancellationToken))
        {
            return Error.Conflict(ListingBatchRules.OverBatchCode,
                $"Somada às publicações das últimas 24 horas, esta passa do limite de lote da conta ({account.PublishBatchLimit}). Use \"Publicar vários\": o lote fica retido até quem tem Aprovar confirmar.");
        }

        return null;
    }

    public static Error DayCap(ChannelAccount account, int sent)
    {
        ArgumentNullException.ThrowIfNull(account);
        return Error.Conflict(ListingBatchRules.DayCapCode,
            $"A conta já publicou {sent} anúncios nas últimas 24 horas (teto por dia: {account.PublishPerDayMax}). Publique de novo amanhã ou ajuste o teto da conta.");
    }
}

/// <summary>Põe o job que cria as fichas do lote na fila (Hangfire), só com ids e o tenant.</summary>
public interface IListingBatchDispatcher
{
    void Dispatch(Guid tenantId, Guid batchId);
}

/// <summary>
/// Publicar em lote (MKT-06g): escolher os produtos (com <c>marketplaces.edit</c>), criar as fichas por job, revisar em grade (ler com <c>marketplaces.view</c>, sem
/// gravar; editar em comum com <c>marketplaces.edit</c>), publicar com os tetos por envio e por dia (<c>marketplaces.publish</c>), o lote acima do limite de lote
/// <b>retido</b> até alguém com <c>marketplaces.approve</c> aprovar (prévia refeita; quem pediu não aprova o próprio), o resultado e "Pausar os publicados deste
/// lote" (pela 06f). Conta, lote, ficha e produto vêm do banco do tenant: de outra conta ou empresa, 404 igual ao de inexistente, também dentro da lista (um id
/// alheio derruba o pedido inteiro). Nada aqui chama o canal: a fila faz o resto.
/// </summary>
public sealed class ListingBatchService(
    IMarketplacesDb db, ConnectorResolver connectors, IProductSelection selection, PublishedStockCalculator stock, ListingPublishPreviewReader previews,
    ListingPublishService publisher, ListingPublishCaps caps, ListingDraftIssueCalculator issues, ListingSpecService specs, ListingStatusService statuses,
    IChannelCategoryCatalog categories, IItemPricing pricing, ISyncQueue queue, IListingBatchDispatcher dispatcher, ITenantContext tenant, IUserDirectory users,
    ICurrentUser currentUser, IPermissionChecker permissions, IOptions<ListingBatchOptions> options, IOptions<ListingPublishOptions> publishOptions, TimeProvider clock)
{
    public const int CandidatesShown = 500;

    /// <summary>Sem andamento do job há mais disto, a tela oferece "Retomar".</summary>
    public static readonly TimeSpan StallAfter = ListingBatchRules.StallAfter;

    public const string BatchRunningCode = "batch_running";

    private ListingBatchOptions Options => options.Value;

    /// <summary>CA 1: os produtos que passam nos filtros, com quem fica fora e por quê. Só lê.</summary>
    public async Task<Result<ListingBatchSelectionDto>> CandidatesAsync(Guid accountId, ListingBatchFilterInput filter, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(filter);
        var account = await db.ChannelAccounts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == accountId, cancellationToken);
        if (account is null)
        {
            return AccountNotFound();
        }

        var rows = await selection.SelectAsync(new ProductSelectionFilter(filter.CategoryId, filter.BrandId, filter.Term, filter.WithPhotos), 1000, cancellationToken);
        var ids = rows.Select(r => r.ProductId).ToArray();
        var reasons = await ReasonsAsync(accountId, ids, cancellationToken);
        var figures = account.StockLocationId is { } location && ids.Length > 0 ? await stock.FiguresAsync(ids, location, cancellationToken) : new Dictionary<Guid, StockFigures>();
        var items = new List<ListingBatchCandidateDto>();
        foreach (var row in rows)
        {
            decimal? published = figures.TryGetValue(row.ProductId, out var figure) && figure.Active
                ? PublishedStockMath.Target(figure.Available, account.SafetyStockUnits, 1) : row.IsGrade ? null : 0m;
            var reason = reasons.GetValueOrDefault(row.ProductId);
            if ((filter.WithoutListing && reason is not null) || (filter.WithStock && !row.IsGrade && published is not > 0m))
            {
                continue;
            }

            items.Add(new ListingBatchCandidateDto(row.ProductId, row.Code, row.Name, row.CategoryName, row.BrandName, row.HasPhotos, row.IsGrade, published, reason));
        }

        var options1 = await selection.OptionsAsync(cancellationToken);
        return new ListingBatchSelectionDto(items.Take(CandidatesShown).ToList(), items.Count, Options.MaxProducts, options1.Categories, options1.Brands);
    }

    /// <summary>
    /// CA 1: "Criar fichas de 120 produtos": grava o lote e põe o job na fila (com o tenant). Todos os produtos têm de existir nesta empresa (um id alheio: 404 e
    /// nada é criado). Quem já tem ficha aberta ou anúncio vinculado é pulado pelo job, com o motivo.
    /// </summary>
    public async Task<Result<ListingBatchDto>> CreateAsync(Guid accountId, CreateListingBatchInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var ids = (input.ProductIds ?? []).Distinct().ToArray();
        if (ids.Length == 0 || ids.Length > Options.MaxProducts)
        {
            return Error.Validation(Error.Codes.Validation, $"Escolha de 1 a {Options.MaxProducts} produtos.",
                new Dictionary<string, string[]> { ["productIds"] = [$"Escolha de 1 a {Options.MaxProducts} produtos."] });
        }

        var listingType = ListingDraftText.Line(input.ListingType, ListingDraftLimits.ListingTypeMax);
        if (listingType is not null && !ChannelValues.IsExternalId(listingType))
        {
            return Error.Validation(Error.Codes.Validation, "Escolha um tipo de anúncio da lista.",
                new Dictionary<string, string[]> { ["listingType"] = ["Escolha um tipo de anúncio da lista."] });
        }

        var account = await db.ChannelAccounts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == accountId, cancellationToken);
        if (account is null)
        {
            return AccountNotFound();
        }

        if ((await selection.FindAsync(ids, cancellationToken)).Count != ids.Length)
        {
            return Error.NotFound(Error.Codes.NotFound, "Produto não encontrado.");
        }

        if (!connectors.SupportsPublish(account.Channel))
        {
            return Error.Conflict(PublishSupport.NotSupportedCode, PublishSupport.NotSupportedMessage);
        }

        if (account.Status != ChannelAccountStatus.Connected)
        {
            return Error.Conflict(ListingDraftService.AccountNotConnectedCode, "A conta precisa estar Conectada para criar as fichas.");
        }

        if (tenant.Tenant?.Id is not { } tenantId)
        {
            return Error.Conflict(Error.Codes.Validation, "Empresa não identificada.");
        }

        var filters = input.Filters is { } f ? JsonSerializer.Serialize(f, Json) : null;
        var batch = ListingBatch.Create(accountId, ids, listingType, filters, currentUser.UserId, clock.GetUtcNow());
        db.ListingBatches.Add(batch);
        await db.SaveChangesAsync(cancellationToken);
        dispatcher.Dispatch(tenantId, batch.Id);
        return await DtoAsync(account, batch, cancellationToken);
    }

    /// <summary>
    /// "Retomar" (o job parou sem terminar): põe o job de novo na fila; ele continua de onde parou, sem criar em dobro. Só o lote <b>parado</b> (revisão B2: sem
    /// atividade há mais de 15 minutos, pela última atividade e não pela criação); o que ainda anda recebe 409 <c>batch_running</c>.
    /// </summary>
    public async Task<Result<ListingBatchDto>> ResumeAsync(Guid accountId, Guid batchId, CancellationToken cancellationToken = default)
    {
        var found = await FindAsync(accountId, batchId, cancellationToken);
        if (found.IsFailure)
        {
            return found.Error!;
        }

        var (account, batch) = found.Value;
        if (batch.State == ListingBatchState.Creating && tenant.Tenant?.Id is { } tenantId)
        {
            if (!ListingBatchRules.IsStalled(batch.State, await LastActivityAsync(batch, cancellationToken), clock.GetUtcNow()))
            {
                return Error.Conflict(BatchRunningCode, "O lote ainda está criando as fichas. Espere terminar: se ele parar, \"Retomar\" aparece aqui.");
            }

            dispatcher.Dispatch(tenantId, batch.Id);
        }

        return await DtoAsync(account, batch, cancellationToken);
    }

    /// <summary>Os lotes da conta, do mais novo ao mais antigo (os últimos 50).</summary>
    public async Task<Result<IReadOnlyList<ListingBatchSummaryDto>>> ListAsync(Guid accountId, CancellationToken cancellationToken = default)
    {
        if (!await db.ChannelAccounts.AsNoTracking().AnyAsync(a => a.Id == accountId, cancellationToken))
        {
            return AccountNotFound();
        }

        var batches = await db.ListingBatches.AsNoTracking().Where(b => b.AccountId == accountId).OrderByDescending(b => b.CreatedAt).Take(50).ToListAsync(cancellationToken);
        var names = await users.DisplayNamesAsync(batches.Where(b => b.CreatedBy is not null).Select(b => b.CreatedBy!.Value).Distinct().ToList(), cancellationToken);
        return batches.Select(b => new ListingBatchSummaryDto(b.Id, b.State.ToString(), b.ProductIds.Length, b.Created,
            b.CreatedBy is { } by ? names.GetValueOrDefault(by) : null, b.CreatedAt)).ToList();
    }

    /// <summary>CA 3, 8 e 10: o lote com a grade, as abas, o resultado e o histórico. Só lê (sem gravar nem chamar o canal).</summary>
    public async Task<Result<ListingBatchDto>> GetAsync(Guid accountId, Guid batchId, CancellationToken cancellationToken = default)
    {
        var found = await FindAsync(accountId, batchId, cancellationToken);
        return found.IsFailure ? found.Error! : await DtoAsync(found.Value.Account, found.Value.Batch, cancellationToken);
    }

    /// <summary>
    /// CA 3: a edição comum para as selecionadas: "Aceitar as categorias sugeridas" (só as marcadas), o tipo de anúncio, a condição ou um atributo da mesma
    /// categoria. Ficha fora de Rascunho ou Pronta fica de fora com o motivo; ficha de outro lote ou conta derruba o pedido (404).
    /// </summary>
    public async Task<Result<ListingBatchBulkResultDto>> BulkAsync(Guid accountId, Guid batchId, ListingBatchBulkInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var ids = (input.DraftIds ?? []).Distinct().ToArray();
        if (ids.Length == 0 || ids.Length > Options.MaxProducts)
        {
            return Error.Validation(Error.Codes.Validation, $"Escolha de 1 a {Options.MaxProducts} fichas.",
                new Dictionary<string, string[]> { ["draftIds"] = [$"Escolha de 1 a {Options.MaxProducts} fichas."] });
        }

        if (!input.AcceptSuggested && input.ListingType is null && input.Condition is null && input.Attribute is null)
        {
            return Error.Validation(Error.Codes.Validation, "Escolha o que mudar nas fichas selecionadas.");
        }

        if (input.Condition is { } c && !Enum.IsDefined(c))
        {
            return Error.Validation(Error.Codes.Validation, "Escolha a condição.", new Dictionary<string, string[]> { ["condition"] = ["Escolha a condição."] });
        }

        var found = await FindAsync(accountId, batchId, cancellationToken);
        if (found.IsFailure)
        {
            return found.Error!;
        }

        var account = found.Value.Account;
        var drafts = await db.ListingDrafts.Where(d => d.AccountId == accountId && d.BatchId == batchId && ids.Contains(d.Id) && !d.IsDeleted).ToListAsync(cancellationToken);
        if (drafts.Count != ids.Length)
        {
            return DraftNotFound();
        }

        var now = clock.GetUtcNow();
        var skipped = new List<ListingStatusSkipDto>();
        var changed = new List<ListingDraft>();
        foreach (var draft in drafts)
        {
            if (!draft.IsEditable)
            {
                skipped.Add(new ListingStatusSkipDto(draft.Id, "A ficha já foi enviada ao canal: mude pela ficha."));
                continue;
            }

            var touched = input.AcceptSuggested && draft.AcceptSuggestedCategory(now);
            if (input.ListingType is not null || input.Condition is not null)
            {
                var edited = draft.Edit(draft.Title, draft.GroupName, input.Condition ?? draft.Condition, draft.WarrantyMonths, draft.ManufacturingDays,
                    input.ListingType ?? draft.ListingType, null, now);
                if (edited.IsFailure)
                {
                    return edited.Error!;
                }

                touched = true;
            }

            if (touched)
            {
                changed.Add(draft);
            }
            else if (input.Attribute is null)
            {
                skipped.Add(new ListingStatusSkipDto(draft.Id, "Nada a mudar nesta ficha."));
            }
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

        if (input.Attribute is { } attribute)
        {
            foreach (var draft in drafts.Where(d => d.IsEditable))
            {
                // O atributo vale só para a ficha cuja categoria o tem: a ficha técnica confere pelo cache da categoria (sem atributo, fica fora com o motivo).
                var saved = await specs.SaveAttributesAsync(accountId, draft.Id, new SaveDraftAttributesInput([attribute], draft.Version), cancellationToken);
                if (saved.IsFailure)
                {
                    skipped.Add(new ListingStatusSkipDto(draft.Id, saved.Error!.Message));
                }
                else if (!changed.Contains(draft))
                {
                    changed.Add(draft);
                }
            }
        }

        foreach (var draft in changed)
        {
            await specs.AfterSaveAsync(account, draft, cancellationToken);
        }

        return new ListingBatchBulkResultDto(changed.Count, skipped);
    }

    /// <summary>CA 5: a prévia agrupada das fichas marcadas, refeita na hora (sem gravar), com os tetos e o texto do botão.</summary>
    public async Task<Result<ListingBatchPreviewDto>> PreviewAsync(Guid accountId, Guid batchId, IReadOnlyList<Guid> draftIds, CancellationToken cancellationToken = default)
    {
        var loaded = await LoadSelectionAsync(accountId, batchId, draftIds, tracked: false, cancellationToken);
        if (loaded.IsFailure)
        {
            return loaded.Error!;
        }

        var (account, drafts) = loaded.Value;
        var built = await BuildAsync(account, drafts, cancellationToken);
        var sent = await caps.SentInWindowAsync(accountId, null, null, clock.GetUtcNow(), cancellationToken);
        var split = ListingBatchRules.Split(built.Weights, account.PublishPerSendMax, account.PublishPerDayMax, sent, out _);
        var held = !await permissions.HasPermissionAsync("marketplaces", "approve", cancellationToken) && OverBatch(account, split.Listings, sent);
        var effect = split.Now == 0 ? "Nada vai ao canal agora."
            : held ? $"Passa do limite de lote da conta ({account.PublishBatchLimit} em 24 horas): o lote fica retido até quem tem Aprovar confirmar."
            : $"{split.Listings} anúncios vão para o canal com o preço e o estoque da prévia. Publicar não tem desfazer: depois, dá para pausar os publicados deste lote.";
        return new ListingBatchPreviewDto(ListingBatchRules.SummaryText(built.Summary), built.Summary.Count, built.Summary.AveragePrice, built.Summary.LowLeftover,
            built.Summary.Units, held && split.Now > 0 ? $"Pedir aprovação de {built.Ready.Count}" : ListingBatchRules.ButtonLabel(split), split.Now, split.Later,
            split.DayCapReached, built.Version, built.NotReady, publishOptions.Value.RequireTwoFactor, effect);
    }

    /// <summary>
    /// CA 5 e 6: "Publicar 37 prontos". Confere a prévia agrupada vista (mudou: 409 <c>preview_stale</c>), aplica o teto por envio e o do dia (somando as últimas
    /// 24 h, também as publicadas uma a uma) e, acima do limite de lote, quem não tem <c>marketplaces.approve</c> deixa o lote <b>retido</b>. Senão, as fichas
    /// passam a "Publicando" e entram na fila <b>na mesma transação</b> (a fila que recusa desfaz tudo). As que passam do teto ficam prontas para o próximo envio.
    /// </summary>
    public async Task<Result<ListingBatchSendResultDto>> PublishAsync(Guid accountId, Guid batchId, PublishListingBatchInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var loaded = await LoadSelectionAsync(accountId, batchId, input.DraftIds, tracked: true, cancellationToken);
        if (loaded.IsFailure)
        {
            return loaded.Error!;
        }

        var (account, drafts) = loaded.Value;
        if (await publisher.TwoFactorAsync(input.Code, cancellationToken) is { } denied)
        {
            return denied;
        }

        var built = await BuildAsync(account, drafts, cancellationToken);
        if (!string.Equals(built.Version, input.PreviewVersion, StringComparison.Ordinal))
        {
            return Error.Conflict(ListingPublishService.PreviewStaleCode, "A prévia mudou: confira de novo.");
        }

        if (built.Ready.Count == 0)
        {
            return Error.Conflict(ListingPublishService.PublishBlockedCode, "Nenhuma das fichas marcadas está pronta para publicar.");
        }

        var now = clock.GetUtcNow();
        var sent = await caps.SentInWindowAsync(accountId, null, null, now, cancellationToken);
        var split = ListingBatchRules.Split(built.Weights, account.PublishPerSendMax, account.PublishPerDayMax, sent, out var mask);
        if (split.Now == 0)
        {
            return NothingFits(account, sent);
        }

        var preview = JsonSerializer.Serialize(built.Summary, Json);
        if (!await permissions.HasPermissionAsync("marketplaces", "approve", cancellationToken) && OverBatch(account, split.Listings, sent))
        {
            // CA 6: o lote inteiro (todas as prontas marcadas) fica retido com a prévia vista; a aprovação refaz a prévia e aplica os tetos de novo.
            var held = ListingBatchSend.Create(batchId, accountId, built.Ready.Select(r => r.Draft.Id).ToList(), true, preview, built.Version, currentUser.UserId, now);
            db.ListingBatchSends.Add(held);
            await db.SaveChangesAsync(cancellationToken);
            return new ListingBatchSendResultDto(held.Id, held.State.ToString(),
                $"Lote retido para conferência: somados às publicações das últimas 24 horas, os anúncios passam do limite de lote da conta ({account.PublishBatchLimit}). Quem tem Aprovar confirma.",
                0, 0, built.NotReady.Count);
        }

        var chosen = built.Ready.Where((_, i) => mask[i]).ToList();
        var send = ListingBatchSend.Create(batchId, accountId, chosen.Select(r => r.Draft.Id).ToList(), false, preview, built.Version, currentUser.UserId, now);
        send.MarkSent(chosen.Count);
        db.ListingBatchSends.Add(send);
        var started = await StartAllAsync(account, chosen, now, cancellationToken);
        if (started.IsFailure)
        {
            return started.Error!;
        }

        var message = split.Later == 0 ? $"{split.Listings} anúncios a caminho do canal."
            : $"{split.Listings} anúncios a caminho do canal; {split.Later} {(split.DayCapReached ? "fichas ficam para amanhã (teto por dia)" : "fichas ficam para o próximo envio (teto por envio)")}.";
        return new ListingBatchSendResultDto(send.Id, send.State.ToString(), message, chosen.Count, split.Later, built.NotReady.Count);
    }

    /// <summary>CA 6: os envios retidos da conta, com a prévia vista e a de agora (refeita). Só lê.</summary>
    public async Task<Result<IReadOnlyList<ListingBatchHeldDto>>> HeldAsync(Guid accountId, CancellationToken cancellationToken = default)
    {
        var account = await db.ChannelAccounts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == accountId, cancellationToken);
        if (account is null)
        {
            return AccountNotFound();
        }

        var now = clock.GetUtcNow();
        var shownSince = now - ListingStatusRequest.ExpiresAfter - ListingStatusRequest.ExpiresAfter;
        var sends = await db.ListingBatchSends.AsNoTracking()
            .Where(s => s.AccountId == accountId && (s.State == ListingStatusRequestState.Held || s.State == ListingStatusRequestState.Expired) && s.RequestedAt >= shownSince)
            .OrderBy(s => s.RequestedAt).Take(20).ToListAsync(cancellationToken);
        var names = await users.DisplayNamesAsync(sends.Where(s => s.RequestedBy is not null).Select(s => s.RequestedBy!.Value).Distinct().ToList(), cancellationToken);
        var canSeeCost = await permissions.HasPermissionAsync("sales", "view_cost", cancellationToken);
        var result = new List<ListingBatchHeldDto>();
        foreach (var send in sends)
        {
            var ids = send.DraftIds;
            var drafts = await db.ListingDrafts.AsNoTracking().Where(d => d.AccountId == accountId && d.BatchId == send.BatchId && ids.Contains(d.Id) && !d.IsDeleted)
                .OrderBy(d => d.CreatedAt).ThenBy(d => d.Id).ToListAsync(cancellationToken);
            var built = await BuildAsync(account, drafts, cancellationToken);
            result.Add(new ListingBatchHeldDto(send.Id, send.BatchId, (send.IsExpired(now) ? ListingStatusRequestState.Expired : send.State).ToString(), ids.Length,
                send.RequestedBy is { } by ? names.GetValueOrDefault(by) : null, send.RequestedAt, SummaryOf(send.Preview, canSeeCost), ListingBatchRules.SummaryText(built.Summary),
                built.Ready.Count, built.Version, send.Version));
        }

        return result;
    }

    /// <summary>
    /// CA 6: aprovar (todos os que continuam prontos) ou descartar o envio retido, com <c>marketplaces.approve</c>. A aprovação é presa à prévia refeita que o
    /// aprovador viu (mudou: 409 <c>preview_stale</c>); quem pediu não aprova o próprio lote (403); os tetos valem de novo. Aprovado: as fichas entram na fila na
    /// mesma transação da decisão.
    /// </summary>
    public async Task<Result<ListingBatchSendResultDto>> DecideAsync(
        Guid accountId, Guid sendId, bool approve, uint version, string? previewVersion, CancellationToken cancellationToken = default)
    {
        var send = await db.ListingBatchSends.FirstOrDefaultAsync(s => s.Id == sendId && s.AccountId == accountId, cancellationToken);
        if (send is null)
        {
            return Error.NotFound(Error.Codes.NotFound, "Lote não encontrado nesta conta.");
        }

        if (send.Version != version)
        {
            return Error.Conflict(BemAqui.BuildingBlocks.Web.ConcurrencyExceptionHandler.Code, "O lote mudou desde que você abriu. Recarregue.");
        }

        var now = clock.GetUtcNow();
        var decided = send.Decide(approve, currentUser.UserId, now);
        db.Entry(send).Property(s => s.Version).OriginalValue = version;
        if (decided.IsFailure)
        {
            if (send.State == ListingStatusRequestState.Expired)
            {
                await db.SaveChangesAsync(cancellationToken);
            }

            return decided.Error!;
        }

        if (!approve)
        {
            await db.SaveChangesAsync(cancellationToken);
            return new ListingBatchSendResultDto(send.Id, send.State.ToString(), "Lote descartado: nada foi enviado ao canal.", 0, 0, 0);
        }

        var account = await db.ChannelAccounts.FirstAsync(a => a.Id == accountId, cancellationToken);
        var ids = send.DraftIds;
        var drafts = await db.ListingDrafts.Where(d => d.AccountId == accountId && d.BatchId == send.BatchId && ids.Contains(d.Id) && !d.IsDeleted)
            .OrderBy(d => d.CreatedAt).ThenBy(d => d.Id).ToListAsync(cancellationToken);
        var built = await BuildAsync(account, drafts, cancellationToken);
        if (!string.Equals(built.Version, previewVersion, StringComparison.Ordinal))
        {
            db.ChangeTracker.Clear();
            return Error.Conflict(ListingPublishService.PreviewStaleCode, "A prévia do lote mudou: confira de novo antes de aprovar.");
        }

        var sent = await caps.SentInWindowAsync(accountId, null, null, now, cancellationToken);
        var split = ListingBatchRules.Split(built.Weights, account.PublishPerSendMax, account.PublishPerDayMax, sent, out var mask);
        if (split.Now == 0 && built.Ready.Count > 0)
        {
            db.ChangeTracker.Clear();
            return NothingFits(account, sent);
        }

        var chosen = built.Ready.Where((_, i) => mask[i]).ToList();
        send.MarkSent(chosen.Count);
        var started = await StartAllAsync(account, chosen, now, cancellationToken);
        if (started.IsFailure)
        {
            return started.Error!;
        }

        var notReady = ids.Length - built.Ready.Count;
        var message = $"Lote aprovado: {split.Listings} anúncios vão para o canal."
            + (notReady > 0 ? $" {notReady} deixaram de estar prontos e ficaram de fora." : string.Empty)
            + (split.Later > 0 ? $" {split.Later} ficam prontos para o próximo envio (tetos da conta)." : string.Empty);
        return new ListingBatchSendResultDto(send.Id, send.State.ToString(), message, chosen.Count, split.Later, notReady);
    }

    /// <summary>
    /// CA 8: "Pausar os publicados deste lote" (com <c>marketplaces.publish</c>), pela 06f: acima do limite de lote, quem não tem <c>marketplaces.approve</c> deixa o
    /// pedido retido. Publicar não tem desfazer no canal: esta é a saída.
    /// </summary>
    public async Task<Result<ListingStatusResultDto>> PauseAsync(Guid accountId, Guid batchId, CancellationToken cancellationToken = default)
    {
        var found = await FindAsync(accountId, batchId, cancellationToken);
        if (found.IsFailure)
        {
            return found.Error!;
        }

        var draftIds = db.ListingDrafts.Where(d => d.AccountId == accountId && d.BatchId == batchId).Select(d => (Guid?)d.Id);
        var active = db.Listings.AsNoTracking()
            .Where(l => l.AccountId == accountId && draftIds.Contains(l.DraftId) && l.Origin == ListingOrigin.PublishedBySystem && l.RemovedAt == null && l.Status == ListingStatus.Active);
        var total = await active.CountAsync(cancellationToken);
        var listingIds = await active.OrderBy(l => l.Id).Select(l => l.Id).Take(ListingStatusRules.BatchMax).ToListAsync(cancellationToken);
        if (listingIds.Count == 0)
        {
            return Error.Conflict(ListingStatusRules.InvalidCode, "Nenhum anúncio ativo deste lote para pausar.");
        }

        var requested = await statuses.RequestAsync(accountId, ListingStatusChange.Pause, listingIds, cancellationToken);
        if (requested.IsFailure || total <= listingIds.Count)
        {
            return requested;
        }

        // Revisão B6: o pedido leva no máximo o teto de um pedido de situação; quem pediu fica sabendo quantos ficaram de fora e como pausar o resto.
        var left = total - listingIds.Count;
        return requested.Value with
        {
            Warnings = [.. requested.Value.Warnings,
                $"Foram pedidos os primeiros {listingIds.Count} de {total} anúncios ativos deste lote; {left} ficaram de fora. Depois que estes pausarem, use \"Pausar os publicados deste lote\" de novo para os outros."],
        };
    }

    /// <summary>CA 5: os tetos de publicação da conta e o que já saiu nas últimas 24 h.</summary>
    public async Task<Result<ListingPublishCapsDto>> CapsAsync(Guid accountId, CancellationToken cancellationToken = default)
    {
        var account = await db.ChannelAccounts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == accountId, cancellationToken);
        return account is null ? AccountNotFound() : await CapsDtoAsync(account, cancellationToken);
    }

    /// <summary>CA 5: ajusta os tetos de publicação da conta (parâmetros com teto de configuração; auditado na conta).</summary>
    public async Task<Result<ListingPublishCapsDto>> SetCapsAsync(Guid accountId, int perSend, int perDay, uint version, CancellationToken cancellationToken = default)
    {
        var account = await db.ChannelAccounts.FirstOrDefaultAsync(a => a.Id == accountId, cancellationToken);
        if (account is null)
        {
            return AccountNotFound();
        }

        if (account.Version != version)
        {
            return Error.Conflict(BemAqui.BuildingBlocks.Web.ConcurrencyExceptionHandler.Code, "A conta mudou desde que você abriu. Recarregue.");
        }

        var set = account.SetPublishCaps(perSend, perDay, Options.PerSendCeiling, Options.PerDayCeiling);
        if (set.IsFailure)
        {
            return set.Error!;
        }

        db.Entry(account).Property(a => a.Version).OriginalValue = version;
        await db.SaveChangesAsync(cancellationToken);
        return await CapsDtoAsync(account, cancellationToken);
    }

    /// <summary>
    /// Grava as fichas em "Publicando" (com a conta marcada, pelo <c>xmin</c>) e põe cada uma na fila <b>na mesma transação</b> (revisão M3 da 06f): a fila que
    /// recusa (cheia, conta desconectada) desfaz tudo e a recusa volta, sem ficha presa em "Publicando". Dois envios ao mesmo tempo (mesma ficha ou mesma conta): o
    /// segundo recebe 409 e nada fica gravado.
    /// </summary>
    private async Task<Result> StartAllAsync(ChannelAccount account, IReadOnlyList<(ListingDraft Draft, ListingPublishPreviewDto Preview)> chosen, DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        foreach (var (draft, preview) in chosen)
        {
            var started = await publisher.StartAsync(account, draft, preview, now, cancellationToken);
            if (started.IsFailure)
            {
                db.ChangeTracker.Clear();
                return started.Error!;
            }
        }

        account.MarkPublishing(now);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException ex)
        {
            db.ChangeTracker.Clear();
            return BemAqui.BuildingBlocks.Web.ConcurrencyExceptionHandler.ToError(ex);
        }
        catch (DbUpdateException ex) when (DbErrors.IsUniqueViolation(ex, ListingDraftVariation.DraftProductIndex))
        {
            db.ChangeTracker.Clear();
            return Error.Conflict(BemAqui.BuildingBlocks.Web.ConcurrencyExceptionHandler.Code, "As fichas mudaram desde que você abriu. Recarregue.");
        }

        foreach (var (draft, _) in chosen)
        {
            var queued = await queue.EnqueueAsync(new SyncEnqueueRequest(account.Id, ListingPublishSyncKinds.Publish, draft.Id.ToString(), SyncRequestOrigin.Manual), cancellationToken);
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

    /// <summary>Os anúncios que vão agora (<paramref name="listings"/>, com o peso das fichas de grade) passam do limite de lote, sozinhos ou somados à janela.</summary>
    private static bool OverBatch(ChannelAccount account, int listings, int sentInWindow) =>
        listings > account.PublishBatchLimit || sentInWindow + listings > account.PublishBatchLimit;

    /// <summary>Nenhuma ficha cabe agora: o teto do dia acabou, ou a ficha de grade (um anúncio por variação) passa sozinha do teto por envio.</summary>
    private static Error NothingFits(ChannelAccount account, int sent) => sent >= account.PublishPerDayMax ? ListingPublishCaps.DayCap(account, sent)
        : Error.Conflict(ListingBatchRules.SendCapCode,
            $"As fichas marcadas não cabem no que sobra dos tetos da conta (por envio: {account.PublishPerSendMax}; no dia: {Math.Max(0, account.PublishPerDayMax - sent)}). A ficha de grade publicada com um anúncio por variação conta cada variação. Ajuste o teto da conta ou publique amanhã.");

    /// <summary>A prévia de cada ficha (a mesma do "Publicar no {canal}", sem gravar) e a agrupada das prontas, na ordem de criação.</summary>
    private async Task<(List<(ListingDraft Draft, ListingPublishPreviewDto Preview)> Ready, List<Guid> NotReady, ListingBatchSummary Summary, string Version, List<int> Weights)>
        BuildAsync(ChannelAccount account, IReadOnlyList<ListingDraft> drafts, CancellationToken cancellationToken)
    {
        var canSeeCost = await permissions.HasPermissionAsync("sales", "view_cost", cancellationToken);
        var ready = new List<(ListingDraft, ListingPublishPreviewDto)>();
        var weights = new List<int>();
        var notReady = new List<Guid>();
        foreach (var draft in drafts.OrderBy(d => d.CreatedAt).ThenBy(d => d.Id))
        {
            var preview = await previews.BuildAsync(account, draft, cancellationToken);
            if (draft.Status == ListingDraftStatus.Ready && preview.PreviewVersion is not null && preview.Blockers.Count == 0 && preview.Price is not null)
            {
                ready.Add((draft, preview));
                // Revisão M2: o teto conta anúncios; a ficha de grade no formato um anúncio por variação pesa as variações marcadas.
                weights.Add(await publisher.WeightAsync(account, draft, cancellationToken));
            }
            else
            {
                notReady.Add(draft.Id);
            }
        }

        var summary = ListingBatchRules.Summarize(
            ready.Select(r => (r.Item2.Price!.Value, r.Item2.Options.FirstOrDefault(o => o.Current)?.LeftoverPercent, r.Item2.Quantity)).ToList(), canSeeCost);
        return (ready, notReady, summary, ListingBatchRules.PreviewVersion(ready.Select(r => (r.Item1.Id, r.Item2.PreviewVersion!))), weights);
    }

    private async Task<Result<(ChannelAccount Account, List<ListingDraft> Drafts)>> LoadSelectionAsync(
        Guid accountId, Guid batchId, IReadOnlyList<Guid>? draftIds, bool tracked, CancellationToken cancellationToken)
    {
        var ids = (draftIds ?? []).Distinct().ToArray();
        if (ids.Length == 0 || ids.Length > Options.MaxProducts)
        {
            return Error.Validation(Error.Codes.Validation, $"Escolha de 1 a {Options.MaxProducts} fichas.",
                new Dictionary<string, string[]> { ["draftIds"] = [$"Escolha de 1 a {Options.MaxProducts} fichas."] });
        }

        var accounts = tracked ? db.ChannelAccounts : db.ChannelAccounts.AsNoTracking();
        var account = await accounts.FirstOrDefaultAsync(a => a.Id == accountId, cancellationToken);
        if (account is null || !await db.ListingBatches.AsNoTracking().AnyAsync(b => b.Id == batchId && b.AccountId == accountId, cancellationToken))
        {
            return Error.NotFound(Error.Codes.NotFound, "Lote não encontrado nesta conta.");
        }

        var query = db.ListingDrafts.Where(d => d.AccountId == accountId && d.BatchId == batchId && ids.Contains(d.Id) && !d.IsDeleted);
        var drafts = await (tracked ? query : query.AsNoTracking()).ToListAsync(cancellationToken);
        // CA 11: um id alheio (de outro lote, conta ou empresa) derruba o pedido inteiro com o mesmo 404 do inexistente.
        return drafts.Count != ids.Length ? DraftNotFound() : (account, drafts);
    }

    private async Task<Result<(ChannelAccount Account, ListingBatch Batch)>> FindAsync(Guid accountId, Guid batchId, CancellationToken cancellationToken)
    {
        var account = await db.ChannelAccounts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == accountId, cancellationToken);
        var batch = account is null ? null : await db.ListingBatches.AsNoTracking().FirstOrDefaultAsync(b => b.Id == batchId && b.AccountId == accountId, cancellationToken);
        return account is null || batch is null ? Error.NotFound(Error.Codes.NotFound, "Lote não encontrado nesta conta.") : (account, batch);
    }

    /// <summary>Por que cada produto não entra num lote desta conta: ficha aberta ou anúncio vinculado (o mesmo que o job confere ao criar).</summary>
    private async Task<Dictionary<Guid, string>> ReasonsAsync(Guid accountId, Guid[] productIds, CancellationToken cancellationToken)
    {
        var result = new Dictionary<Guid, string>();
        if (productIds.Length == 0)
        {
            return result;
        }

        var open = await db.ListingDrafts.AsNoTracking()
            .Where(d => d.AccountId == accountId && productIds.Contains(d.ProductId) && !d.IsDeleted && d.Status != ListingDraftStatus.Closed).Select(d => d.ProductId)
            .Distinct().ToListAsync(cancellationToken);
        foreach (var id in open)
        {
            result[id] = ListingBatchFiller.OpenDraftReason;
        }

        var linked = await (from k in db.ListingLinks.AsNoTracking()
                            join l in db.Listings.AsNoTracking() on k.ListingId equals l.Id
                            where k.AccountId == accountId && productIds.Contains(k.ProductId) && k.Status == ListingLinkStatus.Confirmed && !k.IsDeleted && l.RemovedAt == null
                            select k.ProductId).Distinct().ToListAsync(cancellationToken);
        foreach (var id in linked)
        {
            result.TryAdd(id, ListingBatchFiller.LinkedReason);
        }

        return result;
    }

    private async Task<ListingPublishCapsDto> CapsDtoAsync(ChannelAccount account, CancellationToken cancellationToken) =>
        new(account.PublishPerSendMax, account.PublishPerDayMax, await caps.SentInWindowAsync(account.Id, null, null, clock.GetUtcNow(), cancellationToken), account.PublishBatchLimit,
            Options.PerSendCeiling, Options.PerDayCeiling, account.Version);

    private async Task<ListingBatchDto> DtoAsync(ChannelAccount account, ListingBatch batch, CancellationToken cancellationToken)
    {
        var batchId = batch.Id;
        var drafts = await db.ListingDrafts.AsNoTracking().Where(d => d.AccountId == account.Id && d.BatchId == batchId && !d.IsDeleted)
            .OrderBy(d => d.CreatedAt).ThenBy(d => d.Id).ToListAsync(cancellationToken);
        var draftIds = drafts.Select(d => d.Id).ToArray();
        var counts = await db.ListingDraftIssues.AsNoTracking().Where(i => draftIds.Contains(i.DraftId)).GroupBy(i => i.DraftId)
            .Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.Count, cancellationToken);
        var productIds = drafts.Select(d => d.ProductId).Concat(batch.ProductIds).Distinct().ToArray();
        var products = (await selection.FindAsync(productIds, cancellationToken)).ToDictionary(p => p.ProductId);
        var categoryIds = drafts.Where(d => d.CategoryId is not null).Select(d => d.CategoryId!).Distinct(StringComparer.Ordinal).ToArray();
        var names = categoryIds.Length == 0 ? new Dictionary<string, ChannelCategoryNode>() : (await categories.FindAsync(account.Channel, categoryIds, cancellationToken))
            .ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);
        var memories = await db.CategoryMemories.AsNoTracking().Where(m => m.AccountId == account.Id).ToDictionaryAsync(m => m.ErpCategoryId, m => m.ChannelCategoryId, cancellationToken);
        var listings = await db.Listings.AsNoTracking().Where(l => l.AccountId == account.Id && draftIds.Contains(l.DraftId!.Value) && l.RemovedAt == null)
            .Select(l => new { l.Id, l.DraftId }).ToListAsync(cancellationToken);
        var listingOf = listings.GroupBy(l => l.DraftId!.Value).ToDictionary(g => g.Key, g => g.First().Id);
        var editable = drafts.Where(d => d.IsEditable).ToArray();
        var facts = editable.Length == 0 ? new Dictionary<Guid, DraftFacts>() : await issues.FactsAsync(account, editable, cancellationToken);
        var canSeeCost = await permissions.HasPermissionAsync("sales", "view_cost", cancellationToken);
        var fees = canSeeCost
            ? await db.ListingDraftChannelReads.AsNoTracking().Where(r => draftIds.Contains(r.DraftId) && r.Kind == ListingDraftReadKind.Fees)
                .ToDictionaryAsync(r => r.DraftId, r => r.Data, cancellationToken)
            : new Dictionary<Guid, string>();

        var rows = new List<ListingBatchRowDto>();
        foreach (var d in drafts)
        {
            var product = products.GetValueOrDefault(d.ProductId);
            var open = d.IsEditable ? counts.GetValueOrDefault(d.Id) : 0;
            var tab = ListingBatchRules.Tab(d.Status, open, d.CategorySuggested);
            string? chip = d.CategorySuggested ? "Sugerida: confira"
                : d.CategoryId is not null && product is not null && memories.TryGetValue(product.CategoryId, out var remembered) && remembered == d.CategoryId ? "Lembrada"
                : null;
            var price = d.IsEditable ? facts.GetValueOrDefault(d.Id)?.Price : d.PreviewPrice;
            decimal? leftover = null;
            if (canSeeCost && price is { } p && d.ListingType is { } type && fees.TryGetValue(d.Id, out var data)
                && FeeReadData.Parse(data) is { Supported: true } read && read.Fees.FirstOrDefault(f => f.ListingType == type) is { } fee)
            {
                var cost = (await pricing.ResultForItemAsync(d.ItemId, cancellationToken))?.ReferenceCost;
                leftover = ListingPublishRules.LeftoverPercent(ListingPublishRules.Leftover(p, fee.Fee, cost, ListingPublishRules.Tax(p, account.EstimatedTaxPercent)), p);
            }

            var node = d.CategoryId is { } cid ? names.GetValueOrDefault(cid) : null;
            rows.Add(new ListingBatchRowDto(d.Id, d.ProductId, product?.Code ?? "—", product?.Name ?? "Produto excluído", d.Title ?? d.GroupName, d.CategoryId,
                node?.Path ?? node?.Name, chip, open, price, leftover, d.ListingType, d.Condition.ToString(), d.Status.ToString(), ListingDraftTransitions.Label(d.Status),
                tab.ToString(), d.ModerationReason ?? d.PublishNote, listingOf.TryGetValue(d.Id, out var listingId) ? listingId : null, d.Version));
        }

        var tabs = Enum.GetValues<ListingBatchTab>().Select(t => new ListingBatchTabDto(t.ToString(), ListingBatchRules.TabLabel(t), rows.Count(r => r.Tab == t.ToString())))
            .ToList();
        var sends = await db.ListingBatchSends.AsNoTracking().Where(s => s.BatchId == batchId).OrderByDescending(s => s.RequestedAt).Take(50).ToListAsync(cancellationToken);
        var people = sends.SelectMany(s => new[] { s.RequestedBy, s.DecidedBy }).Append(batch.CreatedBy).Where(u => u is not null).Select(u => u!.Value).Distinct().ToList();
        var who = await users.DisplayNamesAsync(people, cancellationToken);
        var now = clock.GetUtcNow();
        var sendDtos = sends.Select(s => new ListingBatchSendDto(s.Id, (s.IsExpired(now) ? ListingStatusRequestState.Expired : s.State).ToString(), s.DraftIds.Length, s.Sent,
            SummaryOf(s.Preview, canSeeCost), s.RequestedBy is { } r ? who.GetValueOrDefault(r) : null, s.RequestedAt, s.DecidedBy is { } x ? who.GetValueOrDefault(x) : null, s.DecidedAt))
            .ToList();
        var skipped = ParseSkipped(batch.Skipped).Select(s => new ListingBatchSkipDto(s.ProductId, products.GetValueOrDefault(s.ProductId)?.Code ?? "—",
            products.GetValueOrDefault(s.ProductId)?.Name ?? "Produto excluído", s.Reason)).ToList();

        var published = drafts.Count(d => d.Status == ListingDraftStatus.Published);
        var review = drafts.Count(d => d.Status == ListingDraftStatus.UnderReview);
        var rejected = drafts.Count(d => d.Status == ListingDraftStatus.Rejected);
        var failed = drafts.Count(d => d.Status == ListingDraftStatus.Failed);
        var sending = drafts.Count(d => d.Status is ListingDraftStatus.Publishing or ListingDraftStatus.Checking);
        var next = new List<string>();
        if (published + review > 0)
        {
            next.Add("Ver os anúncios publicados");
        }

        if (rejected + failed > 0)
        {
            next.Add("Corrigir os reprovados");
        }

        var result = new ListingBatchResultDto(published, review, rejected, failed, sending, ListingBatchRules.ResultText(published, review, rejected, failed), next);
        var last = drafts.Count == 0 ? batch.ProgressAt ?? batch.CreatedAt : Max(batch.ProgressAt ?? batch.CreatedAt, drafts.Max(d => d.CreatedAt));
        var stalled = ListingBatchRules.IsStalled(batch.State, last, now);
        return new ListingBatchDto(batch.Id, batch.AccountId, batch.State.ToString(), batch.ProductIds.Length, batch.Processed, batch.Created, batch.ListingType,
            batch.CreatedBy is { } c ? who.GetValueOrDefault(c) : null, batch.CreatedAt, stalled, skipped, rows, tabs, sendDtos, result, await CapsDtoAsync(account, cancellationToken),
            canSeeCost, await permissions.HasPermissionAsync("marketplaces", "publish", cancellationToken),
            await permissions.HasPermissionAsync("marketplaces", "approve", cancellationToken), await permissions.HasPermissionAsync("marketplaces", "edit", cancellationToken),
            batch.Version);
    }

    /// <summary>A última atividade do job do lote (revisão B2): o último trecho gravado ou a última ficha criada, o que vier depois.</summary>
    internal async Task<DateTimeOffset> LastActivityAsync(ListingBatch batch, CancellationToken cancellationToken)
    {
        var batchId = batch.Id;
        var lastDraft = await db.ListingDrafts.IgnoreQueryFilters().AsNoTracking().Where(d => d.BatchId == batchId).MaxAsync(d => (DateTimeOffset?)d.CreatedAt, cancellationToken);
        return lastDraft is { } at ? Max(batch.ProgressAt ?? batch.CreatedAt, at) : batch.ProgressAt ?? batch.CreatedAt;
    }

    private static DateTimeOffset Max(DateTimeOffset a, DateTimeOffset b) => a > b ? a : b;

    internal static IReadOnlyList<ListingBatchSkip> ParseSkipped(string? json)
    {
        if (string.IsNullOrEmpty(json))
        {
            return [];
        }

        try
        {
            return JsonSerializer.Deserialize<List<ListingBatchSkip>>(json, Json) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    /// <summary>
    /// A prévia gravada no envio, em texto. "Quanto sobra" vem do custo: quem lê sem <c>sales.view_cost</c> não vê a contagem gravada por quem via (revisão B1).
    /// </summary>
    private static string SummaryOf(string json, bool canSeeCost)
    {
        try
        {
            return JsonSerializer.Deserialize<ListingBatchSummary>(json, Json) is { } summary
                ? ListingBatchRules.SummaryText(canSeeCost ? summary : summary with { LowLeftover = null }) : string.Empty;
        }
        catch (JsonException)
        {
            return string.Empty;
        }
    }

    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private static Error AccountNotFound() => Error.NotFound(Error.Codes.NotFound, "Conta não encontrada.");

    private static Error DraftNotFound() => Error.NotFound(Error.Codes.NotFound, "Ficha do anúncio não encontrada neste lote.");
}

/// <summary>
/// O job do lote (MKT-06g CA 1 e 2): cria as fichas em Rascunho, uma por produto, pelas mesmas conferências da ficha feita uma a uma (pulando quem já tem ficha
/// aberta ou anúncio vinculado nesta conta, com o motivo). A categoria vem da <b>memória</b> da conta para a categoria do ERP do produto; sem memória, a ficha pede a
/// sugestão do canal pela fila (prioridade baixa, fatia do orçamento) e a 1ª sugestão entra marcada "Sugerida: confira". Retoma do ponto onde parou, sem criar em
/// dobro.
/// </summary>
public sealed class ListingBatchFiller(
    IMarketplacesDb db, ListingDraftService drafts, ListingSpecService specs, ListingDraftIssueCalculator issues, IProductSelection selection, ConnectorResolver connectors,
    ISyncQueue queue, TimeProvider clock)
{
    public const int Chunk = 20;
    public const string OpenDraftReason = "Já tem ficha aberta nesta conta.";
    public const string LinkedReason = "Já tem anúncio vinculado nesta conta.";

    public async Task FillAsync(Guid batchId, CancellationToken cancellationToken = default)
    {
        var batch = await db.ListingBatches.AsNoTracking().FirstOrDefaultAsync(b => b.Id == batchId, cancellationToken);
        if (batch is null || batch.State != ListingBatchState.Creating)
        {
            return;
        }

        var account = await db.ChannelAccounts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == batch.AccountId, cancellationToken);
        if (account is null)
        {
            return;
        }

        var skipped = ListingBatchService.ParseSkipped(batch.Skipped).ToList();
        var position = batch.Processed;
        while (position < batch.ProductIds.Length)
        {
            var chunk = batch.ProductIds.Skip(position).Take(Chunk).ToArray();
            var mine = await db.ListingDrafts.AsNoTracking().Where(d => d.BatchId == batchId && chunk.Contains(d.ProductId)).Select(d => d.ProductId).ToListAsync(cancellationToken);
            foreach (var productId in chunk)
            {
                if (mine.Contains(productId) || skipped.Any(s => s.ProductId == productId))
                {
                    continue;
                }

                var made = await drafts.CreateAsync(batch.AccountId, new CreateListingDraftInput(productId, batch.ListingType, false, false), batch.CreatedBy, batchId, cancellationToken);
                if (made.IsFailure)
                {
                    db.ChangeTracker.Clear();
                    // Revisão B2: a ficha aberta é deste lote (outra rodada do job, ao mesmo tempo ou antes de gravar o andamento): conta como criada, não pulada.
                    if (made.Error!.Code == ListingDraftService.DraftExistsCode && await MineAsync(batchId, productId, cancellationToken))
                    {
                        continue;
                    }

                    skipped.Add(new ListingBatchSkip(productId, Reason(made.Error!)));
                    continue;
                }

                await CategorizeAsync(account, made.Value.Id, cancellationToken);
            }

            position += chunk.Length;
            await SaveProgressAsync(batchId, position, skipped, done: false, cancellationToken);
        }

        await SaveProgressAsync(batchId, position, skipped, done: true, cancellationToken);
    }

    private Task<bool> MineAsync(Guid batchId, Guid productId, CancellationToken cancellationToken) =>
        db.ListingDrafts.AsNoTracking().AnyAsync(d => d.BatchId == batchId && d.ProductId == productId && !d.IsDeleted, cancellationToken);

    /// <summary>Grava o andamento: as fichas criadas são contadas no banco (as do lote), para que duas rodadas do job nunca somem em dobro nem percam a conta.</summary>
    private async Task SaveProgressAsync(Guid batchId, int position, List<ListingBatchSkip> skipped, bool done, CancellationToken cancellationToken)
    {
        db.ChangeTracker.Clear();
        var batch = await db.ListingBatches.FirstAsync(b => b.Id == batchId, cancellationToken);
        var created = await db.ListingDrafts.IgnoreQueryFilters().AsNoTracking().CountAsync(d => d.BatchId == batchId, cancellationToken);
        batch.Progress(position, created, JsonSerializer.Serialize(skipped, ListingBatchService.Json), clock.GetUtcNow());
        if (done)
        {
            batch.Filled(clock.GetUtcNow());
        }

        await db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>CA 2: memória da conta para a categoria do ERP; sem memória, a sugestão do canal pela fila (o executor marca "Sugerida: confira").</summary>
    private async Task CategorizeAsync(ChannelAccount account, Guid draftId, CancellationToken cancellationToken)
    {
        if (!connectors.SpecRulesOf(account.Channel).UsesCategories)
        {
            return;
        }

        var draft = await db.ListingDrafts.FirstOrDefaultAsync(d => d.Id == draftId, cancellationToken);
        if (draft is null)
        {
            return;
        }

        var found = await selection.FindAsync([draft.ProductId], cancellationToken);
        var product = found.Count > 0 ? found[0] : null;
        var memory = product is null ? null
            : await db.CategoryMemories.AsNoTracking().Where(m => m.AccountId == account.Id && m.ErpCategoryId == product.CategoryId).Select(m => m.ChannelCategoryId)
                .FirstOrDefaultAsync(cancellationToken);
        if (memory is not null)
        {
            var set = await specs.SetCategoryAsync(account.Id, draftId, new SetDraftCategoryInput(memory, draft.Version, false), cancellationToken);
            if (set.IsSuccess)
            {
                return;
            }

            // Os dados da categoria ainda chegam do canal: a categoria lembrada entra assim mesmo (a pendência "chegando do canal" segura o "Pronta").
            db.ChangeTracker.Clear();
            draft = await db.ListingDrafts.FirstAsync(d => d.Id == draftId, cancellationToken);
            if (draft.CategoryId is null && draft.SetCategory(memory, clock.GetUtcNow()).IsSuccess)
            {
                await db.SaveChangesAsync(cancellationToken);
                await issues.RecalculateAsync([draft], cancellationToken);
            }

            return;
        }

        if (connectors.SupportsCategoryPredict(account.Channel) && (draft.Title ?? draft.GroupName) is { Length: > 0 } && account.Status == ChannelAccountStatus.Connected)
        {
            await queue.EnqueueAsync(new SyncEnqueueRequest(account.Id, ListingSpecSyncKinds.Predict, draftId.ToString(), SyncRequestOrigin.System), cancellationToken);
        }
    }

    internal static string Reason(Error error) => error.Code switch
    {
        ListingDraftService.DraftExistsCode or ListingDraftService.OtherTypeExistsCode => OpenDraftReason,
        ListingDraftService.AlreadyLinkedCode => LinkedReason,
        ListingDraftService.ProductInactiveCode => "O produto está inativo.",
        ListingDraftService.VariationsNotSupportedCode => ListingVariationRules.NotSupportedNote,
        Error.Codes.NotFound => "Produto não encontrado.",
        _ => ListingDraftText.Line(error.Message, 200) ?? "Não foi possível criar a ficha.",
    };
}
