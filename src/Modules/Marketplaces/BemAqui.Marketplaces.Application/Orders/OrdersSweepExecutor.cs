using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Application.Queue;
using BemAqui.Marketplaces.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Marketplaces.Application.Orders;

/// <summary>
/// Varredura de pedidos da conta (<c>orders.sweep</c>, MKT-00j1 CA 3, 4 e 16): lê uma página dos pedidos alterados desde a marca e pede a releitura de cada um
/// (<c>orders.fetch</c>, junta com o aviso do mesmo pedido). A primeira olha 30 dias antes de ligar a chave, para os pedidos abertos entrarem no espelho como
/// "Anterior à importação". Com mais páginas, guarda a posição (fora da linha auditada da conta) e se enfileira de novo; no fim, a marca anda para o início
/// desta varredura, com sobreposição. Com a chave desligada, não lê nada.
/// </summary>
public sealed class OrdersSweepExecutor(IMarketplacesDb db, IServiceProvider services, TimeProvider clock) : ISyncExecutor
{
    public string Kind => OrderSyncKinds.Sweep;

    public SyncPriority Priority => SyncPriority.Sweep;

    public IReadOnlyCollection<string> PayloadKeys => [];

    public async Task<SyncExecution> ExecuteAsync(SyncContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var account = await ChannelOrderAccounts.LoadAsync(db, context.Call.Account.AccountId, cancellationToken);
        if (account is null || !account.ImportOrdersEnabled || account.ImportOrdersEnabledAt is not { } enabledAt)
        {
            return SyncExecution.Ok;
        }

        var now = clock.GetUtcNow();
        var mark = await db.SyncCursors.FirstOrDefaultAsync(c => c.AccountId == account.Id && c.Kind == OrderSyncKinds.CursorMark, cancellationToken);
        var run = await db.SyncCursors.FirstOrDefaultAsync(c => c.AccountId == account.Id && c.Kind == OrderSyncKinds.CursorRun, cancellationToken);
        var startedAt = run?.LastRunAt ?? now;
        var since = mark?.LastRunAt is { } last && last >= enabledAt - OrderSyncKinds.FirstWindow ? last : enabledAt - OrderSyncKinds.FirstWindow;
        var result = await context.Connector.ListOrdersAsync(context.Call, since, run?.Cursor, cancellationToken);
        if (result is null || (result.IsSuccess && result.Value?.OrderIds is null))
        {
            return SyncExecution.Fail(ConnectorError.Rejected(ConnectorGuard.InvalidValueCode, ConnectorGuard.InvalidValueMessage));
        }

        if (!result.IsSuccess)
        {
            return SyncExecution.Fail(result.Error!);
        }

        // O serviço de fila depende do catálogo de executores: resolvido só aqui, para não fechar um ciclo na construção.
        var queue = services.GetRequiredService<ISyncQueue>();
        foreach (var id in result.Value.OrderIds.Where(ChannelValues.IsExternalId).Distinct(StringComparer.Ordinal).Take(OrderSyncKinds.PageMax))
        {
            var queued = await queue.EnqueueAsync(new SyncEnqueueRequest(account.Id, OrderSyncKinds.Fetch, id, SyncRequestOrigin.System), cancellationToken);
            if (!queued.IsSuccess)
            {
                // Fila cheia: a página é relida na próxima execução (a posição não anda).
                return SyncExecution.Fail(ConnectorError.Transient());
            }
        }

        var next = result.Value.NextCursor;
        if (!string.IsNullOrEmpty(next) && next.Length <= OrderSyncKinds.CursorMax && next != run?.Cursor)
        {
            if (run is null)
            {
                run = SyncCursor.Create(account.Id, OrderSyncKinds.CursorRun);
                db.SyncCursors.Add(run);
            }

            run.Advance(next, startedAt);
            await db.SaveChangesAsync(cancellationToken);
            var again = await queue.EnqueueAsync(new SyncEnqueueRequest(account.Id, OrderSyncKinds.Sweep, OrderSyncKinds.SweepKey, SyncRequestOrigin.System), cancellationToken);
            return again.IsSuccess ? SyncExecution.Ok : SyncExecution.Fail(ConnectorError.Transient());
        }

        if (mark is null)
        {
            mark = SyncCursor.Create(account.Id, OrderSyncKinds.CursorMark);
            db.SyncCursors.Add(mark);
        }

        mark.Advance(null, startedAt - OrderSyncKinds.Overlap);
        if (run is not null)
        {
            db.SyncCursors.Remove(run);
        }

        await db.SaveChangesAsync(cancellationToken);
        return SyncExecution.Ok;
    }
}
