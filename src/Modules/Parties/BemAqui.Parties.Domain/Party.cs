using System.Globalization;
using System.Text;
using BemAqui.Parties.Contracts;
using BemAqui.SharedKernel;

namespace BemAqui.Parties.Domain;

/// <summary>
/// Terceiro (<c>parties.parties</c>, PRD §5.2, R-TER-1): um cadastro só, com papéis. Documento opcional (tabela 1.1);
/// quando existe, é válido e único entre os não excluídos. Dado pessoal marcado com <see cref="PersonalDataAttribute"/>
/// sai mascarado na auditoria (ADR 0018).
/// </summary>
public sealed class Party : Entity, IAuditable, ISoftDeletable
{
    private string _legalName = string.Empty;
    private string? _tradeName;

    public PartyKind Kind { get; set; }

    /// <summary>CPF ou CNPJ normalizado (maiúsculas, sem pontuação). Sempre dado pessoal na auditoria, mesmo de PJ.</summary>
    [PersonalData]
    public string? Document { get; set; }

    /// <summary>Razão social ou nome. Dado pessoal (ADR 0037, adendo de 08/12/2026, S-7): sai mascarado na auditoria e no log; a leitura normal não muda.</summary>
    [PersonalData]
    public string LegalName
    {
        get => _legalName;
        set { _legalName = value; SearchText = BuildSearch(); }
    }

    [PersonalData]
    public string? TradeName
    {
        get => _tradeName;
        set { _tradeName = value; SearchText = BuildSearch(); }
    }

    /// <summary>Nomes em minúsculas e sem acento, para a busca com pg_trgm (CA 18). Cópia do nome: dado pessoal como ele (S-7).</summary>
    [PersonalData]
    public string SearchText { get; private set; } = string.Empty;

    public string? StateRegistration { get; set; }

    public string? MunicipalRegistration { get; set; }

    public TaxRegime TaxRegime { get; set; } = TaxRegime.NotInformed;

    [PersonalData]
    public string? Email { get; set; }

    [PersonalData]
    public string? Phone { get; set; }

    /// <summary>
    /// O e-mail foi gravado por aplicativo conectado e ninguém o confirmou no ERP (INT-04 CA 11): não serve de destino do código de identidade.
    /// </summary>
    public bool EmailSetByApp { get; set; }

    /// <summary>O telefone foi gravado por aplicativo conectado e ninguém o confirmou no ERP (INT-04 CA 11): o Conecta não o aceita como prova.</summary>
    public bool PhoneSetByApp { get; set; }

    [PersonalData]
    public string? Notes { get; set; }

    public bool IsActive { get; set; } = true;

    /// <summary>Condição de pagamento padrão (CAD-05b CA 16): só o id de <c>finance.payment_terms</c>, validado por <c>IPaymentTerms</c>.</summary>
    public Guid? DefaultPaymentTermId { get; set; }

    /// <summary>Origem da importação (ex.: <c>dolibarr:llx_societe:42</c>), gravada só pelo <c>IPartyImport</c> (MIG-01b CA 17).</summary>
    public string? ImportSource { get; set; }

    /// <summary>Chave do pacote de dados iniciais do perfil (PERF-04: <c>maquininha</c>); null para os cadastrados pelo tenant.</summary>
    public string? SeedKey { get; init; }

    /// <summary>Origem do cadastro criado por um módulo (MKT-00j1: <c>marketplace</c> para o comprador provisório do canal); null para os cadastrados à mão.</summary>
    public string? Origin { get; init; }

    /// <summary>Canal de origem (código do canal) do comprador provisório; com <see cref="OriginExternalId"/>, único entre os preenchidos.</summary>
    public string? OriginChannel { get; private set; }

    /// <summary>
    /// Id do comprador no canal: identificador opaco, mas de pessoa; sai mascarado na auditoria. Sai na anonimização do titular (LGPD-01b, <see cref="ReleaseOrigin"/>)
    /// e na eliminação pelo prazo do módulo de canais (MKT-00o, <c>IChannelBuyers.MinimizeAsync</c>).
    /// </summary>
    [PersonalData]
    public string? OriginExternalId { get; private set; }

    /// <summary>
    /// Comprador de canal (MKT-00o, revisão B7): marcado ao criar pelo módulo de canais e nunca desmarcado. Sobrevive ao <see cref="ReleaseOrigin"/> e à eliminação
    /// pelo prazo, para a máscara não cair quando o vínculo com o canal sai. O terceiro do próprio canal (a empresa) não é comprador.
    /// </summary>
    public bool ChannelBuyer { get; private set; }

    /// <summary>Marca o comprador provisório do canal (MKT-00j1).</summary>
    public void SetOrigin(string channel, string externalId)
    {
        OriginChannel = channel;
        OriginExternalId = externalId;
        ChannelBuyer |= externalId != ChannelBuyerLabels.ChannelPartyKey;
    }

    /// <summary>
    /// Solta o vínculo com o comprador do canal (revisão A1): o cadastro inativado, excluído ou anonimizado deixa de ser reaproveitado e o índice único libera a
    /// vaga para um provisório novo. Também tira o id do comprador no canal, que é dado pessoal.
    /// </summary>
    public void ReleaseOrigin()
    {
        OriginChannel = null;
        OriginExternalId = null;
    }

    /// <summary>Cadastro anonimizado a pedido do titular (LGPD-01b CA 4): fica inativo e só leitura, com a faixa "Cadastro anonimizado".</summary>
    public DateTimeOffset? AnonymizedAt { get; set; }

    /// <summary>
    /// Logo atual do terceiro (CAD-07): id do anexo <c>PartyLogo</c> (imutável; trocar o logo cria outro anexo). Só aparece depois de limpo pelo antivírus;
    /// nulo = sem logo. Os documentos aprovados guardam o id que valia na aprovação.
    /// </summary>
    public Guid? LogoAttachmentId { get; set; }

    /// <summary>Número do pedido do titular que anonimizou (<c>LGPD-AAAA-NNNN</c>).</summary>
    public string? AnonymizationRequest { get; set; }

    public DateTimeOffset CreatedAt { get; init; }

    public bool IsDeleted { get; private set; }

    public DateTimeOffset? DeletedAt { get; private set; }

    public List<PartyRole> Roles { get; } = [];

    public List<PartyAddress> Addresses { get; } = [];

    public List<PartyContact> Contacts { get; } = [];

    public void MarkDeleted(DateTimeOffset at)
    {
        IsDeleted = true;
        DeletedAt = at;
    }

    public void Restore()
    {
        IsDeleted = false;
        DeletedAt = null;
        IsActive = true;
    }

    public static string Normalize(string? text)
    {
        var decomposed = (text ?? string.Empty).ToLowerInvariant().Normalize(NormalizationForm.FormD);
        var builder = new StringBuilder(decomposed.Length);
        foreach (var c in decomposed.Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark))
        {
            builder.Append(c);
        }

        return builder.ToString().Normalize(NormalizationForm.FormC).Trim();
    }

    private string BuildSearch() => Normalize(_legalName + " " + _tradeName);
}

/// <summary>Papel do terceiro (<c>parties.party_roles</c>), único por terceiro e papel.</summary>
public sealed class PartyRole : Entity, IAuditable
{
    public Guid PartyId { get; init; }

    public PartyRoleKind Role { get; init; }
}

/// <summary>
/// Endereço (<c>parties.party_addresses</c>): cobrança, entrega ou obra; um padrão por tipo. CEP, logradouro, número, complemento e bairro são dado pessoal
/// (ADR 0037, adendo de 08/12/2026, S-7); cidade, UF e IBGE ficam em claro (relatório e frete; sozinhos não identificam o titular).
/// </summary>
public sealed class PartyAddress : Entity, IAuditable
{
    public Guid PartyId { get; init; }

    public AddressKind Kind { get; set; }

    [PersonalData]
    public string ZipCode { get; set; } = string.Empty;

    [PersonalData]
    public string Street { get; set; } = string.Empty;

    [PersonalData]
    public string Number { get; set; } = string.Empty;

    [PersonalData]
    public string? Complement { get; set; }

    [PersonalData]
    public string District { get; set; } = string.Empty;

    public string City { get; set; } = string.Empty;

    public string? IbgeCode { get; set; }

    public string State { get; set; } = string.Empty;

    public bool IsDefault { get; set; }
}

/// <summary>Contato (<c>parties.party_contacts</c>). Nome, e-mail e telefone são dado pessoal.</summary>
public sealed class PartyContact : Entity, IAuditable
{
    public Guid PartyId { get; init; }

    [PersonalData]
    public string Name { get; set; } = string.Empty;

    public string? Role { get; set; }

    [PersonalData]
    public string? Email { get; set; }

    [PersonalData]
    public string? Phone { get; set; }

    public bool ReceivesBilling { get; set; }
}
