using BemAqui.BuildingBlocks.Persistence;
using BemAqui.Parties.Contracts;
using BemAqui.Parties.Domain;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Parties.Application;

/// <summary>
/// <see cref="IChannelBuyers"/> (MKT-00j1): terceiro PF sem documento, e-mail, telefone ou endereço, com o rótulo "Comprador do canal". Duas importações ao mesmo
/// tempo do mesmo comprador deixam um cadastro (índice único parcial; a segunda relê o que a primeira gravou). Só o cadastro ativo, não excluído e não anonimizado,
/// com o papel Cliente, é reaproveitado (revisão A1): o outro solta o vínculo e nasce um provisório novo, para o pedido do canal nunca travar por causa do cadastro.
/// </summary>
public sealed class ChannelBuyers(IPartiesDb db, TimeProvider clock) : IChannelBuyers
{
    public const string OriginIndex = "ux_parties_origin_channel_external";

    public Task<Result<Guid>> EnsureProvisionalAsync(string channel, string buyerExternalId, CancellationToken cancellationToken = default) =>
        string.IsNullOrWhiteSpace(buyerExternalId) || buyerExternalId == ChannelBuyerLabels.ChannelPartyKey
            ? Task.FromResult<Result<Guid>>(Error.Validation(Error.Codes.Validation, "Comprador do canal inválido."))
            : EnsureAsync(channel, buyerExternalId, PartyKind.PF, ChannelBuyerLabels.LegalName, cancellationToken);

    /// <summary>MKT-00l CA 8: o terceiro do canal (a empresa do canal), devedor do título contra o canal; um por canal.</summary>
    public Task<Result<Guid>> EnsureChannelAsync(string channel, string legalName, CancellationToken cancellationToken = default) =>
        string.IsNullOrWhiteSpace(legalName) || legalName.Trim().Length > 100
            ? Task.FromResult<Result<Guid>>(Error.Validation(Error.Codes.Validation, "Nome do canal inválido."))
            : EnsureAsync(channel, ChannelBuyerLabels.ChannelPartyKey, PartyKind.PJ, legalName.Trim(), cancellationToken);

    private async Task<Result<Guid>> EnsureAsync(string channel, string buyerExternalId, PartyKind kind, string legalName, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(channel) || channel.Length > 32 || string.IsNullOrWhiteSpace(buyerExternalId) || buyerExternalId.Length > 40)
        {
            return Error.Validation(Error.Codes.Validation, "Comprador do canal inválido.");
        }

        var existing = await db.Parties.IgnoreQueryFilters().Include(p => p.Roles)
            .FirstOrDefaultAsync(p => p.OriginChannel == channel && p.OriginExternalId == buyerExternalId, cancellationToken);
        if (existing is not null && Usable(existing))
        {
            return existing.Id;
        }

        var party = new Party
        {
            Kind = kind,
            LegalName = legalName,
            CreatedAt = clock.GetUtcNow(),
            Origin = ChannelBuyerLabels.Origin,
        };
        party.SetOrigin(channel, buyerExternalId);
        party.Roles.Add(new PartyRole { PartyId = party.Id, Role = PartyRoleKind.Customer });

        // O cadastro antigo (inativo, excluído, anonimizado ou sem o papel Cliente) fica como está; só deixa de ser o comprador do canal.
        existing?.ReleaseOrigin();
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

            if (existing is not null)
            {
                await db.Parties.Entry(existing).ReloadAsync(cancellationToken);
            }

            var winner = await db.Parties.IgnoreQueryFilters().AsNoTracking().Include(p => p.Roles)
                .FirstOrDefaultAsync(p => p.OriginChannel == channel && p.OriginExternalId == buyerExternalId, cancellationToken);
            return winner is not null && Usable(winner) ? winner.Id : Error.Conflict("channel_buyer_conflict", "Não foi possível gravar o comprador do canal.");
        }
    }

    private static bool Usable(Party party) =>
        party.IsActive && !party.IsDeleted && party.AnonymizedAt is null && party.Roles.Any(r => r.Role == PartyRoleKind.Customer);
}
