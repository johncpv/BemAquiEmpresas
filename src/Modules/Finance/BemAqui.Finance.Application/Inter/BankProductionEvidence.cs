using System.Globalization;
using BemAqui.BuildingBlocks.Integration;
using BemAqui.BuildingBlocks.Time;
using BemAqui.Finance.Contracts;
using BemAqui.Finance.Domain;
using BemAqui.Identity.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace BemAqui.Finance.Application.Inter;

/// <summary>O que as pré-condições da cobrança real olham (LIB-01 CA 1), já lido: a integração, os escopos, o CNPJ da empresa e a conferência da cobrança.</summary>
public sealed record BankReleaseFacts(
    bool Active,
    BankEnvironment Environment,
    DateTimeOffset? LastTestAt,
    BankTestOutcome? LastTestOutcome,
    IReadOnlyList<string> MissingScopes,
    IReadOnlyList<string> PaymentScopes,
    DateTimeOffset? CertificateNotAfter,
    string? CertificateSubject,
    string? CompanyCnpj,
    IReadOnlyList<string> BillingToConfirm);

/// <summary>Pré-condições da cobrança real (LIB-01 CA 1; ADR 0063 §2), regra pura: cada uma com "sim" ou "não" e o que fazer.</summary>
public static class BankReleaseChecks
{
    public const int MinCertificateDays = 30;
    public static readonly TimeSpan TestWindow = TimeSpan.FromHours(24);

    public static IReadOnlyList<ProductionReleaseCheck> Evaluate(BankReleaseFacts facts, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(facts);
        var production = facts.Active && facts.Environment == BankEnvironment.Production;
        var testOk = facts.Active && facts.LastTestOutcome == BankTestOutcome.Ok && facts.LastTestAt is not null;
        var recent = testOk && now - facts.LastTestAt!.Value <= TestWindow;
        var days = facts.CertificateNotAfter is { } notAfter ? (int)Math.Floor((notAfter - now).TotalDays) : (int?)null;
        var company = new string((facts.CompanyCnpj ?? string.Empty).Where(char.IsAsciiDigit).ToArray());
        var inCertificate = InterCertificateValidator.CnpjsIn(facts.CertificateSubject);
        var (cnpjOk, cnpjDetail) = company.Length != 14
            ? (false, "Cadastre o CNPJ da empresa em Configurações → Empresa.")
            : inCertificate.Count == 0
                ? (facts.Active, facts.Active ? "O titular do certificado não traz CNPJ; o BemAqui confere o titular na evidência." : "Configure a integração primeiro.")
                : inCertificate.Contains(company, StringComparer.Ordinal)
                    ? (true, (string?)null)
                    : (false, "O certificado é de outro CNPJ. Troque as credenciais pelas da conta da empresa.");
        return
        [
            new("production", "Credencial salva em Produção", production, production ? null : "Salve a credencial de produção do Inter nesta conta."),
            new("last_test_ok", "\"Testar conexão\" aprovado", testOk, testOk ? null : "Clique em Testar conexão e resolva o que o teste apontar."),
            new(ProductionReleaseCheckCodes.TestRecent, "Teste feito nas últimas 24 horas", recent, recent ? null : "Teste a conexão de novo antes de pedir."),
            new("scopes", "Escopos de cobrança, extrato e webhook concedidos", facts.Active && facts.MissingScopes.Count == 0,
                facts.MissingScopes.Count == 0 ? null : "Libere no Inter: " + string.Join(", ", facts.MissingScopes.Select(InterScopes.Label)) + "."),
            new("no_payment_scopes", "Nenhum escopo de pagamento", facts.Active && facts.PaymentScopes.Count == 0,
                facts.PaymentScopes.Count == 0 ? null : InterScopes.PaymentScopesMessage),
            new("certificate_validity", $"Certificado com mais de {MinCertificateDays} dias de validade", days > MinCertificateDays,
                days is null ? "Envie o certificado do Inter." : days > MinCertificateDays ? null : "Gere o certificado novo no Inter e troque as credenciais."),
            new("certificate_cnpj", "CNPJ do certificado igual ao da empresa", cnpjOk, cnpjDetail),
            new("billing_reviewed", "Multa e juros conferidos em Configurações → Cobrança", facts.BillingToConfirm.Count == 0,
                facts.BillingToConfirm.Count == 0 ? null : "Confira com a contadora e marque como conferidos: " + string.Join(", ", facts.BillingToConfirm) + "."),
        ];
    }

    /// <summary>Impressão digital do pedido (ADR 0063 §3): integração, ambiente, fim do client id, configuração, troca e certificado. Sem segredo.</summary>
    public static string Fingerprint(BankIntegration integration)
    {
        ArgumentNullException.ThrowIfNull(integration);
        return ProductionReleaseEvidence.FingerprintOf(integration.Id.ToString(), integration.Status.ToString(), integration.Environment.ToString(), integration.ClientIdHint,
            integration.ConfiguredAt.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture),
            integration.RotatedAt?.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture), integration.CertificateThumbprint);
    }
}

/// <summary>
/// Evidência da cobrança real no banco do tenant (LIB-01, ADR 0063 §2 e §3): a conta do Inter, as pré-condições e os fatos para o super admin (ambiente, último
/// teste, escopos, validade, titular e impressão digital do certificado, fim do client id). Nunca decifra nada; não depende de quem está logado.
/// </summary>
public sealed class BankProductionEvidence(IFinanceDb db, ICompanyIdentity company, IOptions<InterOptions> options, TimeProvider clock) : IProductionReleaseEvidenceSource
{
    public string Kind => ProductionReleaseKinds.Bank;

    public async Task<ProductionReleaseEvidence?> CollectAsync(Guid? subjectId, CancellationToken cancellationToken = default)
    {
        if (subjectId is not { } accountId)
        {
            return null;
        }

        var account = await db.BankAccounts.AsNoTracking()
            .FirstOrDefaultAsync(a => a.Id == accountId && a.Kind == BankAccountKind.Bank && a.BankCode == BankIntegrationService.InterBankCode, cancellationToken);
        if (account is null)
        {
            return null;
        }

        var integration = await db.BankIntegrations.AsNoTracking().FirstOrDefaultAsync(i => i.BankAccountId == accountId, cancellationToken);
        if (integration is null || integration.IsSimulated)
        {
            return null;
        }

        var now = clock.GetUtcNow();
        var active = integration.IsActive;
        var granted = active ? InterScopes.Parse(integration.GrantedScopes) : [];
        var scopes = InterScopes.Evaluate(granted, options.Value);
        var reviewKeys = BillingSettingsService.Reviewable.Select(r => r.Key).ToArray();
        var confirmed = await db.FinanceParameters.AsNoTracking().Where(p => reviewKeys.Contains(p.Key) && p.ReviewState == ParameterReviewState.Confirmed)
            .Select(p => p.Key).ToListAsync(cancellationToken);
        var toConfirm = BillingSettingsService.Reviewable.Where(r => !confirmed.Contains(r.Key)).Select(r => r.Label).ToList();
        var cnpj = (await company.GetAsync(cancellationToken)).Document;
        var facts = new BankReleaseFacts(active, integration.Environment, integration.LastTestAt, integration.LastTestOutcome, active ? scopes.Missing : [], scopes.NotAllowed,
            integration.CertificateNotAfter, integration.CertificateSubject, cnpj, toConfirm);
        var checks = BankReleaseChecks.Evaluate(facts, now);
        return new ProductionReleaseEvidence(Kind, account.Id, account.Name, checks, Facts(account, integration, granted, now), BankReleaseChecks.Fingerprint(integration));
    }

    private static List<ProductionReleaseFact> Facts(BankAccount account, BankIntegration integration, IReadOnlyList<string> granted, DateTimeOffset now)
    {
        var culture = CultureInfo.GetCultureInfo("pt-BR");
        string When(DateTimeOffset at) => BusinessTime.ToBusiness(at).ToString("dd/MM/yyyy HH:mm", culture);
        var facts = new List<ProductionReleaseFact>
        {
            new("Conta", account.Name + (account.Agency is { Length: > 0 } ? " · ag. " + account.Agency : string.Empty) + (account.Account is { Length: > 0 } ? " · c/c " + account.Account : string.Empty)),
            new("Ambiente", integration.Environment == BankEnvironment.Production ? "Produção" : "Sandbox"),
            new("Último teste", integration.LastTestAt is { } at ? When(at) + " · " + (integration.LastTestOutcome == BankTestOutcome.Ok ? "funcionando" : "recusado") : "ainda não testada"),
            new("Escopos", granted.Count == 0 ? "—" : string.Join(", ", granted)),
            new("Client id", integration.ClientIdHint is { } hint ? "•••• " + hint : "—"),
            new("Configurada em", When(integration.ConfiguredAt) + (integration.RotatedAt is { } rotated ? " · trocada em " + When(rotated) : string.Empty)),
        };
        if (integration.CertificateNotAfter is { } notAfter)
        {
            facts.Add(new("Certificado válido até", InterCertificateValidator.Date(notAfter) + " (" + Math.Floor((notAfter - now).TotalDays).ToString(CultureInfo.InvariantCulture) + " dias)"));
        }

        facts.Add(new("Titular do certificado", integration.CertificateSubject ?? "—"));
        facts.Add(new("Impressão digital do certificado (SHA-256)", integration.CertificateThumbprint ?? "—"));
        return facts;
    }
}
