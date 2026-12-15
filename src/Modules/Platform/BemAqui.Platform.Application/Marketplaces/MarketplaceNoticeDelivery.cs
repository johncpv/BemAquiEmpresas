using System.Text.Json;
using BemAqui.BuildingBlocks.Jobs;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.BuildingBlocks.Webhooks;
using BemAqui.Platform.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BemAqui.Platform.Application.Marketplaces;

/// <summary>Resultado de uma rodada do job de entrega (para o log e o teste): só contagens.</summary>
public sealed record NoticeDeliveryRun(int Delivered, int Discarded, int Retried);

/// <summary>
/// Da caixa de entrada à empresa (MKT-00c2 CA 12 a 14, adendo à ADR 0031). Lê as linhas pendentes em lotes (cada linha reservada por um tempo, com
/// <c>FOR UPDATE SKIP LOCKED</c>, para dois trabalhadores nunca pegarem a mesma), acha a empresa dona <b>só pelo índice de vendedores</b> e entrega no banco
/// dela, sempre com o <c>tenantId</c>: a linha em <c>shared.webhook_events</c> (provedor = o canal; conteúdo = os quatro campos e o id do aviso) e a
/// mensagem do outbox na mesma transação. Só depois marca a linha como entregue; repetir a entrega não duplica (o id da entrega é o id da linha).
/// Vendedor desconhecido ou inativo, empresa suspensa e canal sem conector: descartado e contado, sem tocar em banco de empresa. Banco da empresa fora do ar ou
/// com schema defasado: a linha fica pendente e volta com espera crescente; aviso aceito nunca é perdido por indisponibilidade nossa.
/// </summary>
public sealed partial class MarketplaceNoticeDelivery(
    IMarketplaceCatalogDb db,
    ITenantResolver tenants,
    ITenantScopeFactory scopes,
    WebhookProviderRegistry providers,
    MarketplaceNoticeMonitor monitor,
    IServiceProvider services,
    IOptions<MarketplacePlatformOptions> options,
    TimeProvider clock,
    ILogger<MarketplaceNoticeDelivery> logger)
{
    /// <summary>Quanto tempo a linha fica reservada para o trabalhador que a pegou (se ele morrer, a linha volta sozinha depois disso).</summary>
    public static readonly TimeSpan Lease = TimeSpan.FromMinutes(2);

    /// <summary>Teto da espera entre tentativas de entrega.</summary>
    public static readonly TimeSpan MaxBackoff = TimeSpan.FromHours(1);

    /// <summary>Rodadas de lote por execução do job (o resto fica para a próxima).</summary>
    public const int MaxBatchesPerRun = 10;

    public const string ExternalIdPrefix = "inbox:";

    /// <summary>
    /// Prefixo do id da entrega do aviso recuperado pela conferência dos perdidos do aplicativo (MKT-01b2). É o mesmo que a Saúde da empresa conta como
    /// "recuperado" (<c>NoticeSyncKinds.MissedExternalIdPrefix</c> do módulo Canais de venda; o teste confere que são iguais).
    /// </summary>
    public const string MissedExternalIdPrefix = "missed:";

    /// <summary>O id da entrega no banco da empresa: o id da linha, com o prefixo do caminho por onde o aviso veio.</summary>
    public static string ExternalIdOf(MarketplaceNoticeInboxEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return (entry.MissedKey is null ? ExternalIdPrefix : MissedExternalIdPrefix) + entry.Id.ToString("N");
    }

    /// <summary>Espera antes da próxima tentativa: 30 s, 1 min, 2 min... até <see cref="MaxBackoff"/>.</summary>
    public static TimeSpan Backoff(int attempts)
    {
        var exponent = Math.Clamp(attempts - 1, 0, 16);
        var seconds = 30d * Math.Pow(2, exponent);
        return seconds >= MaxBackoff.TotalSeconds ? MaxBackoff : TimeSpan.FromSeconds(seconds);
    }

    /// <summary>O conteúdo gravado no evento do tenant: os quatro campos e o id do aviso (que torna cada aviso único). Nada do corpo original.</summary>
    public static byte[] Payload(MarketplaceNoticeInboxEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, string>
        {
            ["noticeId"] = entry.Id.ToString(),
            ["channel"] = entry.Channel,
            ["sellerId"] = entry.SellerId,
            ["topic"] = entry.Topic,
            ["resourceId"] = entry.ResourceId,
        });
    }

    /// <summary>Trava consultiva da rodada (revisão de segurança M3): uma rodada por vez em todos os processos; a que chega com a trava ocupada sai sem fazer nada.</summary>
    public const long RunLockKey = 0x4D4B_5400_C2L;

    /// <summary>Tempo máximo de uma entrega a uma empresa (banco lento ou fora do ar não prende o trabalhador).</summary>
    public static readonly TimeSpan DeliveryTimeout = TimeSpan.FromSeconds(20);

    /// <summary>Tempo da rodada; passado disso, as linhas ainda reservadas são soltas para a próxima (a reserva de <see cref="Lease"/> nunca vence no meio do lote).</summary>
    public static readonly TimeSpan RunBudget = TimeSpan.FromSeconds(60);

    /// <summary>Espera das linhas adiadas pelo disjuntor da empresa (não conta como tentativa).</summary>
    public static readonly TimeSpan BreakerDelay = TimeSpan.FromSeconds(30);

    public async Task<NoticeDeliveryRun> RunAsync(CancellationToken cancellationToken = default)
    {
        var total = new NoticeDeliveryRun(0, 0, 0);
        // A trava é da sessão: a conexão fica aberta durante a rodada inteira e a trava sai antes de devolvê-la ao pool.
        await db.Database.OpenConnectionAsync(cancellationToken);
        try
        {
            var locked = await db.Database.SqlQuery<bool>($"SELECT pg_try_advisory_lock({RunLockKey}) AS \"Value\"").FirstAsync(cancellationToken);
            if (!locked)
            {
                return total;
            }

            try
            {
                total = await RunBatchesAsync(cancellationToken);
            }
            finally
            {
                await db.Database.SqlQuery<bool>($"SELECT pg_advisory_unlock({RunLockKey}) AS \"Value\"").FirstAsync(CancellationToken.None);
            }
        }
        finally
        {
            await db.Database.CloseConnectionAsync();
        }

        if (total.Delivered + total.Discarded + total.Retried > 0)
        {
            LogRun(logger, total.Delivered, total.Discarded, total.Retried);
        }

        return total;
    }

    private async Task<NoticeDeliveryRun> RunBatchesAsync(CancellationToken cancellationToken)
    {
        var total = new NoticeDeliveryRun(0, 0, 0);
        var started = clock.GetTimestamp();
        // Disjuntor por empresa (M3): a primeira falha de entrega a uma empresa adia as outras linhas dela nesta rodada, sem nova tentativa nem tentativa contada.
        var failedTenants = new HashSet<Guid>();
        for (var batch = 0; batch < MaxBatchesPerRun; batch++)
        {
            var rows = await ClaimAsync(cancellationToken);
            if (rows.Count == 0)
            {
                break;
            }

            for (var i = 0; i < rows.Count; i++)
            {
                if (clock.GetElapsedTime(started) > RunBudget)
                {
                    await ReleaseAsync(rows.Skip(i).Select(r => r.Id).ToList(), cancellationToken);
                    return total;
                }

                var outcome = await DeliverAsync(rows[i], failedTenants, cancellationToken);
                total = outcome switch
                {
                    MarketplaceNoticeStatus.Delivered => total with { Delivered = total.Delivered + 1 },
                    MarketplaceNoticeStatus.Discarded => total with { Discarded = total.Discarded + 1 },
                    _ => total with { Retried = total.Retried + 1 },
                };
            }

            if (rows.Count < BatchSize)
            {
                break;
            }
        }

        return total;
    }

    /// <summary>Solta a reserva das linhas que a rodada não alcançou: voltam a valer já na próxima.</summary>
    private async Task ReleaseAsync(List<Guid> ids, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        await db.MarketplaceNoticeInbox.Where(e => ids.Contains(e.Id) && e.Status == MarketplaceNoticeStatus.Pending)
            .ExecuteUpdateAsync(u => u.SetProperty(e => e.NextAttemptAt, now), cancellationToken);
    }

    private int BatchSize => Math.Clamp(options.Value.Notices.DeliveryBatchSize, 1, 1000);

    /// <summary>Reserva um lote de linhas pendentes vencidas, numa transação curta: o <c>SKIP LOCKED</c> deixa outro trabalhador pegar outras linhas.</summary>
    private async Task<List<MarketplaceNoticeInboxEntry>> ClaimAsync(CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var size = BatchSize;
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var rows = await db.MarketplaceNoticeInbox
            .FromSql($"SELECT * FROM catalog.marketplace_notice_inbox WHERE status = 'Pending' AND next_attempt_at <= {now} ORDER BY received_at LIMIT {size} FOR UPDATE SKIP LOCKED")
            .AsNoTracking().ToListAsync(cancellationToken);
        if (rows.Count > 0)
        {
            var ids = rows.Select(r => r.Id).ToList();
            var leased = now + Lease;
            await db.MarketplaceNoticeInbox.Where(e => ids.Contains(e.Id)).ExecuteUpdateAsync(u => u.SetProperty(e => e.NextAttemptAt, leased), cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
        return rows;
    }

    private async Task<MarketplaceNoticeStatus> DeliverAsync(MarketplaceNoticeInboxEntry row, HashSet<Guid> failedTenants, CancellationToken cancellationToken)
    {
        if (!providers.TryGet(row.Channel, out var provider) || provider.Validator is not ChannelInboxValidator)
        {
            return await DiscardAsync(row, null, NoticeDiscardReasons.UnknownChannel, cancellationToken);
        }

        // CA 14: a empresa vem só do índice (vendedor ativo); nada do aviso decide o tenant.
        var owner = await db.MarketplaceSellerIndex.AsNoTracking()
            .Where(s => s.Channel == row.Channel && s.SellerId == row.SellerId && s.Status == MarketplaceSellerStatus.Active)
            .Select(s => new { s.TenantId, s.AccountId }).FirstOrDefaultAsync(cancellationToken);
        if (owner is null)
        {
            return await DiscardAsync(row, row.Channel, NoticeDiscardReasons.UnknownSeller, cancellationToken);
        }

        var tenant = await tenants.FindByIdAsync(owner.TenantId, cancellationToken);
        if (tenant is null || tenant.Tenant.Status != TenantStatus.Active || !BemAqui.BuildingBlocks.Sandbox.SandboxEffects.IsLive(tenant))
        {
            return await DiscardAsync(row, row.Channel, NoticeDiscardReasons.TenantInactive, cancellationToken);
        }

        if (failedTenants.Contains(owner.TenantId))
        {
            return await PostponeAsync(row, cancellationToken);
        }

        var expected = services.GetService<ITenantSchemaVersion>()?.Expected;
        if (expected is not null && string.CompareOrdinal(tenant.SchemaVersion ?? string.Empty, expected) < 0)
        {
            failedTenants.Add(owner.TenantId);
            return await RetryAsync(row, "schema", cancellationToken);
        }

        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            limit.CancelAfter(DeliveryTimeout);
            await using var scope = await scopes.CreateScopeAsync(tenant.Tenant, limit.Token);
            await scope.ServiceProvider.GetRequiredService<WebhookReceiver>()
                .ReceiveRoutedAsync(provider, ExternalIdOf(row), row.Topic, owner.AccountId, Payload(row), row.ReceivedAt, limit.Token);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            // Banco da empresa fora, conexão recusada, tempo esgotado: tenta de novo depois (CA 13) e as outras linhas da empresa esperam a próxima rodada.
            // Só o tipo do erro vai ao log.
            failedTenants.Add(owner.TenantId);
            return await RetryAsync(row, ex.GetType().Name, cancellationToken);
        }

        var now = clock.GetUtcNow();
        await db.MarketplaceNoticeInbox.Where(e => e.Id == row.Id && e.Status == MarketplaceNoticeStatus.Pending)
            .ExecuteUpdateAsync(u => u.SetProperty(e => e.Status, MarketplaceNoticeStatus.Delivered).SetProperty(e => e.ProcessedAt, now), cancellationToken);
        return MarketplaceNoticeStatus.Delivered;
    }

    private async Task<MarketplaceNoticeStatus> DiscardAsync(MarketplaceNoticeInboxEntry row, string? knownChannel, string reason, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        await db.MarketplaceNoticeInbox.Where(e => e.Id == row.Id && e.Status == MarketplaceNoticeStatus.Pending)
            .ExecuteUpdateAsync(u => u.SetProperty(e => e.Status, MarketplaceNoticeStatus.Discarded).SetProperty(e => e.ProcessedAt, now).SetProperty(e => e.Reason, reason), cancellationToken);
        await monitor.RecordAsync(knownChannel, reason, cancellationToken);
        return MarketplaceNoticeStatus.Discarded;
    }

    /// <summary>Linha de empresa com o disjuntor aberto nesta rodada: volta mais tarde, sem tentar e sem gastar tentativa.</summary>
    private async Task<MarketplaceNoticeStatus> PostponeAsync(MarketplaceNoticeInboxEntry row, CancellationToken cancellationToken)
    {
        var next = clock.GetUtcNow() + BreakerDelay;
        await db.MarketplaceNoticeInbox.Where(e => e.Id == row.Id && e.Status == MarketplaceNoticeStatus.Pending)
            .ExecuteUpdateAsync(u => u.SetProperty(e => e.NextAttemptAt, next), cancellationToken);
        return MarketplaceNoticeStatus.Pending;
    }

    private async Task<MarketplaceNoticeStatus> RetryAsync(MarketplaceNoticeInboxEntry row, string cause, CancellationToken cancellationToken)
    {
        var attempts = row.Attempts + 1;
        if (attempts >= Math.Max(1, options.Value.Notices.MaxDeliveryAttempts))
        {
            // B1: sem retentativa infinita. Descarta com motivo próprio e o monitor dispara o alerta de plataforma.
            LogRetry(logger, row.Channel, attempts, cause);
            return await DiscardAsync(row, row.Channel, NoticeDiscardReasons.MaxAttempts, cancellationToken);
        }

        var next = clock.GetUtcNow() + Backoff(attempts);
        await db.MarketplaceNoticeInbox.Where(e => e.Id == row.Id && e.Status == MarketplaceNoticeStatus.Pending)
            .ExecuteUpdateAsync(u => u.SetProperty(e => e.Attempts, attempts).SetProperty(e => e.NextAttemptAt, next), cancellationToken);
        LogRetry(logger, row.Channel, attempts, cause);
        return MarketplaceNoticeStatus.Pending;
    }

    /// <summary>
    /// Linhas descartadas por vendedor desconhecido (lixo de quem forja avisos) saem em 1 hora, não nos dias de retenção (revisão de segurança M2). As recuperadas
    /// pela conferência dos perdidos (MKT-01b2) não são forjadas e ficam os dias de retenção: a impressão digital guardada impede que a próxima conferência traga
    /// o mesmo aviso de novo enquanto ele está na lista do canal.
    /// </summary>
    public static readonly TimeSpan UnknownSellerRetention = TimeSpan.FromHours(1);

    /// <summary>
    /// Piso da retenção da linha recuperada pela conferência dos perdidos (MKT-01b2, revisão do PR #448, B5): a permanência do aviso na lista do canal (2 dias).
    /// Vale o maior entre este piso e os dias de retenção configurados.
    /// </summary>
    public static readonly TimeSpan MissedRetentionFloor = TimeSpan.FromDays(2);

    /// <summary>Expurgo (CA 19, de hora em hora): apaga as linhas entregues ou descartadas há mais que o prazo configurado, e as de vendedor desconhecido há mais de 1 hora. As pendentes nunca saem por aqui.</summary>
    public async Task<int> PurgeAsync(CancellationToken cancellationToken = default)
    {
        var limit = clock.GetUtcNow() - TimeSpan.FromDays(Math.Max(1, options.Value.Notices.RetentionDays));
        var unknownSellerLimit = clock.GetUtcNow() - UnknownSellerRetention;
        // Recuperada pela conferência (revisão do PR #448, B5): nunca sai antes de a lista do canal soltar o aviso, para a impressão digital segurar a repetição.
        var missedLimit = clock.GetUtcNow() - (TimeSpan.FromDays(Math.Max(1, options.Value.Notices.RetentionDays)) > MissedRetentionFloor
            ? TimeSpan.FromDays(Math.Max(1, options.Value.Notices.RetentionDays)) : MissedRetentionFloor);
        return await db.MarketplaceNoticeInbox
            .Where(e => e.Status != MarketplaceNoticeStatus.Pending && e.ProcessedAt != null
                && (e.MissedKey == null
                    ? e.ProcessedAt < limit || (e.Status == MarketplaceNoticeStatus.Discarded && e.Reason == NoticeDiscardReasons.UnknownSeller && e.ProcessedAt < unknownSellerLimit)
                    : e.ProcessedAt < missedLimit))
            .ExecuteDeleteAsync(cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Avisos de canal: {Delivered} entregues, {Discarded} descartados, {Retried} para tentar de novo")]
    private static partial void LogRun(ILogger logger, int delivered, int discarded, int retried);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Aviso do canal {Channel}: entrega adiada (tentativa {Attempts}, {Cause})")]
    private static partial void LogRetry(ILogger logger, string channel, int attempts, string cause);
}

public sealed record MarketplaceNoticeDeliveryArgs;

/// <summary>Job da plataforma que leva os avisos da caixa de entrada às empresas (CA 12). Roda a cada minuto e também quando a rota recebe um aviso.</summary>
public sealed class MarketplaceNoticeDeliveryJob(MarketplaceNoticeDelivery delivery) : PlatformJob<MarketplaceNoticeDeliveryArgs>
{
    public const string Id = "marketplaces-notice-delivery";
    public const string Cron = "* * * * *";

    public override Task ExecuteAsync(MarketplaceNoticeDeliveryArgs args, CancellationToken cancellationToken) => delivery.RunAsync(cancellationToken);
}

public sealed record MarketplaceNoticePurgeArgs;

/// <summary>Manutenção da plataforma (CA 19), de hora em hora: expurgo da caixa de entrada dos avisos.</summary>
public sealed class MarketplaceNoticePurgeJob(MarketplaceNoticeDelivery delivery) : PlatformJob<MarketplaceNoticePurgeArgs>
{
    public const string Id = "marketplaces-notice-purge";
    public const string Cron = "50 * * * *";

    public override Task ExecuteAsync(MarketplaceNoticePurgeArgs args, CancellationToken cancellationToken) => delivery.PurgeAsync(cancellationToken);
}
