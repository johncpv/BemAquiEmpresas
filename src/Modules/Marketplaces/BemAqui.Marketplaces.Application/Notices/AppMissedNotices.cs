using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using BemAqui.BuildingBlocks.Jobs;
using BemAqui.BuildingBlocks.Observability;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Application.Queue;
using BemAqui.Marketplaces.Domain;
using BemAqui.Platform.Contracts;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BemAqui.Marketplaces.Application.Notices;

/// <summary>Resultado de uma conferência dos avisos perdidos de um aplicativo (para o log e o teste): só o canal, o código da situação e contagens.</summary>
public sealed record MissedNoticeRunResult(string Channel, string Outcome, int Pages = 0, int Queued = 0, int Duplicate = 0, int AlreadyReceived = 0, int Ignored = 0)
{
    public const string Done = "done";
    public const string NotDue = "not_due";
    public const string AppUnavailable = "app_unavailable";
    public const string Disabled = "disabled";
}

/// <summary>
/// A conferência dos avisos perdidos <b>por aplicativo</b> (MKT-01b2, revisão de segurança M1 da MKT-01b). A lista de perdidos do canal é do aplicativo inteiro:
/// lê-la uma vez por conta custava O(contas). Agora é <b>uma</b> conferência por canal, num job de plataforma, com o acesso do <b>dono do aplicativo</b>
/// (<see cref="ChannelAppOwnerAccess"/>, só em memória). Cada aviso passa pela mesma conferência da rota (formato do recurso por tópico, nosso aplicativo,
/// janela do canal) e vai para a <b>caixa de entrada do catálogo</b> com os mesmos quatro campos e a impressão digital; a partir daí o caminho é o do aviso
/// que chegou pela rota: o job de entrega acha a empresa dona <b>só pelo índice de vendedores</b> (vendedor desconhecido é descartado e contado, sem tocar em
/// banco de empresa) e entrega com o <c>tenantId</c>; na empresa, módulo desligado ou conta fora de "Conectada" deixam o aviso "Ignorado". Nada nasce do aviso:
/// ele só pede a reconsulta, com o token da conta dona. Desligada por padrão (<see cref="ChannelQueueOptions.MissedNoticesEnabled"/>) até a MKT-000b
/// confirmar quem pode ler a lista.
/// </summary>
public sealed partial class AppMissedNoticesConference(
    ConnectorRegistry registry, ChannelNoticeReader reader, IMarketplaceDirectory directory, ChannelAppOwnerAccess access,
    IOptions<ChannelQueueOptions> options, IAlertSink alerts, TimeProvider clock, ILogger<AppMissedNoticesConference> logger)
{
    /// <summary>
    /// Reserva da conferência: se o trabalhador morrer no meio, outro pode conferir depois disso. A conferência para e guarda a posição na metade da reserva, e o
    /// fechamento só vale com o token da própria reserva.
    /// </summary>
    public static readonly TimeSpan Lease = TimeSpan.FromMinutes(10);

    /// <summary>Confere todos os canais com lista de perdidos. Com a conferência desligada, não chama o canal nem toca no catálogo.</summary>
    public async Task<IReadOnlyList<MissedNoticeRunResult>> RunAsync(CancellationToken cancellationToken = default)
    {
        var results = new List<MissedNoticeRunResult>();
        foreach (var connector in registry.Connectors.Where(c => c.Capabilities.HasFlag(ConnectorCapabilities.MissedNotifications)).OrderBy(c => c.Channel, StringComparer.Ordinal))
        {
            results.Add(await RunChannelAsync(connector, cancellationToken));
        }

        return results;
    }

    public async Task<MissedNoticeRunResult> RunChannelAsync(IMarketplaceConnector connector, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connector);
        var channel = connector.Channel;
        if (!options.Value.MissedNoticesEnabled)
        {
            return new MissedNoticeRunResult(channel, MissedNoticeRunResult.Disabled);
        }

        var now = clock.GetUtcNow();
        // Aplicativo sem cadastro, fora de "Ativo"/"Em teste" ou pausado pela plataforma (definitivo ou temporário): não chama o canal.
        if (await directory.AppAsync(channel, cancellationToken) is not { ClientId.Length: > 0 } app || app.Status is not ("Active" or "Testing") || app.Paused
            || await directory.AppPausedUntilAsync(channel, now, cancellationToken) is not null)
        {
            return new MissedNoticeRunResult(channel, MissedNoticeRunResult.AppUnavailable);
        }

        var limits = connector.Limits;
        if (await directory.ClaimMissedNoticeRunAsync(channel, limits.MissedNoticeInterval, Lease, now, cancellationToken) is not { } claim)
        {
            return new MissedNoticeRunResult(channel, MissedNoticeRunResult.NotDue);
        }

        var run = new RunContext(connector, app, claim, now);
        try
        {
            return await ConferAsync(run, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            // Só o tipo do erro vai ao log: nunca o token, a resposta do canal ou o vendedor.
            LogFailed(logger, channel, ex.GetType().Name);
            await directory.FailMissedNoticeRunAsync(channel, claim.Token, "error", false, clock.GetUtcNow(), CancellationToken.None);
            return new MissedNoticeRunResult(channel, "error");
        }
    }

    /// <summary>A conferência em andamento: o conector, o aplicativo, a reserva (com o token que fecha só a própria conferência) e o início.</summary>
    private sealed record RunContext(IMarketplaceConnector Connector, MarketplaceAppInfo App, MissedNoticeRunClaim Claim, DateTimeOffset StartedAt)
    {
        public string Channel => Connector.Channel;
    }

    /// <summary>Uma chamada da cota do aplicativo (revisão do PR #448, B2): toda chamada ao canal, inclusive o pedido do acesso do dono, gasta da mesma cota.</summary>
    private async Task<bool> ReserveAsync(RunContext run, CancellationToken cancellationToken)
    {
        if (run.Connector.Limits.CallsPerMinutePerApp is not { } appLimit)
        {
            return true;
        }

        var now = clock.GetUtcNow();
        return await directory.ReserveQuotaAsync(run.Channel, appLimit, 1, SyncPolicy.WindowOf(now), now, cancellationToken) > 0;
    }

    private async Task<MissedNoticeRunResult> ConferAsync(RunContext run, CancellationToken cancellationToken)
    {
        var channel = run.Channel;
        var connector = run.Connector;
        var app = run.App;
        var limits = connector.Limits;
        if (await access.AppAsync(app, cancellationToken) is not { } channelApp)
        {
            return await FailAsync(run, ConnectorError.Rejected(ChannelAppOwnerAccess.SecretMissingCode, "O segredo do aplicativo não está configurado."), false, cancellationToken);
        }

        if (!await ReserveAsync(run, cancellationToken))
        {
            return await FailAsync(run, ConnectorError.RateLimited(ConnectorScope.App), false, cancellationToken, pauseApp: false);
        }

        var maxAccess = app.MaxAccessLifetimeSeconds is { } seconds ? TimeSpan.FromSeconds(seconds) : limits.MaxAccessLifetime;
        var tokens = ConnectorGuard.CheckTokens(await connector.RequestAppAccessAsync(channelApp, cancellationToken), maxAccess, limits.MaxRefreshLifetime, requireRefresh: false);
        if (!tokens.IsSuccess)
        {
            return await FailAsync(run, tokens.Error!, false, cancellationToken);
        }

        // A conferência não é de conta nenhuma: a chamada leva só o acesso do dono do aplicativo (em memória) e os limites do canal.
        var call = new ChannelCall(new ChannelAccountRef(Guid.Empty, string.Empty), ChannelTokenStore.ForFreshTokens(tokens.Value), limits);
        var cursor = run.Claim.Cursor;
        // Posição da última página lida: ao parar no meio, a próxima conferência relê essa página (revisão do PR #448, B4). A lista é por deslocamento e encolhe
        // quando o canal tira avisos; recuar uma página evita pular o que mudou de lugar, e a impressão digital absorve o que for relido.
        var lastRead = cursor;
        var result = new MissedNoticeRunResult(channel, MissedNoticeRunResult.Done);
        var maxPages = Math.Max(1, limits.MissedNoticeMaxPages);
        string? resume;
        while (true)
        {
            // Perto do fim da reserva (revisão do PR #448, B1): para e guarda a posição, para outro trabalhador nunca conferir ao mesmo tempo.
            if (result.Pages > 0 && clock.GetUtcNow() - run.StartedAt >= Lease / 2)
            {
                resume = lastRead;
                break;
            }

            if (!await ReserveAsync(run, cancellationToken))
            {
                // Cota do aplicativo esgotada (ou aplicativo pausado): o que já foi lido fica; a próxima conferência continua daqui.
                resume = result.Pages == 0 ? cursor : lastRead;
                break;
            }

            var page = await connector.ListMissedNoticesAsync(call, app.ClientId, cursor, cancellationToken);
            if (page is null || (page.IsSuccess && page.Value?.Notices is null))
            {
                return await FailAsync(run, ConnectorError.Rejected(ConnectorGuard.InvalidValueCode, ConnectorGuard.InvalidValueMessage), false, cancellationToken);
            }

            if (!page.IsSuccess)
            {
                // Posição gravada recusada pelo conector (fora da forma): a próxima recomeça do início da lista (revisão de segurança B4 da MKT-01b).
                var badCursor = cursor is not null && page.Error is ConnectorError.RejectedError { Code: ConnectorGuard.InvalidValueCode };
                return await FailAsync(run, page.Error!, badCursor, cancellationToken);
            }

            lastRead = cursor;
            result = await RouteAsync(channel, app.ClientId, limits.MissedNoticeWindow, page.Value.Notices, result with { Pages = result.Pages + 1 }, cancellationToken);
            var next = page.Value.NextCursor;
            if (string.IsNullOrEmpty(next) || next.Length > MissedNoticeKeys.CursorMax || next == cursor)
            {
                resume = null;
                break;
            }

            cursor = next;
            if (result.Pages >= maxPages)
            {
                // Teto de páginas (revisão de segurança M1 da MKT-01b): a posição fica guardada e a próxima conferência continua dali, relendo a última página.
                resume = lastRead;
                break;
            }
        }

        if (!await directory.FinishMissedNoticeRunAsync(channel, run.Claim.Token, resume, result.Queued, run.StartedAt, clock.GetUtcNow(), cancellationToken))
        {
            // A reserva venceu e outro trabalhador a pegou: o que foi gravado na caixa de entrada vale (a impressão digital junta); a marca fica com o outro.
            LogLeaseLost(logger, channel);
        }

        LogDone(logger, channel, result.Pages, result.Queued, result.Duplicate, result.AlreadyReceived, result.Ignored);
        return result;
    }

    /// <summary>
    /// Cada aviso: a mesma conferência da rota (formato do recurso por tópico, nosso aplicativo) e a janela do canal; depois, a caixa de entrada com a impressão
    /// digital. Nada aqui consulta o índice de vendedores nem abre banco de empresa: a empresa é decidida pelo job de entrega.
    /// </summary>
    private async Task<MissedNoticeRunResult> RouteAsync(
        string channel, string appId, TimeSpan window, IReadOnlyList<ChannelNotice> notices, MissedNoticeRunResult result, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var oldest = now - window;
        var foundOn = DateOnly.FromDateTime(now.UtcDateTime);
        foreach (var notice in notices)
        {
            if (!reader.IsValid(channel, notice) || (notice.AppId is not null && !string.Equals(notice.AppId, appId, StringComparison.Ordinal))
                || (notice.SentAt is { } sent && sent < oldest))
            {
                result = result with { Ignored = result.Ignored + 1 };
                continue;
            }

            var key = MissedNoticeKeys.Fingerprint(channel, notice, foundOn);
            var since = notice.SentAt is { } at && at <= now ? at : oldest;
            result = await directory.EnqueueMissedNoticeAsync(channel, notice.SellerId, notice.Topic, notice.ResourceId, key, since, now, cancellationToken) switch
            {
                MissedNoticeOutcome.Queued => result with { Queued = result.Queued + 1 },
                MissedNoticeOutcome.AlreadyReceived => result with { AlreadyReceived = result.AlreadyReceived + 1 },
                _ => result with { Duplicate = result.Duplicate + 1 },
            };
        }

        return result;
    }

    private async Task<MissedNoticeRunResult> FailAsync(RunContext run, ConnectorError error, bool resetCursor, CancellationToken cancellationToken, bool pauseApp = true)
    {
        var channel = run.Channel;
        var code = ErrorCode(error);
        LogFailed(logger, channel, code);
        await directory.FailMissedNoticeRunAsync(channel, run.Claim.Token, code, resetCursor, clock.GetUtcNow(), cancellationToken);
        var now = clock.GetUtcNow();
        switch (error)
        {
            case ConnectorError.RateLimitedError { Scope: ConnectorScope.App } limited when pauseApp:
            {
                // Limite do aplicativo (revisão do PR #448, B2): pausa o aplicativo para todas as empresas pelo tempo pedido, dentro do piso e do teto, como a fila.
                var settings = options.Value;
                var wait = SyncPolicy.ClampRetryAfter(limited.RetryAfter, TimeSpan.FromSeconds(settings.RetryAfterFloorSeconds), TimeSpan.FromSeconds(settings.RetryAfterCeilingSeconds),
                    TimeSpan.FromSeconds(settings.RetryAfterCeilingSeconds));
                await directory.PauseAppAsync(channel, now + wait, "rate_limited", SyncPolicy.WindowOf(now), run.Connector.Limits.CallsPerMinutePerApp ?? 0, cancellationToken);
                break;
            }

            case ConnectorError.AppUnauthorizedError:
            case ConnectorError.RejectedError { Code: ChannelAppOwnerAccess.SecretMissingCode }:
                // Credencial do aplicativo recusada ou ausente (revisão do PR #448, B2): alerta de plataforma, um por canal (o mesmo da MKT-00b1). Sem token, sem segredo.
                await alerts.RaiseAsync(new Alert(AlertKinds.MarketplaceApp, "canal:" + channel,
                    "A conferência dos avisos perdidos do canal " + channel + " não conseguiu o acesso do dono do aplicativo (" + code + ").", "canal=" + channel + "; codigo=" + code), cancellationToken);
                break;
        }

        return new MissedNoticeRunResult(channel, code);
    }

    /// <summary>O código do erro que vai ao catálogo e ao log: de uma lista fixa, nunca texto do canal.</summary>
    public static string ErrorCode(ConnectorError? error) => error switch
    {
        ConnectorError.AppUnauthorizedError => "app_unauthorized",
        ConnectorError.UnauthorizedError => "unauthorized",
        ConnectorError.RateLimitedError => "rate_limited",
        ConnectorError.NotFoundError => "not_found",
        ConnectorError.TransientError => "transient",
        ConnectorError.RejectedError { Code: ChannelAppOwnerAccess.SecretMissingCode } => ChannelAppOwnerAccess.SecretMissingCode,
        ConnectorError.RejectedError { Code: ConnectorGuard.InvalidValueCode } => "invalid_response",
        _ => "refused",
    };

    [LoggerMessage(Level = LogLevel.Information, Message = "Avisos perdidos do canal {Channel}: {Pages} páginas, {Queued} na caixa de entrada, {Duplicate} repetidos, {AlreadyReceived} já recebidos, {Ignored} fora da conferência")]
    private static partial void LogDone(ILogger logger, string channel, int pages, int queued, int duplicate, int alreadyReceived, int ignored);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Avisos perdidos do canal {Channel}: a reserva da conferência venceu antes do fim; a marca fica com quem a pegou")]
    private static partial void LogLeaseLost(ILogger logger, string channel);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Avisos perdidos do canal {Channel}: conferência não concluída ({Code})")]
    private static partial void LogFailed(ILogger logger, string channel, string code);
}

/// <summary>Regras puras da conferência dos perdidos (testadas em unidade).</summary>
public static class MissedNoticeKeys
{
    /// <summary>Tamanho máximo da posição na lista que se guarda (o que passar disso é tratado como fim da lista).</summary>
    public const int CursorMax = 80;

    /// <summary>
    /// Impressão digital do aviso perdido (revisão de segurança B1 da MKT-01b): canal, vendedor, tópico neutro, id do recurso e o que separa um aviso de outro do
    /// mesmo recurso — o id do aviso no canal, quando vem; senão o instante de envio; sem nenhum dos dois, o dia (UTC) em que a conferência achou o aviso. O
    /// mesmo aviso visto em duas conferências dá a mesma impressão digital, e a caixa de entrada guarda uma linha só.
    /// </summary>
    public static string Fingerprint(string channel, ChannelNotice notice, DateOnly foundOn)
    {
        ArgumentNullException.ThrowIfNull(notice);
        var distinct = ChannelValues.IsExternalId(notice.NoticeId) ? "id:" + notice.NoticeId
            : notice.SentAt is { } sent ? "sent:" + sent.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture)
            : "found:" + foundOn.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var text = string.Join('|', channel, notice.SellerId, notice.Topic, notice.ResourceId, distinct);
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..32];
    }
}

/// <summary>
/// O tipo de pedido <c>notices.missed</c> da conferência por conta, substituída pela conferência por aplicativo (MKT-01b2). Fica registrado só para que um
/// pedido que tenha sobrado na fila conclua sem chamar o canal.
/// </summary>
public sealed class RetiredMissedNoticesExecutor : ISyncExecutor
{
    public string Kind => NoticeSyncKinds.Missed;

    public SyncPriority Priority => SyncPriority.Sweep;

    public IReadOnlyCollection<string> PayloadKeys => [];

    public Task<SyncExecution> ExecuteAsync(SyncContext context, CancellationToken cancellationToken) => Task.FromResult(SyncExecution.Ok);
}

public sealed record AppMissedNoticesArgs;

/// <summary>
/// Job de plataforma da conferência dos avisos perdidos (MKT-01b2), a cada 10 minutos: uma conferência por aplicativo, quando o intervalo do conector venceu.
/// Não abre banco de empresa: só lê o canal e grava na caixa de entrada do catálogo; quem leva cada aviso à empresa, com o <c>tenantId</c>, é o job de entrega.
/// </summary>
public sealed class AppMissedNoticesJob(AppMissedNoticesConference conference) : PlatformJob<AppMissedNoticesArgs>
{
    /// <summary>O mesmo id do recorrente da conferência por conta: o registro na subida troca o antigo por este.</summary>
    public const string Id = "marketplaces-missed-notices";
    public const string Cron = "*/10 * * * *";

    public override Task ExecuteAsync(AppMissedNoticesArgs args, CancellationToken cancellationToken) => conference.RunAsync(cancellationToken);
}
