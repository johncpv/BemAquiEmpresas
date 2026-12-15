using System.Text.RegularExpressions;
using BemAqui.BuildingBlocks.Persistence;
using BemAqui.BuildingBlocks.Security;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace BemAqui.BuildingBlocks.Integration;

/// <summary>
/// Chamada recusada de um aplicativo parceiro na API <c>partner-finance-v1</c> (<c>shared.partner_api_refusals</c>, INT-15 CA 4): quando, método, o <b>modelo</b> da rota
/// (nunca o caminho com valores), situação HTTP, <c>code</c> e a mensagem. Sem corpo da requisição nem da resposta e sem dado pessoal: a mensagem que parece ter dado
/// pessoal é trocada por um texto fixo. Não é auditável (é a própria trilha técnica) e sai em <see cref="PartnerApiRefusalStore.Retention"/>.
/// </summary>
public sealed class PartnerApiRefusal
{
    public Guid Id { get; init; }

    public string ClientId { get; init; } = string.Empty;

    public Guid AppId { get; init; }

    public DateTimeOffset OccurredAt { get; init; }

    public string Method { get; init; } = string.Empty;

    public string Route { get; init; } = string.Empty;

    public int Status { get; init; }

    public string Code { get; init; } = string.Empty;

    public string Message { get; init; } = string.Empty;
}

/// <summary>Linha de "Últimas recusas" (INT-15 CA 4).</summary>
public sealed record PartnerApiRefusalRow(DateTimeOffset At, string Method, string Route, int Status, string Code, string Message);

/// <summary>Leitura das recusas de um aplicativo parceiro para a aba "Saúde" (INT-15). Implementada no BuildingBlocks, dono da tabela.</summary>
public interface IPartnerApiRefusals
{
    /// <summary>As <paramref name="take"/> recusas mais recentes do aplicativo, da mais nova para a mais antiga.</summary>
    Task<IReadOnlyList<PartnerApiRefusalRow>> RecentAsync(string clientId, int take, CancellationToken cancellationToken = default);

    /// <summary>
    /// Quantas recusas do aplicativo desde <paramref name="since"/> em rotas que começam com <paramref name="routePrefix"/> (e com o <paramref name="code"/>, quando
    /// informado).
    /// </summary>
    Task<int> CountAsync(string clientId, string routePrefix, DateTimeOffset since, string? code = null, CancellationToken cancellationToken = default);
}

/// <summary>
/// Grava e lê as recusas (INT-15 CA 4). A gravação é um <c>INSERT</c> direto, fora do rastreador do EF: a recusa nunca grava o que o handler deixou pendente no
/// contexto. Teto de <see cref="DailyCapPerApp"/> por aplicativo em 24 h (um parceiro em laço não enche o banco); depois disso a recusa responde igual, sem gravar.
/// </summary>
public sealed partial class PartnerApiRefusalStore(BemAquiDbContext db, TimeProvider clock) : IPartnerApiRefusals
{
    public const int DailyCapPerApp = 1000;

    /// <summary>Teto próprio dos 429 (só em empresa de teste), por aplicativo em 24 h: o mesmo número que a conferência do item 9 lê.</summary>
    public const int RateLimitedDailyCapPerApp = SharedPartnerEvidenceSource.RateLimitRows;
    public const int MaxMessageLength = 200;
    public const int MaxRouteLength = 200;
    public static readonly TimeSpan Retention = TimeSpan.FromDays(30);

    /// <summary>Texto que entra no lugar de uma mensagem com cara de dado pessoal.</summary>
    public const string OmittedMessage = "Mensagem omitida: tinha algo parecido com dado pessoal.";

    [GeneratedRegex("^[a-z][a-z0-9_.]{0,59}$")]
    private static partial Regex CodePattern();

    /// <summary>A mensagem que pode ser guardada: sem dado pessoal, numa linha e com até <see cref="MaxMessageLength"/> caracteres. Pura.</summary>
    public static string SafeMessage(string? message)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            return string.Empty;
        }

        var cleaned = Clean(message);
        if (PartnerFreeText.HasPersonalData(message) || PartnerFreeText.HasPersonalData(cleaned))
        {
            return OmittedMessage;
        }

        var line = string.Join(' ', cleaned.Split(' ', StringSplitOptions.RemoveEmptyEntries)).Trim();
        if (line.Length <= MaxMessageLength)
        {
            return line;
        }

        var cut = MaxMessageLength - 1;
        if (char.IsHighSurrogate(line[cut - 1]))
        {
            cut--; // não parte um par substituto UTF-16
        }

        return line[..cut] + "…";
    }

    /// <summary>Quebras de linha, tabulação e separadores Unicode (U+2028/2029) viram espaço; os demais caracteres de controle (Cc) e de formatação (Cf, como as marcas bidi) saem.</summary>
    private static string Clean(string text)
    {
        var builder = new System.Text.StringBuilder(text.Length);
        foreach (var c in text)
        {
            var category = char.GetUnicodeCategory(c);
            if (c is '\r' or '\n' or '\t' || category is System.Globalization.UnicodeCategory.LineSeparator or System.Globalization.UnicodeCategory.ParagraphSeparator)
            {
                builder.Append(' ');
            }
            else if (category is not (System.Globalization.UnicodeCategory.Control or System.Globalization.UnicodeCategory.Format))
            {
                builder.Append(c);
            }
        }

        return builder.ToString();
    }

    /// <summary>O <c>code</c> estável, ou <c>error</c> quando não veio ou não tem o formato dos códigos da API. Pura.</summary>
    public static string SafeCode(string? code) => code is not null && CodePattern().IsMatch(code) ? code : "error";

    public async Task RecordAsync(string clientId, Guid appId, string method, string route, int status, string? code, string? message, CancellationToken cancellationToken = default)
    {
        var now = clock.GetUtcNow();
        var since = now.AddDays(-1);
        var trimmed = route.Length > 1 ? route.TrimEnd('/') : route; // o grupo com padrão "" deixa a barra final
        var safeRoute = trimmed.Length <= MaxRouteLength ? trimmed : trimmed[..MaxRouteLength];
        var safeMethod = method.Length <= 10 ? method : method[..10];
        // M2 da revisão da INT-17: o 429 tem teto próprio; um aplicativo em laço de 429 nunca esgota o teto das recusas reais (nem as esconde).
        var limited = status == StatusCodes.Status429TooManyRequests;
        var cap = limited ? RateLimitedDailyCapPerApp : DailyCapPerApp;
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"""
             INSERT INTO shared.partner_api_refusals (id, client_id, app_id, occurred_at, method, route, status, code, message)
             SELECT {Guid.CreateVersion7()}, {clientId}, {appId}, {now}, {safeMethod}, {safeRoute}, {status}, {SafeCode(code)}, {SafeMessage(message)}
             WHERE (SELECT count(*) FROM shared.partner_api_refusals
                    WHERE client_id = {clientId} AND occurred_at > {since} AND (status = 429) = {limited}) < {cap}
             """, cancellationToken);
    }

    /// <summary>
    /// Quando o teto diário das recusas gerais (sem os 429) foi atingido pela última vez desde <paramref name="since"/>: alguma recusa que tem, 24 h antes dela,
    /// outras <see cref="DailyCapPerApp"/> − 1. Null se nunca. Daí em diante, naquele dia, recusas deixaram de ser gravadas (M2 da revisão da INT-17).
    /// </summary>
    public static async Task<DateTimeOffset?> CappedAtAsync(BemAquiDbContext db, string clientId, DateTimeOffset since, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(db);
        var rows = await db.Database.SqlQuery<DateTimeOffset?>(
            $"""
             SELECT max(x.occurred_at) AS "Value" FROM (
               SELECT occurred_at, lag(occurred_at, {DailyCapPerApp - 1}) OVER (ORDER BY occurred_at) AS previous
               FROM shared.partner_api_refusals WHERE client_id = {clientId} AND status <> 429 AND occurred_at >= {since.AddDays(-1)}) x
             WHERE x.previous > x.occurred_at - interval '1 day' AND x.occurred_at >= {since}
             """).ToListAsync(cancellationToken);
        return rows.FirstOrDefault();
    }

    public async Task<IReadOnlyList<PartnerApiRefusalRow>> RecentAsync(string clientId, int take, CancellationToken cancellationToken = default) =>
        await db.Set<PartnerApiRefusal>().AsNoTracking().Where(r => r.ClientId == clientId).OrderByDescending(r => r.OccurredAt).Take(Math.Clamp(take, 1, 100))
            .Select(r => new PartnerApiRefusalRow(r.OccurredAt, r.Method, r.Route, r.Status, r.Code, r.Message)).ToListAsync(cancellationToken);

    public Task<int> CountAsync(string clientId, string routePrefix, DateTimeOffset since, string? code = null, CancellationToken cancellationToken = default) =>
        db.Set<PartnerApiRefusal>().AsNoTracking()
            .CountAsync(r => r.ClientId == clientId && r.OccurredAt >= since && r.Route.StartsWith(routePrefix) && (code == null || r.Code == code), cancellationToken);

    /// <summary>Expurgo diário (junto do expurgo de idempotência): recusa com mais de <see cref="Retention"/> sai.</summary>
    public Task<int> PurgeAsync(CancellationToken cancellationToken = default)
    {
        var cutoff = clock.GetUtcNow() - Retention;
        return db.Set<PartnerApiRefusal>().Where(r => r.OccurredAt < cutoff).ExecuteDeleteAsync(cancellationToken);
    }
}

/// <summary>
/// Filtro do grupo <c>/integration</c> do contrato <c>partner-finance-v1</c> (INT-15 CA 4): depois da rota, se a resposta é 4xx de um aplicativo parceiro, grava a
/// recusa. Nunca muda a resposta: falha ao gravar só vai para o log. Fica no grupo, antes dos filtros da rota, para ver também a recusa da idempotência e do escopo.
/// </summary>
public static partial class PartnerApiRefusalRecorder
{
    public static RouteGroupBuilder RecordPartnerRefusals(this RouteGroupBuilder group)
    {
        ArgumentNullException.ThrowIfNull(group);
        group.AddEndpointFilter(async (context, next) =>
        {
            var result = await next(context);
            await TryRecordAsync(context.HttpContext, result);
            return result;
        });
        return group;
    }

    private static async Task TryRecordAsync(HttpContext http, object? result)
    {
        if (result is not IStatusCodeHttpResult { StatusCode: >= 400 and < 500 } failed
            || http.RequestServices.GetService<ConnectedAppContext>()?.Current is not { IsFirstParty: false } grant)
        {
            return;
        }

        var problem = (result as IValueHttpResult)?.Value as ProblemDetails;
        var code = problem?.Extensions.TryGetValue("code", out var value) == true ? value?.ToString() : null;
        var route = (http.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText ?? string.Empty;
        try
        {
            await http.RequestServices.GetRequiredService<PartnerApiRefusalStore>()
                .RecordAsync(grant.ClientId, grant.AppId, http.Request.Method, route, failed.StatusCode!.Value, code, problem?.Detail ?? problem?.Title, CancellationToken.None);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Qualquer falha ao gravar (inclusive serviço ausente) nunca muda a resposta ao parceiro; no log vai só o tipo, sem a mensagem.
            LogFailed(http.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(nameof(PartnerApiRefusalRecorder)), ex.GetType().Name);
        }
    }

    /// <summary>
    /// 429 do limite de taxa da API (INT-17, item 9 do checklist): gravado só em <b>empresa de teste</b> e só para aplicativo parceiro, com o <c>Retry-After</c> na
    /// mensagem, para a homologação conferir que o aplicativo esperou. Em empresa real nada muda (INT-15 D6). Nunca muda a resposta.
    /// </summary>
    public static async Task TryRecordRateLimitedAsync(HttpContext http, int retryAfterSeconds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(http);
        if (http.RequestServices.GetService<Tenancy.TenantContextHolder>()?.Resolved is not { IsSandbox: true } tenant
            || http.RequestServices.GetService<ConnectedAppContext>()?.Current is not { IsFirstParty: false } grant)
        {
            return;
        }

        // M3 da revisão da INT-17: no máximo dois registros por (empresa, aplicativo) e espera, decididos em memória; o resto só soma no contador.
        var clock = http.RequestServices.GetService<TimeProvider>() ?? TimeProvider.System;
        var decision = Sampler.Decide(tenant.Tenant.Id + "|" + grant.ClientId, clock.GetUtcNow(), retryAfterSeconds);
        if (!decision.Record)
        {
            return;
        }

        var route = (http.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText ?? string.Empty;
        try
        {
            // Prazo curto e o token do OnRejected: o 429 nunca espera o banco.
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            deadline.CancelAfter(RecordDeadline);
            await http.RequestServices.GetRequiredService<PartnerApiRefusalStore>().RecordAsync(grant.ClientId, grant.AppId, http.Request.Method, route,
                StatusCodes.Status429TooManyRequests, "rate_limited", SharedPartnerEvidenceSource.RateLimitMessage(retryAfterSeconds, decision.Suppressed), deadline.Token);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            LogFailed(http.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(nameof(PartnerApiRefusalRecorder)), ex.GetType().Name);
        }
    }

    /// <summary>Prazo da gravação do 429 (M3): passou disso, desiste e só registra o tipo no log.</summary>
    public static readonly TimeSpan RecordDeadline = TimeSpan.FromSeconds(2);

    private static readonly PartnerRateLimitSampler Sampler = new();

    [LoggerMessage(Level = LogLevel.Warning, Message = "Não foi possível gravar a recusa do aplicativo parceiro ({ExceptionType}).")]
    private static partial void LogFailed(ILogger logger, string exceptionType);
}

/// <summary>
/// Amostragem em memória dos 429 de empresa de teste (M3 da revisão da INT-17): por chave (empresa e aplicativo), grava o primeiro 429 de cada espera e o primeiro
/// que chega antes de ela acabar (a violação que o item 9 procura); os demais da mesma espera só somam no contador, que vai na mensagem do próximo gravado.
/// Assim um aplicativo em laço gera no máximo dois <c>INSERT</c> por espera, e a conferência continua achando o par que viola o <c>Retry-After</c>.
/// </summary>
public sealed class PartnerRateLimitSampler
{
    /// <summary>Acima disso, as chaves com a espera vencida há mais de uma hora saem (o sandbox tem no máximo dezenas de empresas).</summary>
    public const int MaxKeys = 1000;

    private readonly Dictionary<string, State> states = new(StringComparer.Ordinal);
    private readonly Lock gate = new();

    public readonly record struct Decision(bool Record, int Suppressed);

    private sealed class State
    {
        public DateTimeOffset End { get; set; }

        public bool ViolationRecorded { get; set; }

        public int Suppressed { get; set; }
    }

    public Decision Decide(string key, DateTimeOffset now, int retryAfterSeconds)
    {
        ArgumentNullException.ThrowIfNull(key);
        var end = now.AddSeconds(Math.Max(1, retryAfterSeconds));
        lock (gate)
        {
            if (!states.TryGetValue(key, out var state) || now >= state.End)
            {
                // Espera nova: grava, levando o que ficou sem gravar na anterior.
                var carried = state?.Suppressed ?? 0;
                Prune(now);
                states[key] = new State { End = end };
                return new Decision(true, carried);
            }

            if (end > state.End)
            {
                state.End = end;
            }

            if (!state.ViolationRecorded)
            {
                state.ViolationRecorded = true;
                return new Decision(true, 0);
            }

            state.Suppressed++;
            return new Decision(false, state.Suppressed);
        }
    }

    private void Prune(DateTimeOffset now)
    {
        if (states.Count < MaxKeys)
        {
            return;
        }

        foreach (var old in states.Where(s => s.Value.End < now.AddHours(-1)).Select(s => s.Key).ToList())
        {
            states.Remove(old);
        }
    }
}
