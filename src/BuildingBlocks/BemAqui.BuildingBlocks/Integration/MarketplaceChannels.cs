namespace BemAqui.BuildingBlocks.Integration;

/// <summary>
/// O que a plataforma precisa saber dos conectores de canal (MKT-00b1 CA 10) sem referenciar o módulo Canais de venda: os canais registrados e se o conector
/// declara PKCE. Quem implementa é o módulo Canais de venda, a partir do registro de conectores.
/// </summary>
public interface IMarketplaceChannelInfo
{
    /// <summary>Há conector registrado para o canal?</summary>
    bool IsRegistered(string channel);

    /// <summary>O conector do canal declara PKCE (<c>Capabilities.Pkce</c>)? Canal sem conector: falso.</summary>
    bool SupportsPkce(string channel);

    /// <summary>Nome do canal para a tela; sem conector, o próprio código.</summary>
    string NameOf(string channel);

    /// <summary>Canais com conector registrado (MKT-00c3: a tela de origens confiáveis lista um por canal).</summary>
    IReadOnlyList<string> Channels { get; }

    /// <summary>
    /// Página oficial do canal com a lista de IPs de origem dos avisos (MKT-00c3, "Sincronizar"), declarada pelo conector; nula quando o canal não publica.
    /// O endereço é fixo no conector: nunca vem da requisição.
    /// </summary>
    Uri? NoticeSourcesUrl(string channel);
}

/// <summary>
/// O que a plataforma faz dentro do banco de um tenant sobre uma conta de canal (MKT-00b1 CA 19, "Liberar vendedor"): a plataforma não lê tabela de tenant;
/// quem implementa é o módulo Canais de venda, chamado num escopo do tenant (<see cref="Tenancy.ITenantScopeFactory"/>).
/// </summary>
public interface IMarketplaceTenantOps
{
    /// <summary>
    /// A conta antiga (se existir e não estiver desconectada) vai a <c>Disconnected</c>, o token é apagado e os Proprietários são avisados por e-mail, numa
    /// transação. Idempotente: conta já desconectada ou inexistente não muda nada nem manda e-mail. Devolve se a conta mudou.
    /// </summary>
    Task<bool> ReleaseAccountAsync(Guid accountId, string channel, string sellerId, DateTimeOffset at, CancellationToken cancellationToken = default);
}

/// <summary>Saída da empresa (MKT-00b2 CA 19, S-12): o que acontece no banco do tenant quando o prazo da saída vence.</summary>
public interface IMarketplaceTenantExit
{
    /// <summary>
    /// Tenta revogar o acesso no canal (melhor esforço), apaga o token e leva a conta conectada ou pausada a "Acesso vencido", numa transação. Roda com o módulo
    /// desligado e com a empresa suspensa (é eliminação de credencial, a exceção da revisão §7). Idempotente. Devolve se a conta mudou.
    /// </summary>
    Task<bool> ExitAccountAsync(Guid accountId, string channel, string sellerId, CancellationToken cancellationToken = default);
}

/// <summary>
/// O início da autorização do <b>dono do aplicativo</b> (MKT-000b1): a URL da página de autorização do canal e o verificador do PKCE, que fica só no cookie
/// de início, cifrado (nulo quando o conector não declara PKCE). Nunca o verificador na representação.
/// </summary>
public sealed record MarketplaceOwnerAuthorization(Uri AuthorizationUrl, BemAqui.SharedKernel.Secret? PkceVerifier)
{
    public override string ToString() => "MarketplaceOwnerAuthorization";
}

/// <summary>
/// O usuário de teste que o canal acabou de criar (MKT-000b1): o id e o apelido no canal e a senha, que o canal devolve uma única vez. A senha só passa pela
/// resposta à pessoa: nunca é gravada, nunca vai a log nem a auditoria, e não aparece na representação. <paramref name="OwnerId"/> é o id, no canal, da
/// conta que autorizou (a dona do aplicativo, conferida antes da criação).
/// </summary>
public sealed record MarketplaceTestUserCreated(string UserId, string Nickname, BemAqui.SharedKernel.Secret Password, string OwnerId)
{
    public override string ToString() => "MarketplaceTestUserCreated { user = " + UserId + ", owner = " + OwnerId + " }";
}

/// <summary>
/// "Criar usuário de teste" da plataforma (MKT-000b1) sem referenciar o módulo Canais de venda: o canal cria usuários de teste? quantos? a URL da autorização
/// do dono do aplicativo e a criação com o código que voltou. Quem implementa é o módulo Canais de venda, pelo registro de conectores; o token do dono vive só
/// dentro de <see cref="CreateTestUserAsync"/> e é descartado na saída.
/// </summary>
public interface IMarketplaceTestUsers
{
    /// <summary>Quantos usuários de teste o canal deixa ter por conta (o número é do conector). Zero: o conector não cria usuário de teste.</summary>
    int TestUserLimit(string channel);

    /// <summary>
    /// Monta a URL de autorização do canal para o dono do aplicativo, com o <paramref name="state"/> dado e, com PKCE, o desafio (o verificador volta no
    /// resultado). Não chama o canal. Falha com erro de conflito quando o canal não cria usuário de teste ou o aplicativo não está cadastrado.
    /// </summary>
    Task<BemAqui.SharedKernel.Result<MarketplaceOwnerAuthorization>> AuthorizeOwnerAsync(string channel, string state, CancellationToken cancellationToken = default);

    /// <summary>
    /// Troca o código pelo acesso do dono do aplicativo (só em memória), confere que a conta que autorizou é <paramref name="ownerId"/> (a dona registrada; nulo
    /// = ainda não registrada, aceita a conta que autorizou e a devolve) e só então pede ao canal um usuário de teste. Conta diferente da dona: 409
    /// <c>not_app_owner</c>, sem chamar a criação. O acesso é descartado na saída, com ou sem sucesso. Erros com código e mensagem em português, prontos para a tela.
    /// </summary>
    Task<BemAqui.SharedKernel.Result<MarketplaceTestUserCreated>> CreateTestUserAsync(string channel, BemAqui.SharedKernel.Secret code, BemAqui.SharedKernel.Secret? pkceVerifier,
        string? ownerId, CancellationToken cancellationToken = default);
}
