using BemAqui.BuildingBlocks.Persistence;
using BemAqui.Parties.Contracts;
using BemAqui.Parties.Domain;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Parties.Application;

/// <summary>
/// Cadastro de terceiros (CAD-01a): um cadastro só por documento, com papéis, endereços e contatos. O documento é
/// opcional; quando existe, é válido e único entre os não excluídos (índice único parcial, CA 5).
/// </summary>
public sealed partial class PartyService(
    IPartiesDb db, IEnumerable<IPartyUsageProvider> usages, BemAqui.Finance.Contracts.IPaymentTerms paymentTerms, TimeProvider clock, PartyAddressIbge ibge,
    BemAqui.BuildingBlocks.Email.IEmailSender email, BemAqui.BuildingBlocks.Security.ConnectedAppContext app, PartyLogoService logos,
    BemAqui.BuildingBlocks.Tenancy.ITenantContext tenant, BemAqui.BuildingBlocks.Privacy.IBuyerDataAccess buyerData,
    BemAqui.BuildingBlocks.Persistence.Auditing.IAuditWriter audit)
{
    /// <summary>
    /// P7b (INT-12a CA 9): na empresa de teste, pessoa física só com CPF da lista de documentos de teste do guia — tela, importação e API. Único controle técnico
    /// contra dado pessoal real no sandbox.
    /// </summary>
    private Error? SandboxDocumentRefusal(PartyKind kind, string? document) =>
        kind == PartyKind.PF && BemAqui.BuildingBlocks.Sandbox.SandboxDocuments.RefusesCpf(BemAqui.BuildingBlocks.Sandbox.SandboxEffects.Of(tenant), document)
            ? BemAqui.BuildingBlocks.Sandbox.SandboxErrors.TestDocumentRequired
            : null;

    /// <summary>Aviso ao contato anterior do cliente quando o ERP troca o e-mail ou o telefone (INT-03, Parties).</summary>
    public const string ContactChangedTemplate = "contact-changed";

    public const string DocumentIndex = "ix_parties_document_unique";
    public const string ExistsCode = "party_exists";
    public const string DeletedCode = "party_deleted";
    public const string InUseCode = "party_in_use";
    public const string AnonymizedCode = "party_anonymized";

    /// <summary>Conferência ao sair do campo de documento (CA 4 e 6): vem antes de qualquer outra ação.</summary>
    public async Task<DocumentCheck> CheckDocumentAsync(string? document, CancellationToken cancellationToken = default)
    {
        var doc = BrazilianDocuments.Normalize(document);
        if (!BrazilianDocuments.IsValid(doc))
        {
            return new DocumentCheck(false, false, null, null, false, []);
        }

        var found = await db.Parties.IgnoreQueryFilters().AsNoTracking().Where(p => p.Document == doc).OrderBy(p => p.IsDeleted)
            .Select(p => new { p.Id, p.LegalName, p.IsDeleted, Roles = p.Roles.Select(r => r.Role).ToList(), p.ChannelBuyer }).FirstOrDefaultAsync(cancellationToken);
        if (found is null)
        {
            return new DocumentCheck(true, false, null, null, false, []);
        }

        // MKT-00o (revisão M2): o comprador do canal mascarado responde só "documento já cadastrado", sem o id, o nome e os papéis.
        return await MasksBuyerAsync(found.ChannelBuyer, cancellationToken)
            ? new DocumentCheck(true, true, null, null, found.IsDeleted, [])
            : new DocumentCheck(true, true, found.Id, found.LegalName, found.IsDeleted, found.Roles);
    }

    public async Task<Result<PartyDetail>> GetAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var party = await Load(id).AsNoTracking().FirstOrDefaultAsync(cancellationToken);
        if (party is null)
        {
            return NotFound();
        }

        // CAD-07 CA 1: o logo atual (id só quando limpo; pendente enquanto o antivírus não libera).
        var logo = party.LogoAttachmentId is { } logoId ? (await logos.StatusAsync([(party.Id, logoId)], cancellationToken))[party.Id] : null;
        var detail = ToDetail(party) with { DefaultPaymentTerm = await TermRefAsync(party.DefaultPaymentTermId, cancellationToken), Logo = logo };
        // MKT-00o CA 3: o comprador criado pelo módulo de canais sai mascarado da API para quem não tem marketplaces.view_buyer_data. Quem vê inteiro (a ação,
        // ou o Proprietário com o módulo desligado, revisão B1) deixa a leitura registrada.
        if (!party.ChannelBuyer)
        {
            return detail;
        }

        if (await MasksBuyerAsync(party.ChannelBuyer, cancellationToken))
        {
            return MaskBuyer(detail);
        }

        await audit.RecordReadAsync(nameof(Party), party.Id.ToString(), "Comprador do canal no cadastro de terceiros", cancellationToken);
        return detail;
    }

    public async Task<Result<PartyDetail>> CreateAsync(CreatePartyRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var invalid = PartyValidation.Party(request.Kind, request.Document, request.LegalName, request.TradeName, request.Roles, request.StateRegistration, request.MunicipalRegistration, request.Email, request.Phone, request.Notes)
            ?? PartyValidation.Address(request.BillingAddress, "billingAddress.")
            ?? PartyValidation.Contact(request.MainContact, "mainContact.")
            ?? SandboxDocumentRefusal(request.Kind, request.Document);
        if (invalid is not null)
        {
            return invalid;
        }

        var document = NullIfEmpty(BrazilianDocuments.Normalize(request.Document));
        if (document is not null && await DuplicateAsync(document, null, cancellationToken) is { } duplicate)
        {
            return duplicate;
        }

        if (await InvalidTermAsync(request.DefaultPaymentTermId, null, cancellationToken) is { } badTerm)
        {
            return badTerm;
        }

        var party = new Party { Kind = request.Kind, CreatedAt = clock.GetUtcNow(), TaxRegime = request.TaxRegime ?? TaxRegime.NotInformed, DefaultPaymentTermId = request.DefaultPaymentTermId };
        Apply(party, request.Kind, document, request.LegalName, request.TradeName, request.StateRegistration, request.MunicipalRegistration, party.TaxRegime, request.Email, request.Phone, request.Notes);
        party.Roles.AddRange(request.Roles.Distinct().Select(r => new PartyRole { PartyId = party.Id, Role = r }));
        // INT-04 CA 11: contato gravado por aplicativo fica marcado até uma pessoa confirmar no ERP.
        party.EmailSetByApp = app.Current is not null && party.Email is not null;
        party.PhoneSetByApp = app.Current is not null && party.Phone is not null;
        if (request.BillingAddress is { } billing)
        {
            party.Addresses.Add(NewAddress(party.Id, billing with { Kind = AddressKind.Billing }, isDefault: true));
        }

        if (request.MainContact is { } contact)
        {
            party.Contacts.Add(Apply(new PartyContact { PartyId = party.Id }, contact));
        }

        db.Parties.Add(party);
        return await SaveAsync(party.Id, document, cancellationToken);
    }

    public async Task<Result<PartyDetail>> UpdateAsync(Guid id, UpdatePartyRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var party = await Load(id).FirstOrDefaultAsync(cancellationToken);
        if (party is null)
        {
            return NotFound();
        }

        if (party.AnonymizedAt is not null)
        {
            return Anonymized();
        }

        // MKT-00o: quem recebe o comprador mascarado não grava por cima dele (a tela devolveria a máscara como valor).
        if (await MasksBuyerAsync(party.ChannelBuyer, cancellationToken))
        {
            return Protected();
        }

        var invalid = PartyValidation.Party(request.Kind, request.Document, request.LegalName, request.TradeName, request.Roles, request.StateRegistration, request.MunicipalRegistration, request.Email, request.Phone, request.Notes)
            ?? SandboxDocumentRefusal(request.Kind, request.Document);
        if (invalid is not null)
        {
            return invalid;
        }

        var document = NullIfEmpty(BrazilianDocuments.Normalize(request.Document));
        if (document is not null && document != party.Document && await DuplicateAsync(document, id, cancellationToken) is { } duplicate)
        {
            return duplicate;
        }

        if (await InvalidTermAsync(request.DefaultPaymentTermId, party.DefaultPaymentTermId, cancellationToken) is { } badTerm)
        {
            return badTerm;
        }

        var (oldEmail, oldPhone) = (party.Email, party.Phone);
        Apply(party, request.Kind, document, request.LegalName, request.TradeName, request.StateRegistration, request.MunicipalRegistration, request.TaxRegime, request.Email, request.Phone, request.Notes);
        NotifyContactChange(party, oldEmail, oldPhone);
        // INT-04 CA 11: a pessoa que digitou outro valor no ERP é a origem dele.
        party.EmailSetByApp &= party.Email == oldEmail && party.Email is not null;
        party.PhoneSetByApp &= party.Phone == oldPhone && party.Phone is not null;
        party.DefaultPaymentTermId = request.DefaultPaymentTermId;
        var wanted = request.Roles.Distinct().ToHashSet();
        db.PartyRoles.RemoveRange(party.Roles.Where(r => !wanted.Contains(r.Role)));
        foreach (var role in wanted.Where(w => party.Roles.All(r => r.Role != w)))
        {
            db.PartyRoles.Add(new PartyRole { PartyId = party.Id, Role = role });
        }

        return await SaveAsync(party.Id, document, cancellationToken);
    }

    /// <summary>
    /// "Confirmar contato" (INT-04 CA 11): uma pessoa no ERP confirma o e-mail e o telefone que vieram de aplicativo; a partir daí valem como destino do
    /// código de identidade. Auditado (IAuditable).
    /// </summary>
    public async Task<Result<PartyDetail>> ConfirmContactAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var party = await db.Parties.FirstOrDefaultAsync(p => p.Id == id, cancellationToken);
        if (party is null)
        {
            return NotFound();
        }

        if (party.AnonymizedAt is not null)
        {
            return Anonymized();
        }

        party.EmailSetByApp = false;
        party.PhoneSetByApp = false;
        await db.SaveChangesAsync(cancellationToken);
        return await GetAsync(id, cancellationToken);
    }

    private async Task<Result<PartyDetail>> SaveAsync(Guid id, string? document, CancellationToken cancellationToken)
    {
        await ibge.FillTrackedAsync(cancellationToken);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (document is not null && DbErrors.IsUniqueViolation(ex, DocumentIndex))
        {
            // Duas gravações do mesmo documento ao mesmo tempo (CA 5): só uma passa.
            return await DuplicateAsync(document, id, cancellationToken) ?? Error.Conflict(ExistsCode, "Este documento já está cadastrado.");
        }

        return await GetAsync(id, cancellationToken);
    }

    private async Task<Error?> DuplicateAsync(string document, Guid? except, CancellationToken cancellationToken)
    {
        var other = await db.Parties.IgnoreQueryFilters().AsNoTracking().Where(p => p.Document == document && p.Id != except).OrderBy(p => p.IsDeleted)
            .Select(p => new { p.Id, p.LegalName, p.IsDeleted, p.Kind, p.ChannelBuyer }).FirstOrDefaultAsync(cancellationToken);
        if (other is null)
        {
            return null;
        }

        var label = other.Kind == PartyKind.PF ? "CPF" : "CNPJ";
        // MKT-00o (revisão M2): do comprador do canal mascarado, só "já cadastrado", sem o id e o nome.
        if (await MasksBuyerAsync(other.ChannelBuyer, cancellationToken))
        {
            return Error.Conflict(other.IsDeleted ? DeletedCode : ExistsCode, $"Este {label} já está cadastrado.");
        }

        var name = other.LegalName;
        var data = new Dictionary<string, object?> { ["existingId"] = other.Id, ["existingName"] = name };
        return other.IsDeleted
            ? Error.Conflict(DeletedCode, $"Este {label} pertence a um cadastro excluído. Restaure o cadastro.") with { Data = data }
            : Error.Conflict(ExistsCode, $"Este {label} já está cadastrado como {name}.") with { Data = data };
    }

    private IQueryable<Party> Load(Guid id) =>
        db.Parties.Include(p => p.Roles).Include(p => p.Addresses).Include(p => p.Contacts).AsSplitQuery().Where(p => p.Id == id);

    internal static Error NotFound() => Error.NotFound(Error.Codes.NotFound, "Terceiro não encontrado.");

    private static string? NullIfEmpty(string value) => value.Length == 0 ? null : value;

    /// <summary>
    /// Troca do e-mail ou do telefone do cliente feita no ERP (INT-03 Parties): o e-mail anterior (ou, na troca do telefone, o e-mail do cadastro) recebe o
    /// aviso, na mesma transação da gravação. O modelo leva só o primeiro nome, o campo trocado e a data: nunca o valor novo nem o antigo.
    /// </summary>
    private void NotifyContactChange(Party party, string? oldEmail, string? oldPhone)
    {
        if (!party.Roles.Any(r => r.Role == PartyRoleKind.Customer))
        {
            return;
        }

        var emailChanged = oldEmail is { Length: > 0 } && oldEmail != party.Email;
        var phoneChanged = oldPhone is { Length: > 0 } && oldPhone != party.Phone;
        var to = emailChanged ? oldEmail : party.Email ?? oldEmail;
        if ((!emailChanged && !phoneChanged) || string.IsNullOrWhiteSpace(to))
        {
            return;
        }

        var field = emailChanged && phoneChanged ? "o e-mail e o telefone" : emailChanged ? "o e-mail" : "o telefone";
        var changedOn = BemAqui.BuildingBlocks.Time.BusinessTime.Today(clock).ToString("dd/MM/yyyy", System.Globalization.CultureInfo.InvariantCulture);
        email.Enqueue(ContactChangedTemplate, to, new Dictionary<string, object?>
        {
            ["first_name"] = party.LegalName.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault(), ["field"] = field, ["changed_on"] = changedOn,
        }, nameof(Party), party.Id);
    }
}
