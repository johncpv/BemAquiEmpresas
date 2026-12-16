using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Application.Queue;
using BemAqui.Marketplaces.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Marketplaces.Application.Listings;

/// <summary>
/// Executor do pedido <c>listings.fetch</c> (MKT-00e1 CA 10): relê <b>um</b> anúncio (a chave do pedido é o id dele no canal) quando um aviso diz que mudou. Mesmo
/// hash do que está guardado, nada é gravado; "não existe" marca como removido; vendedor diferente do da conta descarta. A resposta do canal vale como entrada
/// não confiável.
/// </summary>
public sealed class FetchListingExecutor(ListingImporter importer, IMarketplacesDb db, IServiceProvider services) : ISyncExecutor
{
    public string Kind => ListingSyncKinds.Fetch;

    public SyncPriority Priority => SyncPriority.Import;

    public IReadOnlyCollection<string> PayloadKeys => [];

    public IReadOnlyCollection<string> Subjects => [ListingSyncKinds.Fetch, ListingSyncKinds.Subject];

    public async Task<SyncExecution> ExecuteAsync(SyncContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (!ChannelValues.IsExternalId(context.Key))
        {
            return SyncExecution.Ok;
        }

        var accountRef = context.Call.Account.AccountId;
        if (!await db.ChannelAccounts.AsNoTracking().AnyAsync(a => a.Id == accountRef && a.Status == ChannelAccountStatus.Connected, cancellationToken))
        {
            return SyncExecution.Ok;
        }

        var result = await context.Connector.GetListingAsync(context.Call, context.Key, cancellationToken);
        if (result is null)
        {
            return SyncExecution.Fail(ConnectorError.Rejected(ConnectorGuard.InvalidValueCode, ConnectorGuard.InvalidValueMessage));
        }

        var accountId = context.Call.Account.AccountId;
        if (!result.IsSuccess)
        {
            if (result.Error is ConnectorError.NotFoundError)
            {
                await importer.MarkRemovedAsync(accountId, context.Key, cancellationToken);
                await TrackAsync(accountId, context.Key, cancellationToken);
                return SyncExecution.Ok;
            }

            return SyncExecution.Fail(result.Error!);
        }

        var target = new ListingImportTarget(accountId, context.Call.Account.SellerId, context.Connector.ChannelHosts ?? [], context.Connector.Limits.BatchSize);
        await importer.ApplyOneAsync(target, context.Key, result.Value, cancellationToken);
        // MKT-06f CA 4: a leitura compara o conteúdo do canal com o último que o ERP conhece ("Alterado no canal").
        await services.GetRequiredService<ListingContentWatcher>().ObserveAsync(context.Connector.ContentHash, accountId, [result.Value], cancellationToken);
        await TrackAsync(accountId, context.Key, cancellationToken);
        return SyncExecution.Ok;
    }

    // MKT-06d CA 11: a releitura do anúncio publicado pelo sistema leva a ficha junto (revisão do canal). Resolvido na hora do uso (sem ciclo no contêiner).
    private Task TrackAsync(Guid accountId, string externalId, CancellationToken cancellationToken) =>
        services.GetRequiredService<ListingPublishTracker>().OnListingReadAsync(accountId, externalId, cancellationToken);
}
