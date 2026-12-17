using System.Globalization;
using BemAqui.BuildingBlocks.Authorization;
using BemAqui.BuildingBlocks.Identity;
using BemAqui.BuildingBlocks.Persistence;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Application.Queue;
using BemAqui.Marketplaces.Domain;
using BemAqui.Pricing.Contracts;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace BemAqui.Marketplaces.Application.Listings;

/// <summary>O que impede publicar (CA 1): o código, a mensagem, a ação (código e rótulo) e a seção da ficha.</summary>
public sealed record PublishBlockerDto(string Code, string Message, string? Action, string? ActionLabel, string Section);

/// <summary>
/// Um tipo de anúncio lado a lado (CA 2 e 15): o tipo, o nome do canal, se é o da ficha, a tarifa estimada (e de onde veio: <c>Estimated</c>, <c>Loading</c>,
/// <c>NotInformed</c>), o imposto estimado e quanto sobra por unidade e em % (só com <c>sales.view_cost</c>).
/// </summary>
public sealed record PublishOptionDto(string ListingType, string Name, bool Current, decimal? Fee, string FeeState, decimal? Tax, decimal? Leftover, decimal? LeftoverPercent);

/// <summary>Um anúncio que pode estar em dobro (CA 7): o id no canal e o link "Ver no canal" (só https no host do canal).</summary>
public sealed record PublishMatchDto(string ExternalId, string? Url);

/// <summary>
/// A prévia de publicar e o acompanhamento da publicação (MKT-06d CA 1 a 3, 7, 10, 13 e 15). Calculada na hora, sem gravar. <c>PreviewVersion</c> nulo: nada a
/// confirmar. Custo e quanto sobra só com <c>sales.view_cost</c> (<c>CanSeeCost</c>). <c>RefreshNeeded</c>: a tarifa ou o perfil precisam ser lidos do canal
/// (a tela pede pelo POST de atualização; a leitura não grava).
/// </summary>
public sealed record ListingPublishPreviewDto(
    Guid DraftId, Guid AccountId, uint Version, string Status, string StatusLabel, bool WaitingAccount, string ChannelName, string? PreviewVersion, bool CanPublish,
    bool CanRetry, bool CanCopy, bool TwoFactorRequired, IReadOnlyList<PublishBlockerDto> Blockers, IReadOnlyList<string> Warnings, string? Title, bool ChannelAssignsTitle,
    string? CategoryName, string? ListingType, string? ListingTypeName, int PictureCount, decimal? Price, decimal? Minimum, int Quantity, decimal? Available, bool CanSeeCost,
    decimal? UnitCost, decimal? TaxPercent, string TaxState, string FeesState, IReadOnlyList<PublishOptionDto> Options, bool RefreshNeeded, string? PublishNote,
    string? ModerationReason, string? ModerationRemedy, string? ModerationSection, string? ListingUrl, IReadOnlyList<PublishMatchDto> Matches, IReadOnlyList<string> NextSteps)
{
    /// <summary>MKT-06e CA 7: na família de anúncios, o andamento ("3 de 5 publicadas"); nulo fora da família.</summary>
    public string? Progress { get; init; }

    /// <summary>MKT-06e CA 8: "Tentar de novo só as que faltam" (família publicada em parte, com <c>marketplaces.publish</c>).</summary>
    public bool CanRetryMissing { get; init; }
}

/// <summary>"Publicar no {canal}" (CA 4): a versão da ficha e a da prévia vistas, e o código do autenticador quando a publicação pede 2FA.</summary>
public sealed record PublishListingDraftInput(uint Version, string PreviewVersion, string? Code);

/// <summary>A ficha nova de "Criar outra ficha a partir desta" (CA 12).</summary>
public sealed record ListingDraftCopyDto(Guid Id);

/// <summary>O pedido de tarifas de uma ficha: os tipos de anúncio comparados, o preço e a chave (o que a leitura vale).</summary>
public sealed record FeeRequest(IReadOnlyList<string> Types, decimal Price, string Key);

/// <summary>
/// Monta a prévia de publicar (CA 1, 2 e 15) e o pedido de tarifas, só pelos contratos e pelo que a fila já leu. Nunca chama o canal e nunca grava.
/// </summary>
public sealed class ListingPublishPreviewReader(
    IMarketplacesDb db, ListingPublishPlanner planner, ListingDraftIssueCalculator issues, ListingSpecReader specs, ConnectorResolver connectors, IItemPricing pricing,
    IPermissionChecker permissions, IOptions<ListingPublishOptions> options, TimeProvider clock)
{
    public const string NotInformedMessage = "Tarifa: o canal não informa antes da venda";

    /// <summary>Os tipos de anúncio para comparar (os da conta lidos na 06b, senão o da ficha) e o preço de agora; nulo sem preço ou sem tipo.</summary>
    public async Task<FeeRequest?> FeeRequestAsync(ChannelAccount account, ListingDraft draft, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(account);
        ArgumentNullException.ThrowIfNull(draft);
        var facts = (await issues.FactsAsync(account, [draft], cancellationToken))[draft.Id];
        if (facts.Price is not { } raw || raw <= 0m || raw > PublishedPriceMath.ChannelPriceMax)
        {
            return null;
        }

        var spec = await specs.LoadAsync(account, draft, cancellationToken);
        var types = Types(spec, draft);
        if (types.Count == 0)
        {
            return null;
        }

        var price = PublishedPriceMath.Target(raw, 1);
        var key = ListingPublishRules.ContentHash([price.ToString("0.00", CultureInfo.InvariantCulture), draft.CategoryId, string.Join(',', types)])[..32];
        return new FeeRequest(types, price, key);
    }

    public async Task<ListingPublishPreviewDto> BuildAsync(ChannelAccount account, ListingDraft draft, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(account);
        ArgumentNullException.ThrowIfNull(draft);
        var now = clock.GetUtcNow();
        var plan = await planner.PlanAsync(account, draft, cancellationToken);
        var canPublishAction = await permissions.HasPermissionAsync("marketplaces", "publish", cancellationToken);
        var canEdit = await permissions.HasPermissionAsync("marketplaces", "edit", cancellationToken);
        var canSeeCost = await permissions.HasPermissionAsync("sales", "view_cost", cancellationToken);
        var released = connectors.IsChannelReleased(account.Channel);
        var listing = await ListingDescriptionTarget.FindAsync(db, account.Id, draft.Id, cancellationToken);
        var profile = account.ReadPublishProfile();
        var profileStale = profile is null || PublishProfile.IsStale(account.PublishProfileReadAt, now);

        var blockers = new List<PublishBlockerDto>();
        if (!connectors.SupportsPublish(account.Channel))
        {
            blockers.Add(new("publish_not_supported", PublishSupport.NotSupportedMessage, null, null, "preview"));
        }

        if (!released)
        {
            blockers.Add(new("channel_not_released", "Canal não liberado nesta versão do sistema.", null, null, "preview"));
        }

        if (account.Status != ChannelAccountStatus.Connected)
        {
            blockers.Add(new("account_not_connected", "A conta precisa estar Conectada para publicar.", ListingDraftRules.Actions.OpenAccount, "Abrir a conta", "preview"));
        }

        if (profileStale)
        {
            blockers.Add(new("profile_stale", "Estamos lendo o formato de publicação da conta no canal. Confira de novo em alguns minutos.", null, null, "preview"));
        }

        if (draft.IsEditable && listing is not null)
        {
            blockers.Add(new("listing_exists", "Este anúncio já está no canal: as mudanças vão pela edição do anúncio.", null, null, "preview"));
        }

        if (draft.IsEditable && draft.HasGrade && !connectors.SupportsVariations(account.Channel))
        {
            blockers.Add(new(ListingDraftService.VariationsNotSupportedCode, ListingVariationRules.NotSupportedNote, null, null, "preview"));
        }

        if (draft.IsEditable)
        {
            blockers.AddRange(plan.Issues.Select(i => new PublishBlockerDto(i.Code, i.Message, i.Action, i.ActionLabel, ListingDraftRules.SectionOf(i.Field))));
        }

        var warnings = new List<string>();
        if (!account.PublishPriceEnabled)
        {
            warnings.Add("Depois de publicado, o preço não acompanha a tabela até você ligar Enviar preço.");
        }

        if (plan.MissingPictures.Count > 0)
        {
            warnings.Add("As fotos ainda vão subir para o canal: a publicação espera por elas.");
        }

        // Quanto sobra (P6-06): estimativa, nunca lançamento (R-12). Custo só com sales.view_cost.
        var price = plan.Price;
        decimal? cost = null;
        if (canSeeCost)
        {
            cost = (await pricing.ResultForItemAsync(draft.ItemId, cancellationToken))?.ReferenceCost;
        }

        var spec = plan.Specs;
        var request = price is { } p && p > 0m ? await FeeRequestAsync(account, draft, cancellationToken) : null;
        var read = request is null ? null
            : await db.ListingDraftChannelReads.AsNoTracking().FirstOrDefaultAsync(r => r.DraftId == draft.Id && r.Kind == ListingDraftReadKind.Fees, cancellationToken);
        var fees = read is not null && request is not null && read.InputKey == request.Key ? FeeReadData.Parse(read.Data) : null;
        var feesState = request is null ? "NotInformed" : fees is null ? "Loading" : fees.Supported ? "Estimated" : "NotInformed";
        var taxPercent = account.EstimatedTaxPercent;
        var names = (spec.ListingTypes ?? []).ToDictionary(t => t.Id, t => t.Name, StringComparer.Ordinal);
        var options1 = (request?.Types ?? Types(spec, draft)).Select(type =>
        {
            decimal? fee = fees is { Supported: true } ? fees.Fees.FirstOrDefault(f => f.ListingType == type)?.Fee : null;
            var state = feesState == "Estimated" && fee is null ? "NotInformed" : feesState;
            var tax = price is { } pr ? ListingPublishRules.Tax(pr, taxPercent) : null;
            var leftover = canSeeCost && price is { } pp ? ListingPublishRules.Leftover(pp, fee, cost, tax) : null;
            return new PublishOptionDto(type, names.GetValueOrDefault(type) ?? type, type == draft.ListingType, fee, state, tax, leftover,
                price is { } total ? ListingPublishRules.LeftoverPercent(leftover, total) : null);
        }).ToList();

        string? previewVersion = null;
        var ready = draft.Status == ListingDraftStatus.Ready && blockers.Count == 0 && plan.Publishable;
        if (ready)
        {
            previewVersion = ListingPublishRules.PreviewVersion(draft.Version, plan.Price!.Value, plan.Minimum!.Value, plan.Quantity, account.PublishProfileReadAt,
                plan.ContentFingerprint);
        }

        var matches = draft.Status == ListingDraftStatus.Checking
            ? ListingSpecReader.Parse<MatchReadItem>((await db.ListingDraftChannelReads.AsNoTracking()
                    .FirstOrDefaultAsync(r => r.DraftId == draft.Id && r.Kind == ListingDraftReadKind.Matches, cancellationToken))?.Data, 20)
                .Select(m => new PublishMatchDto(m.ExternalId, ListingText.SafeLink(m.Permalink, connectors.ChannelHostsOf(account.Channel)))).ToList()
            : [];
        // MKT-06e: o andamento da família ("3 de 5 publicadas") e as que faltam.
        string? progress = null;
        var canRetryMissing = false;
        if (draft.HasGrade && draft.PreviewShape == VariationShape.ListingPerVariation && !draft.IsEditable)
        {
            var draftId = draft.Id;
            var rows = await db.ListingDraftVariations.AsNoTracking().Where(v => v.DraftId == draftId && v.Selected && v.AttemptKey != null)
                .Select(v => v.Status).ToListAsync(cancellationToken);
            if (rows.Count > 0)
            {
                var done = rows.Count(s => s == DraftVariationStatus.Published);
                progress = ListingVariationRules.Progress(done, rows.Count);
                canRetryMissing = draft.Status == ListingDraftStatus.Published && done < rows.Count;
            }
        }

        var waiting = draft.Status is ListingDraftStatus.Publishing or ListingDraftStatus.Checking && (account.Status != ChannelAccountStatus.Connected || !released);
        var status = draft.IsEditable && draft.Status == ListingDraftStatus.Ready && plan.Issues.Count > 0 ? ListingDraftStatus.Draft : draft.Status;
        return new ListingPublishPreviewDto(
            draft.Id, account.Id, draft.Version, status.ToString(), waiting ? "Aguardando a conta" : ListingDraftTransitions.Label(status), waiting,
            connectors.NameOf(account.Channel), previewVersion, ready && canPublishAction, draft.Status == ListingDraftStatus.Failed && canPublishAction,
            draft.Status == ListingDraftStatus.Closed && canEdit, options.Value.RequireTwoFactor, blockers, warnings, draft.Title ?? draft.GroupName,
            profile?.ChannelAssignsTitle == true, spec.Category?.Path ?? spec.Category?.Name, draft.ListingType,
            draft.ListingType is { } lt ? names.GetValueOrDefault(lt) ?? lt : null, plan.Data.PictureIds.Count + plan.MissingPictures.Count, price,
            plan.Minimum is { } m ? PublishedPriceMath.MinimumShown(m) : null, plan.Quantity, plan.Available, canSeeCost, canSeeCost ? cost : null, taxPercent,
            taxPercent is null ? "Missing" : "Estimated", feesState, options1, feesState == "Loading" || profileStale, draft.PublishNote, draft.ModerationReason,
            draft.ModerationRemedy, draft.ModerationSection, ListingText.SafeLink(listing?.Permalink, connectors.ChannelHostsOf(account.Channel)), matches,
            NextSteps(draft.Status, draft.HasGrade))
        {
            Progress = progress, CanRetryMissing = canRetryMissing && canPublishAction,
        };
    }

    private static List<string> Types(DraftSpecState spec, ListingDraft draft)
    {
        var types = (spec.ListingTypes ?? []).Select(t => t.Id).ToList();
        if (draft.ListingType is { } current && !types.Contains(current, StringComparer.Ordinal))
        {
            types.Insert(0, current);
        }

        return types.Where(ChannelValues.IsExternalId).Distinct(StringComparer.Ordinal).Take(ListingPublishRules.MaxListingTypes).ToList();
    }

    private static List<string> NextSteps(ListingDraftStatus status, bool grade) => status switch
    {
        ListingDraftStatus.Published or ListingDraftStatus.UnderReview => [grade ? "Ver as variações no canal" : "Ver no canal", "Publicar outro produto"],
        ListingDraftStatus.Rejected => ["Corrigir"],
        ListingDraftStatus.Failed => ["Tentar de novo"],
        ListingDraftStatus.Closed => ["Criar outra ficha a partir desta"],
        ListingDraftStatus.Ready => ["Publicar"],
        _ => [],
    };
}

/// <summary>
/// Publicar a ficha (MKT-06d): a prévia (com <c>marketplaces.view</c>, sem gravar), pedir as leituras da prévia ao canal (tarifas e perfil, só pela fila),
/// "Publicar no {canal}" e "Tentar de novo" (com <c>marketplaces.publish</c> e, se ligado, o 2FA) e "Criar outra ficha a partir desta" (com
/// <c>marketplaces.edit</c>). A conta e a ficha vêm do id da URL, no banco do tenant: de outra conta ou empresa, 404 igual ao de inexistente (CA 13). Nada aqui
/// chama o canal.
/// </summary>
public sealed class ListingPublishService(
    IMarketplacesDb db, ListingPublishPreviewReader previews, ListingDraftIssueCalculator issues, ISyncQueue queue, ConnectorResolver connectors, ICurrentUser currentUser,
    IStepUpTwoFactor stepUp, IOptions<ListingPublishOptions> options, ListingPublishPlanner planner, ListingPublishCaps caps, TimeProvider clock)
{
    public const string NothingMissingCode = "nothing_missing";

    public const string PreviewStaleCode = "preview_stale";
    public const string PublishBlockedCode = "publish_blocked";
    public const string TwoFactorRequiredCode = "two_factor_required";
    public const string TwoFactorInvalidCode = "two_factor_invalid";
    public const string SentMessage = "Anúncio enviado ao canal";

    public async Task<Result<ListingPublishPreviewDto>> PreviewAsync(Guid accountId, Guid draftId, CancellationToken cancellationToken = default)
    {
        var found = await FindAsync(accountId, draftId, tracked: false, cancellationToken);
        return found.IsFailure ? found.Error! : await previews.BuildAsync(found.Value.Account, found.Value.Draft, cancellationToken);
    }

    /// <summary>
    /// Pede ao canal, pela fila, o que a prévia ainda não tem: as tarifas para o preço e a categoria de agora e o perfil de publicação vencido. Só pedidos de
    /// leitura; a ficha não é gravada.
    /// </summary>
    public async Task<Result> RefreshAsync(Guid accountId, Guid draftId, CancellationToken cancellationToken = default)
    {
        var found = await FindAsync(accountId, draftId, tracked: false, cancellationToken);
        if (found.IsFailure)
        {
            return found.Error!;
        }

        var (account, draft) = found.Value;
        if (account.Status != ChannelAccountStatus.Connected || !connectors.SupportsPublish(account.Channel) || !connectors.IsChannelReleased(account.Channel))
        {
            return Result.Success();
        }

        if (PublishProfile.IsStale(account.PublishProfileReadAt, clock.GetUtcNow()))
        {
            await queue.EnqueueAsync(new SyncEnqueueRequest(account.Id, ListingDraftSyncKinds.Profile, ListingDraftSyncKinds.ProfileKey, SyncRequestOrigin.System), cancellationToken);
        }

        if (await previews.FeeRequestAsync(account, draft, cancellationToken) is { } request)
        {
            var read = await db.ListingDraftChannelReads.AsNoTracking()
                .FirstOrDefaultAsync(r => r.DraftId == draft.Id && r.Kind == ListingDraftReadKind.Fees, cancellationToken);
            if (read?.InputKey != request.Key)
            {
                await queue.EnqueueAsync(new SyncEnqueueRequest(account.Id, ListingPublishSyncKinds.Fees, draft.Id.ToString(), SyncRequestOrigin.Manual), cancellationToken);
            }
        }

        return Result.Success();
    }

    /// <summary>
    /// "Publicar no {canal}" (CA 3 e 4): confere a prévia de novo (mudou: 409 <c>preview_stale</c>), passa a ficha a "Publicando" com a chave da tentativa e a prévia
    /// vista, e põe o <c>listing.publish</c> na fila. Quem chama o canal é a fila.
    /// </summary>
    public async Task<Result<ListingPublishPreviewDto>> PublishAsync(Guid accountId, Guid draftId, PublishListingDraftInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var found = await FindAsync(accountId, draftId, tracked: true, cancellationToken);
        if (found.IsFailure)
        {
            return found.Error!;
        }

        var (account, draft) = found.Value;
        if (await TwoFactorAsync(input.Code, cancellationToken) is { } denied)
        {
            return denied;
        }

        var preview = await previews.BuildAsync(account, draft, cancellationToken);
        if (preview.Blockers.Count > 0)
        {
            return Error.Conflict(PublishBlockedCode, preview.Blockers[0].Message);
        }

        if (draft.Status != ListingDraftStatus.Ready)
        {
            return Error.Conflict(ListingDraft.InvalidTransitionCode, "Só a ficha Pronta para publicar é publicada.");
        }

        if (draft.Version != input.Version || preview.PreviewVersion is null || !string.Equals(preview.PreviewVersion, input.PreviewVersion, StringComparison.Ordinal))
        {
            return Error.Conflict(PreviewStaleCode, "A prévia mudou: confira de novo.");
        }

        var now = clock.GetUtcNow();
        // MKT-06g (P6-07): o teto do dia e o limite de lote somam as publicações das últimas 24 h da conta, também uma a uma (fatiar não contorna).
        // Revisão M2: a ficha de grade no formato um anúncio por variação pesa as variações marcadas.
        var tracked = await db.ChannelAccounts.FirstAsync(a => a.Id == account.Id, cancellationToken);
        if (await caps.CheckSingleAsync(tracked, draft.Id, null, await WeightAsync(account, draft, cancellationToken), now, cancellationToken) is { } capped)
        {
            return capped;
        }

        var started = await StartAsync(account, draft, preview, now, cancellationToken);
        if (started.IsFailure)
        {
            return started.Error!;
        }

        tracked.MarkPublishing(now);
        try
        {
            return await EnqueueAsync(account, draft, input.Version, cancellationToken);
        }
        catch (DbUpdateException ex) when (DbErrors.IsUniqueViolation(ex, ListingDraftVariation.DraftProductIndex))
        {
            // Revisão 3: duplo clique em Publicar: as linhas das variações já foram gravadas pelo outro pedido.
            db.ChangeTracker.Clear();
            return Changed();
        }
    }

    /// <summary>
    /// Passa a ficha Pronta a "Publicando" com a prévia confirmada (sem gravar): na ficha de grade, cada variação marcada entra na tentativa com chave própria
    /// (MKT-06e). Usado por "Publicar no {canal}" e pelo lote (MKT-06g), que gravam e põem na fila na mesma transação.
    /// </summary>
    internal async Task<Result> StartAsync(ChannelAccount account, ListingDraft draft, ListingPublishPreviewDto preview, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var draftId = draft.Id;
        VariationShape? shape = null;
        if (draft.HasGrade)
        {
            // MKT-06e: cada variação marcada entra na tentativa com chave própria e a prévia dela (preço e quantidade); o formato é o do perfil da prévia.
            var plan = await planner.PlanAsync(account, draft, cancellationToken);
            // Revisão B4: o plano relido aqui é o mesmo da prévia confirmada; mudou entre as duas leituras, a prévia é refeita.
            if (!plan.Publishable || !string.Equals(ListingPublishRules.PreviewVersion(draft.Version, plan.Price!.Value, plan.Minimum!.Value, plan.Quantity,
                    account.PublishProfileReadAt, plan.ContentFingerprint), preview.PreviewVersion, StringComparison.Ordinal))
            {
                return Error.Conflict(PreviewStaleCode, "A prévia mudou: confira de novo.");
            }

            shape = plan.Shape;
            var rows = await db.ListingDraftVariations.Where(v => v.DraftId == draftId).ToDictionaryAsync(v => v.ProductId, cancellationToken);
            foreach (var item in plan.Variants)
            {
                var productId = item.View.Variant.Product.ProductId;
                if (!rows.TryGetValue(productId, out var row))
                {
                    row = ListingDraftVariation.Create(draftId, productId, true, now);
                    db.ListingDraftVariations.Add(row);
                }

                // Revisão A1: a variação já enviada ao canal (conferindo ou publicada) nunca recomeça.
                if (!row.StartAttempt(Guid.CreateVersion7(), item.View.Price!.Value, item.View.Quantity, now))
                {
                    return Error.Conflict(ListingDraftService.VariationsSentCode, ListingVariationRules.SentNote);
                }
            }
        }

        return draft.StartPublish(Guid.CreateVersion7(), preview.PreviewVersion!, preview.Price!.Value, preview.Quantity, currentUser.UserId, now, shape);
    }

    /// <summary>"Tentar de novo" (CA 8): nova chave e procura antes de criar; nunca sai sozinha.</summary>
    public async Task<Result<ListingPublishPreviewDto>> RetryAsync(Guid accountId, Guid draftId, uint version, string? code, CancellationToken cancellationToken = default)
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

        if (await TwoFactorAsync(code, cancellationToken) is { } denied)
        {
            return denied;
        }

        if (account.Status != ChannelAccountStatus.Connected || !connectors.SupportsPublish(account.Channel))
        {
            return Error.Conflict(PublishBlockedCode, "A conta precisa estar Conectada para publicar.");
        }

        // B5: as mesmas travas do "Publicar": canal liberado nesta versão e perfil de publicação lido há pouco (vencido, pede a leitura e avisa).
        if (!connectors.IsChannelReleased(account.Channel))
        {
            return Error.Conflict(PublishBlockedCode, "Canal não liberado nesta versão do sistema.");
        }

        if (account.ReadPublishProfile() is null || PublishProfile.IsStale(account.PublishProfileReadAt, clock.GetUtcNow()))
        {
            await queue.EnqueueAsync(new SyncEnqueueRequest(account.Id, ListingDraftSyncKinds.Profile, ListingDraftSyncKinds.ProfileKey, SyncRequestOrigin.System), cancellationToken);
            return Error.Conflict(PublishBlockedCode, "Estamos lendo o formato de publicação da conta no canal. Tente de novo em alguns minutos.");
        }

        // MKT-06g: "Tentar de novo" também conta no teto do dia e no limite de lote da janela de 24 h.
        // Revisão M2: na família, pesa as variações que voltam à fila.
        var retry = await RetryableAsync(draft, cancellationToken);
        var tracked = await db.ChannelAccounts.FirstAsync(a => a.Id == account.Id, cancellationToken);
        if (await caps.CheckSingleAsync(tracked, draft.Id, null, ListingBatchRules.Weight(draft.HasGrade, draft.PreviewShape, retry.Count), clock.GetUtcNow(), cancellationToken)
            is { } capped)
        {
            return capped;
        }

        var retried = draft.RetryPublish(Guid.CreateVersion7(), currentUser.UserId, clock.GetUtcNow());
        if (retried.IsFailure)
        {
            return retried.Error!;
        }

        tracked.MarkPublishing(clock.GetUtcNow());
        RetryVariations(retry);
        return await EnqueueAsync(account, draft, version, cancellationToken);
    }

    /// <summary>
    /// "Tentar de novo só as que faltam" (MKT-06e CA 8): na família publicada em parte, só as variações que não foram publicadas voltam à fila, com chave nova e
    /// procura antes de criar; nada publicado é repetido. Com <c>marketplaces.publish</c> (e o 2FA, se ligado).
    /// </summary>
    public async Task<Result<ListingPublishPreviewDto>> RetryMissingAsync(Guid accountId, Guid draftId, uint version, string? code, CancellationToken cancellationToken = default)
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

        if (await TwoFactorAsync(code, cancellationToken) is { } denied)
        {
            return denied;
        }

        if (account.Status != ChannelAccountStatus.Connected || !connectors.SupportsPublish(account.Channel) || !connectors.IsChannelReleased(account.Channel))
        {
            return Error.Conflict(PublishBlockedCode, "A conta precisa estar Conectada, com o canal liberado, para publicar.");
        }

        var retry = await RetryableAsync(draft, cancellationToken);
        if (retry.Count == 0)
        {
            return Error.Conflict(NothingMissingCode, "Todas as variações marcadas já estão publicadas.");
        }

        // Revisão M3: como o "Tentar de novo", passa pelo teto do dia e pelo limite de lote (com o peso das variações que voltam; as publicadas continuam na conta
        // pela tentativa delas) e marca a conta (xmin): dois pedidos ao mesmo tempo, o segundo recebe 409 e nada fica gravado.
        var now = clock.GetUtcNow();
        var tracked = await db.ChannelAccounts.FirstAsync(a => a.Id == account.Id, cancellationToken);
        if (await caps.CheckSingleAsync(tracked, null, retry.Select(r => r.Id).ToList(), retry.Count, now, cancellationToken) is { } capped)
        {
            return capped;
        }

        var moved = draft.RetryMissing(currentUser.UserId, now);
        if (moved.IsFailure)
        {
            return moved.Error!;
        }

        tracked.MarkPublishing(now);
        RetryVariations(retry);
        try
        {
            return await EnqueueAsync(account, draft, version, cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            db.ChangeTracker.Clear();
            return Changed();
        }
    }

    /// <summary>Quantos anúncios a ficha cria ao publicar (revisão M2): a de grade no formato um anúncio por variação, as variações marcadas; as outras, 1.</summary>
    internal async Task<int> WeightAsync(ChannelAccount account, ListingDraft draft, CancellationToken cancellationToken)
    {
        if (!draft.HasGrade)
        {
            return 1;
        }

        var plan = await planner.PlanAsync(account, draft, cancellationToken);
        return ListingBatchRules.Weight(true, plan.Shape, plan.Variants.Count);
    }

    /// <summary>As variações da tentativa que não foram publicadas (as que "Tentar de novo" põe de volta na fila), lidas para gravar.</summary>
    private async Task<List<ListingDraftVariation>> RetryableAsync(ListingDraft draft, CancellationToken cancellationToken)
    {
        if (!draft.HasGrade)
        {
            return [];
        }

        var draftId = draft.Id;
        return await db.ListingDraftVariations
            .Where(v => v.DraftId == draftId && v.Selected && v.AttemptKey != null && v.Status != DraftVariationStatus.Published).ToListAsync(cancellationToken);
    }

    /// <summary>As variações voltam com chave nova e procura antes de criar (R-05).</summary>
    private void RetryVariations(IEnumerable<ListingDraftVariation> rows)
    {
        var now = clock.GetUtcNow();
        foreach (var row in rows)
        {
            row.Retry(Guid.CreateVersion7(), now);
        }
    }

    /// <summary>"Criar outra ficha a partir desta" (CA 12): da ficha encerrada nasce uma nova em Rascunho, com tudo copiado (ficha técnica e fotos), sem nada do canal.</summary>
    public async Task<Result<ListingDraftCopyDto>> CopyAsync(Guid accountId, Guid draftId, CancellationToken cancellationToken = default)
    {
        var found = await FindAsync(accountId, draftId, tracked: false, cancellationToken);
        if (found.IsFailure)
        {
            return found.Error!;
        }

        var (_, source) = found.Value;
        if (source.Status != ListingDraftStatus.Closed)
        {
            return Error.Conflict(ListingDraft.InvalidTransitionCode, "Só a ficha encerrada vira outra ficha.");
        }

        var type = source.ListingType;
        var productId = source.ProductId;
        if (await db.ListingDrafts.AsNoTracking().Where(d => d.AccountId == accountId && d.ProductId == productId && d.ListingType == type && !d.IsDeleted
                && d.Status != ListingDraftStatus.Closed).Select(d => (Guid?)d.Id).FirstOrDefaultAsync(cancellationToken) is { } open)
        {
            return Error.Conflict(ListingDraftService.DraftExistsCode, "Já existe uma ficha deste produto com este tipo de anúncio nesta conta.") with
            {
                Data = new Dictionary<string, object?> { ["draftId"] = open },
            };
        }

        var now = clock.GetUtcNow();
        var copy = source.CopyAsNew(currentUser.UserId, now);
        db.ListingDrafts.Add(copy);
        foreach (var value in await db.ListingDraftAttributes.AsNoTracking().Where(a => a.DraftId == draftId).ToListAsync(cancellationToken))
        {
            db.ListingDraftAttributes.Add(ListingDraftSpecValue.Create(copy.Id, value.AttributeId, value.ValueId, value.Value, value.Unit, value.Origin, now));
        }

        foreach (var picture in await db.ListingDraftPictures.AsNoTracking().Where(p => p.DraftId == draftId).OrderBy(p => p.Position).ToListAsync(cancellationToken))
        {
            db.ListingDraftPictures.Add(ListingDraftPicture.Create(copy.Id, picture.AttachmentId, picture.Sha256, picture.Position, now));
        }

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException e) when (e.InnerException?.Message.Contains(ListingDraft.OpenIndex, StringComparison.Ordinal) == true)
        {
            return Error.Conflict(ListingDraftService.DraftExistsCode, "Já existe uma ficha deste produto com este tipo de anúncio nesta conta.");
        }

        await issues.RecalculateAsync([copy], cancellationToken);
        return new ListingDraftCopyDto(copy.Id);
    }

    private async Task<Result<ListingPublishPreviewDto>> EnqueueAsync(ChannelAccount account, ListingDraft draft, uint version, CancellationToken cancellationToken)
    {
        db.Entry(draft).Property(d => d.Version).OriginalValue = version;
        await db.SaveChangesAsync(cancellationToken);
        var queued = await queue.EnqueueAsync(new SyncEnqueueRequest(account.Id, ListingPublishSyncKinds.Publish, draft.Id.ToString(), SyncRequestOrigin.Manual),
            cancellationToken);
        if (queued.IsFailure)
        {
            // Nada saiu: a ficha volta com o motivo.
            draft.StopPublish("A publicação não entrou na fila do canal. Tente de novo em alguns minutos.", clock.GetUtcNow());
            await db.SaveChangesAsync(cancellationToken);
            await issues.RecalculateAsync([draft], cancellationToken);
            return queued.Error!;
        }

        return await previews.BuildAsync(account, draft, cancellationToken);
    }

    /// <summary>2FA no ato, só quando ligado (<see cref="ListingPublishOptions.RequireTwoFactor"/>, pendente de confirmação do PO). O lote (MKT-06g) usa o mesmo.</summary>
    internal async Task<Error?> TwoFactorAsync(string? code, CancellationToken cancellationToken)
    {
        if (!options.Value.RequireTwoFactor)
        {
            return null;
        }

        if (currentUser.UserId is not { } me || !await stepUp.IsEnrolledAsync(me, cancellationToken))
        {
            return Error.Forbidden(TwoFactorRequiredCode, "Para publicar, ative a verificação em duas etapas.") with
            {
                Data = new Dictionary<string, object?> { ["enrolled"] = false },
            };
        }

        if (string.IsNullOrWhiteSpace(code))
        {
            return Error.Forbidden(TwoFactorRequiredCode, "Confirme com o código do autenticador.") with { Data = new Dictionary<string, object?> { ["enrolled"] = true } };
        }

        return await stepUp.VerifyAsync(me, code, cancellationToken) ? null : Error.Forbidden(TwoFactorInvalidCode, "Código inválido ou já usado. Peça um novo.");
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

    private static Error Changed() => Error.Conflict(BemAqui.BuildingBlocks.Web.ConcurrencyExceptionHandler.Code, "A ficha mudou desde que você abriu. Recarregue.");
}

/// <summary>
/// Acompanha a revisão do canal (MKT-06d CA 11): a releitura de um anúncio publicado pelo sistema (aviso do canal) leva a ficha junto: aprovado vira "Publicado";
/// em revisão ou encerrado pede a leitura da revisão. A conferência diária relê as fichas "Em revisão no canal" há mais de 24 h (aviso perdido) e fecha as
/// conferências esquecidas. Nunca chama o canal; sem mudança, nada é gravado.
/// </summary>
public sealed class ListingPublishTracker(IMarketplacesDb db, ISyncQueue queue, TimeProvider clock)
{
    public const int MaxPerRun = 500;

    public async Task OnListingReadAsync(Guid accountId, string externalId, CancellationToken cancellationToken = default)
    {
        var listing = await db.Listings.AsNoTracking()
            .FirstOrDefaultAsync(l => l.AccountId == accountId && l.ExternalId == externalId
                && (l.Origin == ListingOrigin.PublishedBySystem || l.Origin == ListingOrigin.Adopted) && l.DraftId != null, cancellationToken);
        if (listing?.DraftId is not { } draftId)
        {
            return;
        }

        var draft = await db.ListingDrafts.FirstOrDefaultAsync(d => d.Id == draftId && d.AccountId == accountId && !d.IsDeleted
            && (d.Status == ListingDraftStatus.UnderReview || d.Status == ListingDraftStatus.Published || d.Status == ListingDraftStatus.Rejected), cancellationToken);
        if (draft is null)
        {
            return;
        }

        if (listing.Status is ListingStatus.Active or ListingStatus.Paused && listing.RemovedAt is null)
        {
            if (draft.Status != ListingDraftStatus.Published && draft.MarkModeration(approved: true, clock.GetUtcNow()) is { IsSuccess: true, Value: true })
            {
                await db.SaveChangesAsync(cancellationToken);
            }

            return;
        }

        await queue.EnqueueAsync(new SyncEnqueueRequest(accountId, ListingPublishSyncKinds.Moderation, draft.Id.ToString(), SyncRequestOrigin.System), cancellationToken);
    }

    /// <summary>
    /// A conferência diária (CA 11): revisão parada há mais de 24 h, conferência sem resposta há mais de 2 h e "Publicando" parado há mais de 2 h (M1: conta que
    /// desconectou com o pedido na fila, pedido perdido) voltam à fila. Rodízio (B3): começa pelas que estão há mais tempo sem conferir e carimba a conferência,
    /// para que as fichas além do teto da rodada entrem nas próximas.
    /// </summary>
    public async Task DailyAsync(CancellationToken cancellationToken = default)
    {
        var now = clock.GetUtcNow();
        var reviewBefore = now - TimeSpan.FromHours(24);
        var checkBefore = now - TimeSpan.FromHours(2);
        var stuckBefore = now - ListingPublishRules.StuckPublishing;
        var followBefore = now - TimeSpan.FromHours(12);
        var drafts = await db.ListingDrafts.AsNoTracking()
            .Where(d => !d.IsDeleted && (d.FollowUpAt == null || d.FollowUpAt < followBefore)
                && ((d.Status == ListingDraftStatus.UnderReview && d.UpdatedAt < reviewBefore) || (d.Status == ListingDraftStatus.Checking && d.UpdatedAt < checkBefore)
                    || (d.Status == ListingDraftStatus.Publishing && (d.PublishAttemptAt ?? d.UpdatedAt) < stuckBefore)))
            .OrderBy(d => d.FollowUpAt ?? d.UpdatedAt).Take(MaxPerRun).Select(d => new { d.Id, d.AccountId, d.Status }).ToListAsync(cancellationToken);
        foreach (var draft in drafts)
        {
            var request = draft.Status switch
            {
                ListingDraftStatus.UnderReview => new SyncEnqueueRequest(draft.AccountId, ListingPublishSyncKinds.Moderation, draft.Id.ToString(), SyncRequestOrigin.System),
                ListingDraftStatus.Publishing => new SyncEnqueueRequest(draft.AccountId, ListingPublishSyncKinds.Publish, draft.Id.ToString(), SyncRequestOrigin.System),
                _ => new SyncEnqueueRequest(draft.AccountId, ListingPublishSyncKinds.Check, draft.Id.ToString(), SyncRequestOrigin.System,
                    new Dictionary<string, string> { [ListingPublishSyncKinds.RoundPayloadKey] = ListingPublishRules.CheckOffsets.Count.ToString(CultureInfo.InvariantCulture) }),
            };
            await queue.EnqueueAsync(request, cancellationToken);
        }

        if (drafts.Count == 0)
        {
            return;
        }

        // O carimbo é só do rodízio: ficha que mudou no meio (a fila andou) fica para a próxima rodada, sem derrubar a conferência.
        var ids = drafts.Select(d => d.Id).ToArray();
        foreach (var draft in await db.ListingDrafts.Where(d => ids.Contains(d.Id)).ToListAsync(cancellationToken))
        {
            draft.FollowedUp(now);
        }

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            db.ChangeTracker.Clear();
        }
    }
}
