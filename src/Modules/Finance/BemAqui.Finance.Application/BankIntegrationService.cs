using BemAqui.BuildingBlocks.Identity;
using BemAqui.BuildingBlocks.Notifications;
using BemAqui.BuildingBlocks.Security;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Finance.Application.Inter;
using BemAqui.Finance.Contracts;
using BemAqui.Finance.Domain;
using BemAqui.Identity.Contracts;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace BemAqui.Finance.Application;

/// <summary>
/// Configurações → Integrações → Banco Inter (BNK-01a): uma integração por conta com banco 077 (ADR 0032 §1). Salvar, trocar e
/// desligar pedem <c>settings.edit</c> e o 2FA de novo (no endpoint); a credencial é conferida no Inter antes de gravar (escopos de
/// pagamento recusam, CA 8) e a troca testa a nova antes de substituir a atual (CA 14). Os segredos só saem cifrados e nunca voltam.
/// </summary>
public sealed partial class BankIntegrationService(
    IFinanceDb db,
    ISecretProtector secrets,
    IInterApiClient inter,
    TenantContextHolder tenant,
    ICompanyIdentity company,
    IUserDirectory users,
    ICurrentUser currentUser,
    INotificationService notifications,
    IOptions<InterOptions> options,
    BemAqui.BuildingBlocks.Integration.Overview.IIntegrationOverviewCache overviewCache,
    TimeProvider clock)
{
    public const string InterBankCode = "077";
    public const string TestRateLimitPolicy = "bank-integration-test";
    public const string NotFoundMessage = "Conta do Inter não encontrada.";
    public const string ProductionNotAllowedMessage = "A cobrança real desta empresa ainda não foi liberada pelo BemAqui. Para pedir a liberação, fale com o suporte do BemAqui.";
    public const string ProductionConfirmMessage = "Boletos emitidos em produção são cobranças reais ao cliente.";
    public const string NotificationType = "finance.bank_integration";

    public static string Link(Guid bankAccountId) => "/app/configuracoes/integracoes/inter/" + bankAccountId;

    /// <summary>Contas do Inter (banco 077) com a situação da integração (lista da tela).</summary>
    public async Task<BankIntegrationList> ListAsync(CancellationToken cancellationToken = default)
    {
        var now = clock.GetUtcNow();
        var accounts = await db.BankAccounts.AsNoTracking()
            .Where(a => a.Kind == BankAccountKind.Bank && a.IsActive && a.BankCode == InterBankCode)
            .OrderBy(a => a.Name).ToListAsync(cancellationToken);
        var ids = accounts.Select(a => a.Id).ToList();
        var integrations = await db.BankIntegrations.AsNoTracking().Where(i => ids.Contains(i.BankAccountId)).ToDictionaryAsync(i => i.BankAccountId, cancellationToken);
        var rows = accounts.Select(a =>
        {
            var integration = integrations.GetValueOrDefault(a.Id);
            var active = integration is { IsActive: true };
            return new BankIntegrationRow(a.Id, a.Name, a.BankCode, a.Agency, a.Account, true, Situation(integration, now),
                active ? integration!.Environment.ToString() : null, active ? integration!.CertificateNotAfter : null);
        }).ToList();
        return new BankIntegrationList(rows, ProductionAllowed);
    }

    public async Task<Result<BankIntegrationDetail>> GetAsync(Guid bankAccountId, CancellationToken cancellationToken = default)
    {
        var account = await InterAccountAsync(bankAccountId, tracking: false, cancellationToken);
        if (account is null)
        {
            return await NotInterAsync(bankAccountId, cancellationToken);
        }

        var integration = await db.BankIntegrations.AsNoTracking().FirstOrDefaultAsync(i => i.BankAccountId == bankAccountId, cancellationToken);
        return await DetailAsync(account, integration, cancellationToken);
    }

    /// <summary>
    /// Ação com efeito no banco (emitir boleto, registrar webhook, importar extrato; BNK-01b, BNK-02, BNK-03a): integração ativa, produção
    /// só com a flag do catálogo (CA 12, 409 <c>bank_production_not_allowed</c>) e certificado no prazo (CA 15, 409 <c>bank_integration_expired</c>).
    /// "Testar conexão" não passa por aqui (leitura sem efeito, usada no D−1 da GOL-01b).
    /// </summary>
    public async Task<Result<BankIntegration>> EffectsAllowedAsync(Guid bankAccountId, CancellationToken cancellationToken = default)
    {
        // INT-12a CA 11 e INT-12b CA 1: sem tenant resolvido, nada chega ao banco (falha fechada). Na empresa de teste, só a integração Simulada passa
        // (o Inter continua barrado); em empresa real, a Simulada é tratada como desligada (BankEffectGuard).
        if (tenant.Resolved is not { } resolved)
        {
            return BemAqui.BuildingBlocks.Sandbox.SandboxErrors.LiveOnly(BemAqui.BuildingBlocks.Sandbox.SandboxErrors.BankMessage);
        }

        var integration = await db.BankIntegrations.AsNoTracking().FirstOrDefaultAsync(i => i.BankAccountId == bankAccountId, cancellationToken);
        if (integration is null)
        {
            return resolved.UsesSimulators
                ? BemAqui.BuildingBlocks.Sandbox.SandboxErrors.LiveOnly(BemAqui.BuildingBlocks.Sandbox.SandboxErrors.BankMessage)
                : await NotInterAsync(bankAccountId, cancellationToken);
        }

        return BankEffectGuard.Check(integration, ProductionAllowed, clock.GetUtcNow(), resolved.UsesSimulators) is { } refused ? refused : integration;
    }

    /// <summary>
    /// Caminho próprio da integração Simulada (INT-12b CA 1), sem exigir o banco 077: a conta do banco simulado da empresa de teste, ativa, com a
    /// integração. Null fora de empresa de teste (falha fechada) ou sem a conta.
    /// </summary>
    public async Task<(BankAccount Account, BankIntegration Integration)?> SimulatedAccountAsync(Guid bankAccountId, CancellationToken cancellationToken = default)
    {
        if (tenant.Resolved is not { UsesSimulators: true }) // DEMO-02: demonstração usa o banco simulado (D5)
        {
            return null;
        }

        var account = await db.BankAccounts.AsNoTracking()
            .FirstOrDefaultAsync(a => a.Id == bankAccountId && a.Kind == BankAccountKind.Bank && a.IsActive && a.Provider == BankProvider.Simulated, cancellationToken);
        if (account is null)
        {
            return null;
        }

        var integration = await db.BankIntegrations.AsNoTracking().FirstOrDefaultAsync(i => i.BankAccountId == account.Id, cancellationToken);
        return integration is { IsSimulated: true, IsActive: true } ? (account, integration) : null;
    }

    private bool ProductionAllowed => tenant.Resolved?.BankProductionAllowed == true;

    /// <summary>O tenant do escopo (para a guarda das rotinas do banco simulado).</summary>
    public TenantContextHolder Tenant => tenant;

    /// <summary>
    /// Banco barrado no ambiente de teste (INT-12a CA 11 e 12): 409 <c>live_only</c> em empresa de teste e sem tenant resolvido (falha fechada). Antes de ler
    /// conta, credencial ou certificado.
    /// </summary>
    private Error? SandboxRefusal(string message) =>
        BemAqui.BuildingBlocks.Sandbox.SandboxEffects.RefusesBarred(tenant.Resolved) ? BemAqui.BuildingBlocks.Sandbox.SandboxErrors.LiveOnly(message) : null;

    private Guid TenantId => tenant.Tenant?.Id ?? throw new InvalidOperationException("Integração bancária fora do escopo de um tenant.");

    private static string Situation(BankIntegration? integration, DateTimeOffset now)
    {
        if (integration is not { IsActive: true })
        {
            return BankIntegrationSituations.NotConnected;
        }

        if (integration.IsExpired(now))
        {
            return BankIntegrationSituations.Expired;
        }

        if (integration.CertificateNotAfter is { } notAfter && notAfter - now <= TimeSpan.FromDays(BankIntegrationSituations.ExpiringSoonDays))
        {
            return BankIntegrationSituations.ExpiringSoon;
        }

        return integration.Environment == BankEnvironment.Production ? BankIntegrationSituations.Production : BankIntegrationSituations.Sandbox;
    }

    /// <summary>
    /// Erro de "conta do Inter não encontrada"; para conta de gateway (BNK-04 CA 4), a recusa explica que ela não tem integração com o
    /// Banco Inter, de cobrança nem de pagamento.
    /// </summary>
    private async Task<Error> NotInterAsync(Guid bankAccountId, CancellationToken cancellationToken)
    {
        var gateway = await db.BankAccounts.AsNoTracking().AnyAsync(a => a.Id == bankAccountId && a.Kind == BankAccountKind.Gateway, cancellationToken);
        return gateway
            ? Error.Validation("gateway_account_no_integration", FinanceValidation.GatewayNoBankMessage, new Dictionary<string, string[]> { ["bankAccountId"] = [FinanceValidation.GatewayNoBankMessage] })
            : NotFound();
    }

    private Task<BankAccount?> InterAccountAsync(Guid bankAccountId, bool tracking, CancellationToken cancellationToken)
    {
        var accounts = tracking ? db.BankAccounts : db.BankAccounts.AsNoTracking();
        return accounts.FirstOrDefaultAsync(a => a.Id == bankAccountId && a.Kind == BankAccountKind.Bank && a.BankCode == InterBankCode, cancellationToken);
    }

    private async Task<BankIntegrationDetail> DetailAsync(BankAccount account, BankIntegration? integration, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var active = integration is { IsActive: true };
        var granted = active ? InterScopes.Parse(integration!.GrantedScopes) : [];
        var evaluation = InterScopes.Evaluate(granted, options.Value);
        BankCertificateView? certificate = active && integration!.CertificateNotAfter is { } notAfter
            ? new BankCertificateView(notAfter, integration.CertificateSubject ?? string.Empty, integration.CertificateThumbprint ?? string.Empty, integration.CertificateFormat?.ToString() ?? string.Empty,
                (int)Math.Floor((notAfter - now).TotalDays))
            : null;
        var test = active && integration!.LastTestAt is { } testedAt ? new BankTestView(testedAt, integration.LastTestOutcome?.ToString() ?? string.Empty, integration.LastTestMessage) : null;
        return new BankIntegrationDetail(
            account.Id,
            account.Name,
            account.Agency,
            account.Account,
            active,
            Situation(integration, now),
            active ? integration!.Environment.ToString() : nameof(BankEnvironment.Sandbox),
            active && integration!.ClientIdHint is { } hint ? "•••• " + hint : null,
            certificate,
            active ? integration!.AccountNumber : SuggestedAccountNumber(account),
            granted,
            active ? evaluation.Missing : [],
            options.Value.RequiredScopes,
            active ? integration!.ConfiguredAt : null,
            active && integration!.ConfiguredBy is { } by ? await users.DisplayNameAsync(by, cancellationToken) : null,
            active ? integration!.RotatedAt : null,
            active && integration!.RotatedBy is { } rotatedBy ? await users.DisplayNameAsync(rotatedBy, cancellationToken) : null,
            test,
            ProductionAllowed,
            integration?.Id,
            integration?.Version);
    }

    /// <summary>Conta corrente sugerida na primeira configuração: a conta cadastrada, só os dígitos (CA da tela, propositivo).</summary>
    private static string? SuggestedAccountNumber(BankAccount account) =>
        account.Account is { Length: > 0 } number ? new string(number.Where(char.IsAsciiDigit).ToArray()) : null;

    private static Error NotFound() => Error.NotFound(Error.Codes.NotFound, NotFoundMessage);

    /// <summary>Marcador da credencial da integração Simulada (INT-12b CA 1): não é segredo, só preenche o tipo.</summary>
    private const string SimulatedNoSecret = "simulated-no-secret";

    /// <summary>Abre a credencial gravada (decifrada só agora, para montar o handler, CA 5 e 9). Quem chama descarta.</summary>
    public InterCredentials Open(BankIntegration integration)
    {
        ArgumentNullException.ThrowIfNull(integration);

        // INT-12b CA 1: a Simulada não tem credencial e nada é decifrado; só existe em empresa de teste (falha fechada).
        if (integration.IsSimulated)
        {
            if (tenant.Resolved is not { UsesSimulators: true }) // DEMO-02: demonstração usa o banco simulado (D5)
            {
                throw new BemAqui.BuildingBlocks.Sandbox.SandboxRefusedException(BemAqui.BuildingBlocks.Sandbox.SandboxEffects.Bank);
            }

            // Marcador fixo (Secret não aceita vazio): não vem do banco nem é decifrado, e nenhum provedor simulado o lê.
            return new InterCredentials(TenantId, integration.Id, BankEnvironment.Simulated, string.Empty, new Secret(SimulatedNoSecret),
                () => throw new InvalidOperationException("O banco simulado não tem certificado."), string.Empty, null);
        }

        if (BemAqui.BuildingBlocks.Sandbox.SandboxEffects.RefusesBarred(tenant.Resolved))
        {
            throw new BemAqui.BuildingBlocks.Sandbox.SandboxRefusedException(BemAqui.BuildingBlocks.Sandbox.SandboxEffects.Bank);
        }

        var scope = SecretScope.ForTenant(TenantId);
        var clientId = secrets.Unprotect(scope, SecretKind.InterCredentials, integration.Id, integration.ClientIdCipher!).Reveal();
        var clientSecret = secrets.Unprotect(scope, SecretKind.InterCredentials, integration.Id, integration.ClientSecretCipher!);
        var format = integration.CertificateFormat ?? BankCertificateFormat.Pem;
        var stored = secrets.Unprotect(scope, SecretKind.InterCertificate, integration.Id, integration.CertificateCipher!);
        var key = integration.PrivateKeyCipher is { } k ? secrets.Unprotect(scope, SecretKind.InterCertificate, integration.Id, k) : null;
        var password = integration.CertificatePasswordCipher is { } p ? secrets.Unprotect(scope, SecretKind.InterCertificate, integration.Id, p) : null;
        return new InterCredentials(TenantId, integration.Id, integration.Environment, clientId, clientSecret,
            () => InterCertificateValidator.Load(format, stored.Reveal(), key?.Reveal(), password?.Reveal()), integration.CertificateThumbprint ?? string.Empty, integration.AccountNumber);
    }
}

/// <summary>Barreira das ações com efeito no banco (CA 12 e 15), usada pela BNK-01b, BNK-02 e BNK-03a.</summary>
public static class BankEffectGuard
{
    public const string ProductionNotAllowed = "bank_production_not_allowed";
    public const string Expired = "bank_integration_expired";
    public const string Inactive = "bank_integration_inactive";

    public static Error? Check(BankIntegration integration, bool productionAllowed, DateTimeOffset now) => Check(integration, productionAllowed, now, sandboxTenant: false);

    /// <summary>
    /// INT-12b CA 1: a integração Simulada é permitida se e só se a empresa é de teste (sem olhar <c>bank_production_allowed</c>); em empresa real é tratada
    /// como desligada. O Inter (Sandbox ou Produção) continua barrado em empresa de teste (INT-12a CA 11).
    /// </summary>
    public static Error? Check(BankIntegration integration, bool productionAllowed, DateTimeOffset now, bool sandboxTenant)
    {
        ArgumentNullException.ThrowIfNull(integration);
        if (integration.IsSimulated)
        {
            var simulatedOk = sandboxTenant && integration.IsActive && integration.Provider == BankProvider.Simulated && integration.Environment == BankEnvironment.Simulated;
            return simulatedOk ? null : Error.Conflict(Inactive, "A integração bancária está desligada nesta conta.");
        }

        if (sandboxTenant)
        {
            return BemAqui.BuildingBlocks.Sandbox.SandboxErrors.LiveOnly(BemAqui.BuildingBlocks.Sandbox.SandboxErrors.BankMessage);
        }

        if (!integration.IsActive)
        {
            return Error.Conflict(Inactive, "A integração com o Inter está desligada nesta conta. Configure em Configurações → Integrações → Banco Inter.");
        }

        if (integration.Environment == BankEnvironment.Production && !productionAllowed)
        {
            return Error.Conflict(ProductionNotAllowed, BankIntegrationService.ProductionNotAllowedMessage);
        }

        return integration.IsExpired(now)
            ? Error.Conflict(Expired, $"O certificado do Inter venceu em {InterCertificateValidator.Date(integration.CertificateNotAfter!.Value)}. Troque as credenciais para voltar a emitir.")
            : null;
    }
}
