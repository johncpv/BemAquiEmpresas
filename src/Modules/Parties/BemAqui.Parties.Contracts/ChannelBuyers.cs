using BemAqui.SharedKernel;

namespace BemAqui.Parties.Contracts;

/// <summary>
/// Dado fiscal do comprador lido do canal (MKT-00j2, S-7 e S-8): nome, documento e endereço fiscal. Tudo é dado pessoal, exceto cidade, UF e IBGE (ADR 0037,
/// adendo de 08/12/2026). Fica só em memória até ser gravado nas colunas marcadas; <see cref="ToString"/> nunca mostra o dado. Telefone e e-mail nunca passam por
/// aqui (D-11).
/// </summary>
public sealed record ChannelBuyerFiscal(
    [property: PersonalData] string? Name,
    [property: PersonalData] string? Document,
    [property: PersonalData] string? Zip,
    [property: PersonalData] string? Street,
    [property: PersonalData] string? Number,
    [property: PersonalData] string? Complement,
    [property: PersonalData] string? District,
    string? City,
    string? State,
    string? IbgeCode)
{
    public override string ToString() => "ChannelBuyerFiscal { City = " + City + ", State = " + State + ", dados pessoais omitidos }";

    /// <summary>Tem endereço completo o bastante para o cadastro (CEP, logradouro, cidade e UF).</summary>
    public bool HasAddress => !string.IsNullOrWhiteSpace(Zip) && !string.IsNullOrWhiteSpace(Street) && !string.IsNullOrWhiteSpace(City) && !string.IsNullOrWhiteSpace(State);
}

/// <summary>Como o comprador foi resolvido (MKT-00j2 CA 3 a 5).</summary>
public enum ChannelBuyerMatch
{
    /// <summary>Terceiro que já existia com o documento: só referenciado, nada nele muda (S-8).</summary>
    Existing,

    /// <summary>Terceiro criado (ou o provisório completado) pelo módulo, com o mínimo e a marca de origem.</summary>
    Created,

    /// <summary>Sem documento válido: o comprador provisório do canal (por canal e id do comprador); o pedido ganha "Completar o cadastro do comprador".</summary>
    Provisional,
}

/// <summary>
/// Resultado do comprador: o terceiro, como foi achado e, no terceiro existente, se o nome ou o endereço do canal diferem do cadastro (o dado do canal fica no
/// pedido, nunca no cadastro; S-8).
/// </summary>
public sealed record ChannelBuyerOutcome(Guid PartyId, ChannelBuyerMatch Match, bool DiffersFromRegistry);

/// <summary>
/// Comprador do canal (MKT-00j1 CA 11 e 18; MKT-00j2 CA 3 a 6 e 18). O Vendas exige cliente, e o pedido do canal chega sem cadastro. Regras:
/// <list type="bullet">
/// <item>terceiro que já existe com o documento é só <b>referenciado</b>: nenhuma coluna dele muda (S-8);</item>
/// <item>sem terceiro com o documento, o módulo cria o terceiro com o mínimo (nome, documento, endereço fiscal, papel Cliente) e a marca de origem
/// (<c>origin = marketplace</c>, canal e id do comprador), ou completa o comprador provisório daquele comprador;</item>
/// <item>sem documento válido, o provisório sem dado pessoal (rótulo "Comprador do canal"), reaproveitado pelo único (canal, id);</item>
/// <item>só o terceiro criado pelo módulo pode ser completado depois ("Completar o cadastro do comprador"); o que já existia nunca.</item>
/// </list>
/// Telefone e e-mail nunca são gravados (D-11). Tudo grava sozinho (fora da transação de quem chama).
/// </summary>
public interface IChannelBuyers
{
    /// <summary>Id do terceiro provisório do comprador; cria na primeira vez. Grava sozinho (fora de transação de quem chama).</summary>
    Task<Result<Guid>> EnsureProvisionalAsync(string channel, string buyerExternalId, CancellationToken cancellationToken = default);

    /// <summary>Resolve o comprador com o dado fiscal do canal (documento inválido vale como sem documento). Ver as regras da interface.</summary>
    Task<Result<ChannelBuyerOutcome>> EnsureAsync(string channel, string buyerExternalId, ChannelBuyerFiscal? fiscal, CancellationToken cancellationToken = default);

    /// <summary>
    /// "Completar o cadastro do comprador" (CA 5 e 18): só alcança terceiro criado pelo módulo (<c>origin = marketplace</c>); o que já existia responde
    /// <c>NotFound</c>, igual ao inexistente. Documento de outro cadastro é recusado (não junta cadastros). Grava nome, documento e endereço fiscal.
    /// </summary>
    Task<Result<Guid>> CompleteAsync(Guid partyId, ChannelBuyerFiscal fiscal, CancellationToken cancellationToken = default);

    /// <summary>
    /// O terceiro do canal (MKT-00l CA 8): a empresa do canal, devedora do título contra o canal. Pessoa jurídica sem documento, papel cliente, origem
    /// <c>marketplace</c>, um por canal (único (canal, <see cref="ChannelBuyerLabels.ChannelPartyKey"/>)); cria na primeira vez com o nome do canal. Grava sozinho.
    /// </summary>
    Task<Result<Guid>> EnsureChannelAsync(string channel, string legalName, CancellationToken cancellationToken = default);

    /// <summary>
    /// MKT-00o CA 9 (S-8): anonimiza o comprador que o <b>módulo criou</b> (origem <c>marketplace</c>) e que não tem outro motivo para existir. O terceiro que já
    /// existia e foi só referenciado, o terceiro do canal, o anonimizado e o que tem uso em outro módulo (orçamento, título, compra, bem, código de fornecedor) ou
    /// contato cadastrado ficam como estão. Nome vira <see cref="ChannelBuyerLabels.PurgedName"/>; documento, e-mail, telefone, observações e o id no canal saem;
    /// do endereço ficam cidade, UF e IBGE; o cadastro fica inativo e marcado anonimizado. Grava sozinho; devolve os ids anonimizados.
    /// </summary>
    Task<IReadOnlyList<Guid>> MinimizeAsync(IReadOnlyCollection<Guid> partyIds, CancellationToken cancellationToken = default);
}

public static class ChannelBuyerLabels
{
    public const string LegalName = "Comprador do canal";
    public const string Origin = "marketplace";

    /// <summary>Id externo do terceiro do canal (o próprio canal), fora do formato dos ids de comprador (o "#" nunca passa no saneamento do id do canal).</summary>
    public const string ChannelPartyKey = "#canal";

    /// <summary>Nome mostrado no lugar do comprador mascarado quando não sobra o que reduzir (MKT-00o CA 3).</summary>
    public const string MaskedName = "Comprador do canal";

    /// <summary>Id do comprador "sem-id": um cadastro só para todos os pedidos sem o id do comprador (revisão M7 da MKT-00j1); nunca é minimizado.</summary>
    public const string MissingBuyerKey = "sem-id";

    /// <summary>Nome do comprador eliminado pelo prazo (MKT-00o): sem dado pessoal.</summary>
    public const string PurgedName = "Comprador do canal (dados eliminados)";
}
