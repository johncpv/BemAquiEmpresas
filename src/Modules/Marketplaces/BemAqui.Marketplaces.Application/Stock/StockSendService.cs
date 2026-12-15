using BemAqui.BuildingBlocks.Identity;
using BemAqui.BuildingBlocks.Persistence.Auditing;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Application.Queue;
using BemAqui.Marketplaces.Domain;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace BemAqui.Marketplaces.Application.Stock;

/// <summary>Um envio retido (CA 17): por anúncio, "No canal", "Seria publicado", a diferença e a causa. Só ids, textos do anúncio e números.</summary>
public sealed record HeldStockDto(
    Guid AccountId, string AccountName, Guid LinkId, Guid ListingId, Guid? VariationId, string ExternalId, string Title, string? Variation, decimal? ChannelQuantity,
    decimal? Target, decimal? Difference, string Cause, string CauseLabel, DateTimeOffset? HeldAt);

/// <summary>
/// Os retidos de uma conta e o total; <c>CanApprove</c> diz se quem lê pode "Aprovar" e "Descartar" (os demais veem "Aguarda aprovação de quem administra").
/// <c>LatestHeldAt</c> é a retenção mais recente da lista: vai de volta no "Aprovar todos" como corte (revisão B6).
/// </summary>
public sealed record HeldStockPageDto(IReadOnlyList<HeldStockDto> Items, int Total, bool CanApprove, DateTimeOffset? LatestHeldAt);

/// <summary>
/// "Aprovar" ou "Descartar" retidos (CA 17): os vínculos escolhidos, ou <c>All</c> para todos os da conta. Com <c>All</c>, <c>HeldUntil</c> é obrigatório: a
/// retenção mais recente que a pessoa viu; se apareceu retenção depois dela, 409 <c>held_changed</c> (revisão B6).
/// </summary>
/// <summary>Um retido como a pessoa o viu na lista (revisão A1 da MKT-00h): o vínculo e o alvo mostrado. Se o alvo mudou, a decisão responde 409 <c>held_changed</c>.</summary>
public sealed record HeldDecisionItem(Guid LinkId, decimal? Target);

public sealed record HeldStockDecisionInput(IReadOnlyList<HeldDecisionItem>? Items, bool All, DateTimeOffset? HeldUntil = null);

/// <summary>Resultado da decisão: quantos foram aprovados ou descartados.</summary>
public sealed record HeldStockDecisionDto(int Count);

/// <summary>Limites do disjuntor da conta (CA 15, 16 e 19), com os tetos de configuração. <c>Version</c> é a da conta.</summary>
public sealed record StockBreakerDto(int StockRiseLimitUnits, decimal StockRiseLimitFactor, int PublishBatchLimit, int RiseUnitsCeiling, decimal RiseFactorCeiling,
    int BatchLimitCeiling, uint Version);

public sealed record StockBreakerInput(int StockRiseLimitUnits, decimal StockRiseLimitFactor, int PublishBatchLimit, uint Version);

/// <summary>Uma linha do histórico de envios do anúncio (CA 21): o que houve, a causa, o que o canal tinha e o valor.</summary>
public sealed record StockHistoryDto(Guid LinkId, DateTimeOffset At, string Outcome, string Cause, string CauseLabel, decimal? From, decimal? To);

/// <summary>Resumo do envio de estoque por conta (visão geral e Saúde, CA 8 e 21): retidos e o tempo do movimento à chamada (percentil 95, segundos).</summary>
public sealed record StockSendAccountDto(Guid AccountId, string Name, int Held, int? LatencySeconds, bool Late);

public sealed record StockSendSummaryDto(int Held, bool CanApprove, int TargetSeconds, IReadOnlyList<StockSendAccountDto> Accounts);

/// <summary>
/// "Retidos", aprovar, descartar, "Reenviar estoque", limites do disjuntor, histórico de envios e o resumo (MKT-00g2 CA 8, 17 a 19 e 21). A conta vem do id da URL,
/// no banco do tenant: de outra empresa ou inexistente, 404; o vínculo e o anúncio só valem na conta da rota (IDOR). Aprovar <b>recalcula o alvo na hora</b> (a
/// execução da fila lê o saldo do momento) e passa pelo disjuntor uma vez; aprovar e descartar gravam auditoria com quem, quando e os números. Nada aqui chama o
/// canal: tudo vira pedido na fila.
/// </summary>
public sealed class StockSendService(
    IMarketplacesDb db, ISyncQueue queue, ConnectorResolver connectors, StockSendSupport support, ICurrentUser currentUser, IAuditWriter audit,
    BemAqui.BuildingBlocks.Authorization.IPermissionChecker permissions, IOptions<PublishedStockOptions> options, TimeProvider clock)
{
    public const string AuditEntity = "PublishedStock";
    public const string HeldChangedCode = "held_changed";

    private PublishedStockOptions Options => options.Value;

    /// <summary>Os retidos (CA 17), de uma conta ou de todas, os mais antigos primeiro.</summary>
    public async Task<Result<HeldStockPageDto>> HeldAsync(Guid? accountId, int page, int pageSize, CancellationToken cancellationToken = default)
    {
        if (accountId is { } only && !await db.ChannelAccounts.AsNoTracking().AnyAsync(a => a.Id == only, cancellationToken))
        {
            return AccountNotFound();
        }

        var query = from s in db.PublishedStates.AsNoTracking()
                    join k in db.ListingLinks.AsNoTracking() on s.LinkId equals k.Id
                    join a in db.ChannelAccounts.AsNoTracking() on k.AccountId equals a.Id
                    join l in db.Listings.AsNoTracking() on k.ListingId equals l.Id
                    where s.StockStatus == PublishedStockStatus.Held && (accountId == null || k.AccountId == accountId)
                    select new { s, k, a, l };
        var total = await query.CountAsync(cancellationToken);
        var latest = total == 0 ? null : await query.MaxAsync(x => x.s.StockHeldAt, cancellationToken);
        var size = Math.Clamp(pageSize <= 0 ? 50 : pageSize, 1, Options.MaxPageSize);
        var rows = await query.OrderBy(x => x.s.StockHeldAt).ThenBy(x => x.s.LinkId).Skip((Math.Max(1, page) - 1) * size).Take(size).ToListAsync(cancellationToken);
        var variationIds = rows.Where(x => x.k.VariationId != null).Select(x => x.k.VariationId!.Value).ToList();
        var variations = await db.ListingVariations.AsNoTracking().Where(v => variationIds.Contains(v.Id)).ToDictionaryAsync(v => v.Id, cancellationToken);
        var items = rows.Select(x =>
        {
            var variation = x.k.VariationId is { } vid ? variations.GetValueOrDefault(vid) : null;
            var channel = x.s.StockPublished ?? (variation is null ? x.l.ChannelQuantity : variation.ChannelQuantity);
            return new HeldStockDto(x.a.Id, x.a.DisplayName, x.k.Id, x.l.Id, x.k.VariationId, x.l.ExternalId, x.l.Title, variation?.ExternalId, channel, x.s.StockTarget,
                x.s.StockTarget - channel, x.s.StockHeldCause ?? StockCauses.Event, StockCauses.Label(x.s.StockHeldCause), x.s.StockHeldAt);
        }).ToList();
        return new HeldStockPageDto(items, total, await permissions.HasPermissionAsync("marketplaces", "approve", cancellationToken), latest);
    }

    /// <summary>"Aprovar" (um, vários ou todos): volta a "Aguardando envio" e a fila envia o valor do momento, passando pelo disjuntor uma vez. Auditado.</summary>
    public Task<Result<HeldStockDecisionDto>> ApproveAsync(Guid accountId, HeldStockDecisionInput input, CancellationToken cancellationToken = default) =>
        DecideAsync(accountId, input, approve: true, cancellationToken);

    /// <summary>"Descartar": o anúncio fica com o publicado e o vínculo sai do envio de estoque até alguém religar. Auditado.</summary>
    public Task<Result<HeldStockDecisionDto>> DiscardAsync(Guid accountId, HeldStockDecisionInput input, CancellationToken cancellationToken = default) =>
        DecideAsync(accountId, input, approve: false, cancellationToken);

    private async Task<Result<HeldStockDecisionDto>> DecideAsync(Guid accountId, HeldStockDecisionInput input, bool approve, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (currentUser.UserId is not { } me)
        {
            return Error.Forbidden(Error.Codes.Forbidden, "Entre no sistema para conferir os envios retidos.");
        }

        var account = await db.ChannelAccounts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == accountId, cancellationToken);
        if (account is null)
        {
            return AccountNotFound();
        }

        if (!connectors.IsChannelReleased(account.Channel))
        {
            return Error.Forbidden(Error.Codes.ModuleNotReleased, BemAqui.BuildingBlocks.Web.ModuleEndpoints.NotReleasedMessage);
        }

        var items = input.Items?.GroupBy(i => i.LinkId).Select(g => g.First()).ToList() ?? [];
        var requested = items.Select(i => i.LinkId).ToList();
        if (!input.All && (requested.Count == 0 || requested.Count > Options.MaxPageSize * 10))
        {
            return Error.Validation(Error.Codes.Validation, "Escolha os anúncios retidos.", new Dictionary<string, string[]> { ["items"] = ["Escolha ao menos um anúncio retido."] });
        }

        if (input.All && input.HeldUntil is null)
        {
            return Error.Validation(Error.Codes.Validation, "Recarregue a lista de retidos antes de decidir todos.",
                new Dictionary<string, string[]> { ["heldUntil"] = ["Recarregue a lista de retidos antes de decidir todos."] });
        }

        var accountLinks = db.ListingLinks.Where(k => k.AccountId == accountId).Select(k => k.Id);
        var query = db.PublishedStates.Where(s => accountLinks.Contains(s.LinkId) && s.StockStatus == PublishedStockStatus.Held);
        if (input.All)
        {
            // Corte (revisão B6): "todos" são os que a pessoa viu. Retenção nova depois da lista aberta: 409, ela confere de novo.
            var cut = input.HeldUntil!.Value;
            if (await query.AnyAsync(s => s.StockHeldAt == null || s.StockHeldAt > cut, cancellationToken))
            {
                return Error.Conflict(HeldChangedCode, "Há envios retidos novos desde que você abriu a lista. Recarregue e confira antes de decidir todos.");
            }
        }
        else
        {
            query = query.Where(s => requested.Contains(s.LinkId));
        }

        var states = await query.ToListAsync(cancellationToken);
        if (!input.All && states.Count != requested.Count)
        {
            // Vínculo de outra conta, de outra empresa, inexistente ou que não está retido: 404 igual (IDOR).
            return Error.NotFound(Error.Codes.NotFound, "Envio retido não encontrado. Recarregue a lista.");
        }

        if (!input.All && items.Any(i => states.First(s => s.LinkId == i.LinkId).StockTarget != i.Target))
        {
            // Revisão A1 da MKT-00h: a aprovação fica presa ao valor que a pessoa viu; o alvo mudou desde a lista: ela confere de novo.
            return Error.Conflict(HeldChangedCode, "O valor de um envio retido mudou desde que você abriu a lista. Recarregue e confira antes de decidir.");
        }

        var now = clock.GetUtcNow();
        var ids = states.Select(s => s.LinkId).ToList();
        var links = approve ? [] : await db.ListingLinks.Where(k => ids.Contains(k.Id)).ToDictionaryAsync(k => k.Id, cancellationToken);
        foreach (var state in states)
        {
            var details = new Dictionary<string, object?>
            {
                ["accountId"] = accountId, ["linkId"] = state.LinkId, ["published"] = state.StockPublished, ["target"] = state.StockTarget, ["cause"] = state.StockHeldCause,
            };
            if (approve)
            {
                state.Approve(me, now, state.StockTarget);
                db.StockSendLogs.Add(StockSendLog.Of(accountId, state.LinkId, now, StockSendOutcomes.Approved, StockCauses.Manual, state.StockPublished, state.StockTarget, me));
            }
            else
            {
                links[state.LinkId].SetPublishStock(false, ListingLink.DiscardedReason);
                state.SetStock(null, PublishedStockStatus.Skipped, PublishedStockSkipReason.Disabled, now);
                db.StockSendLogs.Add(StockSendLog.Of(accountId, state.LinkId, now, StockSendOutcomes.Discarded, StockCauses.Manual, state.StockPublished, state.StockTarget, me));
            }

            await audit.RecordEventAsync(AuditEntity, state.LinkId.ToString(), approve ? "HeldApproved" : "HeldDiscarded", details, cancellationToken);
        }

        await db.SaveChangesAsync(cancellationToken);
        if (approve)
        {
            foreach (var id in ids)
            {
                await queue.EnqueueAsync(new SyncEnqueueRequest(accountId, StockSyncKinds.Publish, StockSyncKinds.KeyOf(id), SyncRequestOrigin.Manual,
                    new Dictionary<string, string> { [StockSyncKinds.CauseKey] = StockCauses.Manual }), cancellationToken);
            }
        }

        await support.HeldChangedAsync(account, cancellationToken);
        return new HeldStockDecisionDto(states.Count);
    }

    /// <summary>"Reenviar estoque" (CA 18, <c>marketplaces.edit</c>): sai do erro ou da recusa e volta para a fila, que recalcula na hora. Retido só sai por aprovação.</summary>
    public async Task<Result> ResendAsync(Guid accountId, Guid linkId, CancellationToken cancellationToken = default)
    {
        var account = await db.ChannelAccounts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == accountId, cancellationToken);
        var link = account is null ? null : await db.ListingLinks.AsNoTracking()
            .FirstOrDefaultAsync(k => k.Id == linkId && k.AccountId == accountId && k.Status == ListingLinkStatus.Confirmed, cancellationToken);
        if (account is null || link is null)
        {
            return Error.NotFound(Error.Codes.NotFound, "Vínculo não encontrado.");
        }

        if (!connectors.IsChannelReleased(account.Channel))
        {
            return Error.Forbidden(Error.Codes.ModuleNotReleased, BemAqui.BuildingBlocks.Web.ModuleEndpoints.NotReleasedMessage);
        }

        if (!account.PublishStockEnabled || !link.PublishStock)
        {
            return Error.Conflict("publish_stock_off", "\"Enviar estoque\" está desligada para este anúncio: nada a reenviar.");
        }

        var state = await db.PublishedStates.FirstOrDefaultAsync(s => s.LinkId == linkId, cancellationToken);
        if (state?.StockStatus == PublishedStockStatus.Held)
        {
            return Error.Conflict("stock_held", "Este envio está retido: ele sai quando alguém com a permissão de aprovar conferir em \"Retidos\".");
        }

        var now = clock.GetUtcNow();
        if (state is not null)
        {
            state.Resend();
            db.StockSendLogs.Add(StockSendLog.Of(accountId, linkId, now, StockSendOutcomes.Resent, StockCauses.Manual, state.StockPublished, state.StockTarget, currentUser.UserId));
            await db.SaveChangesAsync(cancellationToken);
        }

        var queued = await queue.EnqueueAsync(new SyncEnqueueRequest(accountId, StockSyncKinds.Publish, StockSyncKinds.KeyOf(linkId), SyncRequestOrigin.Manual,
            new Dictionary<string, string> { [StockSyncKinds.CauseKey] = StockCauses.Manual, [StockSyncKinds.VerifyKey] = "1" }), cancellationToken);
        return queued.IsSuccess ? Result.Success() : queued.Error!;
    }

    public async Task<Result<StockBreakerDto>> BreakerAsync(Guid accountId, CancellationToken cancellationToken = default)
    {
        var account = await db.ChannelAccounts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == accountId, cancellationToken);
        return account is null ? AccountNotFound() : ToBreaker(account);
    }

    /// <summary>Ajusta os limites do disjuntor (CA 19, <c>marketplaces.approve</c>): nunca desliga (teto e piso), auditado com antes e depois (a conta é auditada).</summary>
    public async Task<Result<StockBreakerDto>> SetBreakerAsync(Guid accountId, StockBreakerInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var account = await db.ChannelAccounts.FirstOrDefaultAsync(a => a.Id == accountId, cancellationToken);
        if (account is null)
        {
            return AccountNotFound();
        }

        if (!connectors.IsChannelReleased(account.Channel))
        {
            return Error.Forbidden(Error.Codes.ModuleNotReleased, BemAqui.BuildingBlocks.Web.ModuleEndpoints.NotReleasedMessage);
        }

        if (account.Version != input.Version)
        {
            return Error.Conflict(BemAqui.BuildingBlocks.Web.ConcurrencyExceptionHandler.Code, "A conta mudou desde que você abriu. Recarregue.");
        }

        var changed = account.SetBreakerLimits(input.StockRiseLimitUnits, input.StockRiseLimitFactor, input.PublishBatchLimit, Options.RiseUnitsCeiling, Options.RiseFactorCeiling,
            Options.BatchLimitCeiling);
        if (changed.IsFailure)
        {
            return changed.Error!;
        }

        db.Entry(account).Property(a => a.Version).OriginalValue = input.Version;
        await db.SaveChangesAsync(cancellationToken);
        return ToBreaker(account);
    }

    /// <summary>O histórico de envios do anúncio (CA 21): os últimos, de todos os vínculos do anúncio na conta.</summary>
    public async Task<Result<IReadOnlyList<StockHistoryDto>>> HistoryAsync(Guid accountId, Guid listingId, CancellationToken cancellationToken = default)
    {
        if (!await db.Listings.AsNoTracking().AnyAsync(l => l.Id == listingId && l.AccountId == accountId, cancellationToken))
        {
            return Error.NotFound(Error.Codes.NotFound, "Anúncio não encontrado.");
        }

        var links = db.ListingLinks.IgnoreQueryFilters().Where(k => k.ListingId == listingId && k.AccountId == accountId).Select(k => k.Id);
        var rows = await db.StockSendLogs.AsNoTracking().Where(l => l.AccountId == accountId && l.Kind == SendLogKinds.Stock && links.Contains(l.LinkId)).OrderByDescending(l => l.At).ThenByDescending(l => l.Id)
            .Take(50).ToListAsync(cancellationToken);
        return rows.Select(r => new StockHistoryDto(r.LinkId, r.At, r.Outcome, r.Cause, StockCauses.Label(r.Cause), r.FromQuantity, r.ToQuantity)).ToList();
    }

    /// <summary>O resumo do envio (CA 8 e 21): retidos por conta e o tempo do movimento à chamada no percentil 95 da janela.</summary>
    public async Task<StockSendSummaryDto> SummaryAsync(CancellationToken cancellationToken = default)
    {
        var accounts = await db.ChannelAccounts.AsNoTracking().Where(a => a.Status != ChannelAccountStatus.Disconnected && a.PublishStockEnabled).ToListAsync(cancellationToken);
        var held = await (from s in db.PublishedStates.AsNoTracking()
                          join k in db.ListingLinks.AsNoTracking() on s.LinkId equals k.Id
                          where s.StockStatus == PublishedStockStatus.Held
                          group s by k.AccountId into g
                          select new { AccountId = g.Key, Count = g.Count() }).ToDictionaryAsync(x => x.AccountId, x => x.Count, cancellationToken);
        var items = new List<StockSendAccountDto>();
        foreach (var account in accounts.OrderBy(a => a.DisplayName, StringComparer.CurrentCulture))
        {
            var p95 = await support.LatencyP95Async(account.Id, cancellationToken);
            int? seconds = p95 is { } ms ? (int)Math.Round(ms / 1000.0, MidpointRounding.AwayFromZero) : null;
            items.Add(new StockSendAccountDto(account.Id, account.DisplayName, held.GetValueOrDefault(account.Id), seconds, p95 > Options.TargetSeconds * 1000));
        }

        return new StockSendSummaryDto(held.Values.Sum(), await permissions.HasPermissionAsync("marketplaces", "approve", cancellationToken), Options.TargetSeconds, items);
    }

    private StockBreakerDto ToBreaker(ChannelAccount a) => new(a.StockRiseLimitUnits, a.StockRiseLimitFactor, a.PublishBatchLimit, Options.RiseUnitsCeiling, Options.RiseFactorCeiling,
        Options.BatchLimitCeiling, a.Version);

    private static Error AccountNotFound() => Error.NotFound(Error.Codes.NotFound, "Conta do canal não encontrada.");
}
