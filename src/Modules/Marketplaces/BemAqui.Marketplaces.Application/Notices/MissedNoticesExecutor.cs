using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using BemAqui.BuildingBlocks.Jobs;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.BuildingBlocks.Webhooks;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Application.Queue;
using BemAqui.Marketplaces.Domain;
using BemAqui.Platform.Contracts;
using Hangfire;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BemAqui.Marketplaces.Application.Notices;

/// <summary>O que o executor faz com uma falha da lista de perdidos (revisão de segurança M2 e B4).</summary>
public enum MissedFailureAction
{
    /// <summary>Falha passageira, limite ou credencial da conta: a fila trata (nova tentativa, renovação).</summary>
    Retry,

    /// <summary>Recusa permanente do canal (4xx de autorização ou escopo, não encontrado): conta como tentativa e espera o intervalo, sem falha aberta.</summary>
    Refused,

    /// <summary>O conector recusou o cursor gravado (fora da forma): a conferência em andamento é apagada e recomeça do zero.</summary>
    ResetCursor,
}

/// <summary>
/// Executor do pedido <c>notices.missed</c> (MKT-01b CA 9 e 10): a conferência dos avisos que o canal não conseguiu entregar. <b>Desligada por padrão</b>
/// (<see cref="ChannelQueueOptions.MissedNoticesEnabled"/>, revisão de segurança M1). <b>Uma página por execução</b>, uma chamada ao canal dentro do orçamento
/// da conta; o cursor anda em <c>sync_cursors</c> e, se há mais, o executor enfileira o mesmo pedido de novo. Cada aviso perdido passa pela mesma conferência
/// da rota (formato do recurso por tópico, vendedor da conta, nosso aplicativo) e é registrado como aviso da conta em <c>shared.webhook_events</c> (id da
/// entrega <c>missed:</c> + impressão digital, que junta a repetição): a partir daí, o caminho é o mesmo do aviso que chegou pela rota, e o tópico vira o
/// mesmo pedido de reconsulta. Nenhum dado nasce do aviso. A marca da última conferência só anda no fim, depois de tudo registrado; com falha no meio, a nova
/// tentativa recomeça da página que falhou e o que já foi registrado não se repete. No teto de páginas a conferência fecha e a posição fica na marca: a
/// próxima continua dali (M1). Recusa permanente do canal conta como tentativa (M2); cursor gravado fora da forma recomeça do zero (B4).
/// </summary>
public sealed class MissedNoticesExecutor(
    IMarketplacesDb db, ChannelNoticeReader reader, IMarketplaceDirectory directory, WebhookProviderRegistry providers, ITenantScopeFactory scopes,
    TenantContextHolder tenant, IChannelHealth health, IServiceProvider services, IOptions<ChannelQueueOptions> options, TimeProvider clock) : ISyncExecutor
{
    /// <summary>Referência do evento de saúde <c>WebhookGap</c>: um por conta.</summary>
    public const string HealthReference = "notices";

    public string Kind => NoticeSyncKinds.Missed;

    public SyncPriority Priority => SyncPriority.Sweep;

    public IReadOnlyCollection<string> PayloadKeys => [];

    public async Task<SyncExecution> ExecuteAsync(SyncContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (!options.Value.MissedNoticesEnabled)
        {
            // Desligada (M1): pedido que sobrou na fila conclui sem chamar o canal.
            return SyncExecution.Ok;
        }

        var accountId = context.Call.Account.AccountId;
        var account = await db.ChannelAccounts.AsNoTracking().Where(a => a.Id == accountId && a.Status == ChannelAccountStatus.Connected)
            .Select(a => new { a.Channel, a.SellerId }).FirstOrDefaultAsync(cancellationToken);
        if (account is null || !context.Connector.Capabilities.HasFlag(ConnectorCapabilities.MissedNotifications) || tenant.Tenant is not { } info
            || !providers.TryGet(account.Channel, out var provider))
        {
            return SyncExecution.Ok;
        }

        if (await directory.AppAsync(account.Channel, cancellationToken) is not { ClientId.Length: > 0 } app)
        {
            return SyncExecution.Ok;
        }

        var now = clock.GetUtcNow();
        var run = await db.SyncCursors.FirstOrDefaultAsync(c => c.AccountId == accountId && c.Kind == NoticeCursorKinds.Run, cancellationToken);
        var mark = await db.SyncCursors.FirstOrDefaultAsync(c => c.AccountId == accountId && c.Kind == NoticeCursorKinds.Mark, cancellationToken);
        var startedAt = run?.LastRunAt ?? now;
        // Sem conferência em andamento, a nova começa de onde a anterior parou no teto de páginas (posição guardada na marca), ou do início.
        var state = run is not null ? RunState.Parse(run.Cursor) : RunState.Resume(mark?.Cursor);
        var result = await context.Connector.ListMissedNoticesAsync(context.Call, app.ClientId, state.Cursor, cancellationToken);
        if (result is null || (result.IsSuccess && result.Value?.Notices is null))
        {
            return SyncExecution.Fail(ConnectorError.Rejected(ConnectorGuard.InvalidValueCode, ConnectorGuard.InvalidValueMessage));
        }

        if (!result.IsSuccess)
        {
            return await FailedAsync(accountId, result.Error!, state.Cursor is not null, run, mark, now, cancellationToken);
        }

        var limits = context.Call.Limits;
        var oldest = now - limits.MissedNoticeWindow;
        var mine = result.Value.Notices.Where(n => reader.IsValid(account.Channel, n) && n.SellerId == account.SellerId
            && (n.AppId is null || string.Equals(n.AppId, app.ClientId, StringComparison.Ordinal)) && (n.SentAt is null || n.SentAt >= oldest)).ToList();
        var recovered = 0;
        if (mine.Count > 0)
        {
            // Escopo próprio: a gravação do aviso (e o outbox dele) não divide o rastreamento com o pedido que a fila está executando.
            await using var scope = await scopes.CreateScopeAsync(info, cancellationToken);
            var receiver = scope.ServiceProvider.GetRequiredService<WebhookReceiver>();
            var foundOn = DateOnly.FromDateTime(now.UtcDateTime);
            foreach (var notice in mine)
            {
                var id = Fingerprint(account.Channel, notice, foundOn);
                var outcome = await receiver.ReceiveRoutedAsync(provider, NoticeSyncKinds.MissedExternalIdPrefix + id, notice.Topic, accountId, Payload(id, account.Channel, notice), now, cancellationToken);
                if (outcome.Result == WebhookReceiveResult.Accepted)
                {
                    recovered++;
                }
            }
        }

        var pages = state.Pages + 1;
        var total = state.Recovered + recovered;
        var next = result.Value.NextCursor;
        var hasNext = !string.IsNullOrEmpty(next) && next.Length <= RunState.CursorMax && next != state.Cursor;
        if (hasNext && pages < Math.Max(1, limits.MissedNoticeMaxPages))
        {
            if (run is null)
            {
                run = SyncCursor.Create(accountId, NoticeCursorKinds.Run);
                db.SyncCursors.Add(run);
            }

            run.Advance(RunState.Format(pages, total, next!), startedAt);
            await db.SaveChangesAsync(cancellationToken);
            // O serviço de fila depende do catálogo de executores: resolvido só aqui, para não fechar um ciclo na construção.
            var queued = await services.GetRequiredService<ISyncQueue>().EnqueueAsync(
                new SyncEnqueueRequest(accountId, NoticeSyncKinds.Missed, NoticeSyncKinds.MissedKey, SyncRequestOrigin.System), cancellationToken);
            return queued.IsSuccess ? SyncExecution.Ok : SyncExecution.Fail(ConnectorError.Transient());
        }

        // Fim da conferência (lista lida até o fim ou teto de páginas): tudo registrado. Só agora a marca anda (para o início desta conferência) e a corrida em
        // andamento sai. No teto, a posição do canal fica na marca e a próxima conferência continua dali (M1); no fim da lista, a próxima recomeça do início.
        if (mark is null)
        {
            mark = SyncCursor.Create(accountId, NoticeCursorKinds.Mark);
            db.SyncCursors.Add(mark);
        }

        mark.Advance(hasNext ? next : null, startedAt);
        if (run is not null)
        {
            db.SyncCursors.Remove(run);
        }

        if (await db.SyncCursors.FirstOrDefaultAsync(c => c.AccountId == accountId && c.Kind == NoticeCursorKinds.Attempt, cancellationToken) is { } attempt)
        {
            db.SyncCursors.Remove(attempt);
        }

        await db.SaveChangesAsync(cancellationToken);
        if (total > 0)
        {
            await health.RecordAsync(accountId, HealthKinds.WebhookGap, HealthReference, HealthSeverity.Info, GapMessage(total), cancellationToken);
        }
        else
        {
            await health.ResolveAsync(accountId, HealthKinds.WebhookGap, HealthReference, cancellationToken);
        }

        return SyncExecution.Ok;
    }

    /// <summary>
    /// A falha da lista de perdidos: recusa permanente conta como tentativa e conclui o pedido sem falha aberta (M2); cursor gravado recusado apaga a conferência
    /// em andamento e a posição guardada, para a próxima tentativa recomeçar do zero (B4); o resto volta para a fila. Em nenhum caso o evento <c>WebhookGap</c>
    /// fecha (B2).
    /// </summary>
    private async Task<SyncExecution> FailedAsync(
        Guid accountId, ConnectorError error, bool hadCursor, SyncCursor? run, SyncCursor? mark, DateTimeOffset now, CancellationToken cancellationToken)
    {
        switch (Classify(error, hadCursor))
        {
            case MissedFailureAction.Refused:
            {
                var attempt = await db.SyncCursors.FirstOrDefaultAsync(c => c.AccountId == accountId && c.Kind == NoticeCursorKinds.Attempt, cancellationToken);
                if (attempt is null)
                {
                    attempt = SyncCursor.Create(accountId, NoticeCursorKinds.Attempt);
                    db.SyncCursors.Add(attempt);
                }

                attempt.Advance(null, now);
                await db.SaveChangesAsync(cancellationToken);
                return SyncExecution.Ok;
            }

            case MissedFailureAction.ResetCursor:
                if (run is not null)
                {
                    db.SyncCursors.Remove(run);
                }

                if (mark is { Cursor: not null })
                {
                    mark.Advance(null, mark.LastRunAt ?? now);
                }

                await db.SaveChangesAsync(cancellationToken);
                return SyncExecution.Fail(error);

            default:
                return SyncExecution.Fail(error);
        }
    }

    /// <summary>
    /// Classifica a falha (M2 e B4): o valor fora da forma com um cursor gravado é o cursor recusado (recomeça do zero); recusa do canal (<c>Rejected</c> que não
    /// é o valor fora da forma, ou não encontrado) é permanente e conta como tentativa; o resto (passageira, limite, credencial da conta, resposta fora da
    /// forma sem cursor) volta para a fila.
    /// </summary>
    public static MissedFailureAction Classify(ConnectorError error, bool hadCursor) => error switch
    {
        ConnectorError.RejectedError { Code: ConnectorGuard.InvalidValueCode } when hadCursor => MissedFailureAction.ResetCursor,
        ConnectorError.RejectedError { Code: ConnectorGuard.InvalidValueCode } => MissedFailureAction.Retry,
        ConnectorError.RejectedError or ConnectorError.NotFoundError => MissedFailureAction.Refused,
        _ => MissedFailureAction.Retry,
    };

    /// <summary>Mensagem neutra do evento de saúde: só a contagem.</summary>
    public static string GapMessage(int count) => count == 1
        ? "1 aviso do canal que não tinha chegado foi recuperado pela conferência e pedido de novo."
        : count.ToString(CultureInfo.InvariantCulture) + " avisos do canal que não tinham chegado foram recuperados pela conferência e pedidos de novo.";

    /// <summary>
    /// Impressão digital do aviso perdido (revisão de segurança B1): canal, vendedor, tópico neutro, id do recurso e o que separa um aviso de outro do mesmo
    /// recurso — o id do aviso no canal, quando vem; senão o instante de envio; sem nenhum dos dois, o dia (UTC) em que a conferência achou o aviso, para que
    /// avisos diferentes do mesmo recurso não se juntem por toda a permanência do registro. O mesmo aviso visto em duas conferências (ou na nova tentativa
    /// depois de uma falha) dá o mesmo id de entrega, e o registro de eventos junta.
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

    /// <summary>O conteúdo do evento: os mesmos quatro campos e o id do aviso que a entrega pela rota grava. Nada do que o canal mandou além disso.</summary>
    public static byte[] Payload(string noticeId, string channel, ChannelNotice notice)
    {
        ArgumentNullException.ThrowIfNull(notice);
        return JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, string>
        {
            ["noticeId"] = noticeId,
            ["channel"] = channel,
            ["sellerId"] = notice.SellerId,
            ["topic"] = notice.Topic,
            ["resourceId"] = notice.ResourceId,
        });
    }

    /// <summary>A conferência em andamento: páginas lidas, avisos recuperados e o cursor do canal. Texto fora da forma recomeça do zero.</summary>
    internal sealed record RunState(int Pages, int Recovered, string? Cursor)
    {
        public const int CursorMax = 80;

        public static RunState Parse(string? text)
        {
            var parts = text?.Split('|', 3);
            return parts is { Length: 3 } && int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var pages)
                && int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var recovered) && parts[2].Length is > 0 and <= CursorMax
                ? new RunState(pages, recovered, parts[2])
                : new RunState(0, 0, null);
        }

        /// <summary>Conferência nova: começa da posição guardada na marca (teto de páginas atingido na anterior), ou do início.</summary>
        public static RunState Resume(string? cursor) => new(0, 0, cursor is { Length: > 0 and <= CursorMax } ? cursor : null);

        public static string Format(int pages, int recovered, string cursor) =>
            pages.ToString(CultureInfo.InvariantCulture) + "|" + recovered.ToString(CultureInfo.InvariantCulture) + "|" + cursor;
    }
}

public sealed record MissedNoticesArgs;

/// <summary>
/// Job por tenant da conferência dos avisos perdidos (MKT-01b CA 9), sempre com o <c>tenantId</c>: confere a chave da conferência (desligada por padrão, M1) e o
/// módulo base no início e, para cada conta conectada cujo canal está liberado (o que já barra a empresa de teste) e guarda avisos perdidos, enfileira um
/// pedido <c>notices.missed</c> quando a última conferência, ou a última tentativa recusada pelo canal (M2), é mais velha que o intervalo do conector. Só
/// enfileira: quem chama o canal é o executor da fila.
/// </summary>
public sealed class MissedNoticesJob(ITenantDirectory directory, ITenantScopeFactory scopes, ILogger<MissedNoticesJob> logger)
    : TenantJob<MissedNoticesArgs>(directory, scopes, logger)
{
    /// <summary>A conta é devida quando nem a última conferência fechada nem a última tentativa recusada estão dentro do intervalo.</summary>
    public static bool IsDue(DateTimeOffset? lastMark, DateTimeOffset? lastAttempt, DateTimeOffset now, TimeSpan interval)
    {
        var last = lastMark is null ? lastAttempt : lastAttempt is null ? lastMark : (lastMark > lastAttempt ? lastMark : lastAttempt);
        return last is null || now - last.Value >= interval;
    }

    protected override async Task RunAsync(IServiceProvider services, TenantInfo tenant, MissedNoticesArgs args, CancellationToken cancellationToken)
    {
        if (!services.GetRequiredService<IOptions<ChannelQueueOptions>>().Value.MissedNoticesEnabled
            || services.GetRequiredService<TenantContextHolder>().Resolved?.IsReleased(ConnectorResolver.BaseModule) != true)
        {
            return;
        }

        var db = services.GetRequiredService<IMarketplacesDb>();
        var resolver = services.GetRequiredService<ConnectorResolver>();
        var queue = services.GetRequiredService<ISyncQueue>();
        var now = services.GetRequiredService<TimeProvider>().GetUtcNow();
        var accounts = (await db.ChannelAccounts.AsNoTracking().Where(a => a.Status == ChannelAccountStatus.Connected).Select(a => new { a.Id, a.Channel }).ToListAsync(cancellationToken))
            .Where(a => resolver.IsChannelReleased(a.Channel) && resolver.SupportsMissedNotices(a.Channel)).ToList();
        if (accounts.Count == 0)
        {
            return;
        }

        var ids = accounts.Select(a => a.Id).ToList();
        var cursors = await db.SyncCursors.AsNoTracking()
            .Where(c => ids.Contains(c.AccountId) && (c.Kind == NoticeCursorKinds.Mark || c.Kind == NoticeCursorKinds.Attempt) && c.LastRunAt != null)
            .Select(c => new { c.AccountId, c.Kind, c.LastRunAt }).ToListAsync(cancellationToken);
        foreach (var account in accounts)
        {
            var interval = resolver.MissedNoticeIntervalOf(account.Channel) ?? TimeSpan.FromMinutes(30);
            var mark = cursors.FirstOrDefault(c => c.AccountId == account.Id && c.Kind == NoticeCursorKinds.Mark)?.LastRunAt;
            var attempt = cursors.FirstOrDefault(c => c.AccountId == account.Id && c.Kind == NoticeCursorKinds.Attempt)?.LastRunAt;
            if (!IsDue(mark, attempt, now, interval))
            {
                continue;
            }

            await queue.EnqueueAsync(new SyncEnqueueRequest(account.Id, NoticeSyncKinds.Missed, NoticeSyncKinds.MissedKey, SyncRequestOrigin.System), cancellationToken);
        }
    }
}

/// <summary>
/// Recorrente global da conferência dos avisos perdidos (a cada 10 minutos): um job por tenant ativo com o módulo <c>marketplaces</c> liberado. Com a
/// conferência desligada (padrão, M1), não enfileira nada.
/// </summary>
public sealed class MissedNoticesRecurringJob(ITenantDirectory directory, IBackgroundJobClient jobs, ITenantResolver resolver, IOptions<ChannelQueueOptions> options)
    : GlobalRecurringJob<MissedNoticesJob, MissedNoticesArgs>(directory, jobs)
{
    public const string Id = "marketplaces-missed-notices";
    public const string Cron = "*/10 * * * *";

    protected override string Queue => JobQueues.Channels;

    protected override MissedNoticesArgs ArgsFor(TenantInfo tenant) => new();

    protected override async Task<bool> ShouldEnqueueAsync(TenantInfo tenant, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(tenant);
        return options.Value.MissedNoticesEnabled && (await resolver.FindByIdAsync(tenant.Id, cancellationToken))?.IsReleased(ConnectorResolver.BaseModule) == true;
    }
}
