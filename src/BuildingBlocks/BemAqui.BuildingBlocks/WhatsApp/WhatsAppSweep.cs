using System.Globalization;
using BemAqui.BuildingBlocks.Identity;
using BemAqui.BuildingBlocks.Jobs;
using BemAqui.BuildingBlocks.Notifications;
using BemAqui.BuildingBlocks.Observability;
using BemAqui.BuildingBlocks.Persistence;
using BemAqui.BuildingBlocks.Tenancy;
using Hangfire;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace BemAqui.BuildingBlocks.WhatsApp;

public sealed record WhatsAppSweepArgs;

/// <summary>
/// Varredor <c>whatsapp-sweep</c> (ATD-06a CA 7 e 8), a cada 5 min por tenant: libera as que chegaram na hora (janela, nova tentativa ou dia seguinte
/// ao teto); reenvia uma vez o aviso da <c>Pending</c> sem <c>sent</c> há 15 min; passado o <c>not_after</c>, <c>Failed</c> "O Conecta não confirmou o
/// envio"; e, com mensagem parada no teto do dia, avisa os Proprietários uma vez por dia. Idempotente: concorrência otimista na linha.
/// </summary>
public sealed partial class WhatsAppSweepJob(ITenantDirectory directory, ITenantScopeFactory scopes, ILogger<WhatsAppSweepJob> logger)
    : TenantJob<WhatsAppSweepArgs>(directory, scopes, logger)
{
    public const int BatchSize = 200;

    protected override async Task RunAsync(IServiceProvider services, TenantInfo tenant, WhatsAppSweepArgs args, CancellationToken cancellationToken)
    {
        var db = services.GetRequiredService<BemAquiDbContext>();
        var dispatcher = services.GetRequiredService<WhatsAppDispatcher>();
        var clock = services.GetRequiredService<TimeProvider>();
        var now = clock.GetUtcNow();
        var resendBefore = now - WhatsAppRules.ResendAfter;
        var open = await db.WhatsAppLogs
            .Where(l => ((l.Status == WhatsAppStatus.Queued || l.Status == WhatsAppStatus.Held) && l.ScheduledFor <= now)
                || (l.Status == WhatsAppStatus.Pending && (l.NotAfter < now || (l.Notices < WhatsAppRules.MaxNotices && l.LastNoticeAt <= resendBefore))))
            .OrderBy(l => l.ScheduledFor).Take(BatchSize).ToListAsync(cancellationToken);
        var (released, resent, expired) = (0, 0, 0);
        foreach (var log in open)
        {
            if (log.Status == WhatsAppStatus.Pending)
            {
                if (log.NotAfter < now)
                {
                    log.Fail(WhatsAppRules.NotConfirmedReason);
                    expired++;
                }
                else
                {
                    await dispatcher.NoticeAsync(log, now, cancellationToken);
                    resent++;
                }
            }
            else
            {
                await dispatcher.ReleaseAsync(log, now, cancellationToken);
                if (log.Status == WhatsAppStatus.Pending)
                {
                    released++;
                }
            }
        }

        if (open.Count > 0)
        {
            try
            {
                await db.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateConcurrencyException)
            {
                return; // o Conecta informou no meio: a próxima passada confere de novo
            }

            LogSwept(logger, released, resent, expired, tenant.Key);
        }

        await NotifyCapAsync(services, db, tenant, clock, cancellationToken);
    }

    /// <summary>CA 7: mensagem parada no teto do dia avisa os Proprietários (uma vez por dia) e alerta: envio anormal pode ser abuso.</summary>
    private static async Task NotifyCapAsync(IServiceProvider services, BemAquiDbContext db, TenantInfo tenant, TimeProvider clock, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        if (!await db.WhatsAppLogs.AsNoTracking().AnyAsync(l => l.Status == WhatsAppStatus.Held && l.Error == WhatsAppRules.DailyCapReason && l.ScheduledFor > now, cancellationToken))
        {
            return;
        }

        var day = Time.BusinessTime.Today(clock).ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        await services.GetRequiredService<IAlertSink>().RaiseAsync(
            new Alert(AlertKinds.WhatsApp, tenant.Key, "WhatsApp: limite do dia atingido", null, WhatsAppLinks.Settings), cancellationToken);
        var notifications = services.GetRequiredService<INotificationService>();
        foreach (var owner in await services.GetRequiredService<IUserDirectory>().OwnerIdsAsync(cancellationToken))
        {
            await notifications.NotifyOnceAsync(owner, WhatsAppIntegrationService.CapNotification,
                "O limite diário de WhatsApp foi atingido. As mensagens ficaram para amanhã. Confira se o volume é esperado.", WhatsAppLinks.Settings,
                WhatsAppIntegrationService.CapNotification + ":" + day, cancellationToken);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "WhatsApp: {Released} liberadas, {Resent} avisos reenviados e {Expired} vencidas no tenant {Tenant}.")]
    private static partial void LogSwept(ILogger logger, int released, int resent, int expired, string tenant);
}

/// <summary>Recorrente global a cada 5 minutos, um varredor por tenant ativo.</summary>
public sealed class WhatsAppSweepRecurringJob(ITenantDirectory directory, IBackgroundJobClient jobs)
    : GlobalRecurringJob<WhatsAppSweepJob, WhatsAppSweepArgs>(directory, jobs)
{
    public const string Id = "whatsapp-sweep";
    public const string Cron = "*/5 * * * *";

    protected override string Queue => JobQueues.Maintenance;

    protected override WhatsAppSweepArgs ArgsFor(TenantInfo tenant) => new();
}
