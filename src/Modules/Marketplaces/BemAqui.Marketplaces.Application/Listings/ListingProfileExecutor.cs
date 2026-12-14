using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Application.Queue;
using BemAqui.Marketplaces.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Marketplaces.Application.Listings;

/// <summary>Tipos de pedido da ficha do anúncio (MKT-06a) na fila do canal. Os de publicar entram nas histórias seguintes.</summary>
public static class ListingDraftSyncKinds
{
    /// <summary>Ler o perfil de publicação da conta (CA 10): um por conta, chave fixa; a junção da fila é a coalescência.</summary>
    public const string Profile = "listing.profile";

    public const string ProfileKey = "profile";
}

/// <summary>
/// Executor do <c>listing.profile</c> (MKT-06a CA 10): lê o perfil de publicação da conta pelo conector e guarda na conta com a hora. Só lê no canal. Conta que
/// não está "Conectada" ou canal sem <see cref="ConnectorCapabilities.ListingPublish"/>: nada é chamado. Perfil fora da forma é recusado como resposta fora do esperado.
/// </summary>
public sealed class ListingProfileExecutor(IMarketplacesDb db, TimeProvider clock, IServiceProvider services) : ISyncExecutor
{
    public string Kind => ListingDraftSyncKinds.Profile;

    public SyncPriority Priority => SyncPriority.Import;

    public IReadOnlyCollection<string> PayloadKeys => [];

    public async Task<SyncExecution> ExecuteAsync(SyncContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var accountId = context.Call.Account.AccountId;
        var account = await db.ChannelAccounts.FirstOrDefaultAsync(a => a.Id == accountId && a.Status == ChannelAccountStatus.Connected, cancellationToken);
        if (account is null || !context.Connector.Capabilities.HasFlag(ConnectorCapabilities.ListingPublish))
        {
            return SyncExecution.NoCall;
        }

        var result = await context.Connector.GetPublishProfileAsync(context.Call, cancellationToken);
        if (result is null)
        {
            return SyncExecution.Fail(ConnectorError.Rejected(ConnectorGuard.InvalidValueCode, ConnectorGuard.InvalidValueMessage));
        }

        if (!result.IsSuccess)
        {
            return SyncExecution.Fail(ConnectorGuard.CheckError(result.Error));
        }

        if (result.Value is not { IsValid: true } profile || !account.SetPublishProfile(profile, clock.GetUtcNow()))
        {
            return SyncExecution.Fail(ConnectorError.Rejected(ConnectorGuard.InvalidValueCode, ConnectorGuard.InvalidValueMessage));
        }

        await db.SaveChangesAsync(cancellationToken);
        // "Título" ⇄ "Nome do grupo" muda a pendência de título: as fichas abertas da conta são recalculadas (resolvido na hora do uso, sem ciclo de serviços).
        await services.GetRequiredService<ListingDraftIssueCalculator>().RecalculateForAccountsAsync([accountId], cancellationToken);
        return SyncExecution.Ok;
    }
}
