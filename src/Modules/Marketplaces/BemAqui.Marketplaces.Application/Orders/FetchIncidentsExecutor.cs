using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Application.Queue;
using BemAqui.Marketplaces.Domain;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Marketplaces.Application.Orders;

/// <summary>
/// Executor do pedido <c>orders.incidents</c> (MKT-01i CA 2 a 9): relê no canal, com a credencial da conta dona, as ocorrências de <b>um</b> pedido já importado
/// (a chave é a do espelho; no carrinho, cada pedido do carrinho é lido) e entrega ao <see cref="ChannelIncidentRecorder"/>, que cria ou atualiza pela chave
/// (pedido, tipo, id no canal) sem duplicar. A varredura de ocorrências e, quando houver, o aviso de pós-venda levam a esta mesma reconsulta, coalescida por
/// pedido. Só lê: nada é respondido no canal, e nenhum efeito fiscal, financeiro ou de estoque nasce daqui (as tarefas são da base, MKT-00k).
/// </summary>
public sealed class FetchIncidentsExecutor(ChannelIncidentRecorder incidents, IMarketplacesDb db, IChannelHealth health) : ISyncExecutor
{
    /// <summary>Teto de pedidos do carrinho lidos numa reconsulta (os demais ficam de fora com o carrinho inteiro relido na próxima).</summary>
    public const int MaxMembers = 20;

    public string Kind => OrderSyncKinds.Incidents;

    public SyncPriority Priority => SyncPriority.Sweep;

    public IReadOnlyCollection<string> PayloadKeys => [];

    /// <summary>Uma leitura por pedido, no mínimo (o que o conector declara); os membros do carrinho e as leituras de devolução são cobrados depois, pelo que foi feito.</summary>
    public int CallCost(IMarketplaceConnector connector) => Math.Max(1, connector?.GetIncidentsCalls ?? 1);

    public async Task<SyncExecution> ExecuteAsync(SyncContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var cost = CallCost(context.Connector);
        var none = SyncExecution.NoCall;
        if (!ChannelValues.IsExternalId(context.Key) || context.Connector.Limits?.IncidentWindow is not { } window || window <= TimeSpan.Zero)
        {
            return none;
        }

        var account = await ChannelOrderAccounts.LoadAsync(db, context.Call.Account.AccountId, cancellationToken);
        if (account is null || !account.ImportOrdersEnabled)
        {
            return none;
        }

        // CA 9: só o pedido desta conta (o espelho é procurado pela conta da chamada); pedido de outra conta ou empresa não existe aqui e nada é lido.
        var order = await db.ChannelOrders.AsNoTracking().Where(o => o.AccountId == account.Id && o.ExternalId == context.Key && o.ImportState == ChannelOrderImportState.Imported)
            .Select(o => new { o.ExternalId, Members = o.Members.Select(m => m.ExternalId).ToList() }).FirstOrDefaultAsync(cancellationToken);
        if (order is null)
        {
            return none;
        }

        var ids = order.Members.Count == 0 ? [order.ExternalId] : order.Members.Where(ChannelValues.IsExternalId).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).Take(MaxMembers).ToList();
        var meter = new ChannelCallMeter();
        SyncExecution Charged(SyncExecution execution) => meter.Made > cost
            ? execution with { CallsExtra = meter.Made - cost }
            : execution with { CallsUnused = cost - meter.Made };

        var data = new List<ChannelIncidentData>();
        var notes = new List<ChannelOrderNote>();
        foreach (var id in ids)
        {
            var result = await context.Connector.GetIncidentsAsync(context.Call, id, meter, cancellationToken);
            if (result is null || (result.IsSuccess && result.Value is null))
            {
                return Charged(SyncExecution.Fail(ConnectorError.Rejected(ConnectorGuard.InvalidValueCode, ConnectorGuard.InvalidValueMessage)));
            }

            if (!result.IsSuccess)
            {
                // CA 9: o canal diz que o pedido não é da conta: nada é gravado (nem das outras partes do carrinho). Os demais erros ficam com a fila.
                return Charged(SyncExecution.Fail(result.Error!));
            }

            data.AddRange((result.Value.Incidents ?? []).Where(i => i is not null));
            notes.AddRange((result.Value.Notes ?? []).Where(n => n is not null));
        }

        await incidents.RecordAsync(account, order.ExternalId, data, cancellationToken);
        await ReportUnknownAsync(account.Id, notes, cancellationToken);
        return Charged(SyncExecution.Ok);
    }

    /// <summary>
    /// CA 6: a ocorrência de tipo ou situação desconhecidos entrou como reclamação aberta; fica uma linha na saúde por código (forma de id; senão "desconhecido"),
    /// nunca com dado do comprador nem texto do canal.
    /// </summary>
    private async Task ReportUnknownAsync(Guid accountId, IReadOnlyList<ChannelOrderNote> notes, CancellationToken cancellationToken)
    {
        var codes = notes.Where(n => n.Kind == ChannelOrderNoteKinds.UnknownIncident)
            .Select(n => ChannelValues.IsExternalId(n.Code) ? n.Code! : "desconhecido").Distinct(StringComparer.Ordinal).Take(5);
        foreach (var code in codes)
        {
            await health.RecordAsync(accountId, HealthKinds.IncidentUnknown, code, HealthSeverity.Info,
                "O canal informou uma ocorrência de tipo ou situação que o sistema não conhece (código " + code + "): ela entrou como reclamação aberta. Confira no canal.",
                cancellationToken);
        }
    }
}

/// <summary>
/// Varredura de ocorrências da conta (MKT-01i CA 7): sem aviso de pós-venda garantido, a releitura periódica é o caminho que traz reclamações e devoluções. Pede
/// <c>orders.incidents</c> para os pedidos importados e pagos dentro da janela do canal e para os que têm ocorrência aberta, em voltas: cada passada pede até
/// <see cref="OrderSyncKinds.IncidentsPerRun"/> e guarda a posição; a volta seguinte só começa depois do intervalo do canal. Só enfileira (junta com o que já
/// estiver na fila).
/// </summary>
public static class ChannelIncidentSweep
{
    public static async Task EnqueueAsync(IMarketplacesDb db, ISyncQueue queue, Guid accountId, TimeSpan window, TimeSpan interval, DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(queue);
        if (window <= TimeSpan.Zero)
        {
            return;
        }

        var cursor = await db.SyncCursors.FirstOrDefaultAsync(c => c.AccountId == accountId && c.Kind == OrderSyncKinds.CursorIncidents, cancellationToken);
        var offset = int.TryParse(cursor?.Cursor, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var o) && o > 0 ? o : 0;
        if (offset == 0 && cursor?.LastRunAt is { } last && now - last < interval)
        {
            return;
        }

        var startedAt = offset == 0 ? now : cursor?.LastRunAt ?? now;
        var oldest = now - window;
        var open = ChannelIncidentStatus.Open;
        var ids = await db.ChannelOrders.AsNoTracking()
            .Where(c => c.AccountId == accountId && c.ImportState == ChannelOrderImportState.Imported
                && ((c.PaidAt != null && c.PaidAt >= oldest) || db.ChannelOrderIncidents.Any(i => i.ChannelOrderId == c.Id && i.Status == open)))
            .OrderByDescending(c => c.PaidAt).ThenBy(c => c.Id).Skip(offset).Take(OrderSyncKinds.IncidentsPerRun).Select(c => c.ExternalId).ToListAsync(cancellationToken);
        foreach (var id in ids)
        {
            var queued = await queue.EnqueueAsync(new SyncEnqueueRequest(accountId, OrderSyncKinds.Incidents, id, SyncRequestOrigin.System), cancellationToken);
            if (!queued.IsSuccess)
            {
                // Fila cheia: a posição não anda e a próxima passada pede de novo (junta com o que ficou na fila).
                return;
            }
        }

        if (cursor is null)
        {
            cursor = SyncCursor.Create(accountId, OrderSyncKinds.CursorIncidents);
            db.SyncCursors.Add(cursor);
        }

        cursor.Advance(ids.Count < OrderSyncKinds.IncidentsPerRun ? null : (offset + ids.Count).ToString(System.Globalization.CultureInfo.InvariantCulture), startedAt);
        await db.SaveChangesAsync(cancellationToken);
    }
}
