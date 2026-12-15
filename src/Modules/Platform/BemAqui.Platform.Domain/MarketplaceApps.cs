using BemAqui.SharedKernel;

namespace BemAqui.Platform.Domain;

/// <summary>Situação do aplicativo do ERP num canal (modelo §3). Gravada como texto.</summary>
public enum MarketplaceAppStatus
{
    Draft,
    Testing,
    Active,
    Paused,
    Suspended,
}

/// <summary>
/// O cadastro do ERP como aplicativo num canal de venda (<c>catalog.marketplace_apps</c>, modelo §3, MKT-00b1 CA 3): <c>client_id</c>, o segredo (cifrado com
/// <c>SecretKind.MarketplaceAppCredentials</c>, escopo da plataforma e o <c>Id</c> como item; entra pela tela e nunca volta), a URL de retorno (só
/// <c>https</c>, no host de integrações da plataforma), a situação, a exceção de PKCE com o motivo e a sobrescrita dos limites do conector. Gravado só pelo
/// super admin, com 2FA; a auditoria é explícita no catálogo, sem o segredo. Troca do segredo com o anterior valendo junto, pausa e avisos: MKT-00b2 e 00c2.
/// </summary>
public sealed class MarketplaceApp : Entity
{
    public required string Channel { get; init; }

    public string ClientId { get; set; } = string.Empty;

    /// <summary>O segredo do aplicativo, cifrado. Só o serviço de credenciais da plataforma cifra; só o serviço de tokens do módulo de canais lê (decifrado).</summary>
    public string? CredentialsCipher { get; set; }

    public DateTimeOffset? CredentialsUpdatedAt { get; set; }

    /// <summary>
    /// Segredo anterior, cifrado como o atual, durante a troca (MKT-00b2 CA 12, S-1): o novo e o antigo valem juntos até <see cref="PreviousCredentialsExpiresAt"/>;
    /// "Concluir a troca" ou o prazo vencido o apagam. Nunca volta em resposta.
    /// </summary>
    public string? PreviousCredentialsCipher { get; set; }

    public DateTimeOffset? PreviousCredentialsExpiresAt { get; set; }

    /// <summary>
    /// Pausa do aplicativo até a plataforma agir (MKT-00b2 CA 10 e 11): credencial do aplicativo recusada em várias empresas ou disjuntor de contas. Com a pausa,
    /// nenhuma renovação nem chamada daquele canal acontece, e nenhuma conta muda de situação. Só "Retomar" (super admin, 2FA) tira.
    /// </summary>
    public DateTimeOffset? PausedAt { get; set; }

    public string? PauseReason { get; set; }

    public string RedirectUri { get; set; } = string.Empty;

    public MarketplaceAppStatus Status { get; set; } = MarketplaceAppStatus.Draft;

    /// <summary>Exceção ao PKCE (CA 10): só para canal cujo conector não declara PKCE, com o motivo, quem e quando.</summary>
    public string? PkceExceptionReason { get; set; }

    public DateTimeOffset? PkceExceptionAt { get; set; }

    public Guid? PkceExceptionByAdminId { get; set; }

    /// <summary>Teto da validade do acesso, em segundos, que o ERP aceita do canal (sobrescreve o do conector); nulo = o do conector.</summary>
    public int? MaxAccessLifetimeSeconds { get; set; }

    /// <summary>Teto da validade da renovação, em segundos (sobrescreve o do conector); nulo = o do conector.</summary>
    public int? MaxRefreshLifetimeSeconds { get; set; }

    /// <summary>
    /// Id, no canal, da conta dona do aplicativo (MKT-000b1): só ela cria usuário de teste. Travado na primeira criação; "Trocar conta dona" (2FA) zera.
    /// </summary>
    public string? OwnerSellerId { get; set; }

    public DateTimeOffset CreatedAt { get; init; }

    public DateTimeOffset UpdatedAt { get; set; }

    public Guid? UpdatedByAdminId { get; set; }

    /// <summary>Versão da linha (<c>xmin</c>).</summary>
    public uint Version { get; set; }
}

/// <summary>Situação da entrada do índice de vendedores. Gravada como texto.</summary>
public enum MarketplaceSellerStatus
{
    Active,
    Inactive,
}

/// <summary>
/// Índice de vendedores (<c>catalog.marketplace_seller_index</c>, modelo §3): em qual empresa e conta uma conta de vendedor está ativa. <b>Sem nome, apelido,
/// e-mail nem documento</b>. Único parcial <c>(channel, seller_id) WHERE status = 'Active'</c>: uma conta de vendedor fica ativa em uma empresa por vez.
/// </summary>
public sealed class MarketplaceSellerIndexEntry : Entity
{
    public const string ActiveIndex = "ux_marketplace_seller_index_active";

    public required string Channel { get; init; }

    public required string SellerId { get; init; }

    public Guid TenantId { get; set; }

    /// <summary>O <c>channel_accounts.id</c> no banco do tenant (sem chave: outro banco).</summary>
    public Guid AccountId { get; set; }

    public MarketplaceSellerStatus Status { get; set; } = MarketplaceSellerStatus.Active;

    /// <summary>Prazo da liberação na saída da empresa (S-12, MKT-00b2); nulo aqui.</summary>
    public DateTimeOffset? ReleaseDueAt { get; set; }

    public DateTimeOffset CreatedAt { get; init; }

    public DateTimeOffset UpdatedAt { get; set; }
}
