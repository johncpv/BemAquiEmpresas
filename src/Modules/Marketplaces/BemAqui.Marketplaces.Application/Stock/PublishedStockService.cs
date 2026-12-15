using System.Globalization;
using System.Text.Json;
using BemAqui.BuildingBlocks.Authorization;
using BemAqui.BuildingBlocks.Identity;
using BemAqui.BuildingBlocks.Persistence.Auditing;
using BemAqui.Inventory.Contracts;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Application.Links;
using BemAqui.Marketplaces.Domain;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace BemAqui.Marketplaces.Application.Stock;

/// <summary>
/// Estoque publicado (MKT-00g1): calcula o alvo de cada anúncio vinculado, monta a prévia agrupada, liga e desliga "Enviar estoque", grava a reserva de segurança e
/// as exceções por produto. <b>Nenhuma chamada sai para o canal daqui</b>: o alvo fica gravado em <c>published_states</c> e a mudança vira conferência na fila (MKT-00g2).
/// O disponível é lido na hora pelos contratos do Estoque e do Catálogo (<see cref="PublishedStockCalculator"/>); o mesmo disponível vale para todas as contas do
/// mesmo local (não há quota por canal). A conta vem do id da URL, no banco do tenant: de outra empresa ou inexistente, 404; o anúncio, o vínculo e o produto só valem
/// na conta da rota (IDOR).
/// </summary>
public sealed class PublishedStockService(
    IMarketplacesDb db, ConnectorResolver connectors, PublishedStockCalculator calculator, LinkCatalog catalog, ILocations locations, ICurrentUser currentUser,
    IPermissionChecker permissions, TimeProvider clock, IOptions<PublishedStockOptions> options, StockSignals signals,
    IAuditWriter audit, PublishedStateStore store)
{
    public const string PreviewStaleCode = "preview_stale";
    public const string PreviewStaleMessage = "O estoque mudou desde a prévia. Confira de novo.";
    public const string PreviewRequiredCode = "preview_required";
    public const string ZeroDecisionHold = "Hold";
    public const string ZeroDecisionZero = "Zero";

    /// <summary>Motivos de "não entra" (CA 7 e 12), com o texto da tela.</summary>
    public static class Reasons
    {
        public const string Unlinked = "Sem vínculo";
        public const string LinkIssue = "Vínculo com pendência";
        public const string ChannelFulfillment = "Enviado pelo canal (Full)";
        public const string Disabled = "Fora do envio de estoque";
        public const string NoLocation = "Sem local de estoque";
        public const string Unread = "Quantidade no canal não lida";
    }

    private PublishedStockOptions Options => options.Value;

    // ---------------------------------------------------------------- leitura

    /// <summary>A prévia agrupada (CA 12, 14, 17 e 19), com a página do grupo pedido.</summary>
    public async Task<Result<StockPreviewDto>> PreviewAsync(Guid accountId, StockPreviewQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var account = await db.ChannelAccounts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == accountId, cancellationToken);
        if (account is null)
        {
            return AccountNotFound();
        }

        // A prévia sem mudança simulada serve a quem vê e a quem aprova (revisão, achado 6); simular uma mudança exige marketplaces.edit.
        if (query.Change is not null && !await permissions.HasPermissionAsync("marketplaces", "edit", cancellationToken))
        {
            return Error.Forbidden(Error.Codes.Forbidden, "Simular uma mudança no estoque publicado exige a permissão de editar.");
        }

        var scenario = await ScenarioAsync(account, query.Change, cancellationToken);
        if (scenario.IsFailure)
        {
            return scenario.Error!;
        }

        var built = await BuildAsync(account, scenario.Value, cancellationToken);
        var changed = query.Change is null ? 0 : await ChangedAsync(account, built, cancellationToken);

        var group = StockPreviewGroups.All.Contains(query.Group ?? string.Empty) ? query.Group! : FirstGroup(built);
        var size = Math.Clamp(query.PageSize <= 0 ? 50 : query.PageSize, 1, Options.MaxPageSize);
        var page = Math.Max(1, query.Page);
        var inGroup = built.Entries.Where(e => e.Group == group).OrderBy(e => e.Title, StringComparer.CurrentCulture).ThenBy(e => e.Key, StringComparer.Ordinal).ToList();
        var items = inGroup.Skip((page - 1) * size).Take(size).Select(e => new StockPreviewLineDto(
            e.ListingId, e.VariationId, e.Link?.Id, e.ExternalId, e.Title, e.Variation, e.Figures?.ProductCode, e.Figures?.ProductName, e.Figures?.IsKit == true,
            e.ChannelQuantity, StockPreviewGroups.IsReadable(e.ChannelQuantity), e.Target, e.ExcludedReason)).ToList();
        var toSend = built.Entries.Count(e => e.ExcludedReason is null);
        var needsApproval = !await permissions.HasPermissionAsync("marketplaces", "approve", cancellationToken) && await OverBatchAsync(account, SendingLinks(built, []), changed, cancellationToken);
        // A escolha de quem pediu a aprovação só aparece enquanto o grupo "vão a zero" for o mesmo que ele viu (achado 3).
        var requested = account.IsStockApprovalPending && account.StockApprovalZeroKey == ZeroKey(account, built) ? account.StockApprovalZeroDecision : null;
        return new StockPreviewDto(
            built.Token, built.ReadAt, StockPreviewGroups.All.Select(k => new StockPreviewGroupDto(k, GroupLabel(k), built.Entries.Count(e => e.Group == k))).ToList(),
            group, items, page, size, inGroup.Count, toSend, account.PublishBatchLimit, needsApproval, changed, requested);
    }

    /// <summary>O bloco "O que o canal enxerga" de um anúncio (CA 20): uma linha para o anúncio, ou uma por variação.</summary>
    public async Task<Result<IReadOnlyList<PublishedStockLineDto>>> ListingAsync(Guid accountId, Guid listingId, CancellationToken cancellationToken = default)
    {
        var account = await db.ChannelAccounts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == accountId, cancellationToken);
        var listing = account is null ? null : await db.Listings.AsNoTracking().Include(l => l.Variations)
            .FirstOrDefaultAsync(l => l.Id == listingId && l.AccountId == accountId, cancellationToken);
        if (account is null || listing is null)
        {
            return Error.NotFound(Error.Codes.NotFound, "Anúncio não encontrado.");
        }

        var lines = await LinesAsync(account, [listing], cancellationToken);
        return lines.Values.OrderBy(l => l.Variation ?? string.Empty, StringComparer.CurrentCulture).ToList();
    }

    /// <summary>As linhas de estoque publicado dos anúncios de uma página (a coluna "Estoque" da lista). Chave: (anúncio, variação).</summary>
    public async Task<IReadOnlyDictionary<(Guid ListingId, Guid? VariationId), PublishedStockLineDto>> LinesAsync(
        ChannelAccount account, IReadOnlyCollection<Listing> listings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(account);
        var scenario = (await ScenarioAsync(account, null, cancellationToken)).Value;
        var built = await BuildAsync(account, scenario, cancellationToken, listings);
        var exercised = IsExercised(account);
        // Sem inventory.view, só o alvo: o físico, o reservado, o disponível e o componente que limita o kit ficam de fora (achado 7).
        var seesStock = await permissions.HasPermissionAsync("inventory", "view", cancellationToken);
        // MKT-00g2: com a chave ligada, a situação vem do envio (Em dia, Retido, Erro, recusa do canal) e o publicado é o último aceito pelo canal.
        var linkIds = built.Entries.Where(e => e.Link is not null).Select(e => e.Link!.Id).ToList();
        var sent = await db.PublishedStates.AsNoTracking().Where(x => linkIds.Contains(x.LinkId)).ToDictionaryAsync(x => x.LinkId, cancellationToken);
        return built.Entries.ToDictionary(e => (e.ListingId, e.VariationId), e =>
        {
            var row = e.Link is null ? null : sent.GetValueOrDefault(e.Link.Id);
            var state = e.Link is null || e.ExcludedReason == Reasons.LinkIssue ? "Unlinked"
                : e.ExcludedReason is not null ? "Off"
                : account.IsStockApprovalPending ? "AwaitingApproval"
                : !account.PublishStockEnabled ? "WouldPublish"
                : row?.StockStatus switch
                {
                    PublishedStockStatus.InSync => "InSync",
                    PublishedStockStatus.Held => "Held",
                    PublishedStockStatus.Failed => "Failed",
                    PublishedStockStatus.RejectedByChannel => "Rejected",
                    _ => "Pending",
                };
            var message = state is "Pending" or "Failed" or "Rejected" ? row?.StockMessage : null;
            var f = seesStock || e.Figures is null ? e.Figures : e.Figures with { OnHand = null, Reserved = null, LimitingCode = null, LimitingName = null, LimitingAvailable = null };
            return new PublishedStockLineDto(
                e.ListingId, e.VariationId, e.Variation, e.Link?.Id, e.Link?.Version, e.Link?.ProductId, f?.ProductCode, f?.ProductName, f?.IsKit == true,
                f?.OnHand, f?.Reserved, seesStock ? f?.Available : null, e.Safety, e.Link?.UnitsPerSale ?? 1, e.Target, e.ChannelQuantity, StockPreviewGroups.IsReadable(e.ChannelQuantity),
                state, message ?? (e.Link?.PublishStock == false && e.Link.PublishStockOffReason is { } off ? off : e.ExcludedReason), f?.LimitingCode, f?.LimitingName, f?.LimitingAvailable,
                e.Link?.PublishStock ?? true, exercised, row?.StockPublished, row?.StockPublishedAt, row?.StockFixedAt, row?.StockFixedFrom, row?.StockFixedTo,
                state == "Held" ? StockCauses.Label(row?.StockHeldCause) : null, state == "Rejected" ? row?.StockRejectCode : null);
        });
    }

    /// <summary>
    /// O alvo de cada vínculo confirmado, calculado <b>agora</b> pelos contratos do Estoque e do Catálogo (MKT-00g2: o envio nunca confia no alvo gravado). Com
    /// <paramref name="only"/>, só os anúncios dados (carregados com as variações); sem, todos os anúncios ativos da conta.
    /// </summary>
    public async Task<IReadOnlyList<StockTargetLine>> TargetsAsync(ChannelAccount account, IReadOnlyCollection<Listing>? only, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(account);
        var listings = only?.ToList() ?? await db.Listings.AsNoTracking().Where(l => l.AccountId == account.Id && l.RemovedAt == null).Include(l => l.Variations).AsSplitQuery()
            .ToListAsync(cancellationToken);
        var built = await BuildAsync(account, (await ScenarioAsync(account, null, cancellationToken)).Value, cancellationToken, listings);
        var byId = listings.ToDictionary(l => l.Id);
        return built.Entries.Where(e => e.Link is not null).Select(e =>
        {
            var listing = byId[e.ListingId];
            var variation = e.VariationId is { } v ? listing.Variations.FirstOrDefault(x => x.Id == v)?.ExternalId : null;
            return new StockTargetLine(e.Link!.Id, e.ListingId, e.VariationId, e.ExternalId, variation, e.Target, e.ExcludedReason, e.ChannelQuantity, listing.RawHash,
                e.Link.ProductId, e.Title, e.Variation, ListingConnectorDataKeys.IsStockByOrigin(listing.ConnectorData));
        }).ToList();
    }

    /// <summary>As exceções de reserva por produto da conta.</summary>
    public async Task<Result<IReadOnlyList<SafetyOverrideDto>>> OverridesAsync(Guid accountId, CancellationToken cancellationToken = default)
    {
        if (!await db.ChannelAccounts.AsNoTracking().AnyAsync(a => a.Id == accountId, cancellationToken))
        {
            return AccountNotFound();
        }

        var rows = await db.SafetyStockOverrides.AsNoTracking().Where(o => o.AccountId == accountId).ToListAsync(cancellationToken);
        var products = await catalog.FindAsync(rows.Select(r => r.ProductId).ToList(), cancellationToken);
        return rows.Select(r => products.TryGetValue(r.ProductId, out var p)
                ? new SafetyOverrideDto(r.ProductId, p.Code, p.Name, r.Units)
                : new SafetyOverrideDto(r.ProductId, "—", "Produto excluído", r.Units))
            .OrderBy(o => o.ProductCode, StringComparer.Ordinal).ToList();
    }

    // ---------------------------------------------------------------- chaves

    /// <summary>
    /// "Enviar estoque" (CA 9 a 16). Ligar: "Importar pedidos" ligada (409 <c>orders_import_required</c>), local escolhido, prévia vista e ainda igual (409
    /// <c>preview_stale</c>), escolha para os que vão a zero, resposta sobre o outro sistema ("Não sei" exige "Entendi"). Acima do limite de lote sem
    /// <c>marketplaces.approve</c>, a chave fica "Aguardando aprovação". Desligar não pede prévia. A conta é auditada (antes, depois e quem).
    /// </summary>
    public async Task<Result> SetPublishStockAsync(Guid accountId, PublishStockInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (currentUser.UserId is not { } me)
        {
            return Error.Forbidden(Error.Codes.Forbidden, "Entre no sistema para mudar o envio de estoque.");
        }

        var loaded = await LoadForChangeAsync(accountId, input.Version, cancellationToken);
        if (loaded.IsFailure)
        {
            return loaded.Error!;
        }

        var account = loaded.Value;
        var now = clock.GetUtcNow();
        if (!input.Enabled)
        {
            if (!account.TurnOffPublishStock())
            {
                return Result.Success();
            }

            db.Entry(account).Property(a => a.Version).OriginalValue = input.Version;
            await RecordAsync(account, await BuildAsync(account, (await ScenarioAsync(account, null, cancellationToken)).Value, cancellationToken), now, cancellationToken);
            await db.SaveChangesAsync(cancellationToken);
            await signals.AccountChangedAsync(account.Id, StockCauses.Sweep, cancellationToken: cancellationToken);
            return Result.Success();
        }

        if (account.PublishStockEnabled)
        {
            return Result.Success();
        }

        if (account.CanTurnOnPublishStock() is { } refused)
        {
            return refused;
        }

        var fields = new Dictionary<string, string[]>();
        if (!OtherSystemAnswers.IsKnown(input.OtherSystem))
        {
            fields["otherSystem"] = ["Responda se outro sistema atualiza o estoque desta conta."];
        }
        else if (input.OtherSystem == OtherSystemAnswers.Unknown && !input.Understood)
        {
            fields["understood"] = ["Marque \"Entendi\" para seguir: dois sistemas mudando o mesmo número brigam entre si."];
        }

        var built = await BuildAsync(account, (await ScenarioAsync(account, null, cancellationToken)).Value, cancellationToken);
        if (string.IsNullOrEmpty(input.PreviewId))
        {
            return Error.Conflict(PreviewRequiredCode, "Confira a prévia antes de ligar \"Enviar estoque\".");
        }

        if (!string.Equals(input.PreviewId, built.Token, StringComparison.Ordinal))
        {
            return Error.Conflict(PreviewStaleCode, PreviewStaleMessage);
        }

        var toZero = built.Entries.Where(e => e.Group == StockPreviewGroups.ToZero && e.ExcludedReason is null).ToList();
        if (toZero.Count > 0 && input.ZeroDecision is not (ZeroDecisionZero or ZeroDecisionHold))
        {
            fields["zeroDecision"] = [$"Escolha o que fazer com os {toZero.Count} anúncios que vão a zero."];
        }

        if (fields.Count > 0)
        {
            return Error.Validation(Error.Codes.Validation, "Confira as respostas antes de ligar.", fields);
        }

        var holding = toZero.Count > 0 && input.ZeroDecision == ZeroDecisionHold;
        var sending = SendingLinks(built, holding ? toZero : []);
        var approve = !await CanApproveAsync(cancellationToken) && await OverBatchAsync(account, sending, 0, cancellationToken);
        if (approve)
        {
            // Acima do lote, sem marketplaces.approve: a escolha fica guardada para o aprovador e o "Deixar fora" só vale quando a chave ligar (achados 3 e 9).
            var requested = account.RequestPublishStockApproval(me, now, input.OtherSystem, toZero.Count > 0 ? input.ZeroDecision : null, ZeroKey(account, built));
            if (requested.IsFailure)
            {
                return requested.Error!;
            }
        }
        else
        {
            if (holding)
            {
                await HoldAsync(toZero, cancellationToken);
            }

            var changed = account.TurnOnPublishStock(me, now, input.OtherSystem);
            if (changed.IsFailure)
            {
                return changed.Error!;
            }
        }

        db.Entry(account).Property(a => a.Version).OriginalValue = input.Version;
        await db.SaveChangesAsync(cancellationToken);
        await RecordAsync(account, await BuildAsync(account, (await ScenarioAsync(account, null, cancellationToken)).Value, cancellationToken), now, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        await AfterTurnOnAsync(account, PreviewChanges(built, holding ? toZero : []), cancellationToken);
        return Result.Success();
    }

    /// <summary>
    /// Aprovar o "Aguardando aprovação" (CA 16): quem tem <c>marketplaces.approve</c> (na rota) liga a chave, depois de ver a mesma prévia (sem ela, 409
    /// <c>preview_required</c>) e de escolher, ele mesmo, o que fazer com os que vão a zero; o "Deixar fora" só é aplicado aqui, quando a chave liga de fato.
    /// </summary>
    public async Task<Result> ApprovePublishStockAsync(Guid accountId, ApprovePublishStockInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (currentUser.UserId is not { } me)
        {
            return Error.Forbidden(Error.Codes.Forbidden, "Entre no sistema para aprovar o envio de estoque.");
        }

        var loaded = await LoadForChangeAsync(accountId, input.Version, cancellationToken);
        if (loaded.IsFailure)
        {
            return loaded.Error!;
        }

        var account = loaded.Value;
        if (!account.IsStockApprovalPending)
        {
            return Error.Conflict("nothing_to_approve", "Não há envio de estoque aguardando aprovação nesta conta.");
        }

        if (string.IsNullOrEmpty(input.PreviewId))
        {
            return Error.Conflict(PreviewRequiredCode, "Confira a prévia antes de aprovar o envio de estoque.");
        }

        var built = await BuildAsync(account, (await ScenarioAsync(account, null, cancellationToken)).Value, cancellationToken);
        if (!string.Equals(input.PreviewId, built.Token, StringComparison.Ordinal))
        {
            return Error.Conflict(PreviewStaleCode, PreviewStaleMessage);
        }

        var toZero = ToZero(built);
        if (toZero.Count > 0 && input.ZeroDecision is not (ZeroDecisionZero or ZeroDecisionHold))
        {
            return ZeroDecisionRequired(toZero.Count);
        }

        var holdingZero = toZero.Count > 0 && input.ZeroDecision == ZeroDecisionHold;
        if (holdingZero)
        {
            await HoldAsync(toZero, cancellationToken);
        }

        var now = clock.GetUtcNow();
        var changed = account.TurnOnPublishStock(me, now, account.OtherSystemUpdatesStock);
        if (changed.IsFailure)
        {
            return changed.Error!;
        }

        db.Entry(account).Property(a => a.Version).OriginalValue = input.Version;
        await db.SaveChangesAsync(cancellationToken);
        await RecordAsync(account, await BuildAsync(account, (await ScenarioAsync(account, null, cancellationToken)).Value, cancellationToken), now, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        await AfterTurnOnAsync(account, PreviewChanges(built, holdingZero ? toZero : []), cancellationToken);
        return Result.Success();
    }

    /// <summary>
    /// Chave ligada (MKT-00g2 CA 14 e 16): a conferência completa vem antes de qualquer envio por evento; a prévia confirmada por quem tem <c>marketplaces.approve</c>
    /// conta como aprovação <b>só dos vínculos que ela mostrou mudando</b> (<paramref name="previewed"/>, revisão A1). Com a conta em "Aguardando aprovação", nada é
    /// enfileirado nem aprovado.
    /// </summary>
    private async Task AfterTurnOnAsync(ChannelAccount account, IReadOnlyDictionary<Guid, decimal?> previewed, CancellationToken cancellationToken)
    {
        if (account.PublishStockEnabled && await CanApproveAsync(cancellationToken))
        {
            await PreApproveAsync(account, previewed, StockCauses.Sweep, cancellationToken);
        }

        await signals.AccountChangedAsync(account.Id, StockCauses.Sweep, fullSweep: account.PublishStockEnabled, cancellationToken);
    }

    /// <summary>
    /// Mudança gravada (parâmetro, exceção, vínculo): com a chave ligada, a conferência leva a mudança ao canal, pelo disjuntor de lote. Só o "Aplicar e reenviar"
    /// (prévia vista) traz <paramref name="previewed"/>: os vínculos que a prévia mudou ficam aprovados por quem tem <c>marketplaces.approve</c> (revisão A1).
    /// </summary>
    private async Task AfterChangeAsync(ChannelAccount account, string cause, IReadOnlyDictionary<Guid, decimal?>? previewed, CancellationToken cancellationToken)
    {
        if (previewed is { Count: > 0 } && account.PublishStockEnabled && await CanApproveAsync(cancellationToken))
        {
            await PreApproveAsync(account, previewed, cause, cancellationToken);
        }

        await signals.AccountChangedAsync(account.Id, cause, cancellationToken: cancellationToken);
    }

    /// <summary>
    /// A prévia confirmada por quem tem <c>marketplaces.approve</c> conta como aprovação (CA 16), <b>só</b> dos vínculos que ela mostrou mudando (revisão A1) e só dos
    /// que estão "Aguardando envio" ou "Em dia": retido, erro e recusa do canal nunca são aprovados por aqui (cada um tem a sua tela). A aprovação vale até o alvo
    /// gravado agora (revisão M1); cada vínculo aprovado ganha a linha "Aprovado" no histórico e o evento de auditoria.
    /// </summary>
    private async Task PreApproveAsync(ChannelAccount account, IReadOnlyDictionary<Guid, decimal?> previewed, string cause, CancellationToken cancellationToken)
    {
        if (currentUser.UserId is not { } me || previewed.Count == 0)
        {
            return;
        }

        var now = clock.GetUtcNow();
        var ids = previewed.Keys.ToList();
        var links = db.ListingLinks.Where(k => k.AccountId == account.Id && ids.Contains(k.Id)).Select(k => k.Id);
        var states = await db.PublishedStates.Where(x => links.Contains(x.LinkId)
                && (x.StockStatus == PublishedStockStatus.Pending || x.StockStatus == PublishedStockStatus.InSync)
                && x.StockTarget != null && (x.StockPublished == null || x.StockTarget != x.StockPublished)).ToListAsync(cancellationToken);
        foreach (var state in states)
        {
            // Revisão A1 da MKT-00h: a aprovação vale até o alvo que a prévia mostrou, não o gravado agora.
            var seen = previewed[state.LinkId];
            state.Approve(me, now, seen);
            db.StockSendLogs.Add(StockSendLog.Of(account.Id, state.LinkId, now, StockSendOutcomes.Approved, cause, state.StockPublished, seen, me));
            await audit.RecordEventAsync(StockSendService.AuditEntity, state.LinkId.ToString(), "PreviewApproved", new Dictionary<string, object?>
            {
                ["accountId"] = account.Id, ["linkId"] = state.LinkId, ["published"] = state.StockPublished, ["target"] = seen, ["cause"] = cause,
            }, cancellationToken);
        }

        await db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>Os vínculos que a prévia confirmada mostra mudando no canal (fora os que ficam iguais e os deixados fora).</summary>
    private static Dictionary<Guid, decimal?> PreviewChanges(Built built, IReadOnlyCollection<Entry> held)
    {
        var sending = SendingLinks(built, held).ToHashSet();
        return built.Entries.Where(e => e.Group != StockPreviewGroups.Same && e.Link is not null && sending.Contains(e.Link.Id)).GroupBy(e => e.Link!.Id)
            .ToDictionary(g => g.Key, g => g.First().Target);
    }

    // ---------------------------------------------------------------- parâmetros

    /// <summary>
    /// Local de estoque e reserva de segurança (CA 3 e 17): reserva só em unidades (422 para fracionário ou negativo); local ativo da empresa (422). Com "Enviar
    /// estoque" ligada, a mudança só grava com a prévia vista ("Aplicar e reenviar") e segue a regra de ligar: escolha para os que vão a zero e, acima do lote sem
    /// <c>marketplaces.approve</c>, a conta cai em "Aguardando aprovação" (achado 2).
    /// </summary>
    public async Task<Result> UpdateParametersAsync(Guid accountId, StockParametersInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var loaded = await LoadForChangeAsync(accountId, input.Version, cancellationToken);
        if (loaded.IsFailure)
        {
            return loaded.Error!;
        }

        var account = loaded.Value;
        var change = new StockScenarioInput(input.StockLocationId, input.SafetyStockUnits, null, null, false);
        var scenario = await ScenarioAsync(account, change, cancellationToken);
        if (scenario.IsFailure)
        {
            return scenario.Error!;
        }

        var affects = account.StockLocationId != input.StockLocationId || account.SafetyStockUnits != input.SafetyStockUnits;
        Reapply? reapply = null;
        if (affects && Keyed(account))
        {
            var checkedPreview = await ReapplyAsync(account, scenario.Value, input.PreviewId, input.ZeroDecision, cancellationToken);
            if (checkedPreview.IsFailure)
            {
                return checkedPreview.Error!;
            }

            reapply = checkedPreview.Value;
        }

        var result = account.SetStockParameters(input.StockLocationId, input.SafetyStockUnits);
        if (result.IsFailure)
        {
            return result.Error!;
        }

        if (reapply is not null && await ApplyReapplyAsync(account, reapply, cancellationToken) is { } refused)
        {
            return refused;
        }

        db.Entry(account).Property(a => a.Version).OriginalValue = input.Version;
        await db.SaveChangesAsync(cancellationToken);
        await RecordAsync(account, await BuildAsync(account, (await ScenarioAsync(account, null, cancellationToken)).Value, cancellationToken), clock.GetUtcNow(), cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        if (affects)
        {
            await AfterChangeAsync(account, StockCauses.Parameters, reapply?.Changed, cancellationToken);
        }

        return Result.Success();
    }

    /// <summary>Grava a exceção de reserva de um produto (CA 3). O produto precisa existir na empresa (404 igual ao inexistente).</summary>
    public Task<Result> SetOverrideAsync(Guid accountId, Guid productId, SafetyOverrideInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        return ChangeOverrideAsync(accountId, productId, input.Units, false, input.PreviewId, input.ZeroDecision, cancellationToken);
    }

    /// <summary>Tira a exceção de reserva de um produto: volta a valer a da conta.</summary>
    public Task<Result> RemoveOverrideAsync(Guid accountId, Guid productId, string? previewId, string? zeroDecision = null, CancellationToken cancellationToken = default) =>
        ChangeOverrideAsync(accountId, productId, null, true, previewId, zeroDecision, cancellationToken);

    /// <summary>
    /// "Enviar estoque deste anúncio" ou tirar o anúncio do envio (a volta do "Deixar fora por enquanto"). O vínculo só vale na conta da rota; conta desconectada
    /// recusa. Com a chave ligada ou aguardando aprovação, religar exige a prévia daquele vínculo (<c>linkId</c> na prévia) e, se ele vai a zero, a escolha
    /// "Zerar"; os vínculos que passam a receber estoque contam no lote da janela de 24 h, e acima do limite, sem <c>marketplaces.approve</c>, a conta cai em
    /// "Aguardando aprovação" (achado 1: não dá para contornar a aprovação religando aos poucos).
    /// </summary>
    public async Task<Result> SetLinkPublishStockAsync(Guid accountId, Guid linkId, LinkPublishStockInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (currentUser.UserId is not { } me)
        {
            return Error.Forbidden(Error.Codes.Forbidden, "Entre no sistema para mudar o envio de estoque.");
        }

        var account = await db.ChannelAccounts.FirstOrDefaultAsync(a => a.Id == accountId, cancellationToken);
        var link = account is null ? null : await db.ListingLinks.FirstOrDefaultAsync(k => k.Id == linkId && k.AccountId == accountId && k.Status == ListingLinkStatus.Confirmed, cancellationToken);
        if (account is null || link is null)
        {
            return Error.NotFound(Error.Codes.NotFound, "Vínculo não encontrado.");
        }

        if (!connectors.IsChannelReleased(account.Channel))
        {
            return Error.Forbidden(Error.Codes.ModuleNotReleased, BemAqui.BuildingBlocks.Web.ModuleEndpoints.NotReleasedMessage);
        }

        if (account.Status == ChannelAccountStatus.Disconnected)
        {
            return Error.Conflict("invalid_status_transition", "Conta desconectada não envia estoque. Situação atual: Disconnected.");
        }

        if (link.Version != input.Version)
        {
            return Error.Conflict(BemAqui.BuildingBlocks.Web.ConcurrencyExceptionHandler.Code, "O vínculo mudou desde que você abriu. Recarregue.");
        }

        if (link.PublishStock == input.Enabled)
        {
            return Result.Success();
        }

        var now = clock.GetUtcNow();
        if (input.Enabled && Keyed(account))
        {
            if (string.IsNullOrEmpty(input.PreviewId))
            {
                return Error.Conflict(PreviewRequiredCode, "Com \"Enviar estoque\" ligada, confira a prévia deste anúncio antes de pô-lo de volta no envio.");
            }

            var scenario = (await ScenarioAsync(account, new StockScenarioInput(null, null, null, null, false, link.Id), cancellationToken)).Value;
            var built = await BuildAsync(account, scenario, cancellationToken);
            if (!string.Equals(input.PreviewId, built.Token, StringComparison.Ordinal))
            {
                return Error.Conflict(PreviewStaleCode, PreviewStaleMessage);
            }

            if (built.Entries.Any(e => e.Link?.Id == link.Id && e.Group == StockPreviewGroups.ToZero && e.ExcludedReason is null) && input.ZeroDecision != ZeroDecisionZero)
            {
                return Error.Validation(Error.Codes.Validation, "Este anúncio vai a zero no canal: confirme \"Zerar\" para pô-lo de volta no envio.",
                    new Dictionary<string, string[]> { ["zeroDecision"] = ["Este anúncio vai a zero no canal: confirme \"Zerar\"."] });
            }

            if (account.PublishStockEnabled && !await CanApproveAsync(cancellationToken) && await OverBatchAsync(account, SendingLinks(built, []), 0, cancellationToken))
            {
                var requested = account.RequestPublishStockApproval(me, now, account.OtherSystemUpdatesStock, null, ZeroKey(account, built));
                if (requested.IsFailure)
                {
                    return requested.Error!;
                }
            }
        }

        link.SetPublishStock(input.Enabled, input.Enabled ? null : "Tirado do envio de estoque à mão.");
        db.Entry(link).Property(k => k.Version).OriginalValue = input.Version;
        await db.SaveChangesAsync(cancellationToken);
        await RecordAsync(account, await BuildAsync(account, (await ScenarioAsync(account, null, cancellationToken)).Value, cancellationToken), now, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        await AfterChangeAsync(account, StockCauses.Links, null, cancellationToken);
        return Result.Success();
    }

    /// <summary>
    /// Produto desativado ou excluído (CA 7, consumidor de <c>ProductChanged</c>): cada vínculo confirmado com ele tem o alvo levado a zero (a pendência do vínculo é
    /// aberta pelo <see cref="ProductLinkConsumer"/>). Com a chave ligada fica <c>Pending</c>; desligada, <c>Skipped</c> por chave desligada. Nada sai para o canal.
    /// </summary>
    public Task ZeroForInactiveProductAsync(IReadOnlyCollection<ListingLink> links, CancellationToken cancellationToken = default) =>
        RecomputeAsync(() => ZeroCoreAsync(links, cancellationToken));

    private async Task ZeroCoreAsync(IReadOnlyCollection<ListingLink> links, CancellationToken cancellationToken)
    {
        var confirmed = links.Where(k => k.IsConfirmed && !k.IsDeleted).ToList();
        if (confirmed.Count == 0)
        {
            return;
        }

        var accountIds = confirmed.Select(k => k.AccountId).Distinct().ToList();
        var accounts = await db.ChannelAccounts.AsNoTracking().Where(a => accountIds.Contains(a.Id)).ToDictionaryAsync(a => a.Id, cancellationToken);
        var listingIds = confirmed.Select(k => k.ListingId).Distinct().ToList();
        var channelFulfilled = (await db.Listings.AsNoTracking().Where(l => listingIds.Contains(l.Id) && l.Fulfillment == ListingFulfillment.Channel).Select(l => l.Id)
            .ToListAsync(cancellationToken)).ToHashSet();
        var ids = confirmed.Where(k => accounts.ContainsKey(k.AccountId)).Select(k => k.Id).ToList();
        var states = await store.EnsureAsync(ids, cancellationToken);
        var now = clock.GetUtcNow();
        foreach (var link in confirmed)
        {
            if (!accounts.TryGetValue(link.AccountId, out var account))
            {
                continue;
            }

            var state = states[link.Id];

            if (channelFulfilled.Contains(link.ListingId))
            {
                state.SetStock(null, PublishedStockStatus.Skipped, PublishedStockSkipReason.ChannelFulfillment, now);
            }
            else if (!link.PublishStock)
            {
                state.SetStock(null, PublishedStockStatus.Skipped, PublishedStockSkipReason.Disabled, now);
            }
            else if (account.PublishStockEnabled)
            {
                state.SetStock(0m, PublishedStockStatus.Pending, null, now);
            }
            else
            {
                state.SetStock(0m, PublishedStockStatus.Skipped, PublishedStockSkipReason.KeyOff, now);
            }
        }

        await db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>
    /// Desvincular ou anúncio removido (revisão, achado 5): o estado do vínculo vira <c>Skipped</c> por "Sem vínculo", com alvo nulo, para nenhum envio usar um alvo
    /// velho. Grava direto no banco (sem rastrear o estado: o vínculo pode estar sendo removido no mesmo contexto); chame depois de salvar o vínculo.
    /// </summary>
    public static async Task ForgetLinksAsync(IMarketplacesDb db, IReadOnlyCollection<Guid> linkIds, DateTimeOffset at, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(linkIds);
        if (linkIds.Count == 0)
        {
            return;
        }

        await db.PublishedStates.Where(s => linkIds.Contains(s.LinkId)).ExecuteUpdateAsync(u => u
            .SetProperty(s => s.StockTarget, (decimal?)null)
            .SetProperty(s => s.StockStatus, PublishedStockStatus.Skipped)
            .SetProperty(s => s.StockSkipReason, PublishedStockSkipReason.Unlinked)
            .SetProperty(s => s.StockCalculatedAt, at), cancellationToken);
    }

    /// <summary>Produto reativado (revisão, achado 5): recalcula as contas dos vínculos, para o alvo não ficar em zero.</summary>
    public async Task RecalculateForLinksAsync(IReadOnlyCollection<ListingLink> links, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(links);
        foreach (var accountId in links.Where(k => k.IsConfirmed && !k.IsDeleted).Select(k => k.AccountId).Distinct().ToList())
        {
            await RecordAccountAsync(accountId, cancellationToken);
        }
    }

    /// <summary>Regrava o alvo e a situação de todos os vínculos da conta (ex.: "Importar pedidos" desligada levou junto "Enviar estoque", CA 10).</summary>
    public Task RecordAccountAsync(Guid accountId, CancellationToken cancellationToken = default) =>
        RecomputeAsync(() => RecordAccountCoreAsync(accountId, cancellationToken));

    /// <summary>
    /// Recálculo em segundo plano (avisos do Catálogo, mudança da conta): o alvo é dado de máquina, recalculado do saldo do momento. Outra escrita na mesma linha de
    /// <c>published_states</c> ao mesmo tempo (token <c>xmin</c>, revisão B3) não é sobrescrita: o recálculo relê e refaz, até três vezes.
    /// </summary>
    private async Task RecomputeAsync(Func<Task> work)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await work();
                return;
            }
            catch (DbUpdateException ex) when (attempt < 3
                && (ex is DbUpdateConcurrencyException || BemAqui.BuildingBlocks.Persistence.DbErrors.IsUniqueViolation(ex, PublishedState.LinkIndex)))
            {
                foreach (var entry in db.ChangeTracker.Entries<PublishedState>().ToList())
                {
                    entry.State = EntityState.Detached;
                }
            }
        }
    }

    private async Task RecordAccountCoreAsync(Guid accountId, CancellationToken cancellationToken)
    {
        var account = await db.ChannelAccounts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == accountId, cancellationToken);
        if (account is null)
        {
            return;
        }

        await RecordAsync(account, await BuildAsync(account, (await ScenarioAsync(account, null, cancellationToken)).Value, cancellationToken), clock.GetUtcNow(), cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
    }

    // ---------------------------------------------------------------- miolo

    private sealed record Scenario(Guid? LocationId, decimal Safety, IReadOnlyDictionary<Guid, decimal> Overrides, string Key, Guid? EnabledLink = null);

    private sealed record Entry(
        string Key, Guid ListingId, Guid? VariationId, string ExternalId, string Title, string? Variation, ListingLink? Link, decimal? ChannelQuantity, string Group,
        string? ExcludedReason, decimal? Target, StockFigures? Figures, decimal Safety);

    private sealed record Built(IReadOnlyList<Entry> Entries, string Token, DateTimeOffset? ReadAt);

    private async Task<Result> ChangeOverrideAsync(
        Guid accountId, Guid productId, decimal? units, bool remove, string? previewId, string? zeroDecision, CancellationToken cancellationToken)
    {
        var account = await db.ChannelAccounts.FirstOrDefaultAsync(a => a.Id == accountId, cancellationToken);
        if (account is null)
        {
            return AccountNotFound();
        }

        if (!connectors.IsChannelReleased(account.Channel))
        {
            return Error.Forbidden(Error.Codes.ModuleNotReleased, BemAqui.BuildingBlocks.Web.ModuleEndpoints.NotReleasedMessage);
        }

        if (account.Status == ChannelAccountStatus.Disconnected)
        {
            return Error.Conflict("invalid_status_transition", "Conta desconectada não tem parâmetros para editar. Situação atual: Disconnected.");
        }

        if (!remove && !PublishedStockMath.IsValidSafety(units ?? -1m))
        {
            return Error.Validation(Error.Codes.Validation, PublishedStockMath.SafetyMessage, new Dictionary<string, string[]> { ["units"] = [PublishedStockMath.SafetyMessage] });
        }

        if (!(await catalog.FindAsync([productId], cancellationToken)).ContainsKey(productId))
        {
            return Error.NotFound(Error.Codes.NotFound, "Produto não encontrado.");
        }

        var row = await db.SafetyStockOverrides.FirstOrDefaultAsync(o => o.AccountId == accountId && o.ProductId == productId, cancellationToken);
        if (remove && row is null)
        {
            return Result.Success();
        }

        Reapply? reapply = null;
        if (Keyed(account))
        {
            var scenario = await ScenarioAsync(account, new StockScenarioInput(null, null, productId, units, remove), cancellationToken);
            if (scenario.IsFailure)
            {
                return scenario.Error!;
            }

            var checkedPreview = await ReapplyAsync(account, scenario.Value, previewId, zeroDecision, cancellationToken);
            if (checkedPreview.IsFailure)
            {
                return checkedPreview.Error!;
            }

            reapply = checkedPreview.Value;
        }

        if (remove)
        {
            db.SafetyStockOverrides.Remove(row!);
        }
        else if (row is null)
        {
            db.SafetyStockOverrides.Add(SafetyStockOverride.Create(accountId, productId, units!.Value));
        }
        else
        {
            row.SetUnits(units!.Value);
        }

        if (reapply is not null && await ApplyReapplyAsync(account, reapply, cancellationToken) is { } refused)
        {
            return refused;
        }

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (BemAqui.BuildingBlocks.Persistence.DbErrors.IsUniqueViolation(ex, SafetyStockOverride.AccountProductIndex))
        {
            return Error.Conflict(BemAqui.BuildingBlocks.Web.ConcurrencyExceptionHandler.Code, "Outra pessoa mudou esta reserva agora. Recarregue.");
        }

        await RecordAsync(account, await BuildAsync(account, (await ScenarioAsync(account, null, cancellationToken)).Value, cancellationToken), clock.GetUtcNow(), cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        await AfterChangeAsync(account, StockCauses.Parameters, reapply?.Changed, cancellationToken);
        return Result.Success();
    }

    private static bool Keyed(ChannelAccount account) => account.PublishStockEnabled || account.IsStockApprovalPending;

    private bool IsExercised(ChannelAccount account) =>
        account.PublishStockEnabled && account.Status == ChannelAccountStatus.Connected && connectors.IsChannelReleased(account.Channel);

    private ValueTask<bool> CanApproveAsync(CancellationToken cancellationToken) => permissions.HasPermissionAsync("marketplaces", "approve", cancellationToken);

    /// <summary>"Aplicar e reenviar" conferido: a prévia do cenário novo, os que vão a zero, a escolha e se passa do lote.</summary>
    private sealed record Reapply(Built Built, IReadOnlyList<Entry> ToZero, string? ZeroDecision, bool OverBatch, IReadOnlyDictionary<Guid, decimal?>? Changed = null);

    /// <summary>
    /// Com a chave ligada (ou aguardando aprovação), a mudança só grava com a prévia vista e ainda igual (CA 17) e segue a regra de ligar (achado 2): com a chave
    /// ligada e algum anúncio indo a zero, a escolha <c>Zero</c> ou <c>Hold</c> é obrigatória; os anúncios que mudam acima do lote, sem
    /// <c>marketplaces.approve</c>, levam a conta a "Aguardando aprovação".
    /// </summary>
    private async Task<Result<Reapply>> ReapplyAsync(ChannelAccount account, Scenario scenario, string? previewId, string? zeroDecision, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(previewId))
        {
            return Error.Conflict(PreviewRequiredCode, "Com \"Enviar estoque\" ligada, confira a prévia e use \"Aplicar e reenviar\".");
        }

        var built = await BuildAsync(account, scenario, cancellationToken);
        if (!string.Equals(previewId, built.Token, StringComparison.Ordinal))
        {
            return Error.Conflict(PreviewStaleCode, PreviewStaleMessage);
        }

        var toZero = ToZero(built);
        if (!account.PublishStockEnabled)
        {
            // Aguardando aprovação: nada é enviado agora; quem aprovar escolhe o que fazer com os que vão a zero.
            return new Reapply(built, toZero, null, false);
        }

        if (toZero.Count > 0 && zeroDecision is not (ZeroDecisionZero or ZeroDecisionHold))
        {
            return ZeroDecisionRequired(toZero.Count);
        }

        var holding = toZero.Count > 0 && zeroDecision == ZeroDecisionHold;
        var changed = await ChangedEntriesAsync(account, built, cancellationToken);
        var over = !await CanApproveAsync(cancellationToken)
            && await OverBatchAsync(account, SendingLinks(built, holding ? toZero : []), changed.Count, cancellationToken);
        // Os que a prévia muda (alvo novo diferente do atual), fora os deixados fora: só eles contam como aprovados por "Aplicar e reenviar" (revisão A1).
        var sending = SendingLinks(built, holding ? toZero : []).ToHashSet();
        var changedLinks = changed.Where(e => e.Link is not null && sending.Contains(e.Link.Id)).GroupBy(e => e.Link!.Id).ToDictionary(g => g.Key, g => g.First().Target);
        return new Reapply(built, toZero, toZero.Count > 0 ? zeroDecision : null, over, changedLinks);
    }

    /// <summary>Aplica o "Aplicar e reenviar" conferido: acima do lote, a conta cai em aprovação com a escolha guardada; senão, o "Deixar fora" desliga os que zeram.</summary>
    private async Task<Error?> ApplyReapplyAsync(ChannelAccount account, Reapply reapply, CancellationToken cancellationToken)
    {
        if (reapply.OverBatch)
        {
            if (currentUser.UserId is not { } me)
            {
                return Error.Forbidden(Error.Codes.Forbidden, "Entre no sistema para mudar o envio de estoque.");
            }

            var requested = account.RequestPublishStockApproval(me, clock.GetUtcNow(), account.OtherSystemUpdatesStock, reapply.ZeroDecision, ZeroKey(account, reapply.Built));
            return requested.IsFailure ? requested.Error : null;
        }

        if (account.PublishStockEnabled && reapply.ZeroDecision == ZeroDecisionHold)
        {
            await HoldAsync(reapply.ToZero, cancellationToken);
        }

        return null;
    }

    /// <summary>Os que vão a zero e entram no envio (o "Não lido" nunca entra: fica fora até haver leitura válida, achado 4).</summary>
    private static List<Entry> ToZero(Built built) => built.Entries.Where(e => e.Group == StockPreviewGroups.ToZero && e.ExcludedReason is null).ToList();

    /// <summary>Impressão do grupo "vão a zero": guardada no pedido de aprovação para saber se o aprovador viu o mesmo grupo.</summary>
    private static string ZeroKey(ChannelAccount account, Built built) =>
        StockPreviewGroups.Token(account.Id, "zero", ToZero(built).Select(e => (e.Key, e.Group, e.Target, e.ChannelQuantity)));

    private static Error ZeroDecisionRequired(int count) => Error.Validation(Error.Codes.Validation, $"Escolha o que fazer com os {count} anúncios que vão a zero.",
        new Dictionary<string, string[]> { ["zeroDecision"] = [$"Escolha o que fazer com os {count} anúncios que vão a zero."] });

    /// <summary>"Deixar estes N fora por enquanto" (CA 13): o envio de estoque desses vínculos é desligado, com o motivo visível no anúncio (auditado no vínculo).</summary>
    private async Task HoldAsync(IReadOnlyCollection<Entry> toZero, CancellationToken cancellationToken)
    {
        var ids = toZero.Select(e => e.Link!.Id).ToList();
        foreach (var link in await db.ListingLinks.Where(k => ids.Contains(k.Id)).ToListAsync(cancellationToken))
        {
            link.SetPublishStock(false, ListingLink.HeldAtZeroReason);
        }
    }

    /// <summary>Os vínculos que recebem estoque no cenário montado, tirando os que serão deixados fora.</summary>
    private static List<Guid> SendingLinks(Built built, IReadOnlyCollection<Entry> held)
    {
        var heldIds = held.Select(e => e.Link!.Id).ToHashSet();
        return built.Entries.Where(e => e.ExcludedReason is null && e.Link is not null && !heldIds.Contains(e.Link.Id)).Select(e => e.Link!.Id).Distinct().ToList();
    }

    /// <summary>Quantos anúncios mudam de estoque publicado entre a configuração gravada e o cenário montado (CA 17).</summary>
    private async Task<int> ChangedAsync(ChannelAccount account, Built built, CancellationToken cancellationToken) =>
        (await ChangedEntriesAsync(account, built, cancellationToken)).Count;

    /// <summary>As entradas do cenário montado cujo alvo difere da configuração gravada (ou que passam a entrar no envio).</summary>
    private async Task<List<Entry>> ChangedEntriesAsync(ChannelAccount account, Built built, CancellationToken cancellationToken)
    {
        var current = await BuildAsync(account, (await ScenarioAsync(account, null, cancellationToken)).Value, cancellationToken);
        var before = current.Entries.Where(e => e.ExcludedReason is null).ToDictionary(e => e.Key, e => e.Target);
        return built.Entries.Where(e => e.ExcludedReason is null && (!before.TryGetValue(e.Key, out var t) || t != e.Target)).ToList();
    }

    /// <summary>
    /// O disjuntor de lote (S-4, revisão de segurança, achado 1): passa do limite quando os anúncios que mudam passam dele, ou quando os vínculos que
    /// <b>passam a receber estoque</b> somados aos que passaram nas últimas 24 h, na conta, passam dele. Assim, ligar em lotes menores ou tirar e religar vínculos
    /// não contorna a aprovação.
    /// </summary>
    private async Task<bool> OverBatchAsync(ChannelAccount account, IReadOnlyCollection<Guid> sending, int changed, CancellationToken cancellationToken)
    {
        if (changed > account.PublishBatchLimit)
        {
            return true;
        }

        var since = clock.GetUtcNow().AddHours(-24);
        var accountLinks = db.ListingLinks.Where(k => k.AccountId == account.Id).Select(k => k.Id);
        var rows = await db.PublishedStates.AsNoTracking()
            .Where(s => accountLinks.Contains(s.LinkId) && ((s.SendingSince != null && s.SendingSince >= since) || s.StockStatus != PublishedStockStatus.Skipped))
            .Select(s => new { s.LinkId, s.SendingSince, s.StockStatus }).ToListAsync(cancellationToken);
        var sendingNow = account.PublishStockEnabled
            ? rows.Where(r => r.StockStatus != PublishedStockStatus.Skipped).Select(r => r.LinkId).ToHashSet()
            : [];
        var newly = sending.Where(id => !sendingNow.Contains(id)).ToList();
        if (newly.Count == 0)
        {
            return false;
        }

        var window = rows.Where(r => r.SendingSince >= since).Select(r => r.LinkId).ToHashSet();
        window.UnionWith(newly);
        return window.Count > account.PublishBatchLimit;
    }

    /// <summary>A configuração gravada, ou com a mudança simulada aplicada. O local simulado precisa existir e estar ativo na empresa (422).</summary>
    private async Task<Result<Scenario>> ScenarioAsync(ChannelAccount account, StockScenarioInput? change, CancellationToken cancellationToken)
    {
        var overrides = await db.SafetyStockOverrides.AsNoTracking().Where(o => o.AccountId == account.Id).ToDictionaryAsync(o => o.ProductId, o => o.Units, cancellationToken);
        var location = account.StockLocationId;
        var safety = account.SafetyStockUnits;
        if (change is not null)
        {
            var fields = new Dictionary<string, string[]>();
            if (change.SafetyStockUnits is { } s)
            {
                if (PublishedStockMath.IsValidSafety(s))
                {
                    safety = s;
                }
                else
                {
                    fields["safetyStockUnits"] = [PublishedStockMath.SafetyMessage];
                }
            }

            if (change.StockLocationId is { } l && l != account.StockLocationId)
            {
                if ((await locations.FindAsync([l], cancellationToken)).FirstOrDefault(x => x.IsActive) is null)
                {
                    fields["stockLocationId"] = ["Escolha um local de estoque ativo."];
                }

                location = l;
            }

            if (change.OverrideProductId is { } product)
            {
                if (change.RemoveOverride)
                {
                    overrides.Remove(product);
                }
                else if (change.OverrideUnits is { } units && PublishedStockMath.IsValidSafety(units))
                {
                    overrides[product] = units;
                }
                else
                {
                    fields["units"] = [PublishedStockMath.SafetyMessage];
                }
            }

            if (fields.Count > 0)
            {
                return Error.Validation(Error.Codes.Validation, "Confira os parâmetros do estoque publicado.", fields);
            }
        }

        var enabled = change?.EnableLinkId;
        var key = string.Join(';', [
            location?.ToString("N") ?? "-", safety.ToString("0.####", CultureInfo.InvariantCulture),
            .. overrides.OrderBy(o => o.Key).Select(o => o.Key.ToString("N") + "=" + o.Value.ToString("0.####", CultureInfo.InvariantCulture)),
            "+" + (enabled?.ToString("N") ?? "-")]);
        return new Scenario(location, safety, overrides, key, enabled);
    }

    /// <summary>
    /// Monta uma linha por anúncio sem variações, ou por variação ativa, com o vínculo confirmado, o alvo e o grupo (CA 2 a 7, 12 e 19). O disponível é lido uma vez
    /// para todos os produtos (no local do cenário).
    /// </summary>
    private async Task<Built> BuildAsync(ChannelAccount account, Scenario scenario, CancellationToken cancellationToken, IReadOnlyCollection<Listing>? only = null)
    {
        List<Listing> listings;
        if (only is not null)
        {
            listings = only.ToList();
        }
        else
        {
            listings = await db.Listings.AsNoTracking().Where(l => l.AccountId == account.Id && l.RemovedAt == null).Include(l => l.Variations).AsSplitQuery()
                .ToListAsync(cancellationToken);
        }

        var listingIds = listings.Select(l => l.Id).ToList();
        var links = await db.ListingLinks.AsNoTracking()
            .Where(k => k.AccountId == account.Id && listingIds.Contains(k.ListingId) && k.Status == ListingLinkStatus.Confirmed).ToListAsync(cancellationToken);
        var linkIds = links.Select(k => k.Id).ToList();
        var issues = (await db.ListingLinkIssues.AsNoTracking().Where(i => linkIds.Contains(i.LinkId) && i.ResolvedAt == null).Select(i => new { i.LinkId, i.Kind })
            .ToListAsync(cancellationToken)).GroupBy(i => i.LinkId).ToDictionary(g => g.Key, g => g.Select(i => i.Kind).ToList());
        var linkOf = links.GroupBy(k => (k.ListingId, k.VariationId)).ToDictionary(g => g.Key, g => g.First());
        var figures = scenario.LocationId is { } location
            ? await calculator.FiguresAsync(links.Select(k => k.ProductId).Distinct().ToList(), location, cancellationToken)
            : new Dictionary<Guid, StockFigures>();

        var entries = new List<Entry>();
        foreach (var listing in listings)
        {
            if (listing.HasVariations)
            {
                foreach (var variation in listing.Variations.Where(v => v.RemovedAt == null))
                {
                    entries.Add(EntryFor(listing, variation.Id, VariationLabel(variation.Attributes, variation.ExternalId), linkOf.GetValueOrDefault((listing.Id, variation.Id)),
                        variation.ChannelQuantity, issues, figures, scenario));
                }
            }
            else
            {
                entries.Add(EntryFor(listing, null, null, linkOf.GetValueOrDefault((listing.Id, (Guid?)null)), listing.ChannelQuantity, issues, figures, scenario));
            }
        }

        var readAt = listings.Count == 0 ? (DateTimeOffset?)null : listings.Max(l => l.LastSeenAt);
        var token = StockPreviewGroups.Token(account.Id, scenario.Key + "|" + (readAt?.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture) ?? "-"),
            entries.Select(e => (e.Key, e.Group, e.Target, e.ChannelQuantity)));
        return new Built(entries, token, readAt);
    }

    private Entry EntryFor(
        Listing listing, Guid? variationId, string? variation, ListingLink? link, decimal? channelQuantity, Dictionary<Guid, List<string>> issues,
        IReadOnlyDictionary<Guid, StockFigures> figures, Scenario scenario)
    {
        var key = listing.Id.ToString("N") + ":" + (variationId?.ToString("N") ?? "-");
        StockFigures? figure = link is not null && figures.TryGetValue(link.ProductId, out var f) ? f : null;
        var safety = link is not null && scenario.Overrides.TryGetValue(link.ProductId, out var own) ? own : scenario.Safety;
        string? reason = null;
        if (link is null)
        {
            reason = Reasons.Unlinked;
        }
        else if (issues.TryGetValue(link.Id, out var kinds) && kinds.Any(k => k != ListingLinkIssueKinds.ProductInactive))
        {
            reason = Reasons.LinkIssue;
        }
        else if (listing.Fulfillment == ListingFulfillment.Channel)
        {
            reason = Reasons.ChannelFulfillment;
        }
        else if (!link.PublishStock && scenario.EnabledLink != link.Id)
        {
            reason = Reasons.Disabled;
        }
        else if (scenario.LocationId is null)
        {
            reason = Reasons.NoLocation;
        }

        decimal? target = null;
        if (link is not null && scenario.LocationId is not null)
        {
            // Produto desativado ou excluído leva o alvo a zero (CA 7).
            target = figure is { Active: true } ? PublishedStockMath.Target(figure.Available, safety, link.UnitsPerSale) : 0m;
        }

        var group = reason is not null ? StockPreviewGroups.Excluded : StockPreviewGroups.Classify(channelQuantity, target!.Value, Options.DropPercent);
        if (group == StockPreviewGroups.Unread)
        {
            // Leitura do canal inválida (CA 19, achado 4): fica fora do envio até haver leitura válida, com o motivo visível; nunca conta como "vão a zero".
            reason = Reasons.Unread;
        }

        return new Entry(key, listing.Id, variationId, listing.ExternalId, listing.Title, variation, link, channelQuantity, group, reason,
            target, figure, safety);
    }

    /// <summary>
    /// Grava o alvo e a situação de cada vínculo da conta em <c>published_states</c>: ligado, <c>Pending</c> (também com a conta pausada, com acesso vencido ou com o
    /// canal não liberado: a decisão fica guardada, CA 11); desligado ou aguardando aprovação, <c>Skipped</c> por chave desligada; fora do envio, <c>Skipped</c> com o
    /// motivo. Só ids e números.
    /// </summary>
    private async Task RecordAsync(ChannelAccount account, Built built, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var withLink = built.Entries.Where(e => e.Link is not null).ToList();
        var ids = withLink.Select(e => e.Link!.Id).ToList();
        var states = await store.EnsureAsync(ids, cancellationToken);
        foreach (var entry in withLink)
        {
            var state = states[entry.Link!.Id];

            var skip = entry.ExcludedReason switch
            {
                Reasons.ChannelFulfillment => PublishedStockSkipReason.ChannelFulfillment,
                Reasons.Disabled => PublishedStockSkipReason.Disabled,
                Reasons.LinkIssue => PublishedStockSkipReason.Unlinked,
                Reasons.NoLocation => PublishedStockSkipReason.KeyOff,
                Reasons.Unread => PublishedStockSkipReason.Unread,
                _ => account.PublishStockEnabled ? (PublishedStockSkipReason?)null : PublishedStockSkipReason.KeyOff,
            };
            var target = entry.ExcludedReason is null ? entry.Target : null;
            state.SetStock(target, skip is null ? PublishedStockStatus.Pending : PublishedStockStatus.Skipped, skip, now);
        }

        // Vínculos da conta que não estão mais na conta montada (desvinculados, anúncio removido): sem alvo, "Sem vínculo" (achado 5).
        var current = ids.ToHashSet();
        var accountLinks = db.ListingLinks.IgnoreQueryFilters().Where(k => k.AccountId == account.Id).Select(k => k.Id);
        foreach (var stale in await db.PublishedStates.Where(s => accountLinks.Contains(s.LinkId) && s.StockTarget != null).ToListAsync(cancellationToken))
        {
            if (!current.Contains(stale.LinkId))
            {
                stale.SetStock(null, PublishedStockStatus.Skipped, PublishedStockSkipReason.Unlinked, now);
            }
        }
    }

    private async Task<Result<ChannelAccount>> LoadForChangeAsync(Guid id, uint version, CancellationToken cancellationToken)
    {
        var account = await db.ChannelAccounts.FirstOrDefaultAsync(a => a.Id == id, cancellationToken);
        if (account is null)
        {
            return AccountNotFound();
        }

        if (!connectors.IsChannelReleased(account.Channel))
        {
            return Error.Forbidden(Error.Codes.ModuleNotReleased, BemAqui.BuildingBlocks.Web.ModuleEndpoints.NotReleasedMessage);
        }

        if (account.Version != version)
        {
            return Error.Conflict(BemAqui.BuildingBlocks.Web.ConcurrencyExceptionHandler.Code, "A conta mudou desde que você abriu. Recarregue.");
        }

        return account;
    }

    private static string FirstGroup(Built built) =>
        StockPreviewGroups.All.FirstOrDefault(k => built.Entries.Any(e => e.Group == k)) ?? StockPreviewGroups.ToZero;

    public static string GroupLabel(string key) => key switch
    {
        StockPreviewGroups.ToZero => "vão a zero",
        StockPreviewGroups.DropHalf => "caem mais da metade",
        StockPreviewGroups.Drop => "caem menos da metade",
        StockPreviewGroups.Rise => "sobem",
        StockPreviewGroups.Same => "ficam iguais",
        StockPreviewGroups.Unread => "Não lido",
        _ => "não entram",
    };

    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);

    private sealed record Attribute(string Name, string Value);

    internal static string VariationLabel(string json, string externalId)
    {
        try
        {
            var attributes = JsonSerializer.Deserialize<List<Attribute>>(json, WebJson) ?? [];
            return attributes.Count == 0 ? externalId : string.Join(" · ", attributes.Select(a => a.Value));
        }
        catch (JsonException)
        {
            return externalId;
        }
    }

    private static Error AccountNotFound() => Error.NotFound(Error.Codes.NotFound, "Conta do canal não encontrada.");
}
