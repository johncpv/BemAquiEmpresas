using BemAqui.BuildingBlocks.Persistence;
using BemAqui.Commercial.Contracts;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Commercial.Application;

/// <summary>
/// Trava do contrato externo antes de mudar a situação do contrato (conclusão, cancelamento, reabertura): a mesma chave do <c>PUT /contracts/{externalId}</c> e do
/// fechamento de competência (<see cref="PartnerContractLocks"/>), para o fechamento não conferir um contrato que está mudando (revisão de segurança da INT-09a, M1).
/// Contrato sem ligação com aplicativo parceiro não trava nada. Precisa de transação aberta; quem chama relê a situação depois da trava.
/// </summary>
internal static class ContractPartnerLock
{
    public static async Task LockAsync(ICommercialDb db, Guid contractId, CancellationToken cancellationToken)
    {
        var refs = await db.ContractExternalRefs.AsNoTracking().Where(r => r.ContractId == contractId).Select(r => new { r.AppId, r.ExternalId }).ToListAsync(cancellationToken);
        await AdvisoryLocks.LockAllAsync(db.Database, refs.Select(r => PartnerContractLocks.KeyOf(r.AppId, r.ExternalId)), cancellationToken);
    }
}
