using BemAqui.SharedKernel;

namespace BemAqui.Marketplaces.Domain;

/// <summary>
/// Início de uma autorização de conta de canal (<c>marketplaces.oauth_states</c>, modelo §2.1, MKT-00b1 CA 9 a 11): só o SHA-256 do <c>state</c>, o canal, o
/// usuário que iniciou, o verificador do PKCE <b>cifrado</b> (item = este <c>Id</c>), o SHA-256 do cookie de início e a validade de 10 minutos. Uso único:
/// consumir é um <c>UPDATE … WHERE used_at IS NULL AND expires_at &gt; now()</c> com uma linha afetada. Fora da auditoria; expurgado depois de 24 horas.
/// </summary>
public sealed class OAuthState : Entity
{
    public const string StateHashIndex = "ux_oauth_states_state_hash";

    /// <summary>Validade do início: 10 minutos (o <c>state</c> assinado e o cookie de início valem o mesmo).</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(10);

    /// <summary>Expurgo: inícios com mais de 24 horas saem da tabela.</summary>
    public static readonly TimeSpan Retention = TimeSpan.FromHours(24);

    /// <summary>SHA-256 do <c>state</c> em hexadecimal minúsculo (64).</summary>
    public string StateHash { get; private set; } = string.Empty;

    public string Channel { get; private set; } = string.Empty;

    /// <summary>Nulo na primeira conexão; a conta em "Reautorizar" (MKT-00b2).</summary>
    public Guid? AccountId { get; private set; }

    public Guid UserId { get; private set; }

    /// <summary>Verificador do PKCE cifrado (nulo só com a exceção de PKCE registrada para o aplicativo, CA 10).</summary>
    public string? PkceVerifierCipher { get; private set; }

    /// <summary>SHA-256 do valor do cookie de início (CA 11): prova que a volta acontece no mesmo navegador.</summary>
    public string BrowserBindingHash { get; private set; } = string.Empty;

    public DateTimeOffset ExpiresAt { get; private set; }

    public DateTimeOffset? UsedAt { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public static OAuthState Start(Guid id, string stateHash, string channel, Guid userId, string browserBindingHash, DateTimeOffset at) => new()
    {
        Id = id,
        StateHash = stateHash,
        Channel = channel,
        UserId = userId,
        BrowserBindingHash = browserBindingHash,
        CreatedAt = at,
        ExpiresAt = at + Lifetime,
    };

    /// <summary>Início de "Reautorizar" (MKT-00b2 CA 16): a conclusão só troca os tokens desta conta, nunca a de um id que viesse na volta.</summary>
    public void ForAccount(Guid accountId) => AccountId = accountId;

    /// <summary>O verificador cifrado entra depois de criado, porque o <c>Id</c> é o item do propósito.</summary>
    public void SetVerifierCipher(string? cipher) => PkceVerifierCipher = cipher;
}

/// <summary>
/// Tokens da conta do canal (<c>marketplaces.channel_account_tokens</c>, modelo §2.1): uma linha por conta, com o mesmo <c>Id</c> da conta (o item do
/// propósito do segredo e a chave da recifragem). Os dois tokens ficam cifrados com o tipo de segredo do token de canal. <b>Só o serviço de tokens lê esta
/// tabela</b>; não é auditada (só "conectada" na conta), nunca sai em resposta, log, evento ou exportação. Apagada ao desconectar.
/// Renovação (MKT-00b2): só grava quem leu a geração vigente (<see cref="RefreshGeneration"/>) e tem a trava (<see cref="RefreshingUntil"/> e o dono
/// <see cref="RefreshOwner"/>, a coluna <c>refresh_owner</c>, que faz o papel de <c>refreshing_by</c>); <see cref="RefreshNotBefore"/> é a espera crescente
/// depois de uma falha passageira.
/// </summary>
public sealed class ChannelAccountToken : Entity
{
    public const int ScopesMax = 500;

    public string AccessCipher { get; private set; } = string.Empty;

    public string? RefreshCipher { get; private set; }

    public DateTimeOffset AccessExpiresAt { get; private set; }

    public DateTimeOffset? RefreshExpiresAt { get; private set; }

    public string? Scopes { get; private set; }

    public int RefreshGeneration { get; private set; }

    public DateTimeOffset? RefreshingUntil { get; private set; }

    public Guid? RefreshOwner { get; private set; }

    public DateTimeOffset? LastRefreshedAt { get; private set; }

    public string? LastErrorCode { get; private set; }

    public int FailedRefreshes { get; private set; }

    /// <summary>Próxima renovação não antes de (espera crescente depois de falha passageira, MKT-00b2 CA 6).</summary>
    public DateTimeOffset? RefreshNotBefore { get; private set; }

    /// <summary>
    /// "Reautorizar" (MKT-00b2 CA 16): os tokens novos da mesma conta substituem os antigos, as validades vêm da resposta, a geração avança (renovação em voo
    /// com a geração antiga não grava mais) e a trava e a espera são soltas.
    /// </summary>
    public void Replace(string accessCipher, string? refreshCipher, DateTimeOffset accessExpiresAt, DateTimeOffset? refreshExpiresAt, string? scopes, DateTimeOffset at)
    {
        AccessCipher = accessCipher;
        RefreshCipher = refreshCipher;
        AccessExpiresAt = accessExpiresAt;
        RefreshExpiresAt = refreshExpiresAt;
        Scopes = scopes;
        RefreshGeneration++;
        RefreshingUntil = null;
        RefreshOwner = null;
        RefreshNotBefore = null;
        LastRefreshedAt = at;
        LastErrorCode = null;
        FailedRefreshes = 0;
    }

    public DateTimeOffset CreatedAt { get; private set; }

    public uint Version { get; set; }

    public static ChannelAccountToken Create(Guid accountId, string accessCipher, string? refreshCipher, DateTimeOffset accessExpiresAt, DateTimeOffset? refreshExpiresAt,
        string? scopes, DateTimeOffset at) => new()
    {
        Id = accountId,
        AccessCipher = accessCipher,
        RefreshCipher = refreshCipher,
        AccessExpiresAt = accessExpiresAt,
        RefreshExpiresAt = refreshExpiresAt,
        Scopes = scopes,
        CreatedAt = at,
    };
}
