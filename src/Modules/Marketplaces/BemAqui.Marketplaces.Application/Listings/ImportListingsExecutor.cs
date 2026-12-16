using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Application.Queue;
using BemAqui.Marketplaces.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Marketplaces.Application.Listings;

/// <summary>
/// Executor do pedido <c>listings.import</c> (MKT-00e1 CA 3, 4, 5 e 9): <b>uma página por execução</b>, uma chamada ao canal por vez dentro do orçamento, do lote e do
/// tempo da fila (S-9). A página é gravada e o cursor anda em <c>sync_cursors</c>; se há mais, o executor enfileira o mesmo pedido de novo (a fila junta repetições) e
/// cede a vez às outras contas. Só lê o canal: nenhuma chamada altera anúncio, estoque ou preço. É um dos poucos que chamam o conector, sempre pela fila.
/// </summary>
public sealed class ImportListingsExecutor(ListingImporter importer, IMarketplacesDb db, IServiceProvider services) : ISyncExecutor
{
    public string Kind => ListingSyncKinds.Import;

    public SyncPriority Priority => SyncPriority.Import;

    public IReadOnlyCollection<string> PayloadKeys => [];

    public IReadOnlyCollection<string> Subjects => [ListingSyncKinds.Import, ListingSyncKinds.Subject];

    /// <summary>Uma página pode fazer mais de uma chamada (ex.: a busca e o lote de detalhe): o custo é o que o conector declara.</summary>
    public int CallCost(IMarketplaceConnector connector) => Math.Max(1, connector?.ListListingsCalls ?? 1);

    public async Task<SyncExecution> ExecuteAsync(SyncContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var accountId = context.Call.Account.AccountId;
        if (!await db.ChannelAccounts.AsNoTracking().AnyAsync(a => a.Id == accountId && a.Status == ChannelAccountStatus.Connected, cancellationToken))
        {
            return SyncExecution.Ok;
        }

        var run = await importer.BeginAsync(accountId, cancellationToken);
        var result = await context.Connector.ListListingsAsync(context.Call, run.Cursor, cancellationToken);
        if (result is null || (result.IsSuccess && result.Value is null))
        {
            return SyncExecution.Fail(ConnectorError.Rejected(ConnectorGuard.InvalidValueCode, ConnectorGuard.InvalidValueMessage));
        }

        if (!result.IsSuccess)
        {
            if (result.Error is ConnectorError.RejectedError { Code: ListingErrorCodes.ScanRestartsExceeded })
            {
                // A varredura venceu vezes demais (M3): a importação em andamento é abandonada (a próxima recomeça do início) e o pedido falha com o evento de saúde.
                await importer.AbandonRunAsync(accountId, cancellationToken);
            }

            return SyncExecution.Fail(result.Error!);
        }

        var target = new ListingImportTarget(accountId, context.Call.Account.SellerId, context.Connector.ChannelHosts ?? [], context.Connector.Limits.BatchSize);
        var outcome = await importer.ApplyPageAsync(target, run, result.Value, cancellationToken);
        // MKT-06f CA 4: cada página compara o conteúdo lido com o último que o ERP conhece ("Alterado no canal").
        await services.GetRequiredService<ListingContentWatcher>().ObserveAsync(context.Connector.ContentHash, target.AccountId, result.Value.Items, cancellationToken);
        if (outcome.Invalid)
        {
            return SyncExecution.Fail(ConnectorError.Rejected(ConnectorGuard.InvalidValueCode, ConnectorGuard.InvalidValueMessage));
        }

        if (outcome.HasMore)
        {
            // O serviço de fila depende do catálogo de executores: resolvido só aqui, para não fechar um ciclo na construção.
            var queued = await services.GetRequiredService<ISyncQueue>().EnqueueAsync(
                new SyncEnqueueRequest(accountId, ListingSyncKinds.Import, ListingSyncKinds.ImportKey, context.Origin == SyncRequestOrigin.Manual ? SyncRequestOrigin.Manual : SyncRequestOrigin.System), cancellationToken);
            if (queued.IsFailure)
            {
                // O cursor já andou: a nova tentativa continua da próxima página.
                return SyncExecution.Fail(ConnectorError.Transient());
            }
        }

        return SyncExecution.Ok;
    }
}
