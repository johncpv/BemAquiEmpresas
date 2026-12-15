using BemAqui.Commercial.Contracts;
using BemAqui.Commercial.Domain;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Commercial.Application;

/// <summary>
/// Diretório dos contratos externos para o Finance (INT-14a e INT-09a, ADR 0058 §8): acha a ligação pelo <b>aplicativo + externalId</b>
/// (<c>commercial.contract_external_refs</c>, INT-07b). O aplicativo chega como parâmetro, vindo da concessão do token no Finance; aqui nunca se lê o contexto do
/// aplicativo. Devolve a situação e a vigência; a regra de vigência é de quem consome. O de outro aplicativo nunca aparece, mesmo com o mesmo externalId.
/// </summary>
public sealed class PartnerContractDirectory(ICommercialDb db) : IPartnerContractDirectory
{
    public async Task<IReadOnlyDictionary<string, PartnerContractRef>> FindAsync(Guid appId, IReadOnlyCollection<string> externalIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(externalIds);
        var result = new Dictionary<string, PartnerContractRef>(StringComparer.Ordinal);
        var ids = externalIds.Where(e => !string.IsNullOrEmpty(e)).Distinct(StringComparer.Ordinal).ToList();
        if (ids.Count == 0 || ids.Count > IPartnerContractDirectory.MaxPerCall)
        {
            return result;
        }

        var rows = await (from r in db.ContractExternalRefs.AsNoTracking()
                          join c in db.Contracts.AsNoTracking() on r.ContractId equals c.Id
                          where r.AppId == appId && ids.Contains(r.ExternalId)
                          select new { r.ExternalId, r.ContractId, r.Category, c.Number, c.Status, r.StartsOn, r.EndsOn, c.CompletedAt, c.PartyId }).ToListAsync(cancellationToken);
        var contractIds = rows.Select(r => r.ContractId).ToList();
        var projectOf = (await db.Projects.AsNoTracking().Where(p => contractIds.Contains(p.ContractId)).Select(p => new { p.ContractId, p.Id }).ToListAsync(cancellationToken))
            .GroupBy(p => p.ContractId).ToDictionary(g => g.Key, g => g.First().Id);

        // O banco compara sem diferenciar só pela colação; aqui vale a comparação exata (Ordinal) do externalId.
        foreach (var row in rows.Where(r => ids.Contains(r.ExternalId, StringComparer.Ordinal)))
        {
            result[row.ExternalId] = new PartnerContractRef(row.ContractId, row.Category, row.Number, projectOf.TryGetValue(row.ContractId, out var projectId) ? projectId : null,
                Map(row.Status), row.StartsOn, row.EndsOn, row.CompletedAt, row.PartyId);
        }

        return result;
    }

    private static ContractState Map(ContractStatus status) => status switch
    {
        ContractStatus.Completed => ContractState.Completed,
        ContractStatus.Cancelled => ContractState.Cancelled,
        _ => ContractState.Active,
    };
}
