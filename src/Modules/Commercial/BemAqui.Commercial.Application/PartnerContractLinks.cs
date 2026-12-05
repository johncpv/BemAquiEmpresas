using BemAqui.BuildingBlocks.Security;
using BemAqui.Commercial.Contracts;
using BemAqui.Commercial.Domain;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Commercial.Application;

/// <summary>
/// <see cref="IPartnerContractLinks"/> (INT-09a): lê as ligações do aplicativo do token (<see cref="ConnectedAppContext"/>); sem aplicativo na chamada, nada. O contrato de
/// outro aplicativo nunca aparece. Só leitura, sem rastreio.
/// </summary>
public sealed class PartnerContractLinks(ICommercialDb db, ConnectedAppContext app) : IPartnerContractLinks
{
    public const int MaxPerCall = 5_000;

    public async Task<IReadOnlyDictionary<string, PartnerContractLink>> FindManyAsync(IReadOnlyCollection<string> externalIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(externalIds);
        var wanted = externalIds.Where(e => !string.IsNullOrEmpty(e)).Distinct(StringComparer.Ordinal).ToList();
        if (app.Current?.AppId is not { } appId || wanted.Count == 0 || wanted.Count > MaxPerCall)
        {
            return new Dictionary<string, PartnerContractLink>(StringComparer.Ordinal);
        }

        var rows = await (
            from link in db.ContractExternalRefs.AsNoTracking()
            join contract in db.Contracts.AsNoTracking() on link.ContractId equals contract.Id
            where link.AppId == appId && wanted.Contains(link.ExternalId)
            select new { link.ExternalId, ContractId = contract.Id, contract.Number, contract.Status, contract.CompletedAt }).ToListAsync(cancellationToken);
        var contractIds = rows.Select(r => r.ContractId).ToList();
        var projects = await db.Projects.AsNoTracking().Where(p => contractIds.Contains(p.ContractId))
            .Select(p => new { p.ContractId, p.Id }).ToListAsync(cancellationToken);
        var projectOf = projects.GroupBy(p => p.ContractId).ToDictionary(g => g.Key, g => g.First().Id);
        return rows.ToDictionary(
            r => r.ExternalId,
            r => new PartnerContractLink(r.ExternalId, r.ContractId, projectOf.TryGetValue(r.ContractId, out var projectId) ? projectId : null, r.Number, Map(r.Status), r.CompletedAt),
            StringComparer.Ordinal);
    }

    private static ContractState Map(ContractStatus status) => status switch
    {
        ContractStatus.Completed => ContractState.Completed,
        ContractStatus.Cancelled => ContractState.Cancelled,
        _ => ContractState.Active,
    };
}
