using BemAqui.BuildingBlocks.Jobs;
using BemAqui.BuildingBlocks.Messaging;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Inventory.Contracts;
using BemAqui.Purchasing.Contracts;
using BemAqui.Purchasing.Domain;
using Microsoft.EntityFrameworkCore;
using Hangfire;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace BemAqui.Purchasing.Application;

/// <summary>
/// Consumidor de <see cref="StockShortageChanged"/> (CA 5, 6 e 8): o evento é só aviso de qual OS olhar (ADR 0023 §6); a quantidade vem
/// da fonte. Roda na transação da inbox (idempotente por mensagem): reentregas, eventos fora de ordem e faltas repetidas terminam no
/// mesmo estado. Com o módulo não liberado, a mensagem é dada como processada, sem escrita (o job diário recupera depois).
/// </summary>
public sealed class StockShortageChangedHandler(ShortageRecomposer recomposer) : IIntegrationEventConsumer<StockShortageChanged>
{
    public async Task HandleAsync(StockShortageChanged integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        await recomposer.RecomposeOrderAsync(integrationEvent.ProductionOrderId, cancellationToken: cancellationToken);
    }
}

/// <summary>
/// Recomposição das faltas (CA 7, D3): na primeira execução com o módulo liberado, cria ou acerta as linhas de todas as OS com a marca
/// "Calculado na implantação" e grava a marca <c>shortages_backfilled</c>; nas seguintes (o job diário, a rede de segurança), repete a
/// mesma recomposição sem a marca. Módulo não liberado: nada, nem a marca (roda quando for liberado, CA 8).
/// </summary>
public sealed class ShortageBackfill(ShortageRecomposer recomposer, PurchasingParametersService parameters, IPurchasingDb db)
{
    /// <summary>Quantas linhas mudaram.</summary>
    public async Task<int> RunAsync(CancellationToken cancellationToken = default)
    {
        if (!recomposer.ModuleReleased)
        {
            return 0;
        }

        var onboarding = !await parameters.ShortagesBackfilledAsync(cancellationToken);
        var changed = await recomposer.RecomposeAllAsync(onboarding, cancellationToken);
        if (onboarding)
        {
            await parameters.MarkShortagesBackfilledAsync(cancellationToken);
            await db.SaveChangesAsync(cancellationToken);
        }

        return changed;
    }
}

public sealed record ShortageBackfillArgs;

/// <summary>Execução por tenant da recomposição da implantação (CA 7); argumentos só com o tenant.</summary>
public sealed class ShortageBackfillJob(ITenantDirectory directory, ITenantScopeFactory scopes, ILogger<ShortageBackfillJob> logger)
    : TenantJob<ShortageBackfillArgs>(directory, scopes, logger)
{
    protected override async Task RunAsync(IServiceProvider services, TenantInfo tenant, ShortageBackfillArgs args, CancellationToken cancellationToken) =>
        await services.GetRequiredService<ShortageBackfill>().RunAsync(cancellationToken);
}

/// <summary>Recorrente global que enfileira a recomposição por tenant ativo: disparado na subida (logo depois do deploy) e às 03:50 de São Paulo.</summary>
public sealed class ShortageBackfillRecurringJob(ITenantDirectory directory, IBackgroundJobClient jobs)
    : GlobalRecurringJob<ShortageBackfillJob, ShortageBackfillArgs>(directory, jobs)
{
    public const string Id = "purchasing-shortage-backfill";
    public const string Cron = "50 3 * * *";

    protected override string Queue => JobQueues.Maintenance;

    protected override ShortageBackfillArgs ArgsFor(TenantInfo tenant) => new();
}

/// <summary>
/// Consumidor de <see cref="ItemSupplyModeChanged"/> (CFG-05a CA 6): recompõe a falta de cada OS que usa os itens (as linhas automáticas de item
/// Fabricado saem com aviso; de item que voltou a Comprado, a falta entra de novo). Roda na transação da inbox; sem o módulo liberado, não
/// grava nada (o job diário recupera depois).
/// </summary>
public sealed class ItemSupplyModeChangedHandler(ShortageRecomposer recomposer, IPurchasingDb db, IStockReservations reservations) : IIntegrationEventConsumer<ItemSupplyModeChanged>
{
    public async Task HandleAsync(ItemSupplyModeChanged integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        if (!recomposer.ModuleReleased || integrationEvent.ItemIds.Count == 0)
        {
            return;
        }

        var itemIds = integrationEvent.ItemIds.ToHashSet();
        var withLine = await db.PurchaseRequestLines.AsNoTracking()
            .Where(l => l.Origin == PurchaseRequestOrigin.BomShortage && l.ProductionOrderId != null && itemIds.Contains(l.ItemId) && l.Status != PurchaseRequestStatus.Cancelled)
            .Select(l => l.ProductionOrderId!.Value).Distinct().ToListAsync(cancellationToken);
        var withShortage = (await reservations.OpenShortagesAsync(cancellationToken)).Where(s => itemIds.Contains(s.ItemId)).Select(s => s.ProductionOrderId);
        foreach (var orderId in withLine.Union(withShortage).Distinct().Order())
        {
            await recomposer.RecomposeOrderAsync(orderId, cancellationToken: cancellationToken, supplyChangedBy: integrationEvent.ChangedBy, supplyChangeId: integrationEvent.ChangeId);
        }
    }
}

/// <summary>
/// Linhas de solicitação automática que a mudança para Fabricado atinge (CFG-05a CA 3), para a prévia do lote: as abertas e não editadas saem; as
/// editadas à mão ou já cotadas ficam para a pessoa decidir. Lê só as tabelas de Compras (ADR 0006).
/// </summary>
public sealed class PurchasingSupplyImpact(IPurchasingDb db, TenantContextHolder tenant) : IItemSupplyImpactProvider
{
    public async Task<IReadOnlyList<SupplyModeImpactLine>> ImpactOfMakeAsync(IReadOnlyCollection<Guid> itemIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(itemIds);
        // Mesma regra do ShortageRecomposer: sem o módulo Produção liberado, o item Fabricado segue na compra; a prévia não promete cancelamento.
        if (itemIds.Count == 0 || tenant.Resolved?.IsReleased(ShortageRecomposer.Module) != true || tenant.Resolved?.IsReleased(ShortageRecomposer.ProductionModule) != true)
        {
            return [];
        }

        var rows = await db.PurchaseRequestLines.AsNoTracking()
            .Where(l => l.Origin == PurchaseRequestOrigin.BomShortage && itemIds.Contains(l.ItemId) && l.Status != PurchaseRequestStatus.Cancelled)
            .Join(db.PurchaseRequests.AsNoTracking(), l => l.RequestId, r => r.Id, (l, r) => new { l.ItemId, l.RequestId, r.Number, l.Status, l.ManuallyEdited })
            .ToListAsync(cancellationToken);
        return rows.Select(r => new SupplyModeImpactLine(r.ItemId, r.RequestId, r.Number, r.Status == PurchaseRequestStatus.Open && !r.ManuallyEdited)).ToList();
    }
}
