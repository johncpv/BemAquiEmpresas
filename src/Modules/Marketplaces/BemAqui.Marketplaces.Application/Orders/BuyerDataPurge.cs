using BemAqui.BuildingBlocks.Jobs;
using BemAqui.BuildingBlocks.Messaging;
using BemAqui.BuildingBlocks.Persistence.Auditing;
using BemAqui.BuildingBlocks.Privacy;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.BuildingBlocks.Time;
using BemAqui.Marketplaces.Application.Queue;
using BemAqui.Marketplaces.Domain;
using BemAqui.Parties.Contracts;
using BemAqui.Sales.Contracts;
using BemAqui.SharedKernel;
using Hangfire;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace BemAqui.Marketplaces.Application.Orders;

/// <summary>Ponto de falha injetável entre os passos da eliminação (só os testes de falha e retomada o usam; em produção não faz nada).</summary>
public interface IBuyerDataPurgeCheckpoint
{
    Task ReachedAsync(string step, Guid orderId, CancellationToken cancellationToken);
}

public sealed class NoBuyerDataPurgeCheckpoint : IBuyerDataPurgeCheckpoint
{
    public Task ReachedAsync(string step, Guid orderId, CancellationToken cancellationToken) => Task.CompletedTask;
}

/// <summary>Resultado de uma rodada (para o log e os testes; só contagens, nunca o dado).</summary>
public sealed record BuyerDataPurgeRun(int Scheduled, int Purged, int Failed, int PartiesMinimized);

/// <summary>
/// Eliminação do dado do comprador (MKT-00o CA 7 a 12). Marca o dia (<see cref="ChannelOrder.BuyerDataPurgeAfter"/>) dos pedidos que chegaram a uma situação final e
/// elimina os vencidos: primeiro a entrega no pedido de venda (Vendas), depois o dado do canal no espelho, uma linha de auditoria sem o dado e, por fim, o terceiro
/// criado pelo módulo, quando nada mais no ERP o usa. Só apaga: nunca chama o canal, não cancela nota, não mexe em título nem em estoque. Cada pedido é um passo
/// à parte: o que falhar fica para a rodada seguinte e conta na Saúde; o que já saiu não volta para a lista (idempotente).
/// </summary>
public sealed partial class BuyerDataPurger(
    IMarketplacesDb db,
    IExternallyPaidOrders salesOrders,
    IChannelBuyers buyers,
    IAuditWriter audit,
    IChannelHealth health,
    IBuyerDataPurgeCheckpoint checkpoint,
    TimeProvider clock,
    ILogger<BuyerDataPurger> logger)
{
    public const string PurgedAction = "BuyerDataPurged";
    public const int BatchSize = 500;
    public static string FailedText(string number) => $"Não foi possível eliminar o dado do comprador do pedido {number}. A eliminação tenta de novo amanhã.";

    /// <summary>Rodada diária: marca o dia dos pedidos finais e elimina os vencidos.</summary>
    public async Task<BuyerDataPurgeRun> RunAsync(CancellationToken cancellationToken = default)
    {
        var scheduled = await ScheduleAsync(cancellationToken);
        var today = BusinessTime.Today(clock);
        var due = await db.ChannelOrders.AsNoTracking()
            .Where(o => o.BuyerDataPurgedAt == null && o.BuyerDataPurgeAfter != null && o.BuyerDataPurgeAfter <= today)
            .OrderBy(o => o.BuyerDataPurgeAfter).ThenBy(o => o.Id).Select(o => new { o.Id, o.AccountId, o.ExternalId }).Take(BatchSize).ToListAsync(cancellationToken);
        var purged = 0;
        var failed = 0;
        var touched = new HashSet<Guid>();
        foreach (var item in due)
        {
            try
            {
                if (await PurgeAsync(item.Id, force: false, keepFiscalOverride: null, cancellationToken) is { } party)
                {
                    touched.Add(party);
                }

                purged++;
                await health.ResolveAsync(item.AccountId, HealthKinds.BuyerDataPurgeFailed, item.ExternalId, cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                failed++;
                db.ChangeTracker.Clear();
                LogFailed(logger, item.Id, ex.GetType().Name);
                await health.RecordAsync(item.AccountId, HealthKinds.BuyerDataPurgeFailed, item.ExternalId, HealthSeverity.Warning,
                    FailedText(item.ExternalId), cancellationToken);
            }
        }

        var minimized = await MinimizePartiesAsync(touched, cancellationToken);
        LogRun(logger, scheduled, purged, failed, minimized);
        return new BuyerDataPurgeRun(scheduled, purged, failed, minimized);
    }

    /// <summary>
    /// CA 7: o dia da eliminação = dia do fato (no fuso da empresa) + prazo da empresa. Pedido com ocorrência aberta fica sem dia (espera); o prazo novo vale
    /// para os pedidos ainda não eliminados.
    /// </summary>
    public async Task<int> ScheduleAsync(CancellationToken cancellationToken = default)
    {
        var settings = await db.ChannelOrderSettings.AsNoTracking().FirstOrDefaultAsync(cancellationToken) ?? ChannelOrderSettings.Default();
        var final = BuyerDataRetention.Final.ToList();
        var changed = 0;
        Guid? after = null;
        while (true)
        {
            var query = db.ChannelOrders.Include(o => o.Pendings)
                .Where(o => o.BuyerDataPurgedAt == null && o.BuyerAnonymizedAt == null && final.Contains(o.Status));
            if (after is { } last)
            {
                query = query.Where(o => o.Id.CompareTo(last) > 0);
            }

            var page = await query.OrderBy(o => o.Id).Take(BatchSize).ToListAsync(cancellationToken);
            if (page.Count == 0)
            {
                break;
            }

            foreach (var order in page)
            {
                var fact = BuyerDataRetention.FactAt(order);
                var day = fact is { } at ? BuyerDataRetention.PurgeAfter(DateOnly.FromDateTime(BusinessTime.ToBusiness(at).DateTime), settings.BuyerDataRetentionDays) : (DateOnly?)null;
                if (order.ScheduleBuyerDataPurge(day))
                {
                    changed++;
                }
            }

            await db.SaveChangesAsync(cancellationToken);
            db.ChangeTracker.Clear();
            after = page[^1].Id;
        }

        return changed;
    }

    /// <summary>
    /// CA 8: elimina um pedido. <paramref name="force"/>: sem olhar o dia (pedido do titular, CA 12). <paramref name="keepFiscalOverride"/>: nulo segue a nota do
    /// pedido; falso tira também o dado fiscal (o titular teve nome e documento anonimizados). Devolve o terceiro do pedido quando ele pode ser minimizado depois.
    /// </summary>
    public async Task<Guid?> PurgeAsync(Guid orderId, bool force, bool? keepFiscalOverride, CancellationToken cancellationToken = default)
    {
        var order = await db.ChannelOrders.FirstOrDefaultAsync(o => o.Id == orderId, cancellationToken);
        if (order is null || order.BuyerDataPurgedAt is not null)
        {
            return null;
        }

        if (!force && (order.BuyerDataPurgeAfter is not { } day || day > BusinessTime.Today(clock)))
        {
            return null;
        }

        var hadBuyer = order.BuyerExternalId is not null;
        var party = order.BuyerPartyId;
        if (order.SalesOrderId is { } salesOrderId)
        {
            await salesOrders.PurgeDeliveryDataAsync([salesOrderId], cancellationToken);
        }

        await checkpoint.ReachedAsync("sales_purged", order.Id, cancellationToken);
        var keepFiscal = keepFiscalOverride ?? BuyerDataRetention.KeepsFiscal(order);
        order.PurgeBuyerData(keepFiscal && BuyerDataRetention.KeepsFiscal(order), clock.GetUtcNow());
        await db.SaveChangesAsync(cancellationToken);
        await audit.RecordEventAsync(nameof(ChannelOrder), order.Id.ToString(), PurgedAction, new Dictionary<string, object?>
        {
            ["escopo"] = order.BuyerDataFiscalKept ? "Apelido, id no canal e entrega (o dado fiscal segue a guarda da nota)" : "Todo o dado do comprador",
            ["pedido"] = order.ExternalId,
        }, cancellationToken);
        await checkpoint.ReachedAsync("order_purged", order.Id, cancellationToken);

        // O comprador "sem-id" é um cadastro só para todos os pedidos sem id do comprador: nunca é minimizado.
        return hadBuyer && !order.BuyerDataFiscalKept ? party : null;
    }

    /// <summary>
    /// CA 9 (S-8): só terceiro criado pelo módulo, e só quando todos os pedidos do canal dele foram eliminados sem nota e nada mais no ERP o usa (outro pedido de
    /// venda, venda, título, orçamento: Vendas e os provedores de uso de Terceiros dizem). O terceiro que já existia (origem diferente) nunca é tocado.
    /// </summary>
    private async Task<int> MinimizePartiesAsync(HashSet<Guid> parties, CancellationToken cancellationToken)
    {
        if (parties.Count == 0)
        {
            return 0;
        }

        var ids = parties.ToList();
        var blocked = await db.ChannelOrders.AsNoTracking()
            .Where(o => o.BuyerPartyId != null && ids.Contains(o.BuyerPartyId.Value) && (o.BuyerDataPurgedAt == null || o.BuyerDataFiscalKept))
            .Select(o => o.BuyerPartyId!.Value).Distinct().ToListAsync(cancellationToken);
        var candidates = ids.Except(blocked).ToList();
        if (candidates.Count == 0)
        {
            return 0;
        }

        var others = await salesOrders.CustomersWithOtherSalesAsync(candidates, SalesOrderOrigin.Marketplace, cancellationToken);
        var free = candidates.Where(c => !others.Contains(c)).ToList();
        return free.Count == 0 ? 0 : (await buyers.MinimizeAsync(free, cancellationToken)).Count;
    }

    [LoggerMessage(EventId = 7301, Level = LogLevel.Warning, Message = "Eliminação do dado do comprador falhou no pedido {OrderId} ({Error}); tenta de novo amanhã")]
    private static partial void LogFailed(ILogger logger, Guid orderId, string error);

    [LoggerMessage(EventId = 7302, Level = LogLevel.Information, Message = "Eliminação do dado do comprador: {Scheduled} marcados, {Purged} eliminados, {Failed} com falha, {Minimized} terceiros minimizados")]
    private static partial void LogRun(ILogger logger, int scheduled, int purged, int failed, int minimized);
}

public sealed record BuyerDataPurgeArgs;

/// <summary>
/// Job diário por tenant (CA 8 e 11): marca e elimina. <b>Única exceção</b> à regra "módulo desligado, nenhum job roda" (revisão §7, ADR 0060 §1): roda com o módulo
/// <c>marketplaces</c> desligado, a conta desconectada ou o canal não liberado, porque só apaga, nunca chama o canal, e o prazo continua correndo.
/// </summary>
[PersonalDataPurge(typeof(ChannelOrder), BuyerDataRetention.DefaultDays, "Dado do comprador e entrega eliminados no prazo da empresa (30 a 365 dias) depois do fato; com nota, o dado fiscal segue a guarda fiscal")]
public sealed class BuyerDataPurgeJob(ITenantDirectory directory, ITenantScopeFactory scopes, ILogger<BuyerDataPurgeJob> logger)
    : TenantJob<BuyerDataPurgeArgs>(directory, scopes, logger)
{
    protected override async Task RunAsync(IServiceProvider services, TenantInfo tenant, BuyerDataPurgeArgs args, CancellationToken cancellationToken) =>
        await services.GetRequiredService<BuyerDataPurger>().RunAsync(cancellationToken);
}

/// <summary>Recorrente global diário (fila de manutenção): um job por tenant ativo, com o id do tenant. Não filtra pelo módulo (CA 11; ver <see cref="BuyerDataPurgeJob"/>).</summary>
public sealed class BuyerDataPurgeRecurringJob(ITenantDirectory directory, IBackgroundJobClient jobs)
    : GlobalRecurringJob<BuyerDataPurgeJob, BuyerDataPurgeArgs>(directory, jobs)
{
    public const string Id = "marketplaces-buyer-data-purge";
    public const string Cron = "40 3 * * *";

    protected override string Queue => JobQueues.Maintenance;

    protected override BuyerDataPurgeArgs ArgsFor(TenantInfo tenant) => new();
}

/// <summary>
/// Titular anonimizado (CA 12, LGPD-01b): aplica a mesma eliminação nos pedidos do canal do terceiro, sem esperar o prazo. Respeita a guarda fiscal: com nota, o
/// dado fiscal só sai quando o titular teve nome e documento anonimizados (<see cref="SubjectAnonymized.IdentityRemoved"/>). O terceiro é da LGPD (não minimiza).
/// </summary>
public sealed class BuyerDataSubjectAnonymizedConsumer(IMarketplacesDb db, BuyerDataPurger purger) : IIntegrationEventConsumer<SubjectAnonymized>
{
    public async Task HandleAsync(SubjectAnonymized integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        if (integrationEvent.SubjectType != PersonalDataSubjectKind.Party)
        {
            return;
        }

        var party = integrationEvent.PartyId ?? integrationEvent.SubjectId;
        var orders = await db.ChannelOrders.AsNoTracking().Where(o => o.BuyerPartyId == party && o.BuyerDataPurgedAt == null)
            .Select(o => o.Id).ToListAsync(cancellationToken);
        foreach (var id in orders)
        {
            await purger.PurgeAsync(id, force: true, keepFiscalOverride: integrationEvent.IdentityRemoved ? false : null, cancellationToken);
        }
    }
}
