using BemAqui.BuildingBlocks.Security;

namespace BemAqui.Host.Cli.Reencryption;

/// <summary>Banco onde a coluna cifrada mora.</summary>
internal enum SecretDatabase
{
    Catalog,
    Tenant,
}

/// <summary>Como o propósito do segredo é montado (ADR 0007): escopo e, quando houver, o id da linha depois do tipo.</summary>
internal enum SecretPurpose
{
    /// <summary><c>bemaqui → platform → {tipo} → v1</c>.</summary>
    Platform,

    /// <summary><c>bemaqui → tenant:{id do tenant} → {tipo} → v1</c>.</summary>
    Tenant,

    /// <summary>Linha de <c>catalog.tenants</c>: o id da linha é o próprio tenant.</summary>
    TenantRow,

    /// <summary><c>bemaqui → tenant:{id} → {tipo} → {id da linha} → v1</c> (Inter por integração de conta, ADR 0007 adendo).</summary>
    TenantItem,

    /// <summary><c>bemaqui → platform → {tipo} → {id da linha} → v1</c> (aplicativo do canal de venda, MKT-00b1).</summary>
    PlatformItem,
}

/// <summary>Uma coluna cifrada pelo Data Protection, com o tipo do segredo e o jeito de montar o propósito.</summary>
internal sealed record SecretColumn(SecretDatabase Database, string Schema, string Table, string Column, SecretKind Kind, SecretPurpose Purpose)
{
    public string Name => Schema + "." + Table + "." + Column;
}

/// <summary>
/// Todas as colunas cifradas com o key ring (GOL-01a CA 4, ADR 0034 §2), achadas no código: <c>SecretProtector.Protect</c> só é chamado para
/// estas. A convenção é o sufixo <c>_cipher</c> (mais a <c>catalog.tenants.connection_secret</c>, anterior a ela); o comando confere o schema
/// real e recusa rodar se aparecer coluna cifrada fora desta lista. <c>SmtpPassword</c> não tem coluna (o SMTP vem de arquivo de secret) e o
/// certificado A1 não é guardado no BemAqui (ADR 0007 adendo, fica no cofre do EmissorFiscal).
/// </summary>
internal static class SecretColumns
{
    public static readonly SecretColumn TenantConnection =
        new(SecretDatabase.Catalog, "catalog", "tenants", "connection_secret", SecretKind.TenantConnection, SecretPurpose.TenantRow);

    public static readonly IReadOnlyList<SecretColumn> All =
    [
        TenantConnection,
        new(SecretDatabase.Catalog, "catalog", "platform_admins", "totp_secret_cipher", SecretKind.TotpSecret, SecretPurpose.Platform),
        // INT-05: token de confirmação do registro no Conecta (vive até a confirmação).
        new(SecretDatabase.Catalog, "catalog", "conecta_registrations", "confirm_token_cipher", SecretKind.ConectaConfirmToken, SecretPurpose.Platform),
        // MKT-00b1: segredo do aplicativo do ERP em cada canal de venda (item = o aplicativo).
        new(SecretDatabase.Catalog, "catalog", "marketplace_apps", "credentials_cipher", SecretKind.MarketplaceAppCredentials, SecretPurpose.PlatformItem),
        // MKT-00b2: o segredo anterior durante a troca (mesmo tipo e item do atual).
        new(SecretDatabase.Catalog, "catalog", "marketplace_apps", "previous_credentials_cipher", SecretKind.MarketplaceAppCredentials, SecretPurpose.PlatformItem),
        new(SecretDatabase.Tenant, "identity", "users", "totp_secret_cipher", SecretKind.TotpSecret, SecretPurpose.Tenant),
        new(SecretDatabase.Tenant, "identity", "ai_settings", "api_key_cipher", SecretKind.AiApiKey, SecretPurpose.Tenant),
        new(SecretDatabase.Tenant, "fiscal", "integration_settings", "api_key_cipher", SecretKind.FiscalApiKey, SecretPurpose.Tenant),
        new(SecretDatabase.Tenant, "shared", "webhook_tokens", "secret_cipher", SecretKind.WebhookSecret, SecretPurpose.Tenant),
        new(SecretDatabase.Tenant, "shared", "webhook_tokens", "previous_secret_cipher", SecretKind.WebhookSecret, SecretPurpose.Tenant),
        new(SecretDatabase.Tenant, "finance", "bank_integrations", "client_id_cipher", SecretKind.InterCredentials, SecretPurpose.TenantItem),
        new(SecretDatabase.Tenant, "finance", "bank_integrations", "client_secret_cipher", SecretKind.InterCredentials, SecretPurpose.TenantItem),
        new(SecretDatabase.Tenant, "finance", "bank_integrations", "certificate_cipher", SecretKind.InterCertificate, SecretPurpose.TenantItem),
        new(SecretDatabase.Tenant, "finance", "bank_integrations", "private_key_cipher", SecretKind.InterCertificate, SecretPurpose.TenantItem),
        new(SecretDatabase.Tenant, "finance", "bank_integrations", "certificate_password_cipher", SecretKind.InterCertificate, SecretPurpose.TenantItem),
        // OFF-02 CA 17 (PP-26): CPF/CNPJ do consumidor da venda, por linha, e a chave do índice cego do tenant.
        new(SecretDatabase.Tenant, "sales", "sale_customer_documents", "document_cipher", SecretKind.CustomerDocument, SecretPurpose.TenantItem),
        new(SecretDatabase.Tenant, "sales", "blind_index_keys", "key_cipher", SecretKind.BlindIndexKey, SecretPurpose.Tenant),
        // INT-02 (ADR 0053): segredo de assinatura dos avisos de saída por inscrição, e o anterior durante as 24 h da troca.
        new(SecretDatabase.Tenant, "shared", "outbound_webhook_subscriptions", "secret_cipher", SecretKind.OutboundWebhookSecret, SecretPurpose.Tenant),
        new(SecretDatabase.Tenant, "shared", "outbound_webhook_subscriptions", "previous_secret_cipher", SecretKind.OutboundWebhookSecret, SecretPurpose.Tenant),
        // MKT-00b1: tokens da conta de canal (item = a conta, que é o id da linha) e o verificador do PKCE (item = o oauth_state).
        new(SecretDatabase.Tenant, "marketplaces", "channel_account_tokens", "access_cipher", SecretKind.MarketplaceToken, SecretPurpose.TenantItem),
        new(SecretDatabase.Tenant, "marketplaces", "channel_account_tokens", "refresh_cipher", SecretKind.MarketplaceRefreshToken, SecretPurpose.TenantItem),
        new(SecretDatabase.Tenant, "marketplaces", "oauth_states", "pkce_verifier_cipher", SecretKind.MarketplaceToken, SecretPurpose.TenantItem),
    ];

    public static IEnumerable<SecretColumn> In(SecretDatabase database) => All.Where(c => c.Database == database);

    /// <summary>Nome fixo do tipo no propósito (o mesmo do teste golden), para o relatório por tipo.</summary>
    public static string KindName(SecretKind kind) => SecretProtector.Purposes(SecretScope.Platform, kind)[2];

    /// <summary>Colunas cifradas do schema real que não estão na lista: o comando recusa rodar com qualquer uma.</summary>
    public static IReadOnlyList<string> Unknown(SecretDatabase database, IEnumerable<string> schemaColumns)
    {
        var known = In(database).Select(c => c.Name).ToHashSet(StringComparer.Ordinal);
        return schemaColumns.Where(c => !known.Contains(c)).Order(StringComparer.Ordinal).ToList();
    }
}
