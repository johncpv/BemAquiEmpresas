using BemAqui.BuildingBlocks.Persistence;
using BemAqui.Parties.Contracts;
using BemAqui.Parties.Domain;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Parties.Application;

/// <summary>
/// <see cref="IChannelBuyers"/> (MKT-00j1 e MKT-00j2). O provisório é PF sem documento, e-mail, telefone ou endereço, com o rótulo "Comprador do canal"; duas
/// importações ao mesmo tempo do mesmo comprador deixam um cadastro (índice único parcial; a segunda relê o que a primeira gravou). Só o cadastro ativo, não excluído
/// e não anonimizado, com o papel Cliente, é reaproveitado como provisório (revisão A1). Com documento válido, o terceiro que já existe é só referenciado (S-8); o
/// criado pelo módulo leva nome, documento, endereço fiscal e o papel Cliente, nunca telefone nem e-mail (D-11).
/// </summary>
public sealed class ChannelBuyers(IPartiesDb db, TimeProvider clock, IEnumerable<IPartyUsageProvider> usages) : IChannelBuyers
{
    public const string OriginIndex = "ux_parties_origin_channel_external";

    private const string DuplicateDocument = "Já existe um cadastro com este documento. Use o cadastro existente no pedido de venda.";

    public Task<Result<Guid>> EnsureProvisionalAsync(string channel, string buyerExternalId, CancellationToken cancellationToken = default) =>
        buyerExternalId == ChannelBuyerLabels.ChannelPartyKey
            ? Task.FromResult<Result<Guid>>(Error.Validation(Error.Codes.Validation, "Comprador do canal inválido."))
            : EnsureOriginAsync(channel, buyerExternalId, PartyKind.PF, ChannelBuyerLabels.LegalName, cancellationToken);

    /// <summary>MKT-00l CA 8: o terceiro do canal (a empresa do canal), devedor do título contra o canal; um por canal.</summary>
    public Task<Result<Guid>> EnsureChannelAsync(string channel, string legalName, CancellationToken cancellationToken = default) =>
        string.IsNullOrWhiteSpace(legalName) || legalName.Trim().Length > 100
            ? Task.FromResult<Result<Guid>>(Error.Validation(Error.Codes.Validation, "Nome do canal inválido."))
            : EnsureOriginAsync(channel, ChannelBuyerLabels.ChannelPartyKey, PartyKind.PJ, legalName.Trim(), cancellationToken);

    private async Task<Result<Guid>> EnsureOriginAsync(string channel, string buyerExternalId, PartyKind kind, string legalName, CancellationToken cancellationToken)
    {
        if (!ValidKey(channel, buyerExternalId))
        {
            return Error.Validation(Error.Codes.Validation, "Comprador do canal inválido.");
        }

        var existing = await ByOriginAsync(channel, buyerExternalId, tracked: true, cancellationToken);
        if (existing is not null && Usable(existing))
        {
            return existing.Id;
        }

        // O cadastro antigo (inativo, excluído, anonimizado ou sem o papel Cliente) fica como está; só deixa de ser o comprador do canal.
        existing?.ReleaseOrigin();
        var party = NewBuyer(channel, buyerExternalId, null);
        party.Kind = kind;
        party.LegalName = legalName;
        return await AddAsync(party, existing, channel, buyerExternalId, cancellationToken);
    }

    public async Task<Result<ChannelBuyerOutcome>> EnsureAsync(string channel, string buyerExternalId, ChannelBuyerFiscal? fiscal, CancellationToken cancellationToken = default)
    {
        if (!ValidKey(channel, buyerExternalId) || buyerExternalId == ChannelBuyerLabels.ChannelPartyKey)
        {
            return Error.Validation(Error.Codes.Validation, "Comprador do canal inválido.");
        }

        var clean = Clean(fiscal);
        if (clean is null)
        {
            // CA 5 e 6: sem documento (ou com dígito inválido) é o provisório; nada do canal vai ao cadastro.
            return await ProvisionalAsync(channel, buyerExternalId, cancellationToken);
        }

        // CA 3 e 4 (S-8): o terceiro que já existe com o documento é só referenciado; nenhuma coluna dele muda, nem campo vazio, papel ou endereço.
        var byDocument = await ByDocumentAsync(clean.Document!, cancellationToken);
        if (byDocument is not null)
        {
            return byDocument.IsActive && byDocument.AnonymizedAt is null
                ? new ChannelBuyerOutcome(byDocument.Id, Match(byDocument), Differs(byDocument, clean))
                // O cadastro do documento está inativo ou anonimizado: não é reativado nem alterado; o pedido segue com o provisório, sem o documento.
                : await ProvisionalAsync(channel, buyerExternalId, cancellationToken);
        }

        // CA 5: completa o provisório daquele comprador (criado pelo módulo, ainda sem documento) ou cria o terceiro com o mínimo.
        var existing = await ByOriginAsync(channel, buyerExternalId, tracked: true, cancellationToken);
        if (existing is not null && Usable(existing) && existing.Origin == ChannelBuyerLabels.Origin && existing.Document is null)
        {
            var added = Fill(existing, clean);
            Track(added);
            try
            {
                await db.SaveChangesAsync(cancellationToken);
                return new ChannelBuyerOutcome(existing.Id, ChannelBuyerMatch.Created, false);
            }
            catch (DbUpdateException ex) when (DbErrors.IsUniqueViolation(ex, PartyService.DocumentIndex))
            {
                if (added is not null)
                {
                    db.PartyAddresses.Entry(added).State = EntityState.Detached;
                }

                await db.Parties.Entry(existing).ReloadAsync(cancellationToken);
                return await AfterDocumentRaceAsync(clean, cancellationToken);
            }
        }

        var party = NewBuyer(channel, buyerExternalId, clean);
        existing?.ReleaseOrigin();
        try
        {
            var created = await AddAsync(party, existing, channel, buyerExternalId, cancellationToken);
            return created.IsFailure ? created.Error! : new ChannelBuyerOutcome(created.Value, ChannelBuyerMatch.Created, false);
        }
        catch (DbUpdateException ex) when (DbErrors.IsUniqueViolation(ex, PartyService.DocumentIndex))
        {
            // Duas importações do mesmo documento ao mesmo tempo: a outra criou primeiro; este pedido só referencia o que ela gravou.
            Detach(party);
            if (existing is not null)
            {
                await db.Parties.Entry(existing).ReloadAsync(cancellationToken);
            }

            return await AfterDocumentRaceAsync(clean, cancellationToken);
        }
    }

    public async Task<Result<Guid>> CompleteAsync(Guid partyId, ChannelBuyerFiscal fiscal, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(fiscal);
        // CA 18: só o terceiro criado pelo módulo; o que já existia responde igual ao inexistente.
        var party = await db.Parties.Include(p => p.Addresses).Include(p => p.Roles)
            .FirstOrDefaultAsync(p => p.Id == partyId && p.Origin == ChannelBuyerLabels.Origin && !p.IsDeleted && p.AnonymizedAt == null, cancellationToken);
        if (party is null)
        {
            return Error.NotFound(Error.Codes.NotFound, "Comprador não encontrado.");
        }

        // Revisão M6: o cadastro que já tem documento não é sobrescrito (nem o criado pelo módulo).
        if (party.Document is not null)
        {
            return Error.Conflict("buyer_has_document", "Este comprador já tem documento no cadastro. Confira o cadastro do terceiro.");
        }

        var clean = Clean(fiscal);
        var fields = new Dictionary<string, string[]>(StringComparer.Ordinal);
        if (clean is null)
        {
            fields["document"] = ["Informe um CPF ou CNPJ válido."];
        }

        if (Cut(fiscal.Name, 200) is not { Length: >= 2 })
        {
            fields["name"] = ["Informe o nome (de 2 a 200 caracteres)."];
        }

        if (fields.Count > 0)
        {
            return Error.Validation(Error.Codes.Validation, "Confira os dados do comprador.", fields);
        }

        if (await db.Parties.AsNoTracking().AnyAsync(p => p.Id != party.Id && p.Document == clean!.Document && !p.IsDeleted, cancellationToken))
        {
            return Error.Validation(Error.Codes.Validation, DuplicateDocument, new Dictionary<string, string[]> { ["document"] = [DuplicateDocument] });
        }

        var added = Fill(party, clean!);
        Track(added);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (DbErrors.IsUniqueViolation(ex, PartyService.DocumentIndex))
        {
            if (added is not null)
            {
                db.PartyAddresses.Entry(added).State = EntityState.Detached;
            }

            await db.Parties.Entry(party).ReloadAsync(cancellationToken);
            return Error.Validation(Error.Codes.Validation, DuplicateDocument, new Dictionary<string, string[]> { ["document"] = [DuplicateDocument] });
        }

        return party.Id;
    }

    /// <summary>
    /// MKT-00o CA 9 (S-8): só o terceiro que o módulo criou (origem <c>marketplace</c>, que não é o terceiro do canal) e que não tem outro motivo para existir. O
    /// que já existia e foi só referenciado nunca é alcançado (não tem a origem). Uso em outro módulo (orçamento, título, compra, bem) ou contato cadastrado por
    /// alguém: fica como está. O que sai segue a anonimização da LGPD-01b, com a origem solta (o id do comprador no canal é dado pessoal).
    /// </summary>
    public async Task<IReadOnlyList<Guid>> MinimizeAsync(IReadOnlyCollection<Guid> partyIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(partyIds);
        if (partyIds.Count == 0)
        {
            return [];
        }

        var ids = partyIds.Distinct().ToList();
        var parties = await db.Parties.IgnoreQueryFilters().Include(p => p.Addresses).Include(p => p.Contacts)
            .Where(p => ids.Contains(p.Id) && p.Origin == ChannelBuyerLabels.Origin && p.AnonymizedAt == null
                && (p.OriginExternalId == null || p.OriginExternalId != ChannelBuyerLabels.ChannelPartyKey))
            .ToListAsync(cancellationToken);
        var minimized = new List<Guid>();
        var now = clock.GetUtcNow();
        foreach (var party in parties)
        {
            if (party.Contacts.Count > 0 || await InUseAsync(party.Id, cancellationToken))
            {
                continue;
            }

            party.LegalName = ChannelBuyerLabels.PurgedName;
            party.TradeName = null;
            party.Document = null;
            party.Email = null;
            party.Phone = null;
            party.Notes = null;
            foreach (var address in party.Addresses)
            {
                address.ZipCode = string.Empty;
                address.Street = string.Empty;
                address.Number = string.Empty;
                address.Complement = null;
                address.District = string.Empty;
            }

            party.IsActive = false;
            party.ReleaseOrigin();
            party.AnonymizedAt = now;
            minimized.Add(party.Id);
        }

        if (minimized.Count > 0)
        {
            await db.SaveChangesAsync(cancellationToken);
        }

        return minimized;
    }

    private async Task<bool> InUseAsync(Guid partyId, CancellationToken cancellationToken)
    {
        foreach (var usage in usages)
        {
            if (await usage.UsageAsync(partyId, cancellationToken) is not null)
            {
                return true;
            }
        }

        return false;
    }

    private async Task<Result<ChannelBuyerOutcome>> ProvisionalAsync(string channel, string buyerExternalId, CancellationToken cancellationToken)
    {
        var provisional = await EnsureProvisionalAsync(channel, buyerExternalId, cancellationToken);
        return provisional.IsFailure ? provisional.Error! : new ChannelBuyerOutcome(provisional.Value, ChannelBuyerMatch.Provisional, false);
    }

    private async Task<Result<ChannelBuyerOutcome>> AfterDocumentRaceAsync(ChannelBuyerFiscal clean, CancellationToken cancellationToken)
    {
        var winner = await ByDocumentAsync(clean.Document!, cancellationToken);
        return winner is null
            ? Error.Conflict("channel_buyer_conflict", "Não foi possível gravar o comprador do canal.")
            : new ChannelBuyerOutcome(winner.Id, Match(winner), Differs(winner, clean));
    }

    private static ChannelBuyerMatch Match(Party party) => party.Origin == ChannelBuyerLabels.Origin ? ChannelBuyerMatch.Created : ChannelBuyerMatch.Existing;

    private Task<Party?> ByDocumentAsync(string document, CancellationToken cancellationToken) =>
        db.Parties.AsNoTracking().Include(p => p.Addresses).FirstOrDefaultAsync(p => p.Document == document && !p.IsDeleted, cancellationToken);

    private Party NewBuyer(string channel, string buyerExternalId, ChannelBuyerFiscal? fiscal)
    {
        var party = new Party
        {
            Kind = PartyKind.PF,
            LegalName = ChannelBuyerLabels.LegalName,
            CreatedAt = clock.GetUtcNow(),
            Origin = ChannelBuyerLabels.Origin,
        };
        party.SetOrigin(channel, buyerExternalId);
        party.Roles.Add(new PartyRole { PartyId = party.Id, Role = PartyRoleKind.Customer });
        if (fiscal is not null)
        {
            Fill(party, fiscal);
        }

        return party;
    }

    /// <summary>O mínimo: nome, documento e endereço fiscal (cobrança, padrão). Telefone e e-mail nunca (D-11). Devolve o endereço acrescentado, se houver.</summary>
    private static PartyAddress? Fill(Party party, ChannelBuyerFiscal fiscal)
    {
        party.Kind = BrazilianDocuments.KindOf(fiscal.Document) == DocumentKind.Cnpj ? PartyKind.PJ : PartyKind.PF;
        party.Document = fiscal.Document;
        if (!string.IsNullOrWhiteSpace(fiscal.Name))
        {
            party.LegalName = fiscal.Name;
        }

        if (!fiscal.HasAddress || party.Addresses.Any(a => a.Kind == AddressKind.Billing))
        {
            return null;
        }

        var address = new PartyAddress
        {
            PartyId = party.Id, Kind = AddressKind.Billing, ZipCode = fiscal.Zip!, Street = fiscal.Street!, Number = fiscal.Number ?? "S/N",
            Complement = fiscal.Complement, District = fiscal.District ?? string.Empty, City = fiscal.City!, State = fiscal.State!, IbgeCode = fiscal.IbgeCode,
            IsDefault = true,
        };
        party.Addresses.Add(address);
        return address;
    }

    private async Task<Result<Guid>> AddAsync(Party party, Party? existing, string channel, string buyerExternalId, CancellationToken cancellationToken)
    {
        db.Parties.Add(party);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return party.Id;
        }
        catch (DbUpdateException ex) when (DbErrors.IsUniqueViolation(ex, OriginIndex))
        {
            Detach(party);
            if (existing is not null)
            {
                await db.Parties.Entry(existing).ReloadAsync(cancellationToken);
            }

            var winner = await ByOriginAsync(channel, buyerExternalId, tracked: false, cancellationToken);
            return winner is not null && Usable(winner) ? winner.Id : Error.Conflict("channel_buyer_conflict", "Não foi possível gravar o comprador do canal.");
        }
    }

    /// <summary>O endereço novo de um terceiro já rastreado tem id gerado no cliente: sem marcar como novo, o EF tentaria um UPDATE (0 linha, conflito).</summary>
    private void Track(PartyAddress? added)
    {
        if (added is not null)
        {
            db.PartyAddresses.Entry(added).State = EntityState.Added;
        }
    }

    private void Detach(Party party)
    {
        db.Parties.Entry(party).State = EntityState.Detached;
        foreach (var role in party.Roles)
        {
            db.PartyRoles.Entry(role).State = EntityState.Detached;
        }

        foreach (var address in party.Addresses)
        {
            db.PartyAddresses.Entry(address).State = EntityState.Detached;
        }
    }

    private Task<Party?> ByOriginAsync(string channel, string buyerExternalId, bool tracked, CancellationToken cancellationToken)
    {
        var query = db.Parties.IgnoreQueryFilters().Include(p => p.Roles).Include(p => p.Addresses);
        return (tracked ? query : query.AsNoTracking()).FirstOrDefaultAsync(p => p.OriginChannel == channel && p.OriginExternalId == buyerExternalId, cancellationToken);
    }

    private static bool ValidKey(string channel, string buyerExternalId) =>
        !string.IsNullOrWhiteSpace(channel) && channel.Length <= 32 && !string.IsNullOrWhiteSpace(buyerExternalId) && buyerExternalId.Length <= 40;

    private static bool Usable(Party party) =>
        party.IsActive && !party.IsDeleted && party.AnonymizedAt is null && party.Roles.Any(r => r.Role == PartyRoleKind.Customer);

    /// <summary>
    /// O dado do canal é entrada não confiável: documento normalizado e válido (senão, vale como sem documento, CA 6); textos sem controle nem marcação, cortados no
    /// tamanho das colunas; CEP com 8 dígitos e UF com 2 letras, senão o endereço inteiro fica de fora; IBGE só com 7 dígitos.
    /// </summary>
    public static ChannelBuyerFiscal? Clean(ChannelBuyerFiscal? fiscal)
    {
        if (fiscal is null || !BrazilianDocuments.IsValid(fiscal.Document))
        {
            return null;
        }

        var zip = BrazilianDocuments.Normalize(fiscal.Zip);
        var state = Cut(fiscal.State, 2)?.ToUpperInvariant();
        var ibge = BrazilianDocuments.Normalize(fiscal.IbgeCode);
        var street = Cut(fiscal.Street, 200);
        var city = Cut(fiscal.City, 100);
        var addressOk = zip.Length == 8 && zip.All(char.IsAsciiDigit) && state is { Length: 2 } && state.All(char.IsAsciiLetterUpper) && street is not null && city is not null;
        return new ChannelBuyerFiscal(
            Cut(fiscal.Name, 200),
            BrazilianDocuments.Normalize(fiscal.Document),
            addressOk ? zip : null,
            addressOk ? street : null,
            addressOk ? Cut(fiscal.Number, 20) : null,
            addressOk ? Cut(fiscal.Complement, 100) : null,
            addressOk ? Cut(fiscal.District, 100) : null,
            addressOk ? city : null,
            addressOk ? state : null,
            addressOk && ibge.Length == 7 && ibge.All(char.IsAsciiDigit) ? ibge : null);
    }

    /// <summary>CA 4: o nome ou o endereço fiscal do canal diferem do cadastro (comparação sem acento, caixa nem pontuação).</summary>
    private static bool Differs(Party party, ChannelBuyerFiscal fiscal)
    {
        static string N(string? v) => new(Party.Normalize(v).Where(char.IsLetterOrDigit).ToArray());
        if (!string.IsNullOrWhiteSpace(fiscal.Name) && N(fiscal.Name) != N(party.LegalName))
        {
            return true;
        }

        if (!fiscal.HasAddress)
        {
            return false;
        }

        var address = party.Addresses.Where(a => a.Kind == AddressKind.Billing).OrderByDescending(a => a.IsDefault).FirstOrDefault();
        return address is null || N(address.ZipCode) != N(fiscal.Zip) || N(address.Street) != N(fiscal.Street) || N(address.Number) != N(fiscal.Number);
    }

    private static string? Cut(string? value, int max)
    {
        var clean = new string((value ?? string.Empty).Where(c => !char.IsControl(c) && c != '<' && c != '>').ToArray()).Trim();
        return clean.Length == 0 ? null : clean.Length > max ? clean[..max].Trim() : clean;
    }
}
