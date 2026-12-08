using BemAqui.BuildingBlocks.Persistence;
using BemAqui.Parties.Contracts;
using BemAqui.Parties.Domain;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Parties.Application;

/// <summary>
/// <see cref="IChannelBuyers"/> (MKT-00j1): terceiro PF sem documento, e-mail, telefone ou endereço, com o rótulo "Comprador do canal". Duas importações ao mesmo
/// tempo do mesmo comprador deixam um cadastro (índice único parcial; a segunda relê o que a primeira gravou).
/// </summary>
public sealed class ChannelBuyers(IPartiesDb db, TimeProvider clock) : IChannelBuyers
{
    public const string OriginIndex = "ux_parties_origin_channel_external";

    public async Task<Result<Guid>> EnsureProvisionalAsync(string channel, string buyerExternalId, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(channel) || channel.Length > 32 || string.IsNullOrWhiteSpace(buyerExternalId) || buyerExternalId.Length > 40)
        {
            return Error.Validation(Error.Codes.Validation, "Comprador do canal inválido.");
        }

        var existing = await FindAsync(channel, buyerExternalId, cancellationToken);
        if (existing is not null)
        {
            return existing.Value;
        }

        var party = new Party
        {
            Kind = PartyKind.PF,
            LegalName = ChannelBuyerLabels.LegalName,
            CreatedAt = clock.GetUtcNow(),
            Origin = ChannelBuyerLabels.Origin,
            OriginChannel = channel,
            OriginExternalId = buyerExternalId,
        };
        party.Roles.Add(new PartyRole { PartyId = party.Id, Role = PartyRoleKind.Customer });
        db.Parties.Add(party);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return party.Id;
        }
        catch (DbUpdateException ex) when (DbErrors.IsUniqueViolation(ex, OriginIndex))
        {
            db.Parties.Entry(party).State = EntityState.Detached;
            foreach (var role in party.Roles)
            {
                db.PartyRoles.Entry(role).State = EntityState.Detached;
            }

            var winner = await FindAsync(channel, buyerExternalId, cancellationToken);
            return winner is { } id ? id : Error.Conflict("channel_buyer_conflict", "Não foi possível gravar o comprador do canal.");
        }
    }

    private async Task<Guid?> FindAsync(string channel, string buyerExternalId, CancellationToken cancellationToken) =>
        await db.Parties.IgnoreQueryFilters().AsNoTracking()
            .Where(p => p.OriginChannel == channel && p.OriginExternalId == buyerExternalId)
            .Select(p => (Guid?)p.Id)
            .FirstOrDefaultAsync(cancellationToken);
}
