namespace BemAqui.BuildingBlocks.Security;

/// <summary>
/// Tipo do segredo: entra no propósito do Data Protection, então um ciphertext de um tipo
/// não decifra como outro. Novos tipos (Inter, certificado fiscal) entram na Fase 5 sem mudar o mecanismo.
/// O propósito usa um nome fixo por tipo (<see cref="SecretProtector.Purposes"/>), não o nome do enum.
/// </summary>
public enum SecretKind
{
    TenantConnection,
    SmtpPassword,
    TotpSecret,
    AiApiKey,

    /// <summary>Segredo de assinatura de webhook por provedor e tenant (FND-16, ADR 0007 adendo de 21/10/2026).</summary>
    WebhookSecret,

    /// <summary>Client id e client secret do Banco Inter, por integração de conta (BNK-01a, ADR 0007 adendo de 21/10/2026).</summary>
    InterCredentials,

    /// <summary>Certificado, chave privada e senha do <c>.pfx</c> do mTLS do Inter, por integração de conta (BNK-01a).</summary>
    InterCertificate,
    /// <summary>Chave de API do EmissorFiscal por tenant, sem o escopo <c>admin</c> (FIS-01, ADR 0027 §2, ADR 0007 adendo de 21/10/2026).</summary>
    FiscalApiKey,

    /// <summary>CPF ou CNPJ do consumidor ligado à venda do PDV (OFF-02 CA 17, PP-26), por linha (o id da linha entra no propósito).</summary>
    CustomerDocument,

    /// <summary>Chave do índice cego do documento do consumidor (OFF-02 CA 17): HMAC por tenant, guardada cifrada.</summary>
    BlindIndexKey,

    /// <summary>Segredo de assinatura dos avisos de saída por inscrição (INT-02, ADR 0007 adendo de 26/11/2026, ADR 0053).</summary>
    OutboundWebhookSecret,

    /// <summary>Token de confirmação do registro do ambiente no Conecta (INT-05 CA 20), só até a confirmação, no escopo da plataforma.</summary>
    ConectaConfirmToken,

    /// <summary>
    /// Token de acesso e de renovação da conta de um canal de venda e o verificador do PKCE da autorização (MKT-00b1, ADR 0060 §3, adendo à ADR 0007):
    /// escopo do tenant, item = a conta (ou o <c>oauth_state</c>). Só o serviço de tokens do módulo Canais de venda cifra e decifra.
    /// </summary>
    MarketplaceToken,

    /// <summary>Segredo do aplicativo do ERP num canal de venda (MKT-00b1): escopo da plataforma, item = o aplicativo (tabela de aplicativos de canal do catálogo).</summary>
    MarketplaceAppCredentials,

    /// <summary>
    /// Token de renovação da conta de um canal de venda (MKT-00b1, achado M-3): propósito próprio, distinto do <see cref="MarketplaceToken"/> (acesso), para que um
    /// cifrado não possa ser trocado pelo outro na mesma conta. Escopo do tenant, item = a conta.
    /// </summary>
    MarketplaceRefreshToken,
}
