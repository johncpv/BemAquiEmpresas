namespace BemAqui.BuildingBlocks.Observability;

/// <summary>Tipos de alerta operacional (FND-12 CA 6 a 8).</summary>
public static class AlertKinds
{
    public const string JobFailed = "job_failed";
    public const string OutboxDeadLetter = "outbox_dead_letter";
    public const string EmailFailed = "email_failed";
    public const string MigrationFailed = "migration_failed";
    public const string IntegrationDown = "integration_down";
    public const string BackupFailed = "backup_failed";

    /// <summary>Abuso de autenticação: entrada por PIN bloqueada num aparelho da fábrica por excesso de erros (PRD-03b CA 14).</summary>
    public const string AuthAbuse = "auth_abuse";

    /// <summary>Integração bancária parada: certificado do Inter vencido (BNK-01a CA 15).</summary>
    public const string BankIntegration = "bank_integration";

    /// <summary>Aplicativo conectado reapresentou um token de renovação já substituído: a conexão foi revogada (INT-01 CA 13).</summary>
    public const string IntegrationTokenReuse = "integration_token_reuse";

    /// <summary>20 falhas de autenticação de cliente OAuth em 5 min no tenant (INT-01 CA 19).</summary>
    public const string IntegrationAuthFailures = "integration_auth_failures";

    /// <summary>Aviso de saída parado (DeadLettered) depois de 8 tentativas: o aplicativo conectado não está recebendo (INT-02 CA 19).</summary>
    public const string OutboundWebhooks = "outbound_webhooks";

    /// <summary>WhatsApp do ERP pelo Conecta (ATD-06a CA 2, 5 e 7): Conecta desconectado ou sem o escopo, falha depois das tentativas ou teto do dia.</summary>
    public const string WhatsApp = "whatsapp";

    /// <summary>
    /// Cadastro de aplicativo parceiro corrigido na carga do catálogo (INT-06a-2 CA 2 e 4): <c>client_id</c> reservado ignorado, escopo ou tipo de aviso
    /// proibido removido, <c>StartUrl</c> fora de <c>https</c>.
    /// </summary>
    public const string PartnerAppDefinition = "partner_app_definition";

    /// <summary>Canais de venda (MKT-00b1, achado I-3): o canal recusou a credencial do aplicativo do ERP ou o segredo do aplicativo não decifra. Um alerta por canal.</summary>
    public const string MarketplaceApp = "marketplace_app";

    /// <summary>Canais de venda (MKT-00b2 CA 11): disjuntor de contas do canal aberto (muitas contas diferentes com erro na janela). Um alerta por canal, com a contagem e as contas.</summary>
    public const string MarketplaceBreaker = "marketplace_breaker";

    /// <summary>Ambiente de teste (INT-12a CA 3 e 31): empresa de teste com o sandbox desligado, ou migração de empresa de teste que falhou.</summary>
    public const string Sandbox = "sandbox";

    /// <summary>Ambientes de demonstração (DEMO-02 CA 3, DEMO-03): tenant de demonstração com a demonstração desligada, ou falha no modelo ou na volta diária.</summary>
    public const string Demo = "demo";

    /// <summary>Pedido novo de liberação da cobrança real ou da emissão fiscal (LIB-01, ADR 0064 §6), com o link da fila da plataforma.</summary>
    public const string ProductionRelease = "production_release";

    /// <summary>Tipos que podem vir de fora da API, pela CLI <c>alert raise</c> (FND-10).</summary>
    public static readonly string[] External = [BackupFailed];
}

public sealed record Alert(string Kind, string? Tenant, string Summary, string? Details = null, string? Link = null);

/// <summary>
/// Alerta aos super admins (e-mail no MVP), com no máximo um alerta por tipo e tenant a cada 30 min.
/// Nunca lança: falhar ao alertar não pode derrubar o que estava falhando.
/// </summary>
public interface IAlertSink
{
    Task RaiseAsync(Alert alert, CancellationToken cancellationToken = default);
}

/// <summary>Sem destino configurado: alerta só no log (a implementação real vive no módulo Platform).</summary>
public sealed class LogOnlyAlertSink(Microsoft.Extensions.Logging.ILogger<LogOnlyAlertSink> logger) : IAlertSink
{
    public Task RaiseAsync(Alert alert, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(alert);
        AlertLog.Raised(logger, alert.Kind, alert.Tenant, alert.Summary);
        return Task.CompletedTask;
    }
}

public static partial class AlertLog
{
    [Microsoft.Extensions.Logging.LoggerMessage(Level = Microsoft.Extensions.Logging.LogLevel.Error, Message = "ALERTA {Kind} (tenant {Tenant}): {Summary}")]
    public static partial void Raised(Microsoft.Extensions.Logging.ILogger logger, string kind, string? tenant, string summary);
}
