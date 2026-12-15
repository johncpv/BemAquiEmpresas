using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.SharedKernel;

namespace BemAqui.BuildingBlocks.Sandbox;

/// <summary>Como uma saída para fora se comporta numa empresa de teste (INT-12a CA 10).</summary>
public enum SandboxEgressKind
{
    /// <summary>Recusa em empresa de teste e sem tenant resolvido (falha fechada).</summary>
    Barred,

    /// <summary>Permitida em empresa de teste com teto próprio.</summary>
    Limited,

    /// <summary>Permitida em empresa de teste (com as travas do próprio ponto de decisão).</summary>
    Allowed,

    /// <summary>De plataforma: não é por tenant e tem escopo próprio e explícito.</summary>
    Platform,

    /// <summary>Fora da API (CLI de migração): isenta, declarada.</summary>
    Exempt,
}

/// <summary>
/// Uma saída da lista: nome, tipo na empresa de teste, onde a decisão acontece e o porquê; e o mesmo para a demonstração (DEMO-02 CA 11, ADR 0063 §2): toda saída
/// declara os três tipos (na empresa real, sai). Saída nova sem a coluna da demonstração não compila.
/// </summary>
public sealed record SandboxEgress(string Name, SandboxEgressKind Kind, string DecisionPoint, string Reason, SandboxEgressKind DemoKind, string DemoDecisionPoint, string DemoReason)
{
    /// <summary>O tipo desta saída para o tipo de empresa: <see cref="Kind"/> na de teste, <see cref="DemoKind"/> na de demonstração.</summary>
    public SandboxEgressKind For(SharedKernel.TenantKind tenantKind) => tenantKind == SharedKernel.TenantKind.Demo ? DemoKind : Kind;
}

/// <summary>
/// Política das saídas para fora (INT-12a CA 10): toda saída está numa das listas, declaradas aqui; cada ponto de decisão listado aplica a recusa no próprio
/// código (as portas decidem antes de qualquer seletor). O teste de arquitetura confere que todo <c>AddHttpClient</c> e toda implementação das portas está
/// numa das listas; a saída que não é HTTP (SMTP, MySQL) fica listada à mão em <see cref="NonHttp"/>.
/// </summary>
public static class SandboxEffects
{
    public const string Bank = "banco-inter";
    public const string FiscalEmitter = "emissor-fiscal";
    public const string BusinessEmail = "email-negocio";
    public const string AccountEmail = "email-conta";
    public const string WhatsApp = "whatsapp";
    public const string Ai = "provedores-ia";
    public const string CompanyWebhooks = "webhooks-da-empresa";
    public const string PartnerWebhooks = "avisos-aplicativo-parceiro";
    public const string IncomingFiscal = "importacao-fiscal-entrada";
    public const string PublicData = "dados-publicos";
    public const string CentralBankIndexes = "indices-banco-central";
    public const string ConectaRegistration = "registro-conecta";
    public const string PlatformAlerts = "alertas-plataforma";
    public const string LegacyImport = "migracao-mariadb";
    public const string Antivirus = "antivirus-local";
    public const string SalesChannels = "canais-de-venda";
    public const string NoticeSources = "origens-dos-avisos";

    public static IReadOnlyList<SandboxEgress> All { get; } =
    [
        new(Bank, SandboxEgressKind.Barred, "BankIntegrationService (EffectsAllowedAsync e BankEffectGuard: só a integração Simulada passa, e só em empresa de teste; Save/Rotate/Test; Open sem decifrar para a Simulada), BankBillingProviderRouter e InterApiClient", "Cobrança real e credencial real não existem no ambiente de teste; lá o banco é simulado, sem rede (INT-12b CA 1 e 2).",
            SandboxEgressKind.Barred, "BankIntegrationService (só a integração Simulada passa, como na empresa de teste) e InterApiClient (recusa tenant que não é real)", "D5: banco simulado até o sandbox do Inter para o BemAqui ser liberado; credencial e host de produção recusados."),
        new(FiscalEmitter, SandboxEgressKind.Barred, "EmissorFiscalEmitterFactory/EmissorFiscalHttpEmitter e FiscalIntegrationService (chave, teste, certificado); FiscalEmitterAccess.CurrentAsync devolve o SimulatedFiscalEmitter (sem rede) em empresa de teste e recusa sem tenant", "Nota real não sai do ambiente de teste; lá a nota é simulada (INT-12b CA 6 e 7).",
            SandboxEgressKind.Barred, "FiscalEmitterAccess.CurrentAsync devolve o SimulatedFiscalEmitter; EmissorFiscalHttpEmitter recusa tenant que não é real; o CHECK do catálogo impede Production", "D4: nota sem valor fiscal; a homologação pelo emitente de teste do EmissorFiscal liga numa entrega seguinte, sem mudar o roteiro."),
        new(BusinessEmail, SandboxEgressKind.Barred, "SendEmailJob pela SandboxEmailGuard (IEmailSendGuard de todos os modelos)", "Cobrança, nota e pedido por e-mail não saem.",
            SandboxEgressKind.Barred, "SendEmailJob pela SandboxEmailGuard e o transporte (segunda barreira)", "Nada chega ao destinatário (ADR 0063 §2); a Caixa de demonstração mostra a mensagem numa entrega seguinte."),
        new(WhatsApp, SandboxEgressKind.Barred, "WhatsAppDispatcher.ChannelAsync e o módulo conecta (não liberável)", "Mensagem real não sai.",
            SandboxEgressKind.Barred, "WhatsAppDispatcher.ChannelAsync (RefusesBarred)", "D6: não chama o Conecta."),
        new(Ai, SandboxEgressKind.Barred, "HttpAiProvider (cada provedor)", "Desligada pela P9: custo e dado de terceiro.",
            SandboxEgressKind.Barred, "HttpAiProvider (cada provedor)", "D7 (IA com teto diário) liga numa entrega seguinte; até lá, barrada."),
        new(CompanyWebhooks, SandboxEgressKind.Barred, "OutboundSubscriptionService.UpdateAsync (cadastro pela empresa) e a entrega (primeira parte recusada)", "P15: webhooks configurados pela empresa ficam barrados.",
            SandboxEgressKind.Barred, "OutboundSubscriptionService.UpdateAsync e a entrega", "Webhooks da empresa barrados (ADR 0063 §2)."),
        new(IncomingFiscal, SandboxEgressKind.Barred, "IncomingInvoiceService (importar XML e ler PDF)", "Desligada pela P9.",
            SandboxEgressKind.Allowed, "IncomingInvoiceService (importar XML e ler PDF): SandboxEffects.Refuses", "ADR 0063 §2: o XML é enviado pela pessoa e nada sai."),
        new(SalesChannels, SandboxEgressKind.Barred, "ConnectorResolver.Resolve (empresa de teste não resolve conector de canal: não conecta conta nem chama o canal)",
            "MKT-01a: o canal de venda não tem ambiente de teste; a conta conectada é real, com anúncios, estoque e pedidos reais.",
            SandboxEgressKind.Barred, "ConnectorResolver.Resolve e IsChannelReleased (só empresa real resolve conector)", "Conta real de canal nunca; o usuário de teste do Mercado Livre liga numa entrega seguinte."),
        new(PublicData, SandboxEgressKind.Limited, "PublicDataHttp", "A cota do provedor é do IP do SaaS, compartilhada com as empresas reais: 10 por dia por empresa de teste.",
            SandboxEgressKind.Limited, "PublicDataHttp", "30 consultas por dia por tenant de demonstração (ADR 0063 §2)."),
        new(AccountEmail, SandboxEgressKind.Allowed, "SendEmailJob pela SandboxEmailGuard", "Convite e recuperação de senha, só para usuário da empresa, com as travas do CA 14.",
            SandboxEgressKind.Barred, "SendEmailJob pela SandboxEmailGuard", "Usuários de demonstração nascem com a senha definida, sem convite nem link (decisão do PO de 15/12/2026)."),
        new(PartnerWebhooks, SandboxEgressKind.Allowed, "OutboundWebhookDelivery", "Avisos ao aplicativo parceiro, com as guardas de hoje e o cabeçalho BemAqui-Environment.",
            SandboxEgressKind.Barred, "OutboundWebhookDelivery (só empresa real ou de teste)", "Não há aplicativo parceiro em demonstração (ADR 0063 §2)."),
        new(CentralBankIndexes, SandboxEgressKind.Platform, "BcbIndexProvider (job de plataforma, sem tenant)", "Índice público, não é por tenant.",
            SandboxEgressKind.Platform, "BcbIndexProvider", "Não é por tenant."),
        new(ConectaRegistration, SandboxEgressKind.Platform, "HttpConectaRegistrationClient (registro do ambiente, só no painel da plataforma)", "Não é por tenant.",
            SandboxEgressKind.Platform, "HttpConectaRegistrationClient", "Não é por tenant."),
        new(NoticeSources, SandboxEgressKind.Platform, "HttpNoticeSourceFetcher (\"Sincronizar\" das origens confiáveis, só no painel da plataforma; endereço fixo no conector)", "MKT-00c3: página pública do canal, não é por tenant.",
            SandboxEgressKind.Platform, "HttpNoticeSourceFetcher", "Não é por tenant."),
        new(PlatformAlerts, SandboxEgressKind.Platform, "CatalogAlertSink pelo IPlatformEmailTransport", "Alerta aos super admins, com transporte próprio; o transporte dos tenants continua exigindo tenant.",
            SandboxEgressKind.Platform, "CatalogAlertSink", "Não é por tenant."),
        new(LegacyImport, SandboxEgressKind.Exempt, "MariaDbSnapshotSource (CLI de migração)", "Roda só pela CLI, no servidor, fora da API.",
            SandboxEgressKind.Exempt, "MariaDbSnapshotSource (CLI de migração)", "Só pela CLI."),
        new(Antivirus, SandboxEgressKind.Exempt, "ClamAvScanner", "Antivírus da própria stack (rede interna do compose): o arquivo não sai do servidor.",
            SandboxEgressKind.Exempt, "ClamAvScanner", "O arquivo não sai do servidor."),
    ];

    /// <summary>
    /// Clientes HTTP registrados em <c>src/</c> (por nome ou pelo tipo do cliente tipado) e a saída de cada um. O teste de arquitetura falha se um
    /// <c>AddHttpClient</c> novo não estiver aqui.
    /// </summary>
    public static IReadOnlyDictionary<string, string> HttpClients { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["public-data"] = PublicData,
        ["outbound-webhooks"] = PartnerWebhooks,
        ["emissor-fiscal"] = FiscalEmitter,
        ["bcb-sgs"] = CentralBankIndexes,
        ["AnthropicProvider"] = Ai,
        ["GeminiProvider"] = Ai,
        ["OpenAiProvider"] = Ai,
        ["conecta-registration"] = ConectaRegistration,
        ["marketplaces-channels"] = SalesChannels,
        ["marketplace-notice-sources"] = NoticeSources,
    };

    /// <summary>Saídas que não são HTTP e que a varredura não acha: listadas à mão, com o motivo.</summary>
    public static IReadOnlyDictionary<string, string> NonHttp { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["SmtpEmailTransport"] = BusinessEmail + " / " + AccountEmail + ": SMTP dos tenants; exige tenant e, em empresa de teste, o e-mail liberado pela guarda.",
        ["SmtpPlatformEmailTransport"] = PlatformAlerts + ": SMTP dos alertas de plataforma.",
        ["MariaDbSnapshotSource"] = LegacyImport + ": MySqlConnector, só na CLI.",
        ["ClamAvScanner"] = Antivirus + ": TCP ao clamd interno da stack.",
        ["ClamAvHealthCheck"] = Antivirus + ": PING ao clamd interno da stack (health check, sem tenant).",
        ["OutboundUrlGuard"] = PartnerWebhooks + ": conexão do handler dos avisos (ConnectCallback que confere o IP); a entrega decide antes, pela empresa e pelo aplicativo.",
        ["SocketsInterHandlerFactory"] = Bank + ": handler mTLS do Inter (SocketsHttpHandler montado à mão); o InterApiClient recusa antes de montá-lo.",
        ["InterApiClient"] = Bank + ": invoker do handler mTLS (HttpMessageInvoker); recusa empresa de teste ou desconhecida antes de montar o handler.",
        ["SocketPdfInvoiceReader"] = IncomingFiscal + ": socket Unix ao worker local de leitura de PDF; o IncomingInvoiceService recusa antes.",
    };

    public static SandboxEgress Find(string name) => All.First(e => e.Name == name);

    /// <summary>Tenant do escopo, ou null quando não há tenant resolvido.</summary>
    public static ResolvedTenant? Of(ITenantContext? tenant) => (tenant as TenantContextHolder)?.Resolved;

    /// <summary>
    /// Empresa real resolvida: a única situação em que uma saída barrada pode sair (falha fechada: sem tenant, não sai). Demonstração não é real (DEMO-02): o tipo
    /// <c>Live</c> e a marca de teste desligada, os dois.
    /// </summary>
    public static bool IsLive(ResolvedTenant? tenant) => tenant is { IsSandbox: false, Kind: SharedKernel.TenantKind.Live };

    /// <summary>
    /// A saída <paramref name="egress"/> é barrada para este tenant? Empresa real nunca; sem tenant, sempre; nas outras, pela coluna do tipo (teste ou
    /// demonstração). Use nos pontos em que a demonstração difere da empresa de teste (ex.: importação de XML).
    /// </summary>
    public static bool Refuses(string egress, ResolvedTenant? tenant)
    {
        if (IsLive(tenant))
        {
            return false;
        }

        if (tenant is null)
        {
            return true;
        }

        return Find(egress).For(tenant.IsSandbox ? SharedKernel.TenantKind.Sandbox : tenant.Kind) == SandboxEgressKind.Barred;
    }

    public static bool Refuses(string egress, ITenantContext? tenant) => Refuses(egress, Of(tenant));

    /// <summary>Saída barrada recusa aqui? Empresa de teste ou sem tenant resolvido.</summary>
    public static bool RefusesBarred(ResolvedTenant? tenant) => !IsLive(tenant);

    public static bool RefusesBarred(ITenantContext? tenant) => RefusesBarred(Of(tenant));
}

/// <summary>Erros do ambiente de teste (INT-12a, contrato da API): códigos estáveis e mensagens em português.</summary>
public static class SandboxErrors
{
    public const string LiveOnlyCode = "live_only";
    public const string SandboxOnlyCode = "sandbox_only";
    public const string DisabledCode = "sandbox_disabled";
    public const string LimitReachedCode = "sandbox_limit_reached";
    public const string AppLimitCode = "sandbox_app_limit";
    public const string InviteNeedsApprovalCode = "sandbox_invite_needs_approval";
    public const string TestDocumentRequiredCode = "sandbox_test_document_required";
    public const string QuotaExceededCode = "sandbox_quota_exceeded";

    public const string BankMessage = "No ambiente de teste, a cobrança é só pelo banco simulado.";
    public const string RealCredentialMessage = "Credencial real não é aceita no ambiente de teste.";
    public const string FiscalMessage = "Nota fiscal não é emitida no ambiente de teste.";
    public const string UnavailableMessage = "Indisponível no ambiente de teste.";
    public const string EmailSkippedReason = "Ambiente de teste: e-mail não enviado.";
    public const string TestDocumentMessage = "No ambiente de teste, use um CPF da lista de documentos de teste.";

    public static Error LiveOnly(string message) => Error.Conflict(LiveOnlyCode, message);

    public static Error Disabled { get; } = Error.Conflict(DisabledCode, "O ambiente de teste não está ligado neste servidor.");

    public static Error LimitReached(string message) => Error.Conflict(LimitReachedCode, message);

    /// <summary>Total de arquivos da empresa de teste passou do teto (I3): 409.</summary>
    public static Error StorageQuotaExceeded(int maxMb) => Error.Conflict(QuotaExceededCode,
        "A empresa de teste chegou ao limite de " + maxMb + " MB de arquivos. Apague anexos antigos ou peça ao BemAqui para aumentar o limite.");

    /// <summary>Mensagem do teto diário de escritas na API de integração (I3): 429.</summary>
    public static string IntegrationWritesMessage(int perDay) =>
        "A empresa de teste chegou ao limite de " + perDay + " escritas por dia na API de integração. Tente de novo amanhã (o dia vira à meia-noite UTC).";

    public static Error AppLimit { get; } = Error.Conflict(AppLimitCode, "Esta empresa de teste já é usada por outro aplicativo. Crie outra empresa de teste.");

    public static Error InviteNeedsApproval { get; } = Error.Conflict(InviteNeedsApprovalCode,
        "No ambiente de teste, só dá para convidar o Proprietário, endereços do domínio do contato técnico do aplicativo ou endereços aprovados pelo BemAqui. Peça ao BemAqui para aprovar este endereço.");

    public static Error TestDocumentRequired { get; } = Error.Validation(TestDocumentRequiredCode, TestDocumentMessage,
        new Dictionary<string, string[]> { ["document"] = [TestDocumentMessage] });
}

/// <summary>Recusa de uma saída barrada lançada por uma segunda barreira (adaptador), quando a primeira não pegou.</summary>
public sealed class SandboxRefusedException(string egress)
    : InvalidOperationException("Ambiente de teste (ou sem empresa resolvida): a saída " + egress + " é barrada.")
{
    public string Egress { get; } = egress;
}

/// <summary>Segunda barreira das rotas e serviços que só existem na empresa de teste (CA 27): a primeira linha do serviço.</summary>
public static class SandboxGuard
{
    /// <summary>Lança se o escopo não for de uma empresa de teste resolvida (falha fechada).</summary>
    public static void Require(ITenantContext? tenant)
    {
        if (SandboxEffects.Of(tenant) is not { IsSandbox: true })
        {
            throw new InvalidOperationException("Recurso do ambiente de teste fora de uma empresa de teste.");
        }
    }
}
