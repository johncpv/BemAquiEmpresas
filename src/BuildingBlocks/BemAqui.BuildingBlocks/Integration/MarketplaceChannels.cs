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
