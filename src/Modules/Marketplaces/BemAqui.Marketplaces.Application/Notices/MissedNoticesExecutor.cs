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

namespace BemAqui.Marketplaces.Application.Notices;

/// <summary>
/// Executor do pedido <c>notices.missed</c> (MKT-01b CA 9 e 10): a conferência dos avisos que o canal não conseguiu entregar. <b>Uma página por execução</b>, uma
/// chamada ao canal dentro do orçamento da conta; o cursor anda em <c>sync_cursors</c> e, se há mais, o executor enfileira o mesmo pedido de novo. Cada aviso
/// perdido passa pela mesma conferência da rota (formato do recurso por tópico, vendedor da conta, nosso aplicativo) e é registrado como aviso da conta em
/// <c>shared.webhook_events</c> (id da entrega <c>missed:</c> + impressão digital, que junta a repetição): a partir daí, o caminho é o mesmo do aviso que chegou
/// pela rota, e o tópico vira o mesmo pedido de reconsulta. Nenhum dado nasce do aviso. A marca da última conferência só anda no fim, depois de tudo registrado;
/// com falha no meio, a nova tentativa recomeça da página que falhou e o que já foi registrado não se repete.
/// </summary>
public sealed class MissedNoticesExecutor(
    IMarketplacesDb db, ChannelNoticeReader reader, IMarketplaceDirectory directory, WebhookProviderRegistry providers, ITenantScopeFactory scopes,
    TenantContextHolder tenant, IChannelHealth health, IServiceProvider services, TimeProvider clock) : ISyncExecutor
{
    /// <summary>Referência do evento de saúde <c>WebhookGap</c>: um por conta.</summary>
    public const string HealthReference = "notices";

    public string Kind => NoticeSyncKinds.Missed;

    public SyncPriority Priority => SyncPriority.Sweep;

    public IReadOnlyCollection<string> PayloadKeys => [];

    public async Task<SyncExecution> ExecuteAsync(SyncContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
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
        var startedAt = run?.LastRunAt ?? now;
        var state = RunState.Parse(run?.Cursor);
        var result = await context.Connector.ListMissedNoticesAsync(context.Call, app.ClientId, state.Cursor, cancellationToken);
        if (result is null || (result.IsSuccess && result.Value?.Notices is null))
        {
            return SyncExecution.Fail(ConnectorError.Rejected(ConnectorGuard.InvalidValueCode, ConnectorGuard.InvalidValueMessage));
        }

        if (!result.IsSuccess)
        {
            return SyncExecution.Fail(result.Error!);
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
            foreach (var notice in mine)
            {
                var id = Fingerprint(account.Channel, notice);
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
        if (!string.IsNullOrEmpty(next) && next.Length <= RunState.CursorMax && pages < Math.Max(1, limits.MissedNoticeMaxPages) && next != state.Cursor)
        {
            if (run is null)
            {
                run = SyncCursor.Create(accountId, NoticeCursorKinds.Run);
                db.SyncCursors.Add(run);
            }

            run.Advance(RunState.Format(pages, total, next), startedAt);
            await db.SaveChangesAsync(cancellationToken);
            // O serviço de fila depende do catálogo de executores: resolvido só aqui, para não fechar um ciclo na construção.
            var queued = await services.GetRequiredService<ISyncQueue>().EnqueueAsync(
                new SyncEnqueueRequest(accountId, NoticeSyncKinds.Missed, NoticeSyncKinds.MissedKey, SyncRequestOrigin.System), cancellationToken);
            return queued.IsSuccess ? SyncExecution.Ok : SyncExecution.Fail(ConnectorError.Transient());
        }

        // Fim da conferência: tudo registrado. Só agora a marca anda (para o início desta conferência) e a corrida em andamento sai.
        var mark = await db.SyncCursors.FirstOrDefaultAsync(c => c.AccountId == accountId && c.Kind == NoticeCursorKinds.Mark, cancellationToken);
        if (mark is null)
        {
            mark = SyncCursor.Create(accountId, NoticeCursorKinds.Mark);
            db.SyncCursors.Add(mark);
        }

        mark.Advance(null, startedAt);
        if (run is not null)
        {
            db.SyncCursors.Remove(run);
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

    /// <summary>Mensagem neutra do evento de saúde: só a contagem.</summary>
    public static string GapMessage(int count) => count == 1
        ? "1 aviso do canal que não tinha chegado foi recuperado pela conferência e pedido de novo."
        : count.ToString(CultureInfo.InvariantCulture) + " avisos do canal que não tinham chegado foram recuperados pela conferência e pedidos de novo.";

    /// <summary>
    /// Impressão digital do aviso perdido: canal, vendedor, tópico neutro, id do recurso e instante de envio. O mesmo aviso visto em duas conferências (ou na
    /// nova tentativa depois de uma falha) dá o mesmo id de entrega, e o registro de eventos junta.
    /// </summary>
    public static string Fingerprint(string channel, ChannelNotice notice)
    {
        ArgumentNullException.ThrowIfNull(notice);
        var sent = notice.SentAt?.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture) ?? "-";
        var text = string.Join('|', channel, notice.SellerId, notice.Topic, notice.ResourceId, sent);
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

        public static string Format(int pages, int recovered, string cursor) =>
            pages.ToString(CultureInfo.InvariantCulture) + "|" + recovered.ToString(CultureInfo.InvariantCulture) + "|" + cursor;
    }
}

public sealed record MissedNoticesArgs;

/// <summary>
/// Job por tenant da conferência dos avisos perdidos (MKT-01b CA 9), sempre com o <c>tenantId</c>: confere o módulo base no início e, para cada conta conectada
/// cujo canal está liberado (o que já barra a empresa de teste) e guarda avisos perdidos, enfileira um pedido <c>notices.missed</c> quando a última conferência
/// é mais velha que o intervalo do conector. Só enfileira: quem chama o canal é o executor da fila.
/// </summary>
public sealed class MissedNoticesJob(ITenantDirectory directory, ITenantScopeFactory scopes, ILogger<MissedNoticesJob> logger)
    : TenantJob<MissedNoticesArgs>(directory, scopes, logger)
{
    protected override async Task RunAsync(IServiceProvider services, TenantInfo tenant, MissedNoticesArgs args, CancellationToken cancellationToken)
    {
        if (services.GetRequiredService<TenantContextHolder>().Resolved?.IsReleased(ConnectorResolver.BaseModule) != true)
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
        var marks = await db.SyncCursors.AsNoTracking().Where(c => ids.Contains(c.AccountId) && c.Kind == NoticeCursorKinds.Mark && c.LastRunAt != null)
            .ToDictionaryAsync(c => c.AccountId, c => c.LastRunAt!.Value, cancellationToken);
        foreach (var account in accounts)
        {
            var interval = resolver.MissedNoticeIntervalOf(account.Channel) ?? TimeSpan.FromMinutes(30);
            if (marks.TryGetValue(account.Id, out var last) && now - last < interval)
            {
                continue;
            }

            await queue.EnqueueAsync(new SyncEnqueueRequest(account.Id, NoticeSyncKinds.Missed, NoticeSyncKinds.MissedKey, SyncRequestOrigin.System), cancellationToken);
        }
    }
}

/// <summary>Recorrente global da conferência dos avisos perdidos (a cada 10 minutos): um job por tenant ativo com o módulo <c>marketplaces</c> liberado.</summary>
public sealed class MissedNoticesRecurringJob(ITenantDirectory directory, IBackgroundJobClient jobs, ITenantResolver resolver)
    : GlobalRecurringJob<MissedNoticesJob, MissedNoticesArgs>(directory, jobs)
{
    public const string Id = "marketplaces-missed-notices";
    public const string Cron = "*/10 * * * *";

    protected override string Queue => JobQueues.Channels;

    protected override MissedNoticesArgs ArgsFor(TenantInfo tenant) => new();

    protected override async Task<bool> ShouldEnqueueAsync(TenantInfo tenant, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(tenant);
        return (await resolver.FindByIdAsync(tenant.Id, cancellationToken))?.IsReleased(ConnectorResolver.BaseModule) == true;
    }
}
