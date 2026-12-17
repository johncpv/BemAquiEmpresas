using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Application.Queue;
using BemAqui.Marketplaces.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Marketplaces.Application.Listings;

/// <summary>
/// <c>listing.adopt</c> (MKT-06i CA 3, 15, 17 e 18): <b>lê</b> o anúncio no canal para a adoção (nenhuma escrita), na menor prioridade e dentro da cota (o custo
/// declarado é o do conector, e o que não foi usado volta). A resposta é entrada não confiável: outro vendedor, id diferente ou conteúdo fora do esperado
/// descartam como falha de integração, sem criar ficha. 403 ou "não existe" no anúncio: "Não adotado: o canal não deixou ler este anúncio" (sem dizer se existe).
/// Limite e falha passageira: a fila tenta de novo; esgotadas as tentativas, "Não adotado" com "Tentar de novo". No lote, a ficha nasce assim que a leitura chega.
/// </summary>
public sealed class ListingAdoptExecutor(IMarketplacesDb db, IServiceProvider services, TimeProvider clock) : ISyncExecutor
{
    public string Kind => ListingAdoptionSyncKinds.Adopt;

    public SyncPriority Priority => SyncPriority.Sweep;

    public IReadOnlyCollection<string> PayloadKeys => [];

    public int CallCost(IMarketplaceConnector connector)
    {
        ArgumentNullException.ThrowIfNull(connector);
        return Math.Clamp(connector.ReadListingContentCalls, 1, 3);
    }

    public async Task<SyncExecution> ExecuteAsync(SyncContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var connector = context.Connector;
        var cost = CallCost(connector);
        var accountId = context.Call.Account.AccountId;
        if (!Guid.TryParse(context.Key, out var listingId))
        {
            return SyncExecution.NoCall;
        }

        var account = await db.ChannelAccounts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == accountId && a.Status == ChannelAccountStatus.Connected, cancellationToken);
        var listing = account is null ? null : await db.Listings.AsNoTracking().FirstOrDefaultAsync(l => l.Id == listingId && l.AccountId == accountId, cancellationToken);
        var adoption = listing is null ? null
            : await db.ListingAdoptions.Where(a => a.AccountId == accountId && a.ListingId == listingId && a.State == ListingAdoptionState.Reading)
                .OrderByDescending(a => a.CreatedAt).ThenByDescending(a => a.Id).FirstOrDefaultAsync(cancellationToken);
        if (account is null || listing is null || adoption is null)
        {
            return SyncExecution.NoCall;
        }

        if (!connector.Capabilities.HasFlag(ConnectorCapabilities.ListingEdit) || !ChannelValues.IsExternalId(listing.ExternalId))
        {
            adoption.Fail(ListingAdoptionRules.IntegrationReason);
            await db.SaveChangesAsync(cancellationToken);
            return SyncExecution.NoCall;
        }

        var meter = new ChannelCallMeter();
        var read = await connector.ReadListingContentAsync(context.Call, listing.ExternalId, meter, cancellationToken);
        var unused = Math.Max(0, cost - meter.Made);
        if (read is null)
        {
            adoption.Fail(ListingAdoptionRules.IntegrationReason);
            await db.SaveChangesAsync(cancellationToken);
            return SyncExecution.Unused(unused);
        }

        if (!read.IsSuccess)
        {
            switch (read.Error)
            {
                case ConnectorError.NotFoundError:
                    adoption.Fail(ListingAdoptionRules.ForbiddenReason);
                    break;
                case ConnectorError.RejectedError:
                    adoption.Fail(ListingAdoptionRules.IntegrationReason);
                    break;
                default:
                    // Limite, falha passageira ou acesso: a fila decide a espera e a nova tentativa (o anúncio continua "lendo").
                    return SyncExecution.Fail(read.Error!, unused);
            }

            await db.SaveChangesAsync(cancellationToken);
            return SyncExecution.Unused(unused);
        }

        // CA 18: a resposta precisa ser do anúncio pedido e do vendedor da conta; senão, falha de integração e nenhuma ficha.
        var data = read.Value.Listing;
        if (data is null || !string.Equals(data.ExternalId, listing.ExternalId, StringComparison.Ordinal)
            || !string.Equals(data.SellerId, context.Call.Account.SellerId, StringComparison.Ordinal) || string.IsNullOrWhiteSpace(data.Title))
        {
            adoption.Fail(ListingAdoptionRules.IntegrationReason);
            await db.SaveChangesAsync(cancellationToken);
            return SyncExecution.Unused(unused);
        }

        var clean = ListingAdopter.FromRead(read.Value);
        if (string.IsNullOrWhiteSpace(clean.Title))
        {
            adoption.Fail(ListingAdoptionRules.IntegrationReason);
            await db.SaveChangesAsync(cancellationToken);
            return SyncExecution.Unused(unused);
        }

        var now = clock.GetUtcNow();
        adoption.Read(ListingAdopter.Serialize(clean, data.EditRules), connector.ContentHash(clean.ToContent()), now);
        await db.SaveChangesAsync(cancellationToken);
        if (adoption.AutoAdopt && adoption.State == ListingAdoptionState.Ready)
        {
            var adopter = services.GetRequiredService<ListingAdopter>();
            var adopted = await adopter.AdoptAsync(account, adoption, adoption.RequestedBy, cancellationToken);
            if (adopted.IsFailure)
            {
                db.ChangeTracker.Clear();
                var again = await db.ListingAdoptions.FirstAsync(a => a.Id == adoption.Id, cancellationToken);
                again.Fail(adopted.Error!.Message);
                await db.SaveChangesAsync(cancellationToken);
            }
        }

        return SyncExecution.Unused(unused);
    }

    /// <summary>Esgotadas as tentativas (limite ou canal fora do ar), o anúncio fica "Não adotado" com "Tentar de novo" (CA 15).</summary>
    public async Task OnDeadLetteredAsync(Guid accountId, string key, CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(key, out var listingId))
        {
            return;
        }

        var reading = await db.ListingAdoptions.Where(a => a.AccountId == accountId && a.ListingId == listingId && a.State == ListingAdoptionState.Reading)
            .ToListAsync(cancellationToken);
        foreach (var item in reading)
        {
            item.Fail(ListingAdoptionRules.NoAnswerReason);
        }

        await db.SaveChangesAsync(cancellationToken);
    }
}
