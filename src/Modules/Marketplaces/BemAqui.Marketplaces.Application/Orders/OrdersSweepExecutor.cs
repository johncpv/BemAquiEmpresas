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
/// desta varredura, com sobreposição. Com a chave desligada, não lê nada. Página maior que o teto é recusada sem andar a posição (revisão B1), e uma corrida
/// lê no máximo <see cref="OrderSyncKinds.MaxPagesPerRun"/> páginas (revisão B2): a contagem fica na posição guardada e a próxima varredura continua dali.
/// </summary>
public sealed class OrdersSweepExecutor(IMarketplacesDb db, IServiceProvider services, TimeProvider clock) : ISyncExecutor
{
    private const char PageSeparator = '|';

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
        var (pages, position) = ReadRun(run?.Cursor);
        var startedAt = run?.LastRunAt ?? now;
        var since = mark?.LastRunAt is { } last && last >= enabledAt - OrderSyncKinds.FirstWindow ? last : enabledAt - OrderSyncKinds.FirstWindow;
        var result = await context.Connector.ListOrdersAsync(context.Call, since, position, cancellationToken);
        if (result is null || (result.IsSuccess && result.Value?.OrderIds is null))
        {
            return SyncExecution.Fail(ConnectorError.Rejected(ConnectorGuard.InvalidValueCode, ConnectorGuard.InvalidValueMessage));
        }

        if (!result.IsSuccess)
        {
            return SyncExecution.Fail(result.Error!);
        }

        // Revisão B1: o canal devolveu mais do que a página pedida (entrada não confiável). Nada é pedido e a posição não anda: cortar perderia pedidos.
        if (result.Value.OrderIds.Count > OrderSyncKinds.PageMax)
        {
            return SyncExecution.Fail(ConnectorError.Rejected(ConnectorGuard.InvalidValueCode, ConnectorGuard.InvalidValueMessage));
        }

        // O serviço de fila depende do catálogo de executores: resolvido só aqui, para não fechar um ciclo na construção.
        var queue = services.GetRequiredService<ISyncQueue>();
        foreach (var id in result.Value.OrderIds.Where(ChannelValues.IsExternalId).Distinct(StringComparer.Ordinal))
        {
            var queued = await queue.EnqueueAsync(new SyncEnqueueRequest(account.Id, OrderSyncKinds.Fetch, id, SyncRequestOrigin.System), cancellationToken);
            if (!queued.IsSuccess)
            {
                // Fila cheia: a página é relida na próxima execução (a posição não anda).
                return SyncExecution.Fail(ConnectorError.Transient());
            }
        }

        var next = result.Value.NextCursor;
        if (!string.IsNullOrEmpty(next) && next.Length + 8 <= OrderSyncKinds.CursorMax && next != position)
        {
            if (run is null)
            {
                run = SyncCursor.Create(account.Id, OrderSyncKinds.CursorRun);
                db.SyncCursors.Add(run);
            }

            var read = pages + 1;
            var stop = read >= OrderSyncKinds.MaxPagesPerRun;
            run.Advance((stop ? 0 : read).ToString(System.Globalization.CultureInfo.InvariantCulture) + PageSeparator + next, startedAt);
            await db.SaveChangesAsync(cancellationToken);
            if (stop)
            {
                // Revisão B2: a corrida para aqui; a varredura seguinte (aviso, chave, retomada ou a periódica) continua desta posição.
                return SyncExecution.Ok;
            }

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

    /// <summary>A posição guardada é "páginas lidas|posição do canal"; formato antigo ou ilegível conta do zero.</summary>
    public static (int Pages, string? Position) ReadRun(string? stored)
    {
        if (string.IsNullOrEmpty(stored))
        {
            return (0, null);
        }

        var cut = stored.IndexOf(PageSeparator, StringComparison.Ordinal);
        return cut > 0 && int.TryParse(stored.AsSpan(0, cut), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var pages)
            ? (pages, stored[(cut + 1)..])
            : (0, stored);
    }
}
