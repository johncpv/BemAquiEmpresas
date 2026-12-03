using System.Globalization;
using BemAqui.BuildingBlocks.Integration;
using BemAqui.BuildingBlocks.Jobs;
using BemAqui.BuildingBlocks.Notifications;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Identity.Domain;
using Hangfire;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace BemAqui.Identity.Application.ConnectedApps;

/// <summary>
/// Rotinas diárias da conexão (INT-01 CA 14 e regras): aviso 30 dias antes e suspensão aos 12 meses do consentimento; revogação depois de 30 dias
/// com o módulo do aplicativo desligado; tokens, códigos e intenções vencidos ou revogados apagados depois de 30 dias (LGPD).
/// </summary>
public sealed class ConnectedAppMaintenance(IIdentityDb db, AppConnectionLifecycle lifecycle, INotificationService notifications,
    BemAqui.BuildingBlocks.Identity.IUserDirectory users, IAppDefinitions apps, TenantContextHolder tenant, TimeProvider clock, ILogger<ConnectedAppMaintenance> logger)
{
    public static readonly TimeSpan NoticeBefore = TimeSpan.FromDays(30);

    public async Task ReconsentAsync(CancellationToken cancellationToken = default)
    {
        var now = clock.GetUtcNow();
        var open = await db.AppConnections.Where(c => c.Status != AppConnectionStatus.Revoked).ToListAsync(cancellationToken);
        var rows = await db.ConnectedApps.AsNoTracking().ToDictionaryAsync(a => a.Id, cancellationToken);
        var changed = new List<AppConnection>();
        foreach (var connection in open)
        {
            // Por conexão: o módulo, os textos e o link são os do aplicativo dela (INT-06a-1 CA 8). Linha sem definição segue o módulo da própria linha
            // e os textos do Conecta, como antes da INT-06a.
            var row = rows.GetValueOrDefault(connection.AppId);
            var definition = apps.Find(row?.ClientId);
            if (definition is null)
            {
                IntegrationMetrics.DefinitionFallback(logger, row?.ClientId, "reconsent");
            }

            var app = definition ?? apps.Conecta;
            var released = tenant.Resolved?.IsReleased(definition?.RequiredModule ?? row?.RequiredModule ?? app.RequiredModule);
            if (released is { } on)
            {
                connection.MarkModuleOff(!on, now);
                if (connection.ModuleOffSince is { } since && now - since > AppConnection.ModuleOffGrace
                    && await lifecycle.RevokeAsync(connection, AppConnectionReason.ModuleOff, app.Notifications.ModuleOffText, null, notifyOwners: true, cancellationToken))
                {
                    changed.Add(connection);
                    continue;
                }
            }

            if (connection.Status != AppConnectionStatus.Active)
            {
                continue;
            }

            if (connection.ReconsentDueAt <= now)
            {
                if (await lifecycle.SuspendAsync(connection, AppConnectionReason.ReconsentDue, app.Notifications.ReconsentSuspended, cancellationToken))
                {
                    changed.Add(connection);
                }
            }
            else if (connection.ReconsentDueAt - now <= NoticeBefore)
            {
                foreach (var owner in await users.OwnerIdsAsync(cancellationToken))
                {
                    await notifications.NotifyOnceAsync(owner, app.Notifications.Type,
                        string.Format(CultureInfo.InvariantCulture, app.Notifications.ReconsentNoticeFormat, AppConnectionLifecycle.Day(connection.ReconsentDueAt)),
                        app.SettingsPath, "conecta-reconsent:" + connection.Id, cancellationToken);
                }
            }
        }

        await db.SaveChangesAsync(cancellationToken);
        changed.ForEach(lifecycle.AfterSave);
    }

    public async Task PurgeAsync(CancellationToken cancellationToken = default)
    {
        var limit = clock.GetUtcNow() - AppToken.PurgeAfter;
        await db.AppTokens.Where(t => t.ExpiresAt < limit || t.RevokedAt < limit || t.ReplacedAt < limit).ExecuteDeleteAsync(cancellationToken);
        await db.AppAuthorizationCodes.Where(c => c.ExpiresAt < limit).ExecuteDeleteAsync(cancellationToken);
        await db.AppConnectIntents.Where(i => i.ExpiresAt < limit).ExecuteDeleteAsync(cancellationToken);
        // LGPD (ADR 0037 §2): o IP do último uso de conexão revogada há mais de 30 dias sai pela entidade rastreada (auditoria mascarada).
        foreach (var revoked in await db.AppConnections.Where(c => c.RevokedAt < limit && c.LastUsedIp != null).ToListAsync(cancellationToken))
        {
            revoked.ForgetLastUsedIp();
        }

        await db.SaveChangesAsync(cancellationToken);
    }
}

public sealed record ConnectedAppDailyArgs;

/// <summary>Job <c>connected-apps-daily</c> de um tenant: nova autorização (<c>AppReconsentJob</c>) e limpeza (<c>AppTokensPurgeJob</c>).</summary>
[BemAqui.BuildingBlocks.Privacy.PersonalDataPurge(typeof(AppConnection), 30, "IP do último uso apagado 30 dias depois da revogação; enquanto a conexão vale, é a prova do último acesso do aplicativo")]
public sealed class ConnectedAppDailyJob(ITenantDirectory directory, ITenantScopeFactory scopes, ILogger<ConnectedAppDailyJob> logger)
    : TenantJob<ConnectedAppDailyArgs>(directory, scopes, logger)
{
    protected override async Task RunAsync(IServiceProvider services, TenantInfo tenant, ConnectedAppDailyArgs args, CancellationToken cancellationToken)
    {
        var maintenance = services.GetRequiredService<ConnectedAppMaintenance>();
        await maintenance.ReconsentAsync(cancellationToken);
        await maintenance.PurgeAsync(cancellationToken);
    }
}

/// <summary>Recorrente global diário que enfileira a rotina por tenant ativo.</summary>
public sealed class ConnectedAppDailyRecurringJob(ITenantDirectory directory, IBackgroundJobClient jobs)
    : GlobalRecurringJob<ConnectedAppDailyJob, ConnectedAppDailyArgs>(directory, jobs)
{
    public const string Id = "connected-apps-daily";
    public const string Cron = "15 4 * * *";

    protected override string Queue => JobQueues.Maintenance;

    protected override ConnectedAppDailyArgs ArgsFor(TenantInfo tenant) => new();
}
