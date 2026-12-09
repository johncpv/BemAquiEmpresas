using BemAqui.BuildingBlocks.Agenda;
using BemAqui.BuildingBlocks.Time;
using BemAqui.Marketplaces.Domain;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Marketplaces.Application.Orders;

/// <summary>
/// Detector dos Canais de venda para a Minha pauta (MKT-00k1 CA 7, 15 e 19; telas §9): a tarefa "Cancelar ou devolver a nota" dos pedidos cancelados no canal
/// com nota autorizada (só para quem tem <c>fiscal.approve</c>, conferido aqui, porque a categoria é do módulo), e as reclamações e mediações com prazo de
/// resposta nas próximas 24 horas. Só lê as tabelas do módulo; o prazo da nota fica na tela de Ocorrências (lido do Fiscal).
/// </summary>
public sealed class MarketplacesAgendaSource(IMarketplacesDb db, TimeProvider clock) : IAgendaSource
{
    public const string InvoiceTasks = "marketplaces.invoice_tasks";
    public const string ClaimsDue = "marketplaces.claims_due";
    public const string ListLink = ChannelOrderNeedsActionConsumer.IncidentsLink;

    private static readonly AgendaCategory[] Declared =
    [
        // Revisão B2: a mesma regra do aviso, quem vê os Canais (marketplaces.view) e tem fiscal.approve (conferido abaixo).
        new(InvoiceTasks, "marketplaces", "marketplaces.view", AgendaTier.Unblocks, "as notas a cancelar ou devolver"),
        new(ClaimsDue, "marketplaces", "marketplaces.edit", AgendaTier.DueSoon, "as reclamações perto do prazo"),
    ];

    public string Module => "marketplaces";

    public IReadOnlyList<AgendaCategory> Categories => Declared;

    public async Task<IReadOnlyList<AgendaItem>> ItemsAsync(AgendaRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var items = new List<AgendaItem>();
        if (request.Wants(InvoiceTasks) && (request.Permissions.IsOwner || request.Permissions.Has("fiscal.approve")))
        {
            var open = db.ChannelOrderPendings.AsNoTracking().Where(p => p.Kind == ChannelOrderPendingKinds.CancelOrReturnInvoice && p.ResolvedAt == null);
            var count = await open.CountAsync(cancellationToken);
            if (count > 0)
            {
                var rows = await open.OrderBy(p => p.OpenedAt).Take(AgendaLimits.EntriesPerCategory)
                    .Join(db.ChannelOrders.AsNoTracking(), p => p.ChannelOrderId, o => o.Id, (p, o) => new { o.Id, o.ExternalId, o.Channel, p.OpenedAt })
                    .ToListAsync(cancellationToken);
                items.Add(new AgendaItem(
                    InvoiceTasks,
                    AgendaText.Count(count, "nota a cancelar ou devolver", "notas a cancelar ou devolver"),
                    AgendaText.Sentence("o canal cancelou o pedido depois da nota; o prazo para cancelar está nas Ocorrências"),
                    ListLink + "?visao=waiting", null, null, AgendaTier.Unblocks, count, "Ver ocorrências",
                    [.. rows.Select(r => new AgendaEntry("Pedido " + r.ExternalId, "Cancelado no canal", ListLink + "?visao=waiting", null, null))]));
            }
        }

        if (request.Wants(ClaimsDue))
        {
            var limit = clock.GetUtcNow() + ChannelIncidentRecorder.NearDeadline;
            var due = db.ChannelOrderIncidents.AsNoTracking().Where(i => i.Status == ChannelIncidentStatus.Open && i.TaskKind == ChannelIncidentTask.RespondInChannel
                && i.TaskDoneAt == null && i.RespondBy != null && i.RespondBy <= limit);
            var count = await due.CountAsync(cancellationToken);
            if (count > 0)
            {
                var rows = await due.OrderBy(i => i.RespondBy).Take(AgendaLimits.EntriesPerCategory)
                    .Join(db.ChannelOrders.AsNoTracking(), i => i.ChannelOrderId, o => o.Id, (i, o) => new { o.Id, o.ExternalId, i.Kind, i.RespondBy })
                    .ToListAsync(cancellationToken);
                var first = DateOnly.FromDateTime(BusinessTime.ToBusiness(rows[0].RespondBy!.Value).DateTime);
                items.Add(new AgendaItem(
                    ClaimsDue,
                    AgendaText.Count(count, "reclamação perto do prazo", "reclamações perto do prazo"),
                    AgendaText.Sentence("responda no canal antes do prazo"),
                    ListLink + "?visao=waiting", first, null, AgendaTier.DueSoon, count, "Responder no canal",
                    [.. rows.Select(r => new AgendaEntry(
                        ChannelIncidentKinds.Label(r.Kind) + " · pedido " + r.ExternalId, null, ListLink + "?visao=waiting",
                        DateOnly.FromDateTime(BusinessTime.ToBusiness(r.RespondBy!.Value).DateTime), null))]));
            }
        }

        return items;
    }
}
