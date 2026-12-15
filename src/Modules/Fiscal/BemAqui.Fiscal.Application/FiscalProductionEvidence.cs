using System.Globalization;
using BemAqui.BuildingBlocks.Integration;
using BemAqui.BuildingBlocks.Time;
using BemAqui.Fiscal.Application.Settings;
using BemAqui.Fiscal.Domain;
using BemAqui.Identity.Contracts;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Fiscal.Application;

/// <summary>O que as pré-condições da emissão com valor fiscal olham (LIB-02 CA 1; ADR 0064 §2), já lido.</summary>
public sealed record FiscalReleaseFacts(
    bool Active,
    FiscalEnvironment? EmitterEnvironment,
    string? IssuerDocument,
    string? CompanyCnpj,
    DateTimeOffset? CertificateNotAfter,
    IReadOnlyList<string> PendingCritical,
    int ActiveRules,
    IReadOnlyList<string> PendingRules);

/// <summary>Pré-condições da emissão com valor fiscal (LIB-02 CA 1; ADR 0064 §2), regra pura.</summary>
public static class FiscalReleaseChecks
{
    public const int MinCertificateDays = 30;

    public static IReadOnlyList<ProductionReleaseCheck> Evaluate(FiscalReleaseFacts facts, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(facts);
        var company = Digits(facts.CompanyCnpj);
        var issuer = Digits(facts.IssuerDocument);
        var production = facts.Active && facts.EmitterEnvironment == FiscalEnvironment.Production;
        var sameCnpj = facts.Active && company.Length == 14 && issuer == company;
        var days = facts.CertificateNotAfter is { } notAfter ? (int)Math.Floor((notAfter - now).TotalDays) : (int?)null;
        var rules = facts.ActiveRules > 0 && facts.PendingRules.Count == 0;
        return
        [
            new("active", "Integração com o Emissor Fiscal ativa", facts.Active, facts.Active ? null : "Configure a integração e clique em Testar conexão."),
            new("emitter_production", "Emitente em produção no Emissor Fiscal", production,
                production ? null : "Cadastre o emitente em produção no Emissor Fiscal e teste a conexão de novo."),
            new("issuer_cnpj", "CNPJ do emitente igual ao da empresa", sameCnpj,
                sameCnpj ? null : company.Length != 14 ? "Cadastre o CNPJ da empresa em Configurações → Empresa." : "O emitente do Emissor é de outro CNPJ. Use a chave do emitente da empresa."),
            new("certificate_validity", $"Certificado A1 com mais de {MinCertificateDays} dias de validade", days > MinCertificateDays,
                days is null ? "Envie o certificado A1 em Configurações → Fiscal → Certificado digital." : days > MinCertificateDays ? null : "Renove o certificado A1 e envie o novo."),
            new("settings_confirmed", "Nenhum campo crítico \"A confirmar com a contadora\"", facts.PendingCritical.Count == 0,
                facts.PendingCritical.Count == 0 ? null : "Confira com a contadora e marque como conferidos: " + string.Join(", ", facts.PendingCritical) + "."),
            new("tax_rules", "Regras fiscais ativas e conferidas", rules,
                rules ? null : facts.ActiveRules == 0 ? "Ative pelo menos uma regra fiscal em Fiscal → Regras fiscais."
                    : "Confira com a contadora e marque como conferidas as regras: " + string.Join(", ", facts.PendingRules) + "."),
        ];
    }

    private static string Digits(string? value) => new((value ?? string.Empty).Where(char.IsAsciiDigit).ToArray());
}

/// <summary>
/// Evidência da emissão com valor fiscal no banco do tenant (LIB-02, ADR 0064 §2 e §3): a integração com o Emissor, o certificado A1, a conferência com a
/// contadora e as regras fiscais. Nunca decifra a chave. A impressão digital junta a integração (emitente, ambiente, chave salva em), o certificado, os valores críticos conferidos e as regras ativas.
/// </summary>
public sealed class FiscalProductionEvidence(IFiscalDb db, FiscalSettingsService settings, ICompanyFiscalProfile company, TimeProvider clock) : IProductionReleaseEvidenceSource
{
    public string Kind => ProductionReleaseKinds.Fiscal;

    public async Task<ProductionReleaseEvidence?> CollectAsync(Guid? subjectId, CancellationToken cancellationToken = default)
    {
        var integration = await db.FiscalIntegrationSettings.AsNoTracking().FirstOrDefaultAsync(cancellationToken);
        if (integration is null)
        {
            return null;
        }

        var now = clock.GetUtcNow();
        var current = await settings.CurrentAsync(cancellationToken);
        var confirmations = await db.SettingConfirmations.AsNoTracking().ToDictionaryAsync(c => c.SettingKey, StringComparer.Ordinal, cancellationToken);
        // Os mesmos campos críticos que o diálogo "Ligar a emissão com valor fiscal" cobra (NF-e).
        var pending = FiscalSettingKeys.CriticalFor(FiscalDocumentType.Nfe)
            .Where(k => !confirmations.TryGetValue(k.Key, out var c) || !string.Equals(c.ValueHash, k.HashOf(current), StringComparison.Ordinal))
            .Select(k => k.Label).ToList();
        var activeRules = await db.TaxRules.AsNoTracking().CountAsync(r => r.Status == TaxRuleStatus.Active, cancellationToken);
        var pendingRules = await db.TaxRules.AsNoTracking().Where(r => r.Status == TaxRuleStatus.Active && r.ConfirmedAt == null).OrderBy(r => r.Name).Select(r => r.Name)
            .ToListAsync(cancellationToken);
        var cnpj = (await company.GetFiscalProfileAsync(cancellationToken)).Document;
        var notAfter = current.CertificateNotAfter ?? integration.CertificateValidUntil;
        var facts = new FiscalReleaseFacts(integration.Active, integration.Environment, integration.IssuerDocument, cnpj, notAfter, pending, activeRules, pendingRules);
        var checks = FiscalReleaseChecks.Evaluate(facts, now);
        // Os valores críticos conferidos (valor atual e o que a contadora conferiu) e as regras ativas (id, conferência, alteração) entram na impressão
        // digital: mudou depois do pedido, o pedido cai, e o PDF guardado sempre corresponde ao que se aprova.
        var critical = string.Join(';', FiscalSettingKeys.CriticalFor(FiscalDocumentType.Nfe).OrderBy(k => k.Key, StringComparer.Ordinal)
            .Select(k => k.Key + '=' + k.HashOf(current) + '/' + (confirmations.TryGetValue(k.Key, out var c) ? c.ValueHash : string.Empty)));
        var ruleStamps = await db.TaxRules.AsNoTracking().Where(r => r.Status == TaxRuleStatus.Active).OrderBy(r => r.Id)
            .Select(r => new { r.Id, r.ConfirmedAt, r.UpdatedAt }).ToListAsync(cancellationToken);
        var rules = string.Join(';', ruleStamps.Select(r => r.Id.ToString() + '@' + (r.ConfirmedAt?.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture) ?? "-")
            + '/' + r.UpdatedAt.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture)));
        var fingerprint = ProductionReleaseEvidence.FingerprintOf(integration.Id.ToString(), integration.Active.ToString(), integration.Environment?.ToString(),
            integration.EmitterTenantId?.ToString(), integration.IssuerDocument, integration.ApiKeySetAt?.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture),
            current.CertificateThumbprint, ProductionReleaseEvidence.FingerprintOf(critical), ProductionReleaseEvidence.FingerprintOf(rules));
        return new ProductionReleaseEvidence(Kind, null, integration.IssuerName ?? "Emissor Fiscal", checks, Facts(integration, current, notAfter, now), fingerprint);
    }

    private static List<ProductionReleaseFact> Facts(FiscalIntegrationSettings integration, FiscalSettings current, DateTimeOffset? notAfter, DateTimeOffset now)
    {
        var culture = CultureInfo.GetCultureInfo("pt-BR");
        string When(DateTimeOffset at) => BusinessTime.ToBusiness(at).ToString("dd/MM/yyyy HH:mm", culture);
        var facts = new List<ProductionReleaseFact>
        {
            new("Emitente", (integration.IssuerName ?? "—") + (integration.IssuerDocument is { } doc ? " · " + doc : string.Empty)),
            new("Ambiente do emitente", integration.Environment switch { FiscalEnvironment.Production => "Produção", FiscalEnvironment.Homologation => "Homologação", _ => "—" }),
            new("Último teste", integration.LastTestAt is { } at ? When(at) + " · " + (integration.LastTestResult ?? "—") : "ainda não testada"),
            new("Escopos", integration.ScopeList.Count == 0 ? "—" : string.Join(", ", integration.ScopeList)),
            new("Regime", current.Regime.ToString()),
        };
        if (notAfter is { } end)
        {
            facts.Add(new("Certificado A1 válido até", BusinessTime.ToBusiness(end).ToString("dd/MM/yyyy", culture) + " (" + Math.Floor((end - now).TotalDays).ToString(CultureInfo.InvariantCulture) + " dias)"));
        }

        facts.Add(new("Titular do certificado", current.CertificateSubject ?? "—"));
        facts.Add(new("Impressão digital do certificado", current.CertificateThumbprint ?? "—"));
        return facts;
    }
}

/// <summary>O PDF "Baixar para a contadora" do momento do pedido (LIB-02 CA 3), o mesmo de Configurações → Fiscal.</summary>
public sealed class FiscalReleaseDocument(FiscalSettingsExport export) : IProductionReleaseDocumentSource
{
    public string Kind => ProductionReleaseKinds.Fiscal;

    public string FileName => "configuracao-fiscal-para-a-contadora.pdf";

    public Task<byte[]> RenderAsync(CancellationToken cancellationToken = default) => export.RenderAsync(cancellationToken);
}
