using System.Text.RegularExpressions;
using BemAqui.BuildingBlocks.Persistence;
using BemAqui.BuildingBlocks.Security;
using BemAqui.Parties.Contracts;
using BemAqui.Parties.Domain;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Parties.Application;

/// <summary>Endereço de cobrança do cliente enviado pelo aplicativo parceiro (o código IBGE o ERP completa).</summary>
public sealed record PartnerPartyAddress(string? ZipCode, string? Street, string? Number, string? Complement, string? District, string? City, string? State);

/// <summary>
/// Cliente pagador enviado pelo aplicativo parceiro (INT-07a): documento, nome, contato e endereço de cobrança. Não existe campo de papel, chave Pix nem dado bancário:
/// o contrato só tem o papel cliente pagador (LGPD, CA 8).
/// </summary>
public sealed record PartnerPartyInput(
    string? Document, string? LegalName, string? TradeName, string? Email, string? Phone, PartnerPartyAddress? Address, string? MunicipalRegistration);

/// <summary>Resultado do PUT: <c>Created</c> (o ERP criou o terceiro), <c>Matched</c> (ligou a um que já existia pelo documento) ou <c>Updated</c> (o <c>externalId</c> já estava ligado).</summary>
public enum PartnerPartyStatus
{
    Created,
    Matched,
    Updated,
}

public sealed record PartnerPartyOutcome(PartnerPartyStatus Status, Guid PartyId);

/// <summary>O que o token do aplicativo pode fazer em <c>parties</c>: criar cadastro novo e/ou completar e ligar cadastro existente.</summary>
public sealed record PartnerPartyPermissions(bool CanCreate, bool CanEdit);

/// <summary>
/// Cliente pagador por <c>externalId</c> (INT-07a, ADR 0058 §7 e §8): o aplicativo parceiro cria ou liga o cliente dele ao cadastro do ERP e o relê depois, sem guardar
/// id do ERP. A ligação (<see cref="PartyExternalRef"/>) é por <b>aplicativo + externalId</b>: outro aplicativo nunca enxerga nem altera o que não ligou (404 igual ao
/// inexistente). "Liga ao cadastro existente" (<see cref="PartnerPartyStatus.Matched"/>) só vale para cliente ativo, não anonimizado e que seja só cliente (pessoa
/// física com outro papel, como prestador, nunca é ligada), só completa campo vazio e nunca devolve nem sobrescreve o contato que o cadastro já tem.
/// </summary>
public sealed partial class PartnerPartyService(IPartiesDb db, PartyService parties, PartiesContract contract, ConnectedAppContext app, TimeProvider clock) : IPartnerPartyLinks
{
    public const string UnavailableCode = "party_unavailable";
    public const string InsufficientScopeCode = "insufficient_scope";
    public const string ExternalIdConflictCode = "external_id_conflict";
    public const string RefIndex = "ix_party_external_refs_app_external";

    /// <summary>Id do aplicativo na tabela (<c>connected_apps.id</c>): o mesmo que dá o dono do pedido; sobrevive a reconectar.</summary>
    private Guid? AppId => app.Current?.AppId;

    /// <summary><c>externalId</c> até 80 caracteres: letras, números, <c>-</c>, <c>_</c>, <c>:</c> e <c>.</c> (plano 4.2). Null se serve; senão o erro 422.</summary>
    public static Error? ValidateExternalId(string? externalId) =>
        !string.IsNullOrEmpty(externalId) && externalId.Length <= PartyExternalRef.MaxExternalIdLength && ExternalIdPattern().IsMatch(externalId) && !BrazilianDocuments.IsValid(externalId)
            ? null
            : Error.Validation(Error.Codes.Validation, "O externalId tem até 80 caracteres: letras, números, '-', '_', ':' e '.'.",
                new Dictionary<string, string[]> { ["externalId"] = ["Use até 80 caracteres: letras, números, '-', '_', ':' e '.'. O externalId não pode ser CPF nem CNPJ, nem outro dado pessoal."] });

    /// <summary>O aplicativo já ligou este <c>externalId</c>? (decide se a busca por documento gasta o limite de consultas.)</summary>
    public async Task<bool> IsLinkedAsync(string externalId, CancellationToken cancellationToken = default) =>
        AppId is { } appId && await db.PartyExternalRefs.AsNoTracking().AnyAsync(r => r.AppId == appId && r.ExternalId == externalId, cancellationToken);

    /// <summary>
    /// O cliente que o aplicativo ligou a este <c>externalId</c> (CA 5). Sem ligação, ou com o cadastro inativo, excluído ou anonimizado, null: o chamador responde 404 igual,
    /// sem dizer se o <c>externalId</c> é de outro aplicativo.
    /// </summary>
    public async Task<PartySummary?> FindAsync(string externalId, CancellationToken cancellationToken = default)
    {
        if (AppId is not { } appId)
        {
            return null;
        }

        var found = await (from r in db.PartyExternalRefs.AsNoTracking()
                           join p in db.Parties.AsNoTracking() on r.PartyId equals p.Id
                           where r.AppId == appId && r.ExternalId == externalId && p.IsActive && p.AnonymizedAt == null && p.Roles.Any(x => x.Role == PartyRoleKind.Customer)
                                 && (p.Kind == PartyKind.PJ || p.Roles.Count() == 1)
                           select new PartySummary(p.Id, p.Kind, p.LegalName, p.TradeName, p.Document, p.Roles.Select(x => x.Role).ToList(), p.IsActive, false, p.DefaultPaymentTermId, p.CreatedAt))
            .FirstOrDefaultAsync(cancellationToken);
        return found;
    }

    /// <inheritdoc />
    public async Task<Guid?> FindPartyIdAsync(string externalId, CancellationToken cancellationToken = default) =>
        ValidateExternalId(externalId) is null && await FindAsync(externalId, cancellationToken) is { } party ? party.Id : null;

    /// <inheritdoc />
    public async Task<string?> ExternalIdOfAsync(Guid partyId, CancellationToken cancellationToken = default) =>
        AppId is { } appId
            ? await db.PartyExternalRefs.AsNoTracking().Where(r => r.AppId == appId && r.PartyId == partyId).Select(r => r.ExternalId).FirstOrDefaultAsync(cancellationToken)
            : null;

    public async Task<Result<PartnerPartyOutcome>> UpsertAsync(string externalId, PartnerPartyInput input, PartnerPartyPermissions permissions, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(permissions);
        if (AppId is not { } appId || app.Current is not { } grant)
        {
            return Error.NotFound(Error.Codes.NotFound, "Não encontrado.");
        }

        if (ValidateExternalId(externalId) is { } badId)
        {
            return badId;
        }

        var document = BrazilianDocuments.Normalize(input.Document);
        var kind = BrazilianDocuments.KindOf(document) switch { DocumentKind.Cpf => PartyKind.PF, DocumentKind.Cnpj => PartyKind.PJ, _ => (PartyKind?)null };
        if (kind is null || !BrazilianDocuments.IsValid(document))
        {
            return Error.Validation(Error.Codes.Validation, "CPF ou CNPJ inválido.", new Dictionary<string, string[]> { ["document"] = ["Informe um CPF ou CNPJ válido."] });
        }

        var address = input.Address is { } a
            ? new AddressInput(AddressKind.Billing, PartyValidation.Digits(a.ZipCode) ?? string.Empty, a.Street ?? string.Empty, a.Number ?? string.Empty, a.Complement,
                a.District ?? string.Empty, a.City ?? string.Empty, null, a.State ?? string.Empty, true)
            : null;
        // Mesmas regras do cadastro pela tela, igual para cadastro novo e existente (a validação nunca revela o que já existe).
        var invalid = PartyValidation.Party(kind.Value, document, input.LegalName ?? string.Empty, input.TradeName, [PartyRoleKind.Customer], null, input.MunicipalRegistration, input.Email, input.Phone, null)
            ?? PartyValidation.Address(address, "address.");
        if (invalid is not null)
        {
            return invalid;
        }

        var fill = new PartyContactFill(input.Email, input.Phone,
            input.Address is { } f ? new PartyAddressFill(f.ZipCode ?? string.Empty, f.Street ?? string.Empty, f.Number ?? string.Empty, f.Complement, f.District ?? string.Empty, f.City ?? string.Empty, f.State ?? string.Empty) : null,
            input.MunicipalRegistration);
        var hasContact = !string.IsNullOrWhiteSpace(input.Email) || !string.IsNullOrWhiteSpace(input.Phone) || input.Address is not null || !string.IsNullOrWhiteSpace(input.MunicipalRegistration);

        // Criação ou ligação e vínculo numa transação só, serializada por aplicativo + externalId: dois PUT simultâneos não deixam cadastro órfão e o segundo vê o vínculo do primeiro.
        await using var transaction = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(cancellationToken) : null;
        var lockKey = appId.ToString("N") + ":" + externalId;
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({lockKey}, 0))", cancellationToken);
        var result = await UpsertLockedAsync(appId, grant.ConnectionId, externalId, document, kind.Value, input, fill, address, hasContact, permissions, cancellationToken);
        if (result.IsSuccess && transaction is not null)
        {
            await transaction.CommitAsync(cancellationToken);
        }

        return result;
    }

    private async Task<Result<PartnerPartyOutcome>> UpsertLockedAsync(Guid appId, Guid connectionId, string externalId, string document, PartyKind kind, PartnerPartyInput input,
        PartyContactFill fill, AddressInput? address, bool hasContact, PartnerPartyPermissions permissions, CancellationToken cancellationToken)
    {
        var link = await db.PartyExternalRefs.AsNoTracking().FirstOrDefaultAsync(r => r.AppId == appId && r.ExternalId == externalId, cancellationToken);
        if (link is not null)
        {
            return await UpdateLinkedAsync(link, document, fill, hasContact, permissions, cancellationToken);
        }

        // Inclui o excluído: ele conta como cadastro existente e não ligável, para a resposta não virar oráculo (e antes da checagem de escopo).
        var existing = await db.Parties.IgnoreQueryFilters().AsNoTracking().Where(p => p.Document == document).OrderBy(p => p.IsDeleted)
            .Select(p => new { p.Id, p.Kind, p.IsActive, p.IsDeleted, p.AnonymizedAt, Roles = p.Roles.Select(r => r.Role).ToList() }).FirstOrDefaultAsync(cancellationToken);
        PartnerPartyStatus status;
        Guid partyId;
        if (existing is null)
        {
            if (!permissions.CanCreate)
            {
                return ScopeMissing("parties.create");
            }

            var created = await parties.CreateAsync(new CreatePartyRequest(kind, document, input.LegalName!, PartyValidation.Clean(input.TradeName), [PartyRoleKind.Customer],
                MunicipalRegistration: PartyValidation.Clean(input.MunicipalRegistration), Email: input.Email, Phone: input.Phone, BillingAddress: address), cancellationToken);
            if (created.IsFailure)
            {
                // O 409 de corrida pelo documento nunca leva o id do cadastro que ganhou: aqui o aplicativo não descobre o id do ERP.
                return created.Error!.Code is PartyService.ExistsCode or PartyService.DeletedCode ? Exists() : created.Error;
            }

            (status, partyId) = (PartnerPartyStatus.Created, created.Value.Id);
        }
        else
        {
            // Só liga cadastro ativo, não excluído, não anonimizado e só cliente. O resto responde igual ao documento que já existe, antes de olhar o escopo.
            if (existing.IsDeleted || !IsLinkable(existing.Kind, existing.IsActive, existing.AnonymizedAt is not null, existing.Roles))
            {
                return Exists();
            }

            if (!permissions.CanEdit)
            {
                return ScopeMissing("parties.edit");
            }

            // Decisão de segurança (05/12/2026): no "matched" o contato enviado é ignorado, sem erro. O aplicativo não planta e-mail, telefone nem endereço de cobrança
            // num cliente que já existe no ERP.
            (status, partyId) = (PartnerPartyStatus.Matched, existing.Id);
        }

        db.PartyExternalRefs.Add(new PartyExternalRef
        {
            AppId = appId, ExternalId = externalId, PartyId = partyId, ConnectionId = connectionId, CreatedAt = clock.GetUtcNow(),
            Origin = status == PartnerPartyStatus.Created ? PartyLinkOrigin.Created : PartyLinkOrigin.Matched,
        });
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (DbErrors.IsUniqueViolation(ex, RefIndex))
        {
            return Error.Conflict(ExternalIdConflictCode, "Este externalId está sendo gravado por outro envio. Tente de novo.");
        }

        return new PartnerPartyOutcome(status, partyId);
    }

    private async Task<Result<PartnerPartyOutcome>> UpdateLinkedAsync(PartyExternalRef link, string document, PartyContactFill fill, bool hasContact, PartnerPartyPermissions permissions,
        CancellationToken cancellationToken)
    {
        var party = await db.Parties.IgnoreQueryFilters().AsNoTracking().Where(p => p.Id == link.PartyId)
            .Select(p => new { p.Document, p.Kind, p.IsActive, p.IsDeleted, p.AnonymizedAt, Roles = p.Roles.Select(r => r.Role).ToList() }).FirstOrDefaultAsync(cancellationToken);
        if (party is null || party.IsDeleted || !IsLinkable(party.Kind, party.IsActive, party.AnonymizedAt is not null, party.Roles))
        {
            return Error.Conflict(UnavailableCode, "O cadastro deste cliente foi inativado, excluído ou mudou no ERP e não pode mais ser usado pela API. Procure o responsável pelo ERP.");
        }

        // CA 4: o documento nunca muda pela API; só a comparação, sem devolver o documento gravado.
        if (!string.Equals(party.Document, document, StringComparison.Ordinal))
        {
            return Error.Conflict(PartiesContract.BackofficeOnlyCode, "O documento deste externalId não muda pela API. A troca é feita no ERP, por uma pessoa.");
        }

        // Só o cliente que o próprio aplicativo criou completa contato vazio; o ligado a cadastro existente (matched) nunca recebe contato do aplicativo.
        if (hasContact && link.Origin == PartyLinkOrigin.Created)
        {
            if (!permissions.CanEdit)
            {
                return ScopeMissing("parties.edit");
            }

            var filled = await contract.FillAsync(link.PartyId, fill, keepExisting: true, cancellationToken);
            if (filled.IsFailure)
            {
                return filled.Error!;
            }
        }

        return new PartnerPartyOutcome(PartnerPartyStatus.Updated, link.PartyId);
    }

    /// <summary>Ligável: ativo, não anonimizado, com papel cliente e, sendo pessoa física, só cliente (PF com outro papel pode ser prestador). Vale ao ligar, ao ler e ao atualizar.</summary>
    private static bool IsLinkable(PartyKind kind, bool isActive, bool anonymized, List<PartyRoleKind> roles) =>
        isActive && !anonymized && roles.Contains(PartyRoleKind.Customer) && (kind == PartyKind.PJ || roles.Count == 1);

    /// <summary>409 <c>party_exists</c>: o documento já é de um cadastro que a API não liga. Nunca leva o id nem diz o motivo (inativo, fornecedor, prestador).</summary>
    private static Error Exists() => Error.Conflict(PartyService.ExistsCode, "Este documento já está cadastrado no ERP e não pode ser ligado pela API. Procure o responsável pelo ERP.");

    private static Error ScopeMissing(string scope) => Error.Forbidden(InsufficientScopeCode, "O aplicativo não tem permissão para esta ação.") with { Data = new Dictionary<string, object?> { ["scope"] = scope } };

    [GeneratedRegex("^[A-Za-z0-9_:.-]+$")]
    private static partial Regex ExternalIdPattern();
}
