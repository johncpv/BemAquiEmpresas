using BemAqui.Commercial.Contracts;
using BemAqui.Commercial.Domain;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Commercial.Application;

/// <summary>
/// Diretório dos contratos externos para o Finance (INT-14a, ADR 0058 §8): acha a ligação pelo <b>aplicativo + externalId</b> (<c>commercial.contract_external_refs</c>,
/// INT-07b). O aplicativo chega como parâmetro, vindo da concessão do token no Finance; aqui nunca se lê o contexto do aplicativo. Só devolve contrato não cancelado nem
/// concluído e vigente na data pedida (início até a data; fim nulo ou depois dela). O de outro aplicativo nunca aparece, mesmo com o mesmo externalId.
/// </summary>
public sealed class PartnerContractDirectory(ICommercialDb db) : IPartnerContractDirectory
{
    public async Task<IReadOnlyDictionary<string, PartnerContractRef>> FindAsync(Guid appId, IReadOnlyCollection<string> externalIds, DateOnly asOf, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(externalIds);
        var result = new Dictionary<string, PartnerContractRef>(StringComparer.Ordinal);
        if (externalIds.Count == 0)
        {
            return result;
        }

        var ids = externalIds.Distinct(StringComparer.Ordinal).ToList();
        var rows = await (from r in db.ContractExternalRefs.AsNoTracking()
                          join c in db.Contracts.AsNoTracking() on r.ContractId equals c.Id
                          where r.AppId == appId && ids.Contains(r.ExternalId)
                              && c.Status != ContractStatus.Cancelled && c.Status != ContractStatus.Completed
                              && r.StartsOn <= asOf && (r.EndsOn == null || r.EndsOn >= asOf)
                          select new { r.ExternalId, r.ContractId, r.Category }).ToListAsync(cancellationToken);

        // O banco compara sem diferenciar só pela colação; aqui vale a comparação exata (Ordinal) do externalId.
        foreach (var row in rows.Where(r => ids.Contains(r.ExternalId, StringComparer.Ordinal)))
        {
            result[row.ExternalId] = new PartnerContractRef(row.ContractId, row.Category);
        }

        return result;
    }
}
