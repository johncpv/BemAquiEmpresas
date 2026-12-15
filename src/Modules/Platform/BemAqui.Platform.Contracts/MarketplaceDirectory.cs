using BemAqui.SharedKernel;

namespace BemAqui.Platform.Contracts;

/// <summary>
/// O aplicativo do ERP num canal, como o módulo Canais de venda o enxerga (modelo §5.8): <b>sem o segredo</b>. <c>Status</c> é a situação do cadastro
/// (<c>Draft</c>, <c>Testing</c>, <c>Active</c>, <c>Paused</c>, <c>Suspended</c>); <c>PkceExempt</c> marca a exceção registrada pelo super admin para canal
/// cujo conector não declara PKCE (CA 10). Os tetos de validade sobrescrevem os do conector quando preenchidos.
/// </summary>
public sealed record MarketplaceAppInfo(
    Guid Id,
    string Channel,
    string ClientId,
    Uri RedirectUri,
    string Status,
    bool PkceExempt,
    int? MaxAccessLifetimeSeconds,
    int? MaxRefreshLifetimeSeconds,
    string? PausedReason = null)
{
    /// <summary>Situações em que a conexão de contas é aceita: <c>Testing</c> (homologação) e <c>Active</c>, sem a pausa da plataforma (MKT-00b2).</summary>
    public bool AcceptsConnections => Status is "Active" or "Testing" && PausedReason is null;

    /// <summary>Pausado pela plataforma até "Retomar" (MKT-00b2 CA 10 e 11): nenhuma renovação nem chamada do canal.</summary>
    public bool Paused => PausedReason is not null;
}

/// <summary>Resultado da reserva do vendedor no índice do catálogo (CA 13 e 15).</summary>
public enum SellerClaimOutcome
{
    /// <summary>Reservado para esta empresa e esta conta.</summary>
    Claimed,

    /// <summary>Ativo em outra empresa: a mensagem nunca diz qual.</summary>
    OtherTenant,

    /// <summary>A entrada da mesma empresa mudou durante a troca (outra conclusão do mesmo vendedor ao mesmo tempo): nada foi reservado; tente de novo.</summary>
    Contended,
}

/// <summary>
/// O segredo do aplicativo do ERP num canal, decifrado (modelo §5.8, S-12). <b>Só o serviço de tokens do módulo Canais de venda referencia esta interface</b>
/// (teste de arquitetura): ele monta o autenticador do aplicativo e o valor nunca sai dele.
/// </summary>
public interface IMarketplaceAppCredentials
{
    /// <summary>O segredo atual do aplicativo do canal, ou nulo se não está configurado.</summary>
    Task<Secret?> RevealSecretAsync(string channel, CancellationToken cancellationToken = default);

    /// <summary>O segredo anterior, durante a troca (MKT-00b2 CA 12): nulo se não há troca em andamento ou o prazo dela venceu.</summary>
    Task<Secret?> RevealPreviousSecretAsync(string channel, CancellationToken cancellationToken = default);
}
