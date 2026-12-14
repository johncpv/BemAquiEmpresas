using System.Globalization;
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
public sealed class FetchIncidentsExecutor(ChannelIncidentRecorder incidents, IMarketplacesDb db, IChannelHealth health, TimeProvider clock) : ISyncExecutor
{
    /// <summary>Teto de pedidos do carrinho considerados numa reconsulta.</summary>
    public const int MaxMembers = 20;

    /// <summary>
    /// Revisão B2: teto de chamadas de uma reconsulta. Atingido, os pedidos do carrinho que faltam ficam para a próxima; o início gira a cada volta da varredura,
    /// para que todos sejam lidos ao longo das voltas (o que já foi lido só é atualizado: nada é apagado por faltar).
    /// </summary>
    public const int MaxCallsPerRun = 12;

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

        var cart = order.Members.Count > 0;
        var ids = cart
            ? Rotate(order.Members.Where(ChannelValues.IsExternalId).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).Take(MaxMembers).ToList(),
                context.Connector.Limits.IncidentSweepInterval)
            : [order.ExternalId];
        var meter = new ChannelCallMeter();
        SyncExecution Charged(SyncExecution execution) => meter.Made > cost
            ? execution with { CallsExtra = meter.Made - cost }
            : execution with { CallsUnused = cost - meter.Made };

        var data = new List<ChannelIncidentData>();
        var notes = new List<ChannelOrderNote>();
        var skipped = 0;
        foreach (var id in ids)
        {
            if (meter.Made >= MaxCallsPerRun)
            {
                break;
            }

            var result = await context.Connector.GetIncidentsAsync(context.Call, id, meter, cancellationToken);
            if (result is null || (result.IsSuccess && result.Value is null))
            {
                return Charged(SyncExecution.Fail(ConnectorError.Rejected(ConnectorGuard.InvalidValueCode, ConnectorGuard.InvalidValueMessage)));
            }

            if (!result.IsSuccess)
            {
                // Revisão B3: no carrinho, um pedido negado ou recusado pelo canal fica de fora (com registro) e os outros seguem. Pedido avulso negado: nada é
                // gravado (CA 9). Credencial, limite e falha passageira ficam com a fila.
                if (cart && result.Error is ConnectorError.NotFoundError or ConnectorError.RejectedError)
                {
                    skipped++;
                    continue;
                }

                return Charged(SyncExecution.Fail(result.Error!));
            }

            data.AddRange((result.Value.Incidents ?? []).Where(i => i is not null));
            notes.AddRange((result.Value.Notes ?? []).Where(n => n is not null));
        }

        await incidents.RecordAsync(account, order.ExternalId, data, cancellationToken);
        await ReportUnknownAsync(account.Id, notes, cancellationToken);
        if (skipped > 0)
        {
            await health.RecordAsync(account.Id, HealthKinds.IncidentRejected, order.ExternalId, HealthSeverity.Warning,
                "Pedido " + order.ExternalId + ": o canal não deixou ler as ocorrências de " + skipped.ToString(CultureInfo.InvariantCulture)
                + " pedido(s) do carrinho. Os outros foram lidos; confira no canal.", cancellationToken);
        }

        return Charged(SyncExecution.Ok);
    }

    /// <summary>Revisão B2: o início da leitura do carrinho gira a cada intervalo da varredura, para o teto de chamadas não deixar sempre os mesmos de fora.</summary>
    private List<string> Rotate(List<string> ids, TimeSpan interval)
    {
        if (ids.Count < 2)
        {
            return ids;
        }

        var step = Math.Max(1, (long)interval.TotalMinutes);
        var start = (int)((clock.GetUtcNow().ToUnixTimeSeconds() / 60 / step) % ids.Count);
        return [.. ids.Skip(start), .. ids.Take(start)];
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
/// Varredura de ocorrências da conta (MKT-01i CA 7): sem aviso de pós-venda garantido, a releitura periódica é o caminho que traz reclamações e devoluções. Cada volta
/// pede <c>orders.incidents</c> primeiro para os pedidos com ocorrência aberta (revisão B1: o prazo de resposta vem antes) e depois para os importados e pagos dentro
/// da janela do canal. Cada passada pede até <see cref="OrderSyncKinds.IncidentsPerRun"/> e guarda a posição por chave (revisão B1: id e data do pagamento, não
/// deslocamento, para pedido novo não empurrar a lista); a volta seguinte só começa depois do intervalo do canal. Só enfileira (junta com o que já estiver na fila).
/// </summary>
public static class ChannelIncidentSweep
{
    private const string OpenPhase = "o";
    private const string WindowPhase = "w";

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
        var position = Position.Parse(cursor?.Cursor);
        if (position is null && cursor?.LastRunAt is { } last && now - last < interval)
        {
            return;
        }

        var startedAt = position is null ? now : cursor?.LastRunAt ?? now;
        var phase = position ?? new Position(OpenPhase, null, null);
        var budget = OrderSyncKinds.IncidentsPerRun;
        var open = ChannelIncidentStatus.Open;
        var imported = db.ChannelOrders.AsNoTracking().Where(c => c.AccountId == accountId && c.ImportState == ChannelOrderImportState.Imported);

        if (phase.Phase == OpenPhase)
        {
            var after = phase.Id;
            var openOrders = imported.Where(c => db.ChannelOrderIncidents.Any(i => i.ChannelOrderId == c.Id && i.Status == open));
            if (after is { } a)
            {
                openOrders = openOrders.Where(c => c.Id.CompareTo(a) > 0);
            }

            var found = await openOrders.OrderBy(c => c.Id).Take(budget).Select(c => new { c.Id, c.ExternalId }).ToListAsync(cancellationToken);
            if (!await EnqueueAllAsync(queue, accountId, found.Select(f => f.ExternalId), cancellationToken))
            {
                return;
            }

            budget -= found.Count;
            phase = found.Count == OrderSyncKinds.IncidentsPerRun ? new Position(OpenPhase, found[^1].Id, null) : new Position(WindowPhase, null, null);
        }

        if (phase.Phase == WindowPhase && budget > 0)
        {
            var oldest = now - window;
            var inWindow = imported.Where(c => c.PaidAt != null && c.PaidAt >= oldest
                && !db.ChannelOrderIncidents.Any(i => i.ChannelOrderId == c.Id && i.Status == open));
            if (phase.PaidAt is { } paid && phase.Id is { } id)
            {
                inWindow = inWindow.Where(c => c.PaidAt < paid || (c.PaidAt == paid && c.Id.CompareTo(id) > 0));
            }

            var found = await inWindow.OrderByDescending(c => c.PaidAt).ThenBy(c => c.Id).Take(budget)
                .Select(c => new { c.Id, c.ExternalId, c.PaidAt }).ToListAsync(cancellationToken);
            if (!await EnqueueAllAsync(queue, accountId, found.Select(f => f.ExternalId), cancellationToken))
            {
                return;
            }

            phase = found.Count == budget ? new Position(WindowPhase, found[^1].Id, found[^1].PaidAt) : null;
        }

        if (cursor is null)
        {
            cursor = SyncCursor.Create(accountId, OrderSyncKinds.CursorIncidents);
            db.SyncCursors.Add(cursor);
        }

        cursor.Advance(phase?.ToString(), startedAt);
        await db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>Fila cheia: a posição não anda e a próxima passada pede de novo (junta com o que ficou na fila).</summary>
    private static async Task<bool> EnqueueAllAsync(ISyncQueue queue, Guid accountId, IEnumerable<string> ids, CancellationToken cancellationToken)
    {
        foreach (var id in ids)
        {
            var queued = await queue.EnqueueAsync(new SyncEnqueueRequest(accountId, OrderSyncKinds.Incidents, id, SyncRequestOrigin.System), cancellationToken);
            if (!queued.IsSuccess)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Posição da volta: a fase (abertas ou janela), o último pedido pedido e, na janela, a data do pagamento dele. Texto curto, conferido na leitura.</summary>
    private sealed record Position(string Phase, Guid? Id, DateTimeOffset? PaidAt)
    {
        public override string ToString() => Phase + "|" + Id?.ToString("N") + "|" + PaidAt?.UtcTicks.ToString(CultureInfo.InvariantCulture);

        public static Position? Parse(string? text)
        {
            var parts = text?.Split('|');
            if (parts is not { Length: 3 } || parts[0] is not (OpenPhase or WindowPhase))
            {
                return null;
            }

            Guid? id = Guid.TryParseExact(parts[1], "N", out var g) ? g : null;
            DateTimeOffset? paidAt = long.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out var ticks) && ticks > 0 && ticks <= DateTimeOffset.MaxValue.UtcTicks
                ? new DateTimeOffset(ticks, TimeSpan.Zero) : null;
            return new Position(parts[0], id, paidAt);
        }
    }
}
