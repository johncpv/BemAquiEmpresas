using BemAqui.BuildingBlocks.Jobs;
using BemAqui.BuildingBlocks.Messaging;
using BemAqui.BuildingBlocks.Persistence.Auditing;
using BemAqui.BuildingBlocks.Privacy;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.BuildingBlocks.Time;
using BemAqui.Fiscal.Contracts;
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
public sealed record BuyerDataPurgeRun(int Scheduled, int Purged, int Failed, int PartiesMinimized, int CustodyEnded = 0);

/// <summary>
/// Eliminação do dado do comprador (MKT-00o CA 7 a 12). Marca o dia (<see cref="ChannelOrder.BuyerDataPurgeAfter"/>) dos pedidos encerrados e elimina os
/// vencidos: primeiro a entrega no pedido de venda (Vendas), depois o dado do canal no espelho com a linha de auditoria na mesma transação e, por fim, o terceiro
/// criado pelo módulo, quando nada mais no ERP o usa. Pedido com nota autorizada (o Fiscal diz, na hora) guarda o dado fiscal até o fim da guarda fiscal, quando a
/// segunda passada o tira e reavalia o terceiro. Só apaga: nunca chama o canal, não cancela nota, não mexe em título nem em estoque. Cada pedido é um passo à
/// parte: o que falhar fica para a rodada seguinte e conta na Saúde; o que já saiu não volta para a lista (idempotente).
/// </summary>
public sealed partial class BuyerDataPurger(
    IMarketplacesDb db,
    IExternallyPaidOrders salesOrders,
    IChannelBuyers buyers,
    IOutgoingInvoices invoices,
    IAuditWriter audit,
    IChannelHealth health,
    IBuyerDataPurgeCheckpoint checkpoint,
    TimeProvider clock,
    ILogger<BuyerDataPurger> logger,
    BemAqui.BuildingBlocks.Attachments.AttachmentService attachments)
{
    public const string PurgedAction = "BuyerDataPurged";
    public const string CustodyEndedAction = "BuyerFiscalDataPurged";
    public const int BatchSize = 500;

    /// <summary>Referência da Saúde para a falha da minimização dos terceiros (uma por conta).</summary>
    public const string PartiesReference = "terceiros";

    public static string FailedText(string number) => $"Não foi possível eliminar o dado do comprador do pedido {number}. A eliminação tenta de novo amanhã.";

    public const string PartiesFailedText = "Não foi possível eliminar o cadastro dos compradores sem uso. A eliminação tenta de novo amanhã.";

    /// <summary>Rodada diária: marca o dia dos pedidos, elimina os vencidos, encerra a guarda fiscal vencida e minimiza os terceiros sem uso.</summary>
    public async Task<BuyerDataPurgeRun> RunAsync(CancellationToken cancellationToken = default)
    {
        var scheduled = await ScheduleAsync(cancellationToken);
        var today = BusinessTime.Today(clock);
        var due = await db.ChannelOrders.AsNoTracking()
            .Where(o => o.BuyerDataPurgedAt == null && o.BuyerDataPurgeAfter != null && o.BuyerDataPurgeAfter <= today)
            .OrderBy(o => o.BuyerDataPurgeAfter).ThenBy(o => o.Id).Select(o => new { o.Id, o.AccountId, o.ExternalId }).Take(BatchSize).ToListAsync(cancellationToken);
        var purged = 0;
        var failed = 0;
        foreach (var item in due)
        {
            if (await StepAsync(item.AccountId, item.ExternalId, item.Id, () => PurgeAsync(item.Id, force: false, keepFiscalOverride: null, cancellationToken), cancellationToken))
            {
                purged++;
            }
            else
            {
                failed++;
            }
        }

        var custody = await db.ChannelOrders.AsNoTracking()
            .Where(o => o.BuyerDataFiscalKept && o.BuyerDataFiscalKeptUntil != null && o.BuyerDataFiscalKeptUntil < today)
            .OrderBy(o => o.BuyerDataFiscalKeptUntil).ThenBy(o => o.Id).Select(o => new { o.Id, o.AccountId, o.ExternalId }).Take(BatchSize).ToListAsync(cancellationToken);
        var ended = 0;
        foreach (var item in custody)
        {
            if (await StepAsync(item.AccountId, item.ExternalId, item.Id, () => EndCustodyAsync(item.Id, cancellationToken), cancellationToken))
            {
                ended++;
            }
            else
            {
                failed++;
            }
        }

        var minimized = await MinimizePartiesAsync(cancellationToken);
        LogRun(logger, scheduled, purged, failed, minimized);
        return new BuyerDataPurgeRun(scheduled, purged, failed, minimized, ended);
    }

    private async Task<bool> StepAsync(Guid accountId, string externalId, Guid orderId, Func<Task> step, CancellationToken cancellationToken)
    {
        try
        {
            await step();
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            db.ChangeTracker.Clear();
            LogFailed(logger, orderId, ex.GetType().Name);
            await health.RecordAsync(accountId, HealthKinds.BuyerDataPurgeFailed, externalId, HealthSeverity.Warning, FailedText(externalId), cancellationToken);
            return false;
        }
    }

    /// <summary>
    /// CA 7: o dia da eliminação = dia do fato (no fuso da empresa) + prazo da empresa; com o pedido do titular, o dia do fato (revisão M7). O fato do pedido
    /// enviado e nunca entregue e o do pedido parado vêm do adendo S-7 da ADR 0037 (revisão M5). Pedido com ocorrência aberta fica sem dia (espera); o prazo novo
    /// vale para os pedidos ainda não eliminados.
    /// </summary>
    public async Task<int> ScheduleAsync(CancellationToken cancellationToken = default)
    {
        var settings = await db.ChannelOrderSettings.AsNoTracking().FirstOrDefaultAsync(cancellationToken) ?? ChannelOrderSettings.Default();
        var changed = 0;
        Guid? after = null;
        while (true)
        {
            var query = db.ChannelOrders.Include(o => o.Pendings).Where(o => o.BuyerDataPurgedAt == null);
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
                var day = fact is { } at ? BuyerDataRetention.PurgeDay(order, DateOnly.FromDateTime(BusinessTime.ToBusiness(at).DateTime), settings.BuyerDataRetentionDays) : (DateOnly?)null;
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
    /// CA 8: elimina um pedido. <paramref name="force"/>: sem olhar o dia (pedido do titular com o pedido já encerrado, CA 12); no pedido já eliminado, só repassa
    /// a entrega do pedido de venda e, com <paramref name="keepFiscalOverride"/> falso, tira o dado fiscal. <paramref name="keepFiscalOverride"/>: nulo pergunta ao
    /// Fiscal (nota autorizada e não cancelada do pedido de venda ou da venda, revisão M3); falso tira também o dado fiscal (o titular teve nome e documento
    /// anonimizados). A auditoria vai na mesma transação do espelho (revisão B5) e a Saúde do pedido sai pelo estado dele.
    /// </summary>
    public async Task PurgeAsync(Guid orderId, bool force, bool? keepFiscalOverride, CancellationToken cancellationToken = default)
    {
        var order = await db.ChannelOrders.FirstOrDefaultAsync(o => o.Id == orderId, cancellationToken);
        if (order is null)
        {
            return;
        }

        if (order.BuyerDataPurgedAt is not null)
        {
            // Revisão M1: defesa extra; nenhum XML de fora fica com o conteúdo depois da eliminação.
            await attachments.RemoveContentAsync(ChannelExternalInvoiceService.AttachmentOwner, [order.Id], ChannelExternalInvoiceService.PurgedMarker, cancellationToken);
            await db.SaveChangesAsync(cancellationToken);
            if (force)
            {
                if (order.SalesOrderId is { } done)
                {
                    await salesOrders.PurgeDeliveryDataAsync([done], cancellationToken);
                }

                if (keepFiscalOverride == false && order.EndFiscalCustody())
                {
                    await audit.RecordEventAsync(nameof(ChannelOrder), order.Id.ToString(), CustodyEndedAction, Details(order, "Nome, documento e endereço fiscal (titular anonimizado)"), cancellationToken);
                }
            }

            await health.ResolveAsync(order.AccountId, HealthKinds.BuyerDataPurgeFailed, order.ExternalId, cancellationToken);
            return;
        }

        if (!force && (order.BuyerDataPurgeAfter is not { } day || day > BusinessTime.Today(clock)))
        {
            return;
        }

        if (order.SalesOrderId is { } salesOrderId)
        {
            await salesOrders.PurgeDeliveryDataAsync([salesOrderId], cancellationToken);
        }

        await checkpoint.ReachedAsync("sales_purged", order.Id, cancellationToken);
        DateOnly? keptUntil = null;
        if (keepFiscalOverride != false && await invoices.AuthorizedIssuedOnAsync(order.SalesOrderId, order.SaleId, cancellationToken) is { } issuedOn)
        {
            keptUntil = FiscalCustody.Until(issuedOn);
        }

        // MKT-00p3: o XML da nota emitida por fora tem nome, documento e endereço do comprador e sai junto, mesmo com a guarda fiscal do pedido: a guarda desse
        // XML é do sistema que emitiu a nota (premissa registrada na story). A linha do anexo fica com o marcador.
        // Revisão M2: todos os anexos do dono deste pedido (o vigente e qualquer um que a troca não tenha apagado).
        await attachments.RemoveContentAsync(ChannelExternalInvoiceService.AttachmentOwner, [order.Id], ChannelExternalInvoiceService.PurgedMarker, cancellationToken);

        order.PurgeBuyerData(keptUntil, clock.GetUtcNow());
        // B5: o espelho e a linha de auditoria gravam juntos (o RecordEventAsync grava o que está pendente no contexto).
        await audit.RecordEventAsync(nameof(ChannelOrder), order.Id.ToString(), PurgedAction,
            Details(order, order.BuyerDataFiscalKept ? "Apelido, id no canal e entrega (o dado fiscal segue a guarda da nota)" : "Todo o dado do comprador"), cancellationToken);
        await checkpoint.ReachedAsync("order_purged", order.Id, cancellationToken);
        await health.ResolveAsync(order.AccountId, HealthKinds.BuyerDataPurgeFailed, order.ExternalId, cancellationToken);
    }

    /// <summary>Revisão M4: a guarda fiscal venceu: sai o dado fiscal e o terceiro volta para a minimização.</summary>
    private async Task EndCustodyAsync(Guid orderId, CancellationToken cancellationToken)
    {
        var order = await db.ChannelOrders.FirstOrDefaultAsync(o => o.Id == orderId, cancellationToken);
        if (order is null || !order.EndFiscalCustody())
        {
            return;
        }

        await audit.RecordEventAsync(nameof(ChannelOrder), order.Id.ToString(), CustodyEndedAction, Details(order, "Nome, documento e endereço fiscal (fim da guarda fiscal)"), cancellationToken);
        await health.ResolveAsync(order.AccountId, HealthKinds.BuyerDataPurgeFailed, order.ExternalId, cancellationToken);
    }

    private static Dictionary<string, object?> Details(ChannelOrder order, string scope) => new() { ["escopo"] = scope, ["pedido"] = order.ExternalId };

    /// <summary>
    /// CA 9 (S-8), revisão M6: os candidatos saem de uma consulta, não da rodada — terceiro de pedido eliminado sem guarda fiscal e ainda não avaliado. Fica só o
    /// que tem todos os pedidos do canal eliminados sem guarda fiscal e nada mais no ERP o usa (outro pedido de venda, venda, título, orçamento, nota na guarda
    /// fiscal: Vendas e os provedores de uso de Terceiros dizem). O terceiro que já existia (sem a marca de comprador do canal) e o "sem-id" nunca são tocados.
    /// Falha vai para a Saúde de cada conta e a próxima rodada tenta de novo.
    /// </summary>
    private async Task<int> MinimizePartiesAsync(CancellationToken cancellationToken)
    {
        var rows = await db.ChannelOrders.AsNoTracking()
            .Where(o => o.BuyerPartyId != null && o.BuyerDataPurgedAt != null && !o.BuyerDataFiscalKept && o.BuyerPartyCheckedAt == null)
            .OrderBy(o => o.Id).Select(o => new { PartyId = o.BuyerPartyId!.Value, o.AccountId }).Take(BatchSize).ToListAsync(cancellationToken);
        if (rows.Count == 0)
        {
            return 0;
        }

        var accounts = rows.Select(r => r.AccountId).Distinct().ToList();
        try
        {
            var candidates = rows.Select(r => r.PartyId).Distinct().ToList();
            var blocked = await db.ChannelOrders.AsNoTracking()
                .Where(o => o.BuyerPartyId != null && candidates.Contains(o.BuyerPartyId.Value) && (o.BuyerDataPurgedAt == null || o.BuyerDataFiscalKept))
                .Select(o => o.BuyerPartyId!.Value).Distinct().ToListAsync(cancellationToken);
            var free = candidates.Except(blocked).ToList();
            var others = free.Count == 0 ? new HashSet<Guid>() : await salesOrders.CustomersWithOtherSalesAsync(free, SalesOrderOrigin.Marketplace, cancellationToken);
            await checkpoint.ReachedAsync("parties_minimize", Guid.Empty, cancellationToken);
            var toMinimize = free.Where(c => !others.Contains(c)).ToList();
            var minimized = toMinimize.Count == 0 ? 0 : (await buyers.MinimizeAsync(toMinimize, cancellationToken)).Count;

            var now = clock.GetUtcNow();
            var checkedOrders = await db.ChannelOrders
                .Where(o => o.BuyerPartyId != null && candidates.Contains(o.BuyerPartyId.Value) && o.BuyerDataPurgedAt != null && !o.BuyerDataFiscalKept && o.BuyerPartyCheckedAt == null)
                .ToListAsync(cancellationToken);
            foreach (var order in checkedOrders)
            {
                order.MarkBuyerPartyChecked(now);
            }

            await db.SaveChangesAsync(cancellationToken);
            foreach (var account in accounts)
            {
                await health.ResolveAsync(account, HealthKinds.BuyerDataPurgeFailed, PartiesReference, cancellationToken);
            }

            return minimized;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            db.ChangeTracker.Clear();
            LogPartiesFailed(logger, ex.GetType().Name);
            foreach (var account in accounts)
            {
                await health.RecordAsync(account, HealthKinds.BuyerDataPurgeFailed, PartiesReference, HealthSeverity.Warning, PartiesFailedText, cancellationToken);
            }

            return 0;
        }
    }

    [LoggerMessage(EventId = 7301, Level = LogLevel.Warning, Message = "Eliminação do dado do comprador falhou no pedido {OrderId} ({Error}); tenta de novo amanhã")]
    private static partial void LogFailed(ILogger logger, Guid orderId, string error);

    [LoggerMessage(EventId = 7302, Level = LogLevel.Information, Message = "Eliminação do dado do comprador: {Scheduled} marcados, {Purged} eliminados, {Failed} com falha, {Minimized} terceiros minimizados")]
    private static partial void LogRun(ILogger logger, int scheduled, int purged, int failed, int minimized);

    [LoggerMessage(EventId = 7303, Level = LogLevel.Warning, Message = "Minimização dos compradores do canal falhou ({Error}); tenta de novo amanhã")]
    private static partial void LogPartiesFailed(ILogger logger, string error);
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
    /// <summary>
    /// Revisão B6: a <b>única</b> rotina que roda com a empresa suspensa. O prazo de eliminação é obrigação legal (LGPD art. 15 e 16) e continua correndo com a
    /// empresa suspensa; o job só apaga, nunca chama o canal nem cobra.
    /// </summary>
    protected override bool RunsWhenSuspended => true;

    protected override async Task RunAsync(IServiceProvider services, TenantInfo tenant, BuyerDataPurgeArgs args, CancellationToken cancellationToken)
    {
        await services.GetRequiredService<BuyerDataPurger>().RunAsync(cancellationToken);

        // MKT-00m1 CA 17: o relatório bruto do repasse enviado por arquivo (tem dado do comprador) sai no mesmo dia de rotina, com o módulo desligado também.
        await services.GetRequiredService<BemAqui.Marketplaces.Application.Payouts.PayoutAttachmentPurger>().RunAsync(cancellationToken);
    }
}

/// <summary>Recorrente global diário (fila de manutenção): um job por tenant ativo, com o id do tenant. Não filtra pelo módulo (CA 11; ver <see cref="BuyerDataPurgeJob"/>).</summary>
public sealed class BuyerDataPurgeRecurringJob(ITenantDirectory directory, IBackgroundJobClient jobs)
    : GlobalRecurringJob<BuyerDataPurgeJob, BuyerDataPurgeArgs>(directory, jobs)
{
    public const string Id = "marketplaces-buyer-data-purge";
    public const string Cron = "40 3 * * *";

    protected override string Queue => JobQueues.Maintenance;

    /// <summary>Revisão B6: enfileira também para a empresa suspensa (ver <see cref="BuyerDataPurgeJob"/>).</summary>
    protected override bool IncludesSuspended => true;

    protected override BuyerDataPurgeArgs ArgsFor(TenantInfo tenant) => new();
}

/// <summary>
/// Titular anonimizado (CA 12, LGPD-01b). Respeita a decisão do provedor (revisão M7): pedido em que o provedor reteve o dado (nada foi anonimizado) fica como
/// está. Nos outros, o pedido já encerrado (cancelado, entregue ou devolvido) é eliminado na hora, sem esperar o prazo; o pedido em andamento guarda a entrega
/// enquanto ela é necessária para cumprir o contrato (LGPD art. 16, II) e fica marcado: o dado sai no dia em que ele chegar a uma situação final. Com nota, o dado
/// fiscal só sai quando o titular teve nome e documento anonimizados (<see cref="SubjectAnonymized.IdentityRemoved"/>). O terceiro é da LGPD (não minimiza).
/// </summary>
public sealed class BuyerDataSubjectAnonymizedConsumer(IMarketplacesDb db, BuyerDataPurger purger, TimeProvider clock) : IIntegrationEventConsumer<SubjectAnonymized>
{
    public async Task HandleAsync(SubjectAnonymized integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        if (integrationEvent.SubjectType != PersonalDataSubjectKind.Party)
        {
            return;
        }

        var party = integrationEvent.PartyId ?? integrationEvent.SubjectId;
        // O provedor anonimizou (ou não reteve) só onde marcou o pedido; sem a marca, a decisão foi reter.
        var orders = await db.ChannelOrders.Where(o => o.BuyerPartyId == party && (o.BuyerAnonymizedAt != null || o.BuyerDataPurgedAt != null))
            .Select(o => new { o.Id, o.Status }).ToListAsync(cancellationToken);
        var keepFiscal = integrationEvent.IdentityRemoved ? false : (bool?)null;
        var pending = new List<Guid>();
        foreach (var order in orders)
        {
            if (BuyerDataRetention.Final.Contains(order.Status))
            {
                await purger.PurgeAsync(order.Id, force: true, keepFiscal, cancellationToken);
            }
            else
            {
                pending.Add(order.Id);
            }
        }

        if (pending.Count == 0)
        {
            return;
        }

        var now = clock.GetUtcNow();
        foreach (var order in await db.ChannelOrders.Where(o => pending.Contains(o.Id)).ToListAsync(cancellationToken))
        {
            order.RequestBuyerDataPurge(now);
        }

        await db.SaveChangesAsync(cancellationToken);
    }
}
