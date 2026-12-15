using System.Globalization;
using System.Text.RegularExpressions;
using BemAqui.BuildingBlocks.Persistence;
using BemAqui.BuildingBlocks.Webhooks;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.BuildingBlocks.Integration;

/// <summary>
/// Um fato do ambiente de teste que prova um passo do checklist de homologação (INT-17, plano §8): o código do fato, quando aconteceu (o mais recente) e a chamada
/// ou o registro que o prova, sem valor e sem dado pessoal (ex.: "PUT /api/v1/integration/parties/{externalId}").
/// </summary>
public sealed record PartnerEvidence(string Code, DateTimeOffset At, string Detail);

/// <summary>
/// Quem lê, dentro do banco de uma empresa de teste, a evidência de um aplicativo parceiro (INT-17). A plataforma não lê tabela de tenant: cada módulo dono dos
/// registros implementa a sua parte, e a plataforma chama todas num escopo do tenant (<see cref="Tenancy.ITenantScopeFactory"/>). Só leitura; nada é gravado.
/// </summary>
public interface IPartnerEvidenceSource
{
    /// <summary>Fatos do aplicativo desde <paramref name="since"/>, no máximo um por código (o mais recente).</summary>
    Task<IReadOnlyList<PartnerEvidence>> CollectAsync(string clientId, DateTimeOffset since, CancellationToken cancellationToken = default);
}

/// <summary>Códigos dos fatos (INT-17). A regra do checklist (Plataforma) junta os fatos em itens; os nomes ficam aqui para os dois lados usarem o mesmo texto.</summary>
public static class PartnerEvidenceCodes
{
    /// <summary>Identity: uma conexão do aplicativo foi desconectada.</summary>
    public const string ConnectionRevoked = "connection.revoked";

    /// <summary>Identity: o aplicativo renovou o token (<c>refresh_token</c>).</summary>
    public const string TokenRefreshed = "token.refreshed";

    /// <summary>Identity: renovou depois de o token de acesso vencer (o 401 de token vencido seguido da renovação).</summary>
    public const string TokenRefreshedAfterExpiry = "token.refreshed_after_expiry";

    /// <summary>Avisos: o <c>app.disconnected</c> foi entregue (2xx).</summary>
    public const string DisconnectedDelivered = "webhook.app_disconnected_delivered";

    /// <summary>Avisos: um aviso entregue com 2xx em até 10 s (assinatura aceita pelo aplicativo).</summary>
    public const string WebhookDelivered = "webhook.delivered";

    /// <summary>Avisos: uma tentativa de entrega falhou (a falha que o teste guiado simula).</summary>
    public const string WebhookFailed = "webhook.failed";

    /// <summary>Idempotência: a mesma escrita reenviada com a mesma chave devolveu a resposta guardada.</summary>
    public const string IdempotencyReplayed = "idempotency.replayed";

    /// <summary>Qualquer escrita aceita (2xx) pela API: a atividade do aplicativo no ambiente de teste.</summary>
    public const string WriteAccepted = "api.write";

    public const string PartySent = "party.sent";

    public const string ContractSent = "contract.sent";

    /// <summary>Finance: título enviado, alterado e cancelado pelo aplicativo.</summary>
    public const string ReceivableSent = "receivable.sent";

    public const string ReceivableAltered = "receivable.altered";

    public const string ReceivableCancelled = "receivable.cancelled";

    /// <summary>INT-18 CA 31: uma operação do aplicativo passou do teto (na empresa de teste, teto baixo) e recebeu 202 <c>pending_approval</c>.</summary>
    public const string ReceivablePendingApproval = "receivable.pending_approval";

    /// <summary>Finance: lote enviado, substituído por um corrigido e com linha <c>ajuste</c>.</summary>
    public const string BatchSent = "batch.sent";

    public const string BatchReplaced = "batch.replaced";

    public const string BatchAdjustment = "batch.adjustment";

    /// <summary>Fechamento recusado (na chegada, pela API, ou por quem aceita, no Financeiro) e fechamento aceito.</summary>
    public const string ClosingRefused = "closing.refused";

    public const string ClosingAccepted = "closing.accepted";

    /// <summary>O aplicativo recebeu 429 (só gravado em empresa de teste).</summary>
    public const string RateLimited = "rate_limit.hit";

    /// <summary>Nenhum 429 chegou antes de acabar o <c>Retry-After</c> do anterior, e a espera do mais recente já passou.</summary>
    public const string RateLimitRespected = "rate_limit.respected";

    /// <summary>Um 429 chegou antes de acabar o <c>Retry-After</c> do anterior (o aplicativo não esperou). Deixa o item 9 pendente.</summary>
    public const string RateLimitViolated = "rate_limit.violated";

    /// <summary>A leitura dos 429 atingiu o teto de linhas: o item 9 não é decidido sobre dados cortados e fica pendente.</summary>
    public const string RateLimitUnchecked = "rate_limit.unchecked";

    /// <summary>O teto diário das recusas do aplicativo foi atingido (recusas deixaram de ser gravadas). Deixa o item 10 pendente.</summary>
    public const string RefusalsCapped = "refusal.capped";

    /// <summary>Recusa por <c>personal_data_not_allowed</c> (a mais recente).</summary>
    public const string PersonalDataRefused = "refusal.personal_data";
}

/// <summary>
/// Parte do BuildingBlocks na evidência (INT-17): idempotência, recusas da API (INT-15) e entregas de avisos (INT-02), todas pelo <c>client_id</c> do aplicativo.
/// Lê só o necessário, com teto de linhas: o banco é de empresa de teste.
/// </summary>
public sealed partial class SharedPartnerEvidenceSource(BemAquiDbContext db, TimeProvider clock) : IPartnerEvidenceSource
{
    /// <summary>Teto de 429 lidos para conferir o <c>Retry-After</c>.</summary>
    public const int RateLimitRows = 500;

    public const string PartiesRoute = "/api/v1/integration/parties/";
    public const string ContractsRoute = "/api/v1/integration/contracts/";
    public const string ClosingsRoute = "/api/v1/integration/period-closings";

    /// <summary>Cancelamento de título pela API: a evidência do item 4 é o registro de idempotência desta rota, do aplicativo.</summary>
    public const string CancelReceivableCall = "POST /api/v1/integration/receivables/{externalId}/cancel";

    [GeneratedRegex(@"Retry-After: (\d{1,5}) s")]
    private static partial Regex RetryAfterPattern();

    /// <summary>Mensagem gravada no 429 de empresa de teste: a conferência lê o <c>Retry-After</c> dela.</summary>
    public static string RateLimitMessage(int retryAfterSeconds, int suppressed = 0) =>
        "Limite de chamadas atingido. Retry-After: " + retryAfterSeconds.ToString(CultureInfo.InvariantCulture) + " s"
        + (suppressed > 0 ? " (mais " + suppressed.ToString(CultureInfo.InvariantCulture) + " respostas 429 na espera anterior, não gravadas)" : string.Empty);

    public static int? RetryAfterOf(string message)
    {
        var match = RetryAfterPattern().Match(message ?? string.Empty);
        return match.Success ? int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture) : null;
    }

    /// <summary>
    /// O primeiro 429 que chegou antes de acabar o <c>Retry-After</c> do anterior (pura): violação é qualquer par seguido com <c>next.At &lt; at + espera</c>.
    /// Devolve o 429 anterior, o que violou e a espera pedida; null sem violação.
    /// </summary>
    public static (DateTimeOffset Previous, DateTimeOffset At, int RetryAfter)? Violation(IReadOnlyList<(DateTimeOffset At, int RetryAfter)> hits)
    {
        ArgumentNullException.ThrowIfNull(hits);
        var ordered = hits.OrderBy(h => h.At).ToList();
        for (var i = 1; i < ordered.Count; i++)
        {
            var wait = Math.Max(1, ordered[i - 1].RetryAfter);
            if (ordered[i].At < ordered[i - 1].At.AddSeconds(wait))
            {
                return (ordered[i - 1].At, ordered[i].At, wait);
            }
        }

        return null;
    }

    /// <summary>
    /// Respeitou o <c>Retry-After</c> (pura, M1 da revisão da INT-17): nenhuma violação na janela lida (<see cref="Violation"/>) e o 429 mais recente já com a
    /// espera cumprida (<c>at + espera &lt;= now</c>), sem outro 429 depois dele. Devolve o instante desse 429; null caso contrário.
    /// </summary>
    public static DateTimeOffset? Respected(IReadOnlyList<(DateTimeOffset At, int RetryAfter)> hits, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(hits);
        if (hits.Count == 0 || Violation(hits) is not null)
        {
            return null;
        }

        var last = hits.MaxBy(h => h.At);
        return last.At.AddSeconds(Math.Max(1, last.RetryAfter)) <= now ? last.At : null;
    }

    public async Task<IReadOnlyList<PartnerEvidence>> CollectAsync(string clientId, DateTimeOffset since, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(clientId);
        var facts = new List<PartnerEvidence>();
        var suffix = " app:" + clientId;

        // Idempotência (escopo "MÉTODO rota app:{client_id}", só respostas 2xx ficam guardadas).
        var writes = await db.IdempotencyRecords.AsNoTracking()
            .Where(r => r.Scope.EndsWith(suffix) && r.CreatedAt >= since && r.StatusCode != null)
            .GroupBy(r => r.Scope)
            .Select(g => new { Scope = g.Key, At = g.Max(r => r.CreatedAt), Replayed = g.Max(r => r.ReplayedAt) })
            .ToListAsync(cancellationToken);
        foreach (var w in writes)
        {
            var call = w.Scope[..^suffix.Length];
            Add(facts, PartnerEvidenceCodes.WriteAccepted, w.At, call);
            if (call.StartsWith("PUT " + PartiesRoute, StringComparison.Ordinal))
            {
                Add(facts, PartnerEvidenceCodes.PartySent, w.At, call);
            }
            else if (call.StartsWith("PUT " + ContractsRoute, StringComparison.Ordinal))
            {
                Add(facts, PartnerEvidenceCodes.ContractSent, w.At, call);
            }
            else if (call == CancelReceivableCall)
            {
                // B2: o cancelamento do item 4 conta só pela rota do aplicativo (o registro de idempotência dele), nunca o feito por pessoa no Financeiro.
                Add(facts, PartnerEvidenceCodes.ReceivableCancelled, w.At, call);
            }

            if (w.Replayed is { } replayed && replayed >= since)
            {
                Add(facts, PartnerEvidenceCodes.IdempotencyReplayed, replayed, call);
            }
        }

        // Recusas (INT-15): dado pessoal, fechamento recusado na chegada e os 429 de empresa de teste.
        var personal = await db.PartnerApiRefusals.AsNoTracking()
            .Where(r => r.ClientId == clientId && r.OccurredAt >= since && r.Code == PartnerFreeText.PersonalDataCode)
            .OrderByDescending(r => r.OccurredAt).Select(r => new { r.OccurredAt, r.Method, r.Route }).FirstOrDefaultAsync(cancellationToken);
        if (personal is not null)
        {
            Add(facts, PartnerEvidenceCodes.PersonalDataRefused, personal.OccurredAt, personal.Method + " " + personal.Route);
        }

        var closing = await db.PartnerApiRefusals.AsNoTracking()
            .Where(r => r.ClientId == clientId && r.OccurredAt >= since && r.Method == "POST" && r.Route == ClosingsRoute && r.Status != 429)
            .OrderByDescending(r => r.OccurredAt).Select(r => new { r.OccurredAt, r.Status, r.Code }).FirstOrDefaultAsync(cancellationToken);
        if (closing is not null)
        {
            Add(facts, PartnerEvidenceCodes.ClosingRefused, closing.OccurredAt,
                "POST " + ClosingsRoute + " → " + closing.Status.ToString(CultureInfo.InvariantCulture) + " " + closing.Code);
        }

        var limited = await db.PartnerApiRefusals.AsNoTracking()
            .Where(r => r.ClientId == clientId && r.OccurredAt >= since && r.Status == 429)
            .OrderByDescending(r => r.OccurredAt).Take(RateLimitRows).Select(r => new { r.OccurredAt, r.Method, r.Route, r.Message }).ToListAsync(cancellationToken);
        if (limited.Count > 0)
        {
            Add(facts, PartnerEvidenceCodes.RateLimited, limited[0].OccurredAt, limited[0].Method + " " + limited[0].Route + " → 429");
            var hits = limited.Select(r => (r.OccurredAt, RetryAfterOf(r.Message) ?? 60)).ToList();
            if (limited.Count >= RateLimitRows)
            {
                // M1: a leitura bateu no teto; sobre dados cortados não se decide (nem cumprido, nem violado).
                Add(facts, PartnerEvidenceCodes.RateLimitUnchecked, limited[0].OccurredAt,
                    RateLimitRows.ToString(CultureInfo.InvariantCulture) + " ou mais respostas 429 na janela: o Retry-After não pôde ser conferido");
            }
            else if (Violation(hits) is { } violation)
            {
                Add(facts, PartnerEvidenceCodes.RateLimitViolated, violation.At,
                    "Novo 429 " + ((int)(violation.At - violation.Previous).TotalSeconds).ToString(CultureInfo.InvariantCulture)
                    + " s depois do anterior, antes do Retry-After de " + violation.RetryAfter.ToString(CultureInfo.InvariantCulture) + " s");
            }
            else if (Respected(hits, clock.GetUtcNow()) is { } at)
            {
                Add(facts, PartnerEvidenceCodes.RateLimitRespected, at, "Nenhum 429 dentro do Retry-After");
            }
        }

        // M2: o teto diário das recusas gerais (os 429 têm teto próprio) foi atingido na janela; o item 10 não decide sobre recusas que não foram gravadas.
        if (await PartnerApiRefusalStore.CappedAtAsync(db, clientId, since, cancellationToken) is { } capped)
        {
            Add(facts, PartnerEvidenceCodes.RefusalsCapped, capped,
                "Teto de " + PartnerApiRefusalStore.DailyCapPerApp.ToString(CultureInfo.InvariantCulture) + " recusas em 24 h atingido: as seguintes não foram gravadas");
        }

        // Avisos (INT-02): entregas para as inscrições do aplicativo.
        var deliveries = from d in db.OutboundDeliveries.AsNoTracking()
                         join s in db.OutboundSubscriptions.AsNoTracking() on d.SubscriptionId equals s.Id
                         join e in db.OutboundEvents.AsNoTracking() on d.EventId equals e.Id
                         where s.ClientId == clientId
                         select new { d.Id, d.Status, d.DeliveredAt, e.Type };
        var disconnected = await deliveries.Where(d => d.Status == OutboundDeliveryStatus.Delivered && d.DeliveredAt >= since && d.Type == AppDisconnectedType)
            .MaxAsync(d => d.DeliveredAt, cancellationToken);
        if (disconnected is { } off)
        {
            Add(facts, PartnerEvidenceCodes.DisconnectedDelivered, off, AppDisconnectedType + " entregue");
        }

        var attempts = from a in db.OutboundAttempts.AsNoTracking()
                       join d in deliveries on a.DeliveryId equals d.Id
                       where a.At >= since
                       select new { a.At, a.StatusCode, a.DurationMs, a.Error, d.Type };
        var ok = await attempts.Where(a => a.StatusCode >= 200 && a.StatusCode < 300 && a.DurationMs <= DeliveryLimitMs)
            .OrderByDescending(a => a.At).FirstOrDefaultAsync(cancellationToken);
        if (ok is not null)
        {
            Add(facts, PartnerEvidenceCodes.WebhookDelivered, ok.At,
                ok.Type + " → " + ok.StatusCode!.Value.ToString(CultureInfo.InvariantCulture) + " em " + ok.DurationMs.ToString(CultureInfo.InvariantCulture) + " ms");
        }

        var failed = await attempts.Where(a => a.StatusCode == null || a.StatusCode < 200 || a.StatusCode >= 300)
            .OrderByDescending(a => a.At).FirstOrDefaultAsync(cancellationToken);
        if (failed is not null)
        {
            Add(facts, PartnerEvidenceCodes.WebhookFailed, failed.At,
                failed.Type + " → " + (failed.StatusCode?.ToString(CultureInfo.InvariantCulture) ?? "sem resposta"));
        }

        return facts;
    }

    /// <summary>Tipo do aviso de desconexão (INT-02).</summary>
    public const string AppDisconnectedType = OutboundWebhookCatalog.AppDisconnected;

    /// <summary>Até 10 s (plano §8, item 8): o mesmo limite do cliente HTTP da entrega.</summary>
    public const int DeliveryLimitMs = 10_000;

    private static void Add(List<PartnerEvidence> facts, string code, DateTimeOffset at, string detail)
    {
        var current = facts.FindIndex(f => f.Code == code);
        if (current < 0)
        {
            facts.Add(new PartnerEvidence(code, at, detail));
        }
        else if (facts[current].At < at)
        {
            facts[current] = new PartnerEvidence(code, at, detail);
        }
    }
}
