using BemAqui.BuildingBlocks.Time;
using BemAqui.BuildingBlocks.Webhooks;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Application.Queue;
using BemAqui.Marketplaces.Domain;
using BemAqui.Platform.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace BemAqui.Marketplaces.Application.Health;

/// <summary>Quando o acesso de cada conta vence (MKT-00d2). A implementação lê o cofre de tokens da MKT-00b2 (só a data da renovação, nunca o token).</summary>
public interface IChannelAccessInfo
{
    /// <summary>Instante em que o acesso de cada conta vence; conta sem data conhecida fica de fora. Só ids e instantes: nunca o token.</summary>
    Task<IReadOnlyDictionary<Guid, DateTimeOffset>> ExpiresAtAsync(IReadOnlyCollection<Guid> accountIds, CancellationToken cancellationToken = default);
}

public sealed class ChannelTokenAccessInfo(IMarketplacesDb db) : IChannelAccessInfo
{
    public async Task<IReadOnlyDictionary<Guid, DateTimeOffset>> ExpiresAtAsync(IReadOnlyCollection<Guid> accountIds, CancellationToken cancellationToken = default)
    {
        var ids = accountIds.ToList();
        // Projeção só do id e da data: as colunas cifradas do cofre nem saem do banco.
        return await db.ChannelAccountTokens.AsNoTracking().Where(t => ids.Contains(t.Id) && t.RefreshExpiresAt != null)
            .Select(t => new { t.Id, t.RefreshExpiresAt })
            .ToDictionaryAsync(t => t.Id, t => t.RefreshExpiresAt!.Value, cancellationToken);
    }
}

/// <summary>Uma linha do resumo por conta: o chip, o código do motivo e, se couber, um número ou um instante. Nenhum texto do canal; o texto de cada código é fixo no front.</summary>
public sealed record HealthSummaryItem(
    Guid AccountId, string Channel, string ChannelName, string Name, string Status, bool ChannelReleased, string Chip, string Reason, int? ReasonCount, DateTimeOffset? ReasonAt,
    bool ImportOrdersEnabled, bool PublishStockEnabled, bool PublishPriceEnabled);

/// <summary>Bloco "Fila" de uma conta: quantas esperam, o mais antigo e, se o canal pediu para ir devagar, até quando.</summary>
public sealed record HealthQueueItem(Guid AccountId, string ChannelName, string Name, int Pending, DateTimeOffset? OldestAt, int DelayMinutes, DateTimeOffset? ThrottledUntil);

/// <summary>
/// Uma falha, por causa (código). <see cref="RequestId"/> só vem nas linhas de uma chamada que parou ou foi recusada (a ação é "Reenviar"); sem ele, a ação, se houver,
/// é da conta ("Tentar agora", "Reautorizar").
/// </summary>
public sealed record HealthFailureItem(Guid AccountId, string ChannelName, string Name, string Cause, int Count, DateTimeOffset? LastAt, Guid? RequestId);

/// <summary>Bloco "Acesso à conta": situação, quando vence (se conhecido) e se o aplicativo está pausado do nosso lado.</summary>
public sealed record HealthAccessItem(
    Guid AccountId, string Channel, string ChannelName, string Name, string Status, bool ChannelReleased, DateTimeOffset? ExpiresAt, int? DaysLeft, bool AppPaused, DateTimeOffset? AppPausedUntil);

/// <summary>Causas das falhas (códigos que o front traduz em texto fixo).</summary>
public static class FailureCauses
{
    public const string AccessExpired = "access_expired";
    public const string AppPaused = "app_paused";
    public const string AppRefused = "app_refused";
    public const string Throttled = "throttled";
    public const string ChannelDown = "channel_down";
    public const string TooManyNotices = "too_many_notices";
    public const string RequestStopped = "request_stopped";
    public const string RequestRejected = "request_rejected";

    /// <summary>A conferência recuperou avisos que o canal não entregou (MKT-01b CA 13): o próximo passo é "Ver o que foi recuperado" (aba Avisos da conta).</summary>
    public const string WebhookGap = "webhook_gap";

    /// <summary>
    /// A plataforma ainda não cadastrou as origens confiáveis do canal (MKT-00c3): os avisos dele estão desligados para todas as empresas. Informativo, fora do
    /// chip: as novidades seguem chegando pela conferência periódica.
    /// </summary>
    public const string NoticesOff = "notices_off";
    public const string Other = "other";

    public static string OfEvent(string kind) => kind switch
    {
        HealthKinds.CallFailed => ChannelDown,
        HealthKinds.AppRefused => AppRefused,
        HealthKinds.TooManyNotices => TooManyNotices,
        HealthKinds.WebhookGap => WebhookGap,
        _ => Other,
    };
}

/// <summary>"Números do dia" de uma conta (MKT-01b CA 13): avisos do canal recebidos hoje (horário de Brasília) e, deles, os recuperados pela conferência.</summary>
public sealed record HealthNoticesItem(Guid AccountId, string ChannelName, string Name, int Received, int Recovered);

/// <summary>
/// Leitura da Saúde da integração (MKT-00d2 CA 2 a 5). Só <b>lê</b> as tabelas do módulo (nunca depende de a fila estar de pé) e só devolve tipos, contagens, horários e códigos:
/// nunca o <c>payload</c>, a resposta do canal, o token nem dado de comprador. Cada bloco é uma consulta própria: erro num não derruba os outros. O banco é do tenant, então
/// conta de outra empresa nem aparece (IDOR). A situação gravada da conta nunca muda por aqui; "Canal não liberado" é só a marca de quando o módulo do canal está desligado.
/// </summary>
public sealed class ChannelHealthReader(
    IMarketplacesDb db, ConnectorResolver connectors, IMarketplaceDirectory directory, IChannelAccessInfo access, IOptions<ChannelQueueOptions> options, TimeProvider clock,
    ScopedWebhookEvents events)
{
    private const int FailureRowsMax = 20;

    private sealed record Row(ChannelAccount Account, bool Released);

    public async Task<IReadOnlyList<HealthSummaryItem>> SummaryAsync(CancellationToken cancellationToken = default)
    {
        var now = clock.GetUtcNow();
        var rows = await LoadAsync(cancellationToken);
        var ids = rows.Select(r => r.Account.Id).ToList();
        var pending = await PendingByAccountAsync(ids, now, cancellationToken);
        var throttles = await ThrottlesAsync(ids, cancellationToken);
        var problems = await OpenProblemsAsync(ids, cancellationToken);
        var expiry = await access.ExpiresAtAsync(ids, cancellationToken);
        var paused = await AppPausesAsync(rows, now, cancellationToken);
        var result = new List<HealthSummaryItem>();
        foreach (var (account, released) in rows.Select(r => (r.Account, r.Released)))
        {
            pending.TryGetValue(account.Id, out var due);
            var inputs = new HealthInputs(
                account.Status, released, paused.ContainsKey(account.Channel), throttles.GetValueOrDefault(account.Id), due?.Count ?? 0, DelayMinutes(due?.OldestDue, now),
                problems.GetValueOrDefault(account.Id), ChannelHealthRules.DaysLeft(expiry.TryGetValue(account.Id, out var at) ? at : null, now));
            var verdict = ChannelHealthRules.Evaluate(inputs, options.Value.Health, now);
            result.Add(new HealthSummaryItem(
                account.Id, account.Channel, connectors.NameOf(account.Channel), account.DisplayName, account.Status.ToString(), released, verdict.Chip.ToString(), verdict.Reason, verdict.Count,
                verdict.At, account.ImportOrdersEnabled, account.PublishStockEnabled, account.PublishPriceEnabled));
        }

        return result;
    }

    public async Task<IReadOnlyList<HealthQueueItem>> QueueAsync(CancellationToken cancellationToken = default)
    {
        var now = clock.GetUtcNow();
        var rows = await LoadAsync(cancellationToken);
        var ids = rows.Select(r => r.Account.Id).ToList();
        var pending = await PendingByAccountAsync(ids, now, cancellationToken);
        var throttles = await ThrottlesAsync(ids, cancellationToken);
        return rows.Select(r =>
        {
            pending.TryGetValue(r.Account.Id, out var p);
            return new HealthQueueItem(
                r.Account.Id, connectors.NameOf(r.Account.Channel), r.Account.DisplayName, p?.Total ?? 0, p?.Oldest, DelayMinutes(p?.OldestDue, now),
                throttles.TryGetValue(r.Account.Id, out var until) ? until : null);
        }).ToList();
    }

    public async Task<IReadOnlyList<HealthFailureItem>> FailuresAsync(CancellationToken cancellationToken = default)
    {
        var now = clock.GetUtcNow();
        var rows = await LoadAsync(cancellationToken);
        var ids = rows.Select(r => r.Account.Id).ToList();
        var byId = rows.ToDictionary(r => r.Account.Id);
        var result = new List<HealthFailureItem>();
        HealthFailureItem Item(ChannelAccount a, string cause, int count, DateTimeOffset? last, Guid? requestId = null) =>
            new(a.Id, connectors.NameOf(a.Channel), a.DisplayName, cause, count, last, requestId);

        var paused = await AppPausesAsync(rows, now, cancellationToken);
        var throttles = await ThrottlesAsync(ids, cancellationToken);
        // MKT-00c3: canal com a recepção de avisos desligada por falta das origens confiáveis (uma consulta por canal, lida em memória na plataforma).
        var noticesOff = new HashSet<string>(StringComparer.Ordinal);
        foreach (var channel in rows.Where(r => r.Released && r.Account.Status == ChannelAccountStatus.Connected).Select(r => r.Account.Channel).Distinct(StringComparer.Ordinal))
        {
            // Sem resposta do catálogo (nulo): sem informação, a Saúde não mostra o aviso nem falha.
            if (await directory.NoticeReceptionOffAsync(channel, cancellationToken) == true)
            {
                noticesOff.Add(channel);
            }
        }

        foreach (var (account, released) in rows.Select(r => (r.Account, r.Released)))
        {
            if (!released)
            {
                continue;
            }

            if (account.Status == ChannelAccountStatus.Connected && noticesOff.Contains(account.Channel))
            {
                result.Add(Item(account, FailureCauses.NoticesOff, 1, null));
            }

            if (account.Status == ChannelAccountStatus.AccessExpired)
            {
                result.Add(Item(account, FailureCauses.AccessExpired, 1, null));
            }

            if (paused.ContainsKey(account.Channel))
            {
                result.Add(Item(account, FailureCauses.AppPaused, 1, null));
            }

            if (throttles.ContainsKey(account.Id))
            {
                result.Add(Item(account, FailureCauses.Throttled, 1, null));
            }
        }

        // Eventos abertos agrupados por conta e tipo (a chamada recusada aparece pelas linhas dos pedidos, logo abaixo; os urgentes não são falha de integração).
        var urgent = HealthKinds.Urgent.ToList();
        var events = await db.HealthEvents.AsNoTracking()
            .Where(h => h.ResolvedAt == null && ids.Contains(h.AccountId) && h.Kind != HealthKinds.CallRejected && !urgent.Contains(h.Kind))
            .GroupBy(h => new { h.AccountId, h.Kind }).Select(g => new { g.Key.AccountId, g.Key.Kind, Count = g.Sum(h => h.Occurrences), Last = g.Max(h => h.LastAt) })
            .ToListAsync(cancellationToken);
        foreach (var e in events.OrderByDescending(e => e.Last))
        {
            if (byId.TryGetValue(e.AccountId, out var row) && row.Released)
            {
                result.Add(Item(row.Account, FailureCauses.OfEvent(e.Kind), e.Count, e.Last));
            }
        }

        var stopped = await db.SyncRequests.AsNoTracking()
            .Where(r => (r.Status == SyncRequestStatus.DeadLettered || r.Status == SyncRequestStatus.Failed) && ids.Contains(r.AccountId))
            .OrderByDescending(r => r.UpdatedAt).Take(FailureRowsMax)
            .Select(r => new { r.Id, r.AccountId, r.Status, r.Attempts, r.UpdatedAt }).ToListAsync(cancellationToken);
        foreach (var r in stopped)
        {
            if (byId.TryGetValue(r.AccountId, out var row) && row.Released)
            {
                result.Add(Item(row.Account, r.Status == SyncRequestStatus.DeadLettered ? FailureCauses.RequestStopped : FailureCauses.RequestRejected, 1, r.UpdatedAt, r.Id));
            }
        }

        return result;
    }

    public async Task<IReadOnlyList<HealthAccessItem>> AccessAsync(CancellationToken cancellationToken = default)
    {
        var now = clock.GetUtcNow();
        var rows = await LoadAsync(cancellationToken);
        var expiry = await access.ExpiresAtAsync(rows.Select(r => r.Account.Id).ToList(), cancellationToken);
        var paused = await AppPausesAsync(rows, now, cancellationToken);
        return rows.Select(r =>
        {
            DateTimeOffset? at = expiry.TryGetValue(r.Account.Id, out var value) ? value : null;
            DateTimeOffset? until = paused.TryGetValue(r.Account.Channel, out var p) ? p : null;
            return new HealthAccessItem(
                r.Account.Id, r.Account.Channel, connectors.NameOf(r.Account.Channel), r.Account.DisplayName, r.Account.Status.ToString(), r.Released, at,
                ChannelHealthRules.DaysLeft(at, now), until is not null, until);
        }).ToList();
    }

    /// <summary>
    /// "Números do dia" (MKT-01b CA 13): por conta, os avisos do canal recebidos desde a meia-noite de Brasília e, deles, os recuperados pela conferência dos
    /// perdidos. Só contagens, lidas do registro de eventos da empresa; conta com o canal desligado fica de fora.
    /// </summary>
    public async Task<IReadOnlyList<HealthNoticesItem>> NoticesTodayAsync(CancellationToken cancellationToken = default)
    {
        var rows = (await LoadAsync(cancellationToken)).Where(r => r.Released).ToList();
        if (rows.Count == 0)
        {
            return [];
        }

        var since = BusinessTime.StartOfDayUtc(BusinessTime.Today(clock));
        var channels = rows.Select(r => r.Account.Channel).Distinct(StringComparer.Ordinal).ToList();
        var counts = await events.CountSinceAsync(channels, rows.Select(r => r.Account.Id).ToList(), since, NoticeSyncKinds.MissedExternalIdPrefix, cancellationToken);
        return rows.Select(r =>
        {
            var (received, recovered) = counts.TryGetValue(r.Account.Id, out var c) ? c : (0, 0);
            return new HealthNoticesItem(r.Account.Id, connectors.NameOf(r.Account.Channel), r.Account.DisplayName, received, recovered);
        }).ToList();
    }

    /// <summary>Contas que ainda têm integração (as desconectadas ficam de fora), com a marca de "canal liberado" por conta.</summary>
    private async Task<List<Row>> LoadAsync(CancellationToken cancellationToken)
    {
        var accounts = await db.ChannelAccounts.AsNoTracking().Where(a => a.Status != ChannelAccountStatus.Disconnected).OrderBy(a => a.Channel).ThenBy(a => a.ConnectedAt)
            .ToListAsync(cancellationToken);
        return accounts.Select(a => new Row(a, connectors.IsChannelReleased(a.Channel))).ToList();
    }

    private sealed record PendingInfo(int Total, int Count, DateTimeOffset Oldest, DateTimeOffset? OldestDue);

    private async Task<Dictionary<Guid, PendingInfo>> PendingByAccountAsync(List<Guid> ids, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var all = await db.SyncRequests.AsNoTracking().Where(r => r.Status == SyncRequestStatus.Pending && ids.Contains(r.AccountId))
            .GroupBy(r => r.AccountId).Select(g => new { AccountId = g.Key, Total = g.Count(), Oldest = g.Min(r => r.CreatedAt) }).ToListAsync(cancellationToken);
        var due = await db.SyncRequests.AsNoTracking().Where(r => r.Status == SyncRequestStatus.Pending && r.NotBefore <= now && ids.Contains(r.AccountId))
            .GroupBy(r => r.AccountId).Select(g => new { AccountId = g.Key, Count = g.Count(), Oldest = g.Min(r => r.NotBefore) }).ToListAsync(cancellationToken);
        var dueBy = due.ToDictionary(d => d.AccountId);
        return all.ToDictionary(
            r => r.AccountId,
            r => new PendingInfo(r.Total, dueBy.TryGetValue(r.AccountId, out var d) ? d.Count : 0, r.Oldest, dueBy.TryGetValue(r.AccountId, out var d2) ? d2.Oldest : null));
    }

    private async Task<Dictionary<Guid, DateTimeOffset>> ThrottlesAsync(List<Guid> ids, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var rows = await db.ChannelThrottles.AsNoTracking().Where(t => ids.Contains(t.AccountId) && t.PausedUntil > now).Select(t => new { t.AccountId, Until = t.PausedUntil!.Value })
            .ToListAsync(cancellationToken);
        return rows.ToDictionary(t => t.AccountId, t => t.Until);
    }

    /// <summary>Quantas ocorrências de problema de chamada estão abertas por conta (os eventos urgentes não contam: não são falha da integração).</summary>
    private async Task<Dictionary<Guid, int>> OpenProblemsAsync(List<Guid> ids, CancellationToken cancellationToken)
    {
        // A conferência que recuperou avisos (MKT-01b) também fica de fora: o que faltava já foi pedido de novo, não é falha.
        var urgent = HealthKinds.Urgent.Append(HealthKinds.WebhookGap).ToList();
        var rows = await db.HealthEvents.AsNoTracking().Where(h => h.ResolvedAt == null && ids.Contains(h.AccountId) && !urgent.Contains(h.Kind))
            .GroupBy(h => h.AccountId).Select(g => new { g.Key, Count = g.Sum(h => h.Occurrences) }).ToListAsync(cancellationToken);
        return rows.ToDictionary(r => r.Key, r => r.Count);
    }

    /// <summary>Canais com o aplicativo pausado agora (do catálogo, vale para todas as empresas): canal → até quando.</summary>
    private async Task<Dictionary<string, DateTimeOffset>> AppPausesAsync(List<Row> rows, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var paused = new Dictionary<string, DateTimeOffset>(StringComparer.Ordinal);
        foreach (var channel in rows.Where(r => r.Released).Select(r => r.Account.Channel).Distinct(StringComparer.Ordinal))
        {
            if (await directory.AppPausedUntilAsync(channel, now, cancellationToken) is { } until)
            {
                paused[channel] = until;
            }
        }

        return paused;
    }

    private static int DelayMinutes(DateTimeOffset? oldestDue, DateTimeOffset now) => oldestDue is { } due ? (int)Math.Max(0, (now - due).TotalMinutes) : 0;
}
