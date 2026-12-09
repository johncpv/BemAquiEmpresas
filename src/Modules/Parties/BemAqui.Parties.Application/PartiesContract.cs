using BemAqui.Parties.Contracts;
using BemAqui.Parties.Domain;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Parties.Application;

/// <summary>Implementação do <see cref="IParties"/> (CA 21): a porta dos outros módulos para os terceiros.</summary>
public sealed class PartiesContract(IPartiesDb db, PartyAddressIbge ibge, BemAqui.BuildingBlocks.Privacy.IBuyerDataAccess buyerData) : IParties
{
    public const string BackofficeOnlyCode = "field_change_requires_backoffice";

    /// <summary>
    /// MKT-00o (revisão A2): quem chama — pessoa ou aplicativo — sem acesso ao comprador do canal recebe o resumo mascarado (nome reduzido, documento com os 2
    /// últimos dígitos, sem nome fantasia). Job e evento recebem inteiro; o fluxo de sistema que precisa do dado sem mostrar a uma pessoa usa os métodos
    /// <c>*UnmaskedAsync</c>.
    /// </summary>
    private async ValueTask<bool> MasksAsync(CancellationToken cancellationToken) => buyerData.HasCaller && !await buyerData.SeesAsync(cancellationToken);

    /// <summary>Resumo do comprador do canal mascarado (MKT-00o CA 3); o terceiro comum volta como veio.</summary>
    public static PartySummary Mask(PartySummary party)
    {
        ArgumentNullException.ThrowIfNull(party);
        return party.ChannelBuyer
            ? party with { LegalName = BemAqui.BuildingBlocks.Privacy.BuyerDataMask.Name(party.LegalName) ?? ChannelBuyerLabels.MaskedName, TradeName = null, Document = BemAqui.BuildingBlocks.Privacy.BuyerDataMask.Document(party.Document) }
            : party;
    }

    private async Task<PartySummary?> MaskedAsync(Task<PartySummary?> found, CancellationToken cancellationToken)
    {
        var party = await found;
        return party is { ChannelBuyer: true } && await MasksAsync(cancellationToken) ? Mask(party) : party;
    }

    private async Task<IReadOnlyList<PartySummary>> MaskedAsync(Task<List<PartySummary>> found, CancellationToken cancellationToken)
    {
        var list = await found;
        return list.Any(p => p.ChannelBuyer) && await MasksAsync(cancellationToken) ? [.. list.Select(Mask)] : list;
    }

    public Task<int> FillIbgeCodesAsync(Guid id, CancellationToken cancellationToken = default) => ibge.FillPartyAsync(id, cancellationToken);

    public async Task<IReadOnlyList<PartySummary>> FindByPhoneAsync(string phone, CancellationToken cancellationToken = default)
    {
        var digits = PartyValidation.Digits(phone);
        if (digits is not { Length: 10 or 11 })
        {
            return [];
        }

        return await MaskedAsync(db.Parties.AsNoTracking().Where(p => p.IsActive && (p.Phone == digits || p.Contacts.Any(c => c.Phone == digits))).OrderBy(p => p.SearchText).Take(10)
            .Select(p => new PartySummary(p.Id, p.Kind, p.LegalName, p.TradeName, p.Document, p.Roles.Select(r => r.Role).ToList(), p.IsActive, false, p.DefaultPaymentTermId, p.CreatedAt, p.ChannelBuyer))
            .ToListAsync(cancellationToken), cancellationToken);
    }

    public async Task<bool> PhoneSetByAppAsync(Guid id, string phone, CancellationToken cancellationToken = default)
    {
        var digits = PartyValidation.Digits(phone);
        return await db.Parties.AsNoTracking().AnyAsync(p => p.Id == id && p.PhoneSetByApp && p.Phone == digits && !p.Contacts.Any(c => c.Phone == digits), cancellationToken);
    }

    public Task<Result> FillEmptyContactAsync(Guid id, PartyContactFill fill, CancellationToken cancellationToken = default) => FillAsync(id, fill, keepExisting: false, cancellationToken);

    /// <summary>
    /// Completa o contato (INT-03 CA 11). Com <paramref name="keepExisting"/> (INT-07a CA 2, "liga ao cadastro existente"), campo já preenchido com outro valor
    /// <b>fica como está</b>, sem erro e sem dizer que estava preenchido: o aplicativo não descobre o contato do cadastro nem o sobrescreve. Dado inválido
    /// continua recusado, igual para qualquer cadastro.
    /// </summary>
    public async Task<Result> FillAsync(Guid id, PartyContactFill fill, bool keepExisting, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(fill);
        var party = await db.Parties.Include(p => p.Addresses).FirstOrDefaultAsync(p => p.Id == id, cancellationToken);
        if (party is null)
        {
            return Error.NotFound(Error.Codes.NotFound, "Terceiro não encontrado.");
        }

        if (party.AnonymizedAt is not null)
        {
            return Error.Conflict("party_anonymized", "Cadastro anonimizado: não pode ser alterado.");
        }

        var address = fill.BillingAddress is { } a
            ? new AddressInput(AddressKind.Billing, PartyValidation.Digits(a.ZipCode) ?? string.Empty, a.Street ?? string.Empty, a.Number ?? string.Empty, a.Complement,
                a.District ?? string.Empty, a.City ?? string.Empty, null, a.State ?? string.Empty, true)
            : null;
        var invalid = PartyValidation.Party(party.Kind, null, party.LegalName, null, [PartyRoleKind.Customer], null, fill.MunicipalRegistration, fill.Email, fill.Phone, null)
            ?? PartyValidation.Address(address, "address.");
        if (invalid is not null)
        {
            return invalid;
        }

        var email = PartyValidation.Clean(fill.Email)?.ToLowerInvariant();
        var phone = PartyValidation.Digits(fill.Phone);
        var blocked = new Dictionary<string, string[]>();
        if (email is not null && party.Email is { Length: > 0 } && party.Email != email)
        {
            blocked["email"] = ["O e-mail já está preenchido. A troca é feita no ERP."];
        }

        if (phone is not null && party.Phone is { Length: > 0 } && party.Phone != phone)
        {
            blocked["phone"] = ["O telefone já está preenchido. A troca é feita no ERP."];
        }

        var billing = party.Addresses.Where(x => x.Kind == AddressKind.Billing).OrderByDescending(x => x.IsDefault).FirstOrDefault();
        if (address is not null && billing is not null && !SameAddress(billing, address))
        {
            blocked["billingAddress"] = ["O endereço de cobrança já está preenchido. A troca é feita no ERP."];
        }

        if (blocked.Count > 0 && !keepExisting)
        {
            return Error.Validation(BackofficeOnlyCode, "Trocar um contato existente é só no ERP, por uma pessoa.", blocked);
        }

        // INT-04 CA 11: o que o aplicativo preencheu fica marcado até uma pessoa confirmar no ERP.
        party.EmailSetByApp |= party.Email is null && email is not null;
        party.PhoneSetByApp |= party.Phone is null && phone is not null;
        party.MunicipalRegistration ??= PartyValidation.Clean(fill.MunicipalRegistration);
        party.Email ??= email;
        party.Phone ??= phone;
        if (address is not null && billing is null)
        {
            party.Addresses.Add(new PartyAddress
            {
                PartyId = party.Id, Kind = AddressKind.Billing, IsDefault = true, ZipCode = address.ZipCode, Street = address.Street.Trim(), Number = address.Number.Trim(),
                Complement = PartyValidation.Clean(address.Complement), District = address.District.Trim(), City = address.City.Trim(), State = address.State.Trim().ToUpperInvariant(),
            });
        }

        await ibge.FillTrackedAsync(cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        return Result.Success();
    }

    private static bool SameAddress(PartyAddress current, AddressInput input) =>
        current.ZipCode == input.ZipCode && Same(current.Street, input.Street) && Same(current.Number, input.Number) && Same(current.City, input.City)
        && Same(current.State, input.State) && Same(current.District, input.District);

    private static bool Same(string? a, string? b) => string.Equals(a?.Trim(), b?.Trim(), StringComparison.OrdinalIgnoreCase);

    public Task<PartySummary?> FindAsync(Guid id, CancellationToken cancellationToken = default) => MaskedAsync(FindUnmaskedAsync(id, cancellationToken), cancellationToken);

    public Task<IReadOnlyList<PartySummary>> FindManyAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken = default) =>
        MaskedAsync(FindManyRawAsync(ids, cancellationToken), cancellationToken);

    public async Task<IReadOnlyList<PartySummary>> FindManyUnmaskedAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken = default) =>
        await FindManyRawAsync(ids, cancellationToken);

    public async Task<PartySummary?> FindUnmaskedAsync(Guid id, CancellationToken cancellationToken = default) =>
        await db.Parties.IgnoreQueryFilters().AsNoTracking().Where(p => p.Id == id)
            .Select(p => new PartySummary(p.Id, p.Kind, p.LegalName, p.TradeName, p.Document, p.Roles.Select(r => r.Role).ToList(), p.IsActive, p.IsDeleted, p.DefaultPaymentTermId, p.CreatedAt, p.ChannelBuyer))
            .FirstOrDefaultAsync(cancellationToken);

    private async Task<List<PartySummary>> FindManyRawAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(ids);
        if (ids.Count == 0)
        {
            return [];
        }

        return await db.Parties.IgnoreQueryFilters().AsNoTracking().Where(p => ids.Contains(p.Id))
            .Select(p => new PartySummary(p.Id, p.Kind, p.LegalName, p.TradeName, p.Document, p.Roles.Select(r => r.Role).ToList(), p.IsActive, p.IsDeleted, p.DefaultPaymentTermId, p.CreatedAt, p.ChannelBuyer))
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<PartySummary>> SearchAsync(string? term, PartyRoleKind? role, int limit = 20, CancellationToken cancellationToken = default)
    {
        var text = Domain.Party.Normalize(term);
        var masks = await MasksAsync(cancellationToken);
        var parties = db.Parties.AsNoTracking().Where(p => p.IsActive);
        if (text.Length > 0)
        {
            // MKT-00o (revisão M2): sem acesso, o comprador do canal não é achado pelo nome nem pelo documento (a busca confirmaria quem é).
            parties = parties.Where(p => p.SearchText.Contains(text) && !(masks && p.ChannelBuyer));
        }

        if (role is { } r)
        {
            parties = parties.Where(p => p.Roles.Any(x => x.Role == r));
        }

        // M2: na ordem por nome, o mascarado vai para o fim (a máscara não revela a posição alfabética do nome inteiro).
        var ordered = masks ? parties.OrderBy(p => p.ChannelBuyer).ThenBy(p => p.SearchText) : parties.OrderBy(p => p.SearchText);
        var found = await ordered.Take(Math.Clamp(limit, 1, 100))
            .Select(p => new PartySummary(p.Id, p.Kind, p.LegalName, p.TradeName, p.Document, p.Roles.Select(x => x.Role).ToList(), p.IsActive, false, p.DefaultPaymentTermId, p.CreatedAt, p.ChannelBuyer))
            .ToListAsync(cancellationToken);
        return masks ? [.. found.Select(Mask)] : found;
    }

    public async Task<PartySummary?> FindBySeedKeyAsync(string seedKey, CancellationToken cancellationToken = default) =>
        await db.Parties.AsNoTracking().Where(p => p.SeedKey == seedKey)
            .Select(p => new PartySummary(p.Id, p.Kind, p.LegalName, p.TradeName, p.Document, p.Roles.Select(r => r.Role).ToList(), p.IsActive, false, p.DefaultPaymentTermId, p.CreatedAt, p.ChannelBuyer))
            .FirstOrDefaultAsync(cancellationToken);

    public async Task<PartySummary?> FindByDocumentAsync(string document, CancellationToken cancellationToken = default)
    {
        var doc = BemAqui.SharedKernel.BrazilianDocuments.Normalize(document);
        if (!BemAqui.SharedKernel.BrazilianDocuments.IsValid(doc))
        {
            return null;
        }

        return await MaskedAsync(db.Parties.AsNoTracking().Where(p => p.Document == doc).OrderByDescending(p => p.IsActive)
            .Select(p => new PartySummary(p.Id, p.Kind, p.LegalName, p.TradeName, p.Document, p.Roles.Select(r => r.Role).ToList(), p.IsActive, false, p.DefaultPaymentTermId, p.CreatedAt, p.ChannelBuyer))
            .FirstOrDefaultAsync(cancellationToken), cancellationToken);
    }

    public Task<bool> HasRoleAsync(Guid id, PartyRoleKind role, CancellationToken cancellationToken = default) =>
        db.PartyRoles.AnyAsync(r => r.PartyId == id && r.Role == role, cancellationToken);

    /// <summary>
    /// MKT-00o (revisão 2): endereço e contato do comprador do canal seguem a mesma máscara do resumo para quem chama sem acesso — CEP parcial, sem logradouro,
    /// número, complemento e bairro; contato com o nome reduzido e sem e-mail e telefone. Documento gravado, PDF, e-mail ao cliente, NF-e, boleto e romaneio usam
    /// os métodos <c>*UnmaskedAsync</c>.
    /// </summary>
    private async ValueTask<bool> MasksPartyAsync(Guid id, CancellationToken cancellationToken) =>
        await MasksAsync(cancellationToken) && await db.Parties.AsNoTracking().AnyAsync(p => p.Id == id && p.ChannelBuyer, cancellationToken);

    public static PartyAddressInfo Mask(PartyAddressInfo address)
    {
        ArgumentNullException.ThrowIfNull(address);
        return address with { ZipCode = BemAqui.BuildingBlocks.Privacy.BuyerDataMask.Zip(address.ZipCode) ?? "", Street = "", Number = "", Complement = null, District = "" };
    }

    public static PartyContactInfo Mask(PartyContactInfo contact)
    {
        ArgumentNullException.ThrowIfNull(contact);
        return contact with { Name = BemAqui.BuildingBlocks.Privacy.BuyerDataMask.Name(contact.Name) ?? ChannelBuyerLabels.MaskedName, Email = null, Phone = null };
    }

    public async Task<PartyAddressInfo?> DefaultAddressAsync(Guid id, AddressKind kind, CancellationToken cancellationToken = default)
    {
        var address = await DefaultAddressUnmaskedAsync(id, kind, cancellationToken);
        return address is not null && await MasksPartyAsync(id, cancellationToken) ? Mask(address) : address;
    }

    public async Task<PartyContactInfo?> BillingContactAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var contact = await BillingContactUnmaskedAsync(id, cancellationToken);
        return contact is not null && await MasksPartyAsync(id, cancellationToken) ? Mask(contact) : contact;
    }

    public async Task<IReadOnlyList<PartyContactInfo>> ContactsAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var contacts = await ContactsUnmaskedAsync(id, cancellationToken);
        return contacts.Count > 0 && await MasksPartyAsync(id, cancellationToken) ? [.. contacts.Select(Mask)] : contacts;
    }

    public async Task<IReadOnlyList<PartyAddressInfo>> AddressesAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var addresses = await AddressesUnmaskedAsync(id, cancellationToken);
        return addresses.Count > 0 && await MasksPartyAsync(id, cancellationToken) ? [.. addresses.Select(Mask)] : addresses;
    }

    public async Task<PartyAddressInfo?> DefaultAddressUnmaskedAsync(Guid id, AddressKind kind, CancellationToken cancellationToken = default) =>
        await db.PartyAddresses.AsNoTracking().Where(a => a.PartyId == id && a.Kind == kind).OrderByDescending(a => a.IsDefault)
            .Select(a => new PartyAddressInfo(a.Id, a.Kind, a.ZipCode, a.Street, a.Number, a.Complement, a.District, a.City, a.IbgeCode, a.State))
            .FirstOrDefaultAsync(cancellationToken);

    public async Task<PartyContactInfo?> BillingContactUnmaskedAsync(Guid id, CancellationToken cancellationToken = default) =>
        await db.PartyContacts.AsNoTracking().Where(c => c.PartyId == id).OrderByDescending(c => c.ReceivesBilling).ThenBy(c => c.Name)
            .Select(c => new PartyContactInfo(c.Id, c.Name, c.Role, c.Email, c.Phone, c.ReceivesBilling))
            .FirstOrDefaultAsync(cancellationToken);

    public async Task<IReadOnlyList<PartyContactInfo>> ContactsUnmaskedAsync(Guid id, CancellationToken cancellationToken = default) =>
        await db.PartyContacts.AsNoTracking().Where(c => c.PartyId == id).OrderByDescending(c => c.ReceivesBilling).ThenBy(c => c.Name)
            .Select(c => new PartyContactInfo(c.Id, c.Name, c.Role, c.Email, c.Phone, c.ReceivesBilling)).ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<PartyAddressInfo>> AddressesUnmaskedAsync(Guid id, CancellationToken cancellationToken = default) =>
        await db.PartyAddresses.AsNoTracking().Where(a => a.PartyId == id).OrderBy(a => a.Kind).ThenByDescending(a => a.IsDefault)
            .Select(a => new PartyAddressInfo(a.Id, a.Kind, a.ZipCode, a.Street, a.Number, a.Complement, a.District, a.City, a.IbgeCode, a.State)).ToListAsync(cancellationToken);

    public async Task<PartyFiscalInfo?> FiscalInfoAsync(Guid id, CancellationToken cancellationToken = default) =>
        await db.Parties.IgnoreQueryFilters().AsNoTracking().Where(p => p.Id == id)
            .Select(p => new PartyFiscalInfo(p.Id, p.Kind, p.LegalName, p.Document, p.StateRegistration, p.Email, p.Phone))
            .FirstOrDefaultAsync(cancellationToken);
}
