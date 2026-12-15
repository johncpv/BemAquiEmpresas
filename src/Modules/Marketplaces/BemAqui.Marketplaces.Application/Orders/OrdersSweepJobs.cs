using BemAqui.BuildingBlocks.Jobs;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Application.Queue;
using BemAqui.Marketplaces.Domain;
using Hangfire;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace BemAqui.Marketplaces.Application.Orders;

public sealed record OrdersSweepArgs;

/// <summary>
/// MKT-01f CA 3: a nota entregue e ainda "Aguardando o canal aceitar a nota" depois do prazo do conector abre o alerta "O canal ainda não aceitou a nota" (uma vez
/// por pedido: alerta já aberto não é gravado de novo) e pede uma releitura do pedido. Nunca reenvia a nota. Prazo zero: o canal responde na hora, sem alerta.
/// </summary>
public static class ChannelInvoiceAcceptanceSweep
{
    public const int PerRun = 50;

    public static async Task RunAsync(IMarketplacesDb db, ISyncQueue queue, IChannelHealth health, Guid accountId, string channelName, TimeSpan wait, DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (wait <= TimeSpan.Zero)
        {
            return;
        }

        var limit = now - wait;
        var overdue = await db.ChannelOrders.AsNoTracking()
            .Where(o => o.AccountId == accountId && o.InvoiceSendStatus == ChannelInvoiceSendStatus.Sent && o.InvoiceSentAt != null && o.InvoiceSentAt <= limit
                && !db.HealthEvents.Any(e => e.AccountId == accountId && e.Kind == HealthKinds.OrderInvoiceNotAccepted && e.Reference == o.ExternalId && e.ResolvedAt == null))
            .OrderBy(o => o.InvoiceSentAt).ThenBy(o => o.Id).Take(PerRun).Include(o => o.Members).ToListAsync(cancellationToken);
        foreach (var order in overdue)
        {
            await health.RecordAsync(accountId, HealthKinds.OrderInvoiceNotAccepted, order.ExternalId, HealthSeverity.Warning,
                "Pedido " + order.ExternalId + ": o canal ainda não aceitou a nota. Confira a nota no " + channelName + " (abre em outra aba); o sistema não reenvia sozinho.",
                cancellationToken);
            await queue.EnqueueAsync(new SyncEnqueueRequest(accountId, OrderSyncKinds.Fetch, order.FetchKey(), SyncRequestOrigin.System), cancellationToken);
        }
    }
}

/// <summary>
/// Varredura periódica de pedidos por tenant (MKT-00j1 revisão M6): o aviso do canal pode se perder; para cada conta conectada, com o canal liberado e
/// "Importar pedidos" ligada, enfileira <c>orders.sweep</c> (junta com a que já estiver na fila). Só enfileira; quem chama o canal é a fila. Confere o módulo.
/// </summary>
public sealed class OrdersSweepJob(ITenantDirectory directory, ITenantScopeFactory scopes, ILogger<OrdersSweepJob> logger)
    : TenantJob<OrdersSweepArgs>(directory, scopes, logger)
{
    protected override async Task RunAsync(IServiceProvider services, TenantInfo tenant, OrdersSweepArgs args, CancellationToken cancellationToken)
    {
        if (services.GetRequiredService<TenantContextHolder>().Resolved?.IsReleased(ConnectorResolver.BaseModule) != true)
        {
            return;
        }

        var db = services.GetRequiredService<IMarketplacesDb>();
        var resolver = services.GetRequiredService<ConnectorResolver>();
        var queue = services.GetRequiredService<ISyncQueue>();
        var finance = services.GetRequiredService<TenantContextHolder>().Resolved?.IsReleased(ChannelOrderFeesService.FinanceModule) == true;
        var oldest = services.GetRequiredService<TimeProvider>().GetUtcNow().AddDays(-OrderSyncKinds.FeesRetryDays);
        var accounts = await db.ChannelAccounts.AsNoTracking().Where(a => a.Status == ChannelAccountStatus.Connected && a.ImportOrdersEnabled)
            .Select(a => new { a.Id, a.Channel }).ToListAsync(cancellationToken);
        foreach (var account in accounts.Where(a => resolver.IsChannelReleased(a.Channel)))
        {
            await queue.EnqueueAsync(new SyncEnqueueRequest(account.Id, OrderSyncKinds.Sweep, OrderSyncKinds.SweepKey, SyncRequestOrigin.System), cancellationToken);

            // MKT-00l CA 6: os pedidos importados com "Tarifas a confirmar" (ou ainda sem tarifas) pedem as tarifas de novo; ao conseguir, regravam. Revisão B2: com o
            // Financeiro liberado, também o pedido pago que ficou sem título (a gravação falhou). Só os dos últimos FeesRetryDays dias e com teto por vez.
            var pending = await db.ChannelOrders.AsNoTracking()
                .Where(o => o.AccountId == account.Id && o.ImportState == ChannelOrderImportState.Imported && o.OrderedAt >= oldest
                    && o.Status != ChannelOrderStatus.Cancelled && o.Status != ChannelOrderStatus.Returned
                    && (o.FeesState != ChannelOrderFeesState.Informed
                        || (finance && o.ReceivableId == null && o.SalesOrderId != null && o.Status != ChannelOrderStatus.PendingPayment)))
                .OrderBy(o => o.FeesFetchedAt).ThenBy(o => o.Id).Take(OrderSyncKinds.FeesRetryPerRun).Select(o => o.ExternalId).ToListAsync(cancellationToken);
            foreach (var externalId in pending)
            {
                await queue.EnqueueAsync(new SyncEnqueueRequest(account.Id, OrderSyncKinds.Fees, externalId, SyncRequestOrigin.System), cancellationToken);
            }

            // MKT-01i CA 7: as ocorrências (reclamação, devolução, mediação) dos pedidos pagos na janela do canal, em voltas com intervalo; canal sem ocorrências, nada.
            await ChannelIncidentSweep.EnqueueAsync(db, queue, account.Id, resolver.IncidentWindowOf(account.Channel), resolver.IncidentSweepIntervalOf(account.Channel),
                services.GetRequiredService<TimeProvider>().GetUtcNow(), cancellationToken);

            // MKT-01f CA 3: nota entregue que o canal ainda não aceitou depois do prazo do conector: o alerta abre uma vez e o pedido é relido; nada é reenviado.
            await ChannelInvoiceAcceptanceSweep.RunAsync(db, queue, services.GetRequiredService<IChannelHealth>(), account.Id, resolver.NameOf(account.Channel),
                resolver.InvoiceAcceptanceWaitOf(account.Channel), services.GetRequiredService<TimeProvider>().GetUtcNow(), cancellationToken);
        }

        // MKT-00j2 CA 10 e 11: o prazo do "Aguardando vínculo" e a reserva do "Vendido sem saldo" (o aviso de disponível pode não ter saído).
        var followUp = services.GetRequiredService<ChannelOrderFollowUp>();
        await followUp.DeadlinesAsync(cancellationToken);
        await followUp.RecheckStockAsync(cancellationToken: cancellationToken);
        // Revisão M3 e M4: pendências que o cancelamento do pedido de venda resolve e reserva do espelho presa.
        await followUp.SettleCancelledSalesAsync(cancellationToken);
        await followUp.ReleaseStrandedAsync(cancellationToken);
        // MKT-00k1 CA 18: reclamação e mediação perto do prazo de resposta avisam quem responde.
        await services.GetRequiredService<ChannelIncidentRecorder>().DeadlinesAsync(cancellationToken);
    }
}

/// <summary>Recorrente global (a cada 30 minutos) da varredura de pedidos: um job por tenant ativo com o módulo <c>marketplaces</c> liberado, com o id do tenant.</summary>
public sealed class OrdersSweepRecurringJob(ITenantDirectory directory, IBackgroundJobClient jobs, ITenantResolver resolver)
    : GlobalRecurringJob<OrdersSweepJob, OrdersSweepArgs>(directory, jobs)
{
    public const string Id = "marketplaces-orders-sweep";
    public const string Cron = "*/30 * * * *";

    protected override string Queue => JobQueues.Channels;

    protected override OrdersSweepArgs ArgsFor(TenantInfo tenant) => new();

    protected override async Task<bool> ShouldEnqueueAsync(TenantInfo tenant, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(tenant);
        return (await resolver.FindByIdAsync(tenant.Id, cancellationToken))?.IsReleased(ConnectorResolver.BaseModule) == true;
    }
}
