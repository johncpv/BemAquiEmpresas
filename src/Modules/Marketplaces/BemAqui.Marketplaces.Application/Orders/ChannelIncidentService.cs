using System.Globalization;
using BemAqui.BuildingBlocks.Identity;
using BemAqui.BuildingBlocks.Paging;
using BemAqui.Fiscal.Contracts;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Domain;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Marketplaces.Application.Orders;

/// <summary>
/// Uma linha das Ocorrências (MKT-00k1 CA 22): ocorrência do canal (<c>Source = incident</c>) ou tarefa do pedido (<c>Source = task</c>: "Cancelar ou devolver a
/// nota", "Cancelamento parcial no canal" e "Cancelar no canal"). Tipo, situação, prazo, valor e a saída. Nada do comprador. <c>Actions</c>: <c>cancel_invoice</c>,
/// <c>return_invoice</c>, <c>respond_in_channel</c>, <c>cancel_in_channel</c>, <c>done</c>, <c>register_return</c> (MKT-00k2), <c>mark_received</c>, <c>mark_resolved</c>, <c>view_order</c>.
/// <c>Restricted</c>: a tarefa da nota vista por quem não tem <c>fiscal.approve</c> (só o aviso, sem prazo, nota nem ações).
/// </summary>
public sealed record ChannelIncidentRow(
    Guid Id, string Source, Guid ChannelOrderId, Guid AccountId, string AccountName, string Channel, string ChannelName, string ExternalOrderId, Guid? SalesOrderId,
    string Kind, string Title, bool Open, bool AwaitingYou, bool AwaitingChannel, DateTimeOffset? Deadline, string? DeadlineState, string? DeadlineText, decimal? Amount,
    string? ReasonCode, string? Outcome, DateTimeOffset OpenedAt, DateTimeOffset? DoneAt, string? PanelUrl, Guid? InvoiceId, bool Restricted, string? Notice,
    IReadOnlyList<string> Actions)
{
    /// <summary>MKT-01i CA 13: o motivo em português, pelo conector do canal (nulo: a tela mostra o código).</summary>
    public string? ReasonName { get; init; }

    /// <summary>MKT-01i CA 13: o resultado ou o andamento (devolução a caminho, entregue, recebida pelo canal) em português, pelo conector (nulo: o código).</summary>
    public string? OutcomeName { get; init; }
}

/// <summary>O que o sistema fez sozinho no pedido ("Cancelado pelo comprador no canal. Reserva liberada.") e as ocorrências e tarefas dele.</summary>
public sealed record ChannelOrderIncidentsView(Guid ChannelOrderId, IReadOnlyList<string> SystemActions, IReadOnlyList<ChannelIncidentRow> Items);

/// <summary>Resultado de concluir: a linha como ficou e o próximo passo (<c>view_payouts</c> quando há valor; senão <c>back_to_queue</c>).</summary>
public sealed record ChannelIncidentActionResult(ChannelIncidentRow Row, string NextStep);

/// <summary>Filtro da lista: <c>open</c> (Abertas), <c>waiting</c> (Aguardando você), <c>resolved</c> (Resolvidas).</summary>
public sealed record ChannelIncidentFilter(string? View = null, Guid? AccountId = null, Guid? ChannelOrderId = null);

/// <summary>
/// Ocorrências e tarefas dos pedidos do canal (MKT-00k1 CA 8, 13 a 17, 19 e 22). Tudo pelo id da rota, no banco do tenant: ocorrência, tarefa, pedido ou conta de
/// outra conta, de outra empresa ou inexistente respondem o mesmo 404. A tarefa "Cancelar ou devolver a nota" só é vista e concluída por quem tem
/// <c>fiscal.approve</c>; quem não tem vê o aviso sem as ações. Concluir grava quem e quando e <b>nunca</b> movimenta estoque, emite nem cancela nota (CA 17).
/// </summary>
public sealed class ChannelIncidentService(
    IMarketplacesDb db,
    ConnectorResolver connectors,
    IOutgoingInvoices invoices,
    ChannelOrderCancellation cancellation,
    ICurrentUser currentUser,
    BemAqui.BuildingBlocks.Authorization.IPermissionChecker permissions,
    TimeProvider clock)
{
    public const string RestrictedNotice = "Há uma nota a cancelar ou devolver: avise quem cuida do fiscal";
    public const string MoneyNotice = "O efeito no dinheiro aparece no próximo repasse";
    /// <summary>MKT-00k2: a mercadoria devolvida entra pela devolução de venda do pedido ("Registrar a devolução"), com a confirmação de estoque.</summary>
    public const string ReturnStockNotice = "A entrada no estoque é feita em \"Registrar a devolução\", com a sua confirmação";
    public const string ConfirmNotice = "Confirmado o cancelamento, a venda é estornada e a mercadoria volta ao estoque pelo estorno";
    public const string Source = "incident";
    public const string TaskSource = "task";

    /// <summary>Pendências do pedido que aparecem como tarefa nas Ocorrências.</summary>
    public static readonly IReadOnlySet<string> TaskKinds = new HashSet<string>(StringComparer.Ordinal)
    {
        ChannelOrderPendingKinds.CancelOrReturnInvoice, ChannelOrderPendingKinds.PartialCancellation, ChannelOrderPendingKinds.CancelInChannel,
        ChannelOrderPendingKinds.ConfirmCancellation,
    };


    /// <summary>Os mesmos tipos em array, para as consultas (o EF não traduz IReadOnlySet.Contains).</summary>
    private static readonly string[] TaskKindList = [.. TaskKinds];
    private const int MaxRows = 1000;
    private static readonly CultureInfo PtBr = CultureInfo.GetCultureInfo("pt-BR");
    private static readonly TimeZoneInfo SaoPaulo = TimeZoneInfo.FindSystemTimeZoneById("America/Sao_Paulo");

    /// <summary>
    /// A lista das Ocorrências (CA 22), paginada no banco (revisão B5): cada fonte (ocorrências e tarefas) é filtrada pela visão e contada no banco, e só a janela
    /// da página sai de cada uma. Ordem: prazo de resposta mais próximo primeiro (o atrasado no topo), depois a mais recente.
    /// </summary>
    public async Task<PagedList<ChannelIncidentRow>> ListAsync(ChannelIncidentFilter filter, PageRequest page, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(filter);
        ArgumentNullException.ThrowIfNull(page);
        var request = page.Normalize();
        var canFiscal = await permissions.HasPermissionAsync("fiscal", "approve", cancellationToken);
        var (incidents, pendings) = Sources(filter);
        var fiscalKinds = ChannelOrderPendingKinds.FiscalOnly.ToArray();
        switch (filter.View ?? "open")
        {
            case "waiting":
                incidents = incidents.Where(i => i.TaskKind != ChannelIncidentTask.None && i.TaskDoneAt == null
                    && (i.Status == ChannelIncidentStatus.Open || i.TaskKind == ChannelIncidentTask.ReceiveReturn));
                pendings = pendings.Where(p => p.ResolvedAt == null && (p.DoneAt == null || p.ReopenedAt != null) && (canFiscal || !fiscalKinds.Contains(p.Kind)));
                break;
            case "resolved":
                incidents = incidents.Where(i => i.Status != ChannelIncidentStatus.Open && !(i.TaskKind == ChannelIncidentTask.ReceiveReturn && i.TaskDoneAt == null));
                pendings = pendings.Where(p => p.ResolvedAt != null);
                break;
            default:
                incidents = incidents.Where(i => i.Status == ChannelIncidentStatus.Open || (i.TaskKind == ChannelIncidentTask.ReceiveReturn && i.TaskDoneAt == null));
                pendings = pendings.Where(p => p.ResolvedAt == null);
                break;
        }

        var total = await incidents.CountAsync(cancellationToken) + await pendings.CountAsync(cancellationToken);
        var window = request.Skip + request.PageSize;
        var incidentWindow = await incidents
            .OrderBy(i => i.TaskKind == ChannelIncidentTask.RespondInChannel && i.Status == ChannelIncidentStatus.Open ? i.RespondBy : null)
            .ThenByDescending(i => i.OpenedAt).ThenBy(i => i.Id).Take(window).ToListAsync(cancellationToken);
        var pendingWindow = await pendings.OrderByDescending(p => p.OpenedAt).ThenBy(p => p.Id).Take(window).ToListAsync(cancellationToken);
        var merged = incidentWindow.Select(i => (Due: RespondDue(i), i.OpenedAt, i.Id, Incident: (ChannelOrderIncident?)i, Pending: (ChannelOrderPending?)null))
            .Concat(pendingWindow.Select(p => (Due: (DateTimeOffset?)null, p.OpenedAt, p.Id, Incident: (ChannelOrderIncident?)null, Pending: (ChannelOrderPending?)p)))
            .OrderBy(r => r.Due ?? DateTimeOffset.MaxValue).ThenByDescending(r => r.OpenedAt).ThenBy(r => r.Id)
            .Skip(request.Skip).Take(request.PageSize).ToList();
        var rows = await BuildAsync([.. merged.Where(m => m.Incident is not null).Select(m => m.Incident!)], [.. merged.Where(m => m.Pending is not null).Select(m => m.Pending!)],
            canFiscal, cancellationToken);
        var byId = rows.ToDictionary(r => r.Id);
        return new PagedList<ChannelIncidentRow>([.. merged.Select(m => byId[m.Id])], request.Page, request.PageSize, total);
    }

    private static DateTimeOffset? RespondDue(ChannelOrderIncident incident) =>
        incident.TaskKind == ChannelIncidentTask.RespondInChannel && incident.Status == ChannelIncidentStatus.Open ? incident.RespondBy : null;

    /// <summary>A aba Ocorrências do pedido: o que o sistema fez sozinho e todas as ocorrências e tarefas (abertas e resolvidas). Pedido de outra conta: 404.</summary>
    public async Task<Result<ChannelOrderIncidentsView>> ForOrderAsync(Guid channelOrderId, Guid? accountId, CancellationToken cancellationToken = default)
    {
        var order = await db.ChannelOrders.AsNoTracking().FirstOrDefaultAsync(o => o.Id == channelOrderId && (accountId == null || o.AccountId == accountId), cancellationToken);
        if (order is null)
        {
            return OrderNotFound();
        }

        var rows = await RowsAsync(new ChannelIncidentFilter(ChannelOrderId: order.Id), cancellationToken);
        return new ChannelOrderIncidentsView(order.Id, SystemActions(order), [.. rows.OrderByDescending(r => r.Open).ThenByDescending(r => r.OpenedAt)]);
    }

    /// <summary>
    /// Concluir a tarefa da ocorrência (CA 14, 15 e 17): "Marcar como recebida" (devolução) ou "Já fiz" (resposta no canal). Grava quem e quando; nada mais.
    /// </summary>
    public async Task<Result<ChannelIncidentActionResult>> CompleteIncidentAsync(Guid incidentId, Guid? accountId, CancellationToken cancellationToken = default)
    {
        if (currentUser.UserId is not { } me)
        {
            return Error.Forbidden(Error.Codes.Forbidden, "Entre no sistema para concluir a tarefa.");
        }

        var incident = await db.ChannelOrderIncidents.FirstOrDefaultAsync(i => i.Id == incidentId && (accountId == null || i.AccountId == accountId), cancellationToken);
        if (incident is null)
        {
            return IncidentNotFound();
        }

        if (await WritableAccountAsync(incident.AccountId, cancellationToken) is { } blocked)
        {
            return blocked;
        }

        if (incident.TaskKind == ChannelIncidentTask.None)
        {
            return Error.Conflict("incident_without_task", "Esta ocorrência não pede uma ação aqui.");
        }

        if (!incident.CompleteTask(me, clock.GetUtcNow()))
        {
            return Error.Conflict("incident_task_done", "Esta tarefa já foi concluída.");
        }

        await db.SaveChangesAsync(cancellationToken);
        var row = (await RowsAsync(new ChannelIncidentFilter(ChannelOrderId: incident.ChannelOrderId), cancellationToken)).First(r => r.Id == incident.Id);
        return new ChannelIncidentActionResult(row, NextStep(row.Amount));
    }

    /// <summary>
    /// Concluir a tarefa do pedido (CA 8, 11 e 17): "Marcar como resolvida" em "Cancelar ou devolver a nota" (só com <c>fiscal.approve</c>, revisão §7) e em
    /// "Cancelamento parcial no canal". Grava quem e quando; não cancela nem emite nota, não mexe no pedido de venda nem no estoque. "Cancelar no canal" sai pelo
    /// "Já fiz" das pendências (a reconsulta confere).
    /// </summary>
    public async Task<Result<ChannelIncidentActionResult>> CompleteTaskAsync(Guid pendingId, Guid? accountId, CancellationToken cancellationToken = default)
    {
        if (currentUser.UserId is not { } me)
        {
            return Error.Forbidden(Error.Codes.Forbidden, "Entre no sistema para concluir a tarefa.");
        }

        var pending = await db.ChannelOrderPendings
            .FirstOrDefaultAsync(p => p.Id == pendingId && TaskKindList.Contains(p.Kind)
                && db.ChannelOrders.Any(o => o.Id == p.ChannelOrderId && (accountId == null || o.AccountId == accountId)), cancellationToken);
        if (pending is null)
        {
            return IncidentNotFound();
        }

        var accountOfTask = await db.ChannelOrders.AsNoTracking().Where(o => o.Id == pending.ChannelOrderId).Select(o => o.AccountId).FirstAsync(cancellationToken);
        if (await WritableAccountAsync(accountOfTask, cancellationToken) is { } blocked)
        {
            return blocked;
        }

        if (ChannelOrderPendingKinds.FiscalOnly.Contains(pending.Kind) && !await permissions.HasPermissionAsync("fiscal", "approve", cancellationToken))
        {
            return Error.Forbidden(Error.Codes.Forbidden, RestrictedNotice + ".");
        }

        if (pending.Kind == ChannelOrderPendingKinds.CancelInChannel)
        {
            return Error.Conflict("pending_in_channel", "Esta tarefa se resolve no painel do canal: use \"Já fiz\".");
        }

        if (pending.Kind == ChannelOrderPendingKinds.ConfirmCancellation)
        {
            // Revisão A1: esta tarefa só sai pelo "Confirmar cancelamento" (que estorna a venda), nunca por "Marcar como resolvida".
            return Error.Conflict("pending_needs_confirm", "Esta tarefa se resolve com \"Confirmar cancelamento\".");
        }

        if (pending.ResolvedAt is not null)
        {
            return Error.Conflict("pending_resolved", "Esta tarefa já foi concluída.");
        }

        pending.Resolve(clock.GetUtcNow(), me);
        await db.SaveChangesAsync(cancellationToken);
        var row = (await RowsAsync(new ChannelIncidentFilter(ChannelOrderId: pending.ChannelOrderId), cancellationToken)).First(r => r.Id == pending.Id);
        return new ChannelIncidentActionResult(row, NextStep(row.Amount));
    }

    /// <summary>
    /// Revisão A1 e A2: "Confirmar cancelamento" na tarefa "Confirmar cancelamento / receber a devolução" (pedido cancelado no canal depois do envio, ou devolvido).
    /// É o clique da pessoa: o pedido de venda é cancelado e a venda estornada em nome dela (a mercadoria volta ao estoque pelo estorno, uma vez só), a tarefa
    /// fecha com quem e quando e o título contra o canal é cancelado sem baixa. Com nota autorizada, nada muda e volta o conflito (a nota vem antes, no Fiscal).
    /// </summary>
    public async Task<Result<ChannelIncidentActionResult>> ConfirmCancellationAsync(Guid pendingId, Guid? accountId, CancellationToken cancellationToken = default)
    {
        if (currentUser.UserId is not { } me)
        {
            return Error.Forbidden(Error.Codes.Forbidden, "Entre no sistema para confirmar o cancelamento.");
        }

        var found = await db.ChannelOrderPendings.AsNoTracking()
            .Where(p => p.Id == pendingId && p.Kind == ChannelOrderPendingKinds.ConfirmCancellation
                && db.ChannelOrders.Any(o => o.Id == p.ChannelOrderId && (accountId == null || o.AccountId == accountId)))
            .Select(p => new { p.ChannelOrderId }).FirstOrDefaultAsync(cancellationToken);
        if (found is null)
        {
            return IncidentNotFound();
        }

        var order = await db.ChannelOrders.Include(o => o.Pendings).Include(o => o.Members).FirstAsync(o => o.Id == found.ChannelOrderId, cancellationToken);
        if (await WritableAccountAsync(order.AccountId, cancellationToken) is { } blocked)
        {
            return blocked;
        }

        // Estornar a venda é cancelar o pedido de venda: quem confirma precisa poder cancelá-lo no Vendas (ninguém faz pelo canal o que não faz lá).
        if (!await permissions.HasPermissionAsync("sales", "edit", cancellationToken))
        {
            return Error.Forbidden(Error.Codes.Forbidden, "Confirmar o cancelamento estorna a venda: peça a quem pode cancelar pedidos de venda.");
        }

        var pending = order.Pendings.First(p => p.Id == pendingId);
        if (pending.ResolvedAt is not null)
        {
            return Error.Conflict("pending_resolved", "Esta tarefa já foi concluída.");
        }

        var confirmed = await cancellation.ConfirmAsync(order, pending, me, cancellationToken);
        if (confirmed.IsFailure)
        {
            return confirmed.Error!;
        }

        var row = (await RowsAsync(new ChannelIncidentFilter(ChannelOrderId: order.Id), cancellationToken)).First(r => r.Id == pendingId);
        return new ChannelIncidentActionResult(row, "view_order");
    }

    /// <summary>Resolvida a tarefa (CA 22): "Ver repasses" quando houver valor; senão "Voltar para a fila".</summary>
    public static string NextStep(decimal? amount) => amount is > 0 ? "view_payouts" : "back_to_queue";

    /// <summary>"Dá para cancelar até 14/12 às 10h32. Depois disso, só com nota de devolução." ou "O prazo para cancelar acabou em 14/12" (CA 8; prazo do Fiscal).</summary>
    public static (string Text, bool Expired) InvoiceDeadlineText(DateTimeOffset deadline, DateTimeOffset now)
    {
        var local = TimeZoneInfo.ConvertTime(deadline, SaoPaulo);
        var day = local.ToString("dd/MM", PtBr);
        if (deadline < now)
        {
            return ("O prazo para cancelar acabou em " + day, true);
        }

        var hour = local.Minute == 0 ? local.ToString("H'h'", PtBr) : local.ToString("H'h'mm", PtBr);
        return ("Dá para cancelar até " + day + " às " + hour + ". Depois disso, só com nota de devolução.", false);
    }

    /// <summary>Prazo em destaque (CA 15): <c>late</c> = "Atrasada" (faixa vermelha), <c>today</c> = "Vence hoje" (âmbar); nulo fora disso.</summary>
    public static string? DeadlineState(DateTimeOffset? deadline, DateTimeOffset now)
    {
        if (deadline is not { } due)
        {
            return null;
        }

        if (due < now)
        {
            return "late";
        }

        return TimeZoneInfo.ConvertTime(due, SaoPaulo).Date == TimeZoneInfo.ConvertTime(now, SaoPaulo).Date ? "today" : null;
    }

    /// <summary>O que o sistema fez sozinho no pedido (CA 3 e telas §9): o cancelamento e a reserva liberada.</summary>
    public static IReadOnlyList<string> SystemActions(ChannelOrder order)
    {
        ArgumentNullException.ThrowIfNull(order);
        if (order.Status != ChannelOrderStatus.Cancelled || order.CancelledAt is null)
        {
            return [];
        }

        var text = ChannelOrderCancellation.TimelineText(order.CancelOrigin) + ".";
        return order.ImportState == ChannelOrderImportState.Cancelled || order.SalesOrderId is not null ? [text + " Reserva liberada."] : [text];
    }

    /// <summary>Todas as linhas de um pedido (a aba do pedido e a linha devolvida depois de uma ação): poucas, com teto.</summary>
    private async Task<List<ChannelIncidentRow>> RowsAsync(ChannelIncidentFilter filter, CancellationToken cancellationToken)
    {
        var (incidents, pendings) = Sources(filter);
        var incidentList = await incidents.OrderByDescending(i => i.OpenedAt).Take(MaxRows).ToListAsync(cancellationToken);
        var pendingList = await pendings.OrderByDescending(p => p.OpenedAt).Take(MaxRows).ToListAsync(cancellationToken);
        var canFiscal = pendingList.Any(p => ChannelOrderPendingKinds.FiscalOnly.Contains(p.Kind)) && await permissions.HasPermissionAsync("fiscal", "approve", cancellationToken);
        return await BuildAsync(incidentList, pendingList, canFiscal, cancellationToken);
    }

    private (IQueryable<ChannelOrderIncident> Incidents, IQueryable<ChannelOrderPending> Pendings) Sources(ChannelIncidentFilter filter)
    {
        var incidents = db.ChannelOrderIncidents.AsNoTracking();
        var pendings = db.ChannelOrderPendings.AsNoTracking().Where(p => TaskKindList.Contains(p.Kind));
        if (filter.ChannelOrderId is { } orderId)
        {
            incidents = incidents.Where(i => i.ChannelOrderId == orderId);
            pendings = pendings.Where(p => p.ChannelOrderId == orderId);
        }

        if (filter.AccountId is { } accountId)
        {
            incidents = incidents.Where(i => i.AccountId == accountId);
            pendings = pendings.Where(p => db.ChannelOrders.Any(o => o.Id == p.ChannelOrderId && o.AccountId == accountId));
        }

        return (incidents, pendings);
    }

    private async Task<List<ChannelIncidentRow>> BuildAsync(List<ChannelOrderIncident> incidentList, List<ChannelOrderPending> pendingList, bool canFiscal,
        CancellationToken cancellationToken)
    {
        var orderIds = incidentList.Select(i => i.ChannelOrderId).Concat(pendingList.Select(p => p.ChannelOrderId)).Distinct().ToList();
        if (orderIds.Count == 0)
        {
            return [];
        }

        var orders = await db.ChannelOrders.AsNoTracking().Where(o => orderIds.Contains(o.Id)).Include(o => o.Members).ToDictionaryAsync(o => o.Id, cancellationToken);
        var accountIds = orders.Values.Select(o => o.AccountId).Distinct().ToList();
        var accounts = await db.ChannelAccounts.AsNoTracking().Where(a => accountIds.Contains(a.Id)).ToDictionaryAsync(a => a.Id, a => a.DisplayName, cancellationToken);
        // Revisão B5: as notas das tarefas de nota saem numa consulta só (e só para quem pode vê-las).
        var invoiceOrders = canFiscal
            ? pendingList.Where(p => p.Kind == ChannelOrderPendingKinds.CancelOrReturnInvoice).Select(p => orders[p.ChannelOrderId].SalesOrderId)
                .OfType<Guid>().Distinct().ToList()
            : [];
        var invoiceBySales = invoiceOrders.Count > 0 ? await invoices.ForSalesOrdersAsync(invoiceOrders, includeHomologation: true, cancellationToken) : new Dictionary<Guid, OutgoingInvoiceSummary>();
        // Revisão A1: no pedido com "Confirmar cancelamento", a devolução entra pelo estorno; o aviso de ajuste de estoque faria a entrada em dobro.
        var returnOrders = incidentList.Where(i => i.TaskKind == ChannelIncidentTask.ReceiveReturn).Select(i => i.ChannelOrderId).Distinct().ToList();
        HashSet<Guid> byReversal = returnOrders.Count == 0
            ? []
            : (await db.ChannelOrderPendings.AsNoTracking().Where(p => returnOrders.Contains(p.ChannelOrderId) && p.Kind == ChannelOrderPendingKinds.ConfirmCancellation)
                .Select(p => p.ChannelOrderId).Distinct().ToListAsync(cancellationToken)).ToHashSet();
        var now = clock.GetUtcNow();
        var rows = new List<ChannelIncidentRow>();
        foreach (var incident in incidentList)
        {
            var order = orders[incident.ChannelOrderId];
            rows.Add(IncidentRow(incident, order, accounts[order.AccountId], byReversal.Contains(order.Id), now));
        }

        foreach (var pending in pendingList)
        {
            var order = orders[pending.ChannelOrderId];
            var invoice = order.SalesOrderId is { } salesOrderId && invoiceBySales.TryGetValue(salesOrderId, out var found) ? found : null;
            rows.Add(TaskRow(pending, order, accounts[order.AccountId], canFiscal, invoice, now));
        }

        return rows;
    }

    /// <summary>Revisão B3: como o "Já fiz" das pendências, a conta precisa estar liberada, conectada e importando pedidos.</summary>
    private async Task<Error?> WritableAccountAsync(Guid accountId, CancellationToken cancellationToken)
    {
        var account = await db.ChannelAccounts.AsNoTracking().Where(a => a.Id == accountId).Select(a => new { a.Channel, a.Status, a.ImportOrdersEnabled })
            .FirstOrDefaultAsync(cancellationToken);
        if (account is null)
        {
            return IncidentNotFound();
        }

        if (!connectors.IsChannelReleased(account.Channel))
        {
            return Error.Forbidden(Error.Codes.ModuleNotReleased, BemAqui.BuildingBlocks.Web.ModuleEndpoints.NotReleasedMessage);
        }

        return account.Status != ChannelAccountStatus.Connected || !account.ImportOrdersEnabled
            ? Error.Conflict("import_orders_disabled", "Ligue \"Importar pedidos\" na conta (e deixe a conta conectada) para concluir a tarefa.")
            : null;
    }

    private ChannelIncidentRow IncidentRow(ChannelOrderIncident incident, ChannelOrder order, string accountName, bool stockByReversal, DateTimeOffset now)
    {
        var open = incident.Status == ChannelIncidentStatus.Open || incident.AwaitingYou;
        var respond = incident.TaskKind == ChannelIncidentTask.RespondInChannel;
        var deadline = respond && incident.Status == ChannelIncidentStatus.Open ? incident.RespondBy : null;
        var actions = new List<string>();
        string? notice = incident.Amount is > 0 ? MoneyNotice : null;
        if (incident.TaskKind == ChannelIncidentTask.ReceiveReturn && incident.TaskDoneAt is null)
        {
            // MKT-00k2 CA 14: a ação principal leva à devolução de venda do pedido (a tarefa fecha sozinha quando ela é concluída); "Marcar como recebida" fica
            // para o caso sem mercadoria a dar entrada. No pedido com "Confirmar cancelamento", a mercadoria volta pelo estorno.
            if (!stockByReversal && order.SalesOrderId is not null)
            {
                actions.Add("register_return");
            }

            actions.Add("mark_received");
            notice = (stockByReversal ? ConfirmNotice : ReturnStockNotice) + (incident.Amount is > 0 ? ". " + MoneyNotice : string.Empty);
        }
        else if (respond && incident.Status == ChannelIncidentStatus.Open && incident.TaskDoneAt is null)
        {
            actions.Add("respond_in_channel");
            actions.Add("done");
        }

        if (order.SalesOrderId is not null)
        {
            actions.Add("view_order");
        }

        return new ChannelIncidentRow(
            incident.Id, Source, order.Id, order.AccountId, accountName, order.Channel, connectors.NameOf(order.Channel), order.ExternalId, order.SalesOrderId,
            incident.Kind, ChannelIncidentKinds.Label(incident.Kind), open, incident.AwaitingYou, respond && incident.TaskDoneAt is not null && incident.Status == ChannelIncidentStatus.Open,
            deadline, DeadlineState(deadline, now), null, incident.Amount, incident.ReasonCode, incident.Outcome, incident.OpenedAt, incident.TaskDoneAt,
            respond ? connectors.OrderPanelUrlOf(order.Channel, order.ExternalId, order.FetchKey()) : null, null, false, notice, actions)
        {
            ReasonName = connectors.IncidentReasonNameOf(order.Channel, incident.ReasonCode),
            OutcomeName = connectors.IncidentOutcomeNameOf(order.Channel, incident.Outcome),
        };
    }

    private ChannelIncidentRow TaskRow(ChannelOrderPending pending, ChannelOrder order, string accountName, bool canFiscal, OutgoingInvoiceSummary? invoice,
        DateTimeOffset now)
    {
        var open = pending.ResolvedAt is null;
        var title = pending.Kind switch
        {
            ChannelOrderPendingKinds.CancelOrReturnInvoice => "Cancelar ou devolver a nota",
            ChannelOrderPendingKinds.PartialCancellation => "Cancelamento parcial no canal",
            ChannelOrderPendingKinds.ConfirmCancellation => "Confirmar cancelamento / receber a devolução",
            _ => "Cancelar no canal",
        };
        var actions = new List<string>();
        DateTimeOffset? deadline = null;
        string? deadlineText = null;
        string? notice = null;
        Guid? invoiceId = null;
        string? panel = null;
        var restricted = false;
        if (pending.Kind == ChannelOrderPendingKinds.CancelOrReturnInvoice)
        {
            if (!canFiscal)
            {
                restricted = true;
                notice = RestrictedNotice;
            }
            else
            {
                invoiceId = invoice?.Id;
                if (open)
                {
                    if (invoice?.CancellationDeadline is { } due)
                    {
                        // CA 8: o prazo é lido do Fiscal, nunca calculado aqui.
                        var (text, expired) = InvoiceDeadlineText(due, now);
                        deadline = due;
                        deadlineText = text;
                        actions.Add(expired ? "return_invoice" : "cancel_invoice");
                    }
                    else
                    {
                        deadlineText = "O Fiscal não informou o prazo para cancelar: confira a nota no Fiscal.";
                        actions.Add("cancel_invoice");
                    }

                    actions.Add("mark_resolved");
                }
            }
        }
        else if (pending.Kind == ChannelOrderPendingKinds.ConfirmCancellation)
        {
            // Revisão A1: a venda só é estornada com o clique; a mercadoria volta ao estoque pelo estorno, sem ajuste à mão.
            notice = ConfirmNotice;
            if (open)
            {
                actions.Add("confirm_cancel");
            }
        }
        else if (pending.Kind == ChannelOrderPendingKinds.PartialCancellation)
        {
            notice = pending.Amount is > 0 ? MoneyNotice : null;
            if (open)
            {
                actions.Add("mark_resolved");
            }
        }
        else
        {
            panel = connectors.OrderPanelUrlOf(order.Channel, order.ExternalId, order.FetchKey());
            if (open && !pending.AwaitingChannel)
            {
                actions.Add("cancel_in_channel");
                actions.Add("done");
            }
        }

        if (order.SalesOrderId is not null && !restricted)
        {
            actions.Add("view_order");
        }

        return new ChannelIncidentRow(
            pending.Id, TaskSource, order.Id, order.AccountId, accountName, order.Channel, connectors.NameOf(order.Channel), order.ExternalId, order.SalesOrderId,
            pending.Kind, title, open, open && !pending.AwaitingChannel && !restricted, open && pending.AwaitingChannel, deadline, restricted ? null : DeadlineState(deadline, now),
            deadlineText, restricted ? null : pending.Amount, null, null, pending.OpenedAt, pending.ResolvedBy is not null ? pending.ResolvedAt : pending.DoneAt, panel, invoiceId,
            restricted, notice, actions);
    }

    private static Error IncidentNotFound() => Error.NotFound(Error.Codes.NotFound, "Ocorrência não encontrada.");

    private static Error OrderNotFound() => Error.NotFound(Error.Codes.NotFound, "Pedido do canal não encontrado.");
}
