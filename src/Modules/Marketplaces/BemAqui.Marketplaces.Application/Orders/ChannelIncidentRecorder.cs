using BemAqui.BuildingBlocks.Messaging;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Application.Queue;
using BemAqui.Marketplaces.Contracts;
using BemAqui.Marketplaces.Domain;
using BemAqui.Sales.Contracts;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Marketplaces.Application.Orders;

/// <summary>
/// Grava as ocorrências relidas do canal (MKT-00k1 CA 11, 13, 14, 16, 18 e 20). Entram ou são atualizadas pelo único (pedido, tipo, id no canal), já saneadas: o que
/// não passa é descartado com registro na Saúde. Devolução aprovada pede "Receber a devolução" (nenhuma entrada de estoque acontece sozinha, CA 14); reclamação e
/// mediação abertas pedem a resposta no canal; cancelamento parcial abre a pendência "Cancelamento parcial no canal" (o pedido de venda não é editado, CA 11).
/// <b>Nenhum lançamento financeiro</b> nasce aqui (CA 16): o efeito no dinheiro aparece no próximo repasse.
/// </summary>
public sealed class ChannelIncidentRecorder(IMarketplacesDb db, IChannelHealth health, IEventPublisher events, ISalesOrderLookup salesLookup, TimeProvider clock)
{
    /// <summary>Reclamação e mediação a menos disto do prazo de resposta contam como "perto do prazo" (aviso e Minha pauta, CA 18).</summary>
    public static readonly TimeSpan NearDeadline = TimeSpan.FromHours(24);

    public async Task RecordAsync(ChannelOrderAccount account, string externalId, IReadOnlyList<ChannelIncidentData> data, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(account);
        ArgumentNullException.ThrowIfNull(data);
        if (data.Count == 0)
        {
            return;
        }

        var order = await db.ChannelOrders.Include(o => o.Pendings).FirstOrDefaultAsync(o => o.AccountId == account.Id && o.ExternalId == externalId, cancellationToken);
        if (order is null)
        {
            return;
        }

        var clean = new Dictionary<(string Kind, string Id), ChannelIncidentSnapshot>();
        var rejected = new List<ChannelIncidentRejection>();
        foreach (var item in data.Take(ChannelIncidentInput.MaxPerOrder))
        {
            if (item is null)
            {
                continue;
            }

            var (snapshot, rejection) = ChannelIncidentInput.Sanitize(new ChannelIncidentRaw(item.Kind, item.ExternalId, item.Status, item.Outcome, item.Amount, item.OpenedAt,
                item.ClosedAt, item.RespondBy, item.ReasonCode, item.ReturnApproved), order.OrderedAt);
            if (rejection is not null)
            {
                rejected.Add(rejection);
                continue;
            }

            clean[(snapshot!.Kind, snapshot.ExternalId)] = snapshot;
        }

        var now = clock.GetUtcNow();
        var existing = await db.ChannelOrderIncidents.Where(i => i.ChannelOrderId == order.Id).ToListAsync(cancellationToken);
        var changed = false;
        bool? salesCancelled = null;
        foreach (var snapshot in clean.Values.OrderBy(s => s.OpenedAt))
        {
            var incident = existing.FirstOrDefault(i => i.Kind == snapshot.Kind && i.ExternalId == snapshot.ExternalId);
            var hadTask = incident?.TaskKind ?? ChannelIncidentTask.None;
            // Revisão M1: a parcial só se abre quando a ocorrência nasce ou passa a ter valor; a releitura igual não a reabre.
            var partialIsNew = snapshot.Kind == ChannelIncidentKinds.PartialCancellation
                && (incident is null || (incident.Amount is not > 0 && snapshot.Amount is > 0));
            if (incident is null && ChannelIncidentKinds.ClaimFamily.Contains(snapshot.Kind))
            {
                // MKT-01i (revisão M1): a mesma reclamação com outro tipo (virou mediação ou devolução) fecha a linha do tipo anterior, em vez de deixá-la aberta.
                foreach (var previous in existing.Where(i => i.ExternalId == snapshot.ExternalId && i.Kind != snapshot.Kind && ChannelIncidentKinds.ClaimFamily.Contains(i.Kind)))
                {
                    changed |= previous.Supersede(now);
                }
            }

            if (incident is null)
            {
                incident = ChannelOrderIncident.Create(order.Id, account.Id, snapshot, now);
                db.ChannelOrderIncidents.Add(incident);
                existing.Add(incident);
                changed = true;
                events.Publish(new ChannelOrderNeedsAction(order.Id, order.SalesOrderId, snapshot.Kind));
            }
            else if (incident.Apply(snapshot, now))
            {
                changed = true;
                if (hadTask == ChannelIncidentTask.None && incident.TaskKind != ChannelIncidentTask.None)
                {
                    events.Publish(new ChannelOrderNeedsAction(order.Id, order.SalesOrderId, snapshot.Kind));
                }
            }

            // Revisão M1: nunca com o pedido de venda já cancelado, e a pendência que uma pessoa já resolveu não volta.
            if (partialIsNew && order.SalesOrderId is { } salesOrderId && order.Status is not (ChannelOrderStatus.Cancelled or ChannelOrderStatus.Returned)
                && !(salesCancelled ??= (await salesLookup.FindAsync(salesOrderId, cancellationToken))?.Status is null or SalesOrderStatus.Cancelled)
                && order.OpenPendingUnlessDecided(ChannelOrderPendingKinds.PartialCancellation, PartialDetail, snapshot.Amount, now) is not null)
            {
                events.Publish(new ChannelOrderNeedsAction(order.Id, order.SalesOrderId, ChannelOrderPendingKinds.PartialCancellation));
                changed = true;
            }
        }

        if (changed)
        {
            await db.SaveChangesAsync(cancellationToken);
        }

        foreach (var rejection in rejected.DistinctBy(r => r.Code))
        {
            // CA 20: o que o canal devolve é não confiável; a ocorrência malformada é descartada com registro (só o número do pedido e o motivo, nada do canal).
            await health.RecordAsync(account.Id, HealthKinds.IncidentRejected, order.ExternalId, HealthSeverity.Warning,
                "Pedido " + order.ExternalId + ": " + rejection.Message, cancellationToken);
        }
    }

    /// <summary>
    /// CA 18: reclamação e mediação perto do prazo de resposta (ou vencidas) sem o "Já fiz" geram o aviso agrupado (um por tipo e por dia, na permissão da ação).
    /// Chamado pela varredura de 30 minutos. Devolve quantas estão perto do prazo.
    /// </summary>
    public async Task<int> DeadlinesAsync(CancellationToken cancellationToken = default)
    {
        var limit = clock.GetUtcNow() + NearDeadline;
        var kinds = ChannelIncidentKinds.RespondInChannel.ToArray();
        var near = await db.ChannelOrderIncidents.AsNoTracking()
            .Where(i => kinds.Contains(i.Kind) && i.Status == ChannelIncidentStatus.Open && i.TaskDoneAt == null && i.RespondBy != null && i.RespondBy <= limit)
            .Select(i => new { i.ChannelOrderId, i.Kind }).Take(500).ToListAsync(cancellationToken);
        foreach (var group in near.GroupBy(i => i.Kind, StringComparer.Ordinal))
        {
            events.Publish(new ChannelOrderNeedsAction(group.First().ChannelOrderId, null, group.Key));
        }

        if (near.Count > 0)
        {
            await db.SaveChangesAsync(cancellationToken);
        }

        return near.Count;
    }

    public const string PartialDetail =
        "O canal cancelou ou reembolsou só uma parte do pedido. O pedido de venda não foi alterado: decida com o cliente e com o canal o que fica.";
}
