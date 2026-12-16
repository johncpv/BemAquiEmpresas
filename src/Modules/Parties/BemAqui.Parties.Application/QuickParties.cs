using BemAqui.Parties.Contracts;
using BemAqui.Parties.Domain;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Parties.Application;

/// <summary><see cref="IQuickParties"/> (BNK-05a): o terceiro mínimo, só com o nome, para o lançamento a partir do extrato.</summary>
public sealed class QuickParties(IPartiesDb db, TimeProvider clock) : IQuickParties
{
    public const int MaxNameLength = 100;

    public async Task<Result<Guid>> EnsureByNameAsync(string name, PartyRoleKind role, CancellationToken cancellationToken = default)
    {
        var clean = name?.Trim() ?? string.Empty;
        if (clean.Length is < 2 or > MaxNameLength)
        {
            return Error.Validation(Error.Codes.Validation, $"Informe o nome do {(role == PartyRoleKind.Customer ? "cliente" : "fornecedor")} com 2 a {MaxNameLength} caracteres.",
                new Dictionary<string, string[]> { ["partyName"] = ["Informe o nome com 2 a 100 caracteres."] });
        }

        var pattern = clean.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("%", "\\%", StringComparison.Ordinal).Replace("_", "\\_", StringComparison.Ordinal);
        var existing = await db.Parties.Where(p => p.IsActive && p.AnonymizedAt == null && !p.ChannelBuyer && p.Roles.Any(r => r.Role == role)
            && (EF.Functions.ILike(p.LegalName, pattern, "\\") || (p.TradeName != null && EF.Functions.ILike(p.TradeName, pattern, "\\")))).Select(p => (Guid?)p.Id).FirstOrDefaultAsync(cancellationToken);
        if (existing is { } id)
        {
            return id;
        }

        var party = new Party { Kind = PartyKind.PJ, LegalName = clean, CreatedAt = clock.GetUtcNow() };
        party.Roles.Add(new PartyRole { PartyId = party.Id, Role = role });
        db.Parties.Add(party);
        await db.SaveChangesAsync(cancellationToken);
        return party.Id;
    }
}
