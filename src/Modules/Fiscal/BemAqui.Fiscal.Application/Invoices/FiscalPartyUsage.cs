using BemAqui.Fiscal.Contracts;
using BemAqui.Fiscal.Domain;
using BemAqui.Parties.Contracts;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Fiscal.Application.Invoices;

/// <summary>
/// Uso do terceiro pelo Fiscal (MKT-00o, revisão M3): nota de saída de produção autorizada contra o terceiro, ainda na guarda fiscal (5 anos do fim do
/// exercício), segura o cadastro — não é excluído nem minimizado pela eliminação do dado do comprador do canal. Passada a guarda, deixa de contar.
/// </summary>
public sealed class FiscalPartyUsage(IFiscalDb db, TimeProvider clock) : IPartyUsageProvider
{
    public async Task<string?> UsageAsync(Guid partyId, CancellationToken cancellationToken = default)
    {
        // Emitida a partir de 1/1 do ano (hoje − 5 anos): a guarda dela vai até 31/12 de (ano + 5), ainda não vencida.
        var from = new DateOnly(DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime).Year - FiscalCustody.Years, 1, 1);
        return await db.OutgoingInvoices.AsNoTracking().AnyAsync(i => i.PartyId == partyId && i.Environment == FiscalEnvironment.Production
            && (i.Status == OutgoingInvoiceStatus.Authorized || i.Status == OutgoingInvoiceStatus.Cancelled) && i.IssuedOn != null && i.IssuedOn >= from, cancellationToken)
            ? "notas fiscais"
            : null;
    }
}
