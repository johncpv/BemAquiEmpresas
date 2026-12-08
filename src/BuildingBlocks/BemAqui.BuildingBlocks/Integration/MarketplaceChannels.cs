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
