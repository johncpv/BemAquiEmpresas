using System.Text.Json.Serialization;
using BemAqui.SharedKernel;

namespace BemAqui.Parties.Contracts;

/// <summary>Pessoa física ou jurídica.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<PartyKind>))]
public enum PartyKind
{
    PF,
    PJ,
}

/// <summary>Papel do terceiro (R-TER-1): um mesmo documento pode ter vários.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<PartyRoleKind>))]
public enum PartyRoleKind
{
    Customer,
    Supplier,
    Installer,
    Carrier,

    /// <summary>Empresa da maquininha de cartão (PAG-01): a forma de pagamento aponta para ela; o CNPJ serve ao grupo de cartão da NFC-e.</summary>
    Acquirer,
}

[JsonConverter(typeof(JsonStringEnumConverter<AddressKind>))]
public enum AddressKind
{
    Billing,
    Delivery,
    Site,
}

[JsonConverter(typeof(JsonStringEnumConverter<TaxRegime>))]
public enum TaxRegime
{
    NotInformed,
    SimplesNacional,
    Mei,
    LucroPresumido,
    LucroReal,
    Exempt,
}

/// <summary>Resumo para outros módulos (CAD-01a CA 21). <c>Document</c> é o normalizado, para o documento fiscal.</summary>
/// <param name="DefaultPaymentTermId">Condição de pagamento padrão (CAD-05b CA 16), para o documento vir preenchido (R-PRP-1).</param>
/// <param name="ChannelBuyer">Comprador criado pelo módulo de canais (MKT-00o): quem mostra o nome a uma pessoa mascara sem <c>marketplaces.view_buyer_data</c>.</param>
public sealed record PartySummary(Guid Id, PartyKind Kind, string LegalName, string? TradeName, string? Document, IReadOnlyList<PartyRoleKind> Roles, bool IsActive, bool IsDeleted, Guid? DefaultPaymentTermId = null, DateTimeOffset? CreatedAt = null, bool ChannelBuyer = false);

public sealed record PartyAddressInfo(Guid Id, AddressKind Kind, string ZipCode, string Street, string Number, string? Complement, string District, string City, string? IbgeCode, string State);

public sealed record PartyContactInfo(Guid Id, string Name, string? Role, string? Email, string? Phone, bool ReceivesBilling);

/// <summary>
/// Terceiros para os outros módulos (Commercial, Purchasing, Finance, Inventory): a única porta de entrada, nunca a
/// tabela. A busca devolve só ativos; o resumo por id devolve até excluído (documento antigo continua mostrando o nome).
/// </summary>
public interface IParties
{
    Task<PartySummary?> FindAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>Vários por id numa consulta só, inclusive excluídos (nomes nas listas por página, ADR 0019 §13).</summary>
    Task<IReadOnlyList<PartySummary>> FindManyAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<PartySummary>> SearchAsync(string? term, PartyRoleKind? role, int limit = 20, CancellationToken cancellationToken = default);

    /// <summary>
    /// MKT-00o (revisão A2): o resumo inteiro, mesmo do comprador do canal, para regra de sistema que não mostra o dado a uma pessoa (registro do boleto no
    /// banco, conciliação pelo documento, pagamento no banco, livro e exportação fiscal — custódia fiscal, ADR 0018). <see cref="FindAsync"/>,
    /// <see cref="FindManyAsync"/> e <see cref="SearchAsync"/> mascaram conforme quem chama.
    /// </summary>
    Task<PartySummary?> FindUnmaskedAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>Vários por id, inteiros (ver <see cref="FindUnmaskedAsync"/>).</summary>
    Task<IReadOnlyList<PartySummary>> FindManyUnmaskedAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken = default);

    /// <summary>
    /// O terceiro do documento (FIS-04a CA 6: o emitente da nota de entrada pelo CNPJ), ativo ou inativo; excluído não volta. Documento
    /// inválido ou sem cadastro: null.
    /// </summary>
    Task<PartySummary?> FindByDocumentAsync(string document, CancellationToken cancellationToken = default);

    /// <summary>
    /// O terceiro de um pacote de dados iniciais do perfil (PERF-04: a adquirente <c>maquininha</c>), se ainda existe (excluído: null).
    /// </summary>
    Task<PartySummary?> FindBySeedKeyAsync(string seedKey, CancellationToken cancellationToken = default) => Task.FromResult<PartySummary?>(null);

    Task<bool> HasRoleAsync(Guid id, PartyRoleKind role, CancellationToken cancellationToken = default);

    Task<PartyAddressInfo?> DefaultAddressAsync(Guid id, AddressKind kind, CancellationToken cancellationToken = default);

    Task<PartyContactInfo?> BillingContactAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>Contatos do terceiro (seletor do orçamento, COM-01a CA 4 e 5).</summary>
    Task<IReadOnlyList<PartyContactInfo>> ContactsAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>Endereços do terceiro (endereço da obra do orçamento).</summary>
    Task<IReadOnlyList<PartyAddressInfo>> AddressesAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>
    /// Endereço e contato inteiros, sem a máscara do comprador do canal (MKT-00o, revisão 2): para o que é gravado ou enviado — PDF, documento congelado,
    /// e-mail ao cliente, NF-e, boleto, romaneio e conferências de prontidão. <see cref="DefaultAddressAsync"/>, <see cref="BillingContactAsync"/>,
    /// <see cref="ContactsAsync"/> e <see cref="AddressesAsync"/> mascaram conforme quem chama.
    /// </summary>
    Task<PartyAddressInfo?> DefaultAddressUnmaskedAsync(Guid id, AddressKind kind, CancellationToken cancellationToken = default) => DefaultAddressAsync(id, kind, cancellationToken);

    /// <summary>Contato de cobrança inteiro (ver <see cref="DefaultAddressUnmaskedAsync"/>).</summary>
    Task<PartyContactInfo?> BillingContactUnmaskedAsync(Guid id, CancellationToken cancellationToken = default) => BillingContactAsync(id, cancellationToken);

    /// <summary>Contatos inteiros (ver <see cref="DefaultAddressUnmaskedAsync"/>).</summary>
    Task<IReadOnlyList<PartyContactInfo>> ContactsUnmaskedAsync(Guid id, CancellationToken cancellationToken = default) => ContactsAsync(id, cancellationToken);

    /// <summary>Endereços inteiros (ver <see cref="DefaultAddressUnmaskedAsync"/>).</summary>
    Task<IReadOnlyList<PartyAddressInfo>> AddressesUnmaskedAsync(Guid id, CancellationToken cancellationToken = default) => AddressesAsync(id, cancellationToken);

    /// <summary>
    /// Texto já montado com o dado inteiro (termos congelados, em texto ou em JSON) como sai para quem chama: sem acesso ao comprador do canal, o nome e o
    /// documento viram os mascarados (MKT-00o, revisão 2). O texto gravado não muda; terceiro comum ou quem vê o dado recebe o texto como veio.
    /// </summary>
    async Task<string?> RedactForCallerAsync(Guid id, string? text, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(text) || await FindAsync(id, cancellationToken) is not { ChannelBuyer: true } shown
            || await FindUnmaskedAsync(id, cancellationToken) is not { } full || (shown.LegalName == full.LegalName && shown.Document == full.Document))
        {
            return text;
        }

        var pairs = new List<(string From, string To)>();
        void Add(string? from, string? to)
        {
            if (!string.IsNullOrWhiteSpace(from) && from != to)
            {
                pairs.Add((from, to ?? string.Empty));
            }
        }

        Add(full.LegalName, shown.LegalName);
        Add(full.TradeName, shown.LegalName);
        if (full.Document is { Length: > 0 } document)
        {
            Add(BrazilianDocuments.Format(document), shown.Document);
            Add(document, shown.Document);
        }

        foreach (var (from, to) in pairs.OrderByDescending(p => p.From.Length))
        {
            text = text.Replace(from, to, StringComparison.Ordinal);
            var escaped = System.Text.Json.JsonSerializer.Serialize(from)[1..^1];
            if (escaped != from)
            {
                text = text.Replace(escaped, System.Text.Json.JsonSerializer.Serialize(to)[1..^1], StringComparison.Ordinal);
            }
        }

        return text;
    }

    /// <summary>
    /// Endereços do terceiro com município e UF e sem o código IBGE recebem o código pelo nome do município e ficam gravados no cadastro
    /// (rascunho da NF-e). Sem resposta do provedor, nada muda. Devolve quantos foram preenchidos.
    /// </summary>
    Task<int> FillIbgeCodesAsync(Guid id, CancellationToken cancellationToken = default) => Task.FromResult(0);

    /// <summary>
    /// Dados fiscais do terceiro para o destinatário da nota (FIS-03a CA 1): tipo, documento, razão social, IE, e-mail e telefone do
    /// cadastro. Dado pessoal: só para montar o documento fiscal, nunca para evento ou log.
    /// </summary>
    async Task<PartyFiscalInfo?> FiscalInfoAsync(Guid id, CancellationToken cancellationToken = default) =>
        await FindUnmaskedAsync(id, cancellationToken) is { } p ? new PartyFiscalInfo(p.Id, p.Kind, p.LegalName, p.Document, null, null, null) : null;

    /// <summary>
    /// Terceiros ativos pelo telefone (INT-03 CA 7): os 10 ou 11 dígitos com DDD, no telefone do cadastro ou no de um contato; até 10, nome em
    /// ordem. Telefone inválido: lista vazia.
    /// </summary>
    Task<IReadOnlyList<PartySummary>> FindByPhoneAsync(string phone, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<PartySummary>>([]);

    /// <summary>
    /// O telefone que achou o terceiro é o do cadastro gravado por aplicativo e ainda não confirmado no ERP (INT-04 CA 11): o Conecta não o aceita como
    /// prova de identidade. Telefone de um contato do terceiro (cadastrado no ERP) não conta como de aplicativo.
    /// </summary>
    Task<bool> PhoneSetByAppAsync(Guid id, string phone, CancellationToken cancellationToken = default) => Task.FromResult(false);

    /// <summary>
    /// Completa o contato pelo aplicativo conectado (INT-03 CA 11): e-mail, telefone e endereço de cobrança <b>só preenchem campo vazio</b>; valor igual
    /// ao gravado não muda nada; trocar um valor existente é só no ERP, por pessoa (422 <c>field_change_requires_backoffice</c>). O documento nunca
    /// muda por aqui. Não existe ou excluído: 404.
    /// </summary>
    Task<Result> FillEmptyContactAsync(Guid id, PartyContactFill fill, CancellationToken cancellationToken = default) =>
        Task.FromResult(Result.Failure(Error.NotFound(Error.Codes.NotFound, "Terceiro não encontrado.")));
}

/// <summary>O que o aplicativo pode completar no cadastro (INT-03 CA 11): e-mail, telefone e o endereço de cobrança; a inscrição municipal só no PUT de cliente (INT-07a).</summary>
public sealed record PartyContactFill(string? Email, string? Phone, PartyAddressFill? BillingAddress, string? MunicipalRegistration = null);

/// <summary>Endereço de cobrança vindo do aplicativo: CEP, rua, número, complemento, bairro, cidade e UF (o código IBGE o ERP completa).</summary>
public sealed record PartyAddressFill(string ZipCode, string Street, string Number, string? Complement, string District, string City, string State);

/// <summary>Destinatário da nota fiscal (FIS-03a): tipo, razão social, documento normalizado, IE, e-mail e telefone do cadastro.</summary>
public sealed record PartyFiscalInfo(Guid Id, PartyKind Kind, string LegalName, string? Document, string? StateRegistration, string? Email, string? Phone);

/// <summary>
/// Quem usa um terceiro (CAD-01a CA 20): cada módulo que guarda o id de um terceiro implementa e registra no DI.
/// Em uso, o terceiro não é excluído, só inativado.
/// </summary>
public interface IPartyUsageProvider
{
    /// <summary>Descrição curta do uso ("código de fornecedor", "orçamentos") ou null se não usa.</summary>
    Task<string?> UsageAsync(Guid partyId, CancellationToken cancellationToken = default);
}

/// <summary>
/// Ligações <c>externalId</c> ↔ cliente do aplicativo parceiro que está na chamada (INT-07a/07b, ADR 0058 §8). O aplicativo vem do token: quem chama nunca informa o
/// aplicativo, e o cliente de outro aplicativo (ou inativo, excluído, anonimizado ou que não seja só cliente) responde <c>null</c>, igual ao inexistente.
/// </summary>
public interface IPartnerPartyLinks
{
    /// <summary>Id do cliente que o aplicativo ligou a este <c>externalId</c>; null se não há ligação ou o cadastro não pode mais ser usado pela API.</summary>
    Task<Guid?> FindPartyIdAsync(string externalId, CancellationToken cancellationToken = default);

    /// <summary>O <c>externalId</c> que o aplicativo da chamada deu a este cliente; null sem ligação.</summary>
    Task<string?> ExternalIdOfAsync(Guid partyId, CancellationToken cancellationToken = default);
}
