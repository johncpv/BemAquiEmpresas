using System.Globalization;
using BemAqui.BuildingBlocks.Integration;
using BemAqui.BuildingBlocks.Integration.Overview;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Fiscal.Application.Settings;
using BemAqui.Fiscal.Domain;
using BemAqui.Platform.Contracts;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Fiscal.Application;

/// <summary>
/// O que a Central precisa saber do fiscal: a integração com o Emissor, o A1 guardado (sem chamar o Emissor) e a liberação. Sem chave, titular nem URL.
/// ITG-04: as anotações dos passos de fora (<see cref="Notes"/>), quantos campos de Configurações → Fiscal faltam conferir com a contadora (a mesma conta da
/// tela, "N de M campos conferidos"), se a NFS-e e o CNAE principal já foram conferidos, as regras fiscais ativas e as que faltam conferir, a emissão ligada
/// em produção (Configurações → Fiscal) e a primeira nota autorizada em produção.
/// Os dois ambientes (revisão de segurança da ITG-04): <see cref="IssuerEnvironment"/> é o do emitente no Emissor (o real na SEFAZ, gravado no teste da conexão);
/// <see cref="CompanyEnvironment"/> é o de Configurações → Fiscal, que marca a nota e dispara os efeitos financeiros e de estoque. Só há produção com os dois.
/// </summary>
public sealed record FiscalIntegrationFacts(
    bool Configured,
    bool Active,
    string? LastTestResult,
    FiscalEnvironment? IssuerEnvironment,
    DateTimeOffset? CertificateNotAfter,
    FiscalEnvironmentAllowance Allowance,
    IReadOnlyDictionary<string, DateOnly>? Notes = null,
    int PendingFields = 0,
    bool NfseConfirmed = true,
    bool CnaeConfirmed = true,
    int ActiveRules = 1,
    int PendingRules = 0,
    FiscalEnvironment CompanyEnvironment = FiscalEnvironment.Homologation,
    bool FirstInvoice = false,
    int PendingCriticalFields = 0)
{
    /// <summary>Emissão ligada em produção: o emitente no Emissor e Configurações → Fiscal em produção.</summary>
    public bool ProductionOn => IssuerEnvironment == FiscalEnvironment.Production && CompanyEnvironment == FiscalEnvironment.Production;

    /// <summary>O Emissor emite com valor fiscal, mas a empresa marca a nota como homologação: nota real sem financeiro nem estoque (crítico, para).</summary>
    public bool IssuerAheadOfCompany => IssuerEnvironment == FiscalEnvironment.Production && CompanyEnvironment == FiscalEnvironment.Homologation;

    /// <summary>A empresa ligou a produção, mas o emitente ainda está em homologação no Emissor: as notas saem sem valor fiscal (alerta).</summary>
    public bool CompanyAheadOfIssuer => CompanyEnvironment == FiscalEnvironment.Production && IssuerEnvironment == FiscalEnvironment.Homologation;
}

/// <summary>
/// Cartão "Emissor fiscal e certificado A1" da Central (ITG-02): integração salva e testada, o A1 (o valor guardado no envio, nunca o "atualizar" que chama o
/// Emissor), a liberação da emissão com valor fiscal (LIB-02) e o ligar da produção. Certificado "vencendo" em 30 dias (decisão 3 do PO).
/// Checklist guiado (ITG-04): os passos de fora vêm das anotações (ou do dado que os prova: o A1 enviado prova o A1 comprado; nenhum campo a conferir prova as
/// respostas da contadora); a chave do Emissor diz quem faz (o suporte do BemAqui) e a situação; o passo da contadora e o dos campos conferidos dizem quantos
/// campos faltam; a liberação vem da LIB-02.
/// </summary>
public sealed class FiscalIntegrationStatusSource(IFiscalDb db, ITenantContext tenant, ITenantProfile profile, IProductionReleaseSnapshots releases, TimeProvider clock)
    : IIntegrationStatusSource
{
    public const string Link = "/app/configuracoes/integracoes/emissor-fiscal";
    public const string CertificateLink = "/app/configuracoes/fiscal/certificado";
    public const string SettingsLink = FiscalSettingsService.ScreenLink;

    public IReadOnlyList<string> Keys => [IntegrationCatalog.Fiscal];

    public async Task<IReadOnlyList<IntegrationStatus>> StatusAsync(IntegrationStatusRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Simulated)
        {
            return [Status(new FiscalIntegrationFacts(false, false, null, null, null, FiscalEnvironmentAllowance.None), null, clock.GetUtcNow(), simulated: true)];
        }

        var settings = await db.FiscalIntegrationSettings.AsNoTracking().FirstOrDefaultAsync(cancellationToken);
        var fiscal = await db.FiscalSettings.AsNoTracking().FirstOrDefaultAsync(cancellationToken) ?? new FiscalSettings();
        var tenantId = tenant.Tenant?.Id ?? throw new InvalidOperationException("Central de integrações fora do escopo de um tenant.");
        var allowance = await profile.FiscalEnvironmentAllowedAsync(tenantId, cancellationToken);
        var notes = await db.FiscalOutsideSteps.AsNoTracking().Where(s => s.IntegrationKey == IntegrationCatalog.Fiscal)
            .ToDictionaryAsync(s => s.StepKey, s => s.DoneOn, StringComparer.Ordinal, cancellationToken);
        // A conferência da contadora (FIS-02a): o valor confirmado vale pelo hash; mudou o valor, volta a "A confirmar com a contadora".
        var confirmations = await db.SettingConfirmations.AsNoTracking().ToDictionaryAsync(c => c.SettingKey, c => c.ValueHash, StringComparer.Ordinal, cancellationToken);
        bool Confirmed(FiscalSettingKey key) => confirmations.TryGetValue(key.Key, out var hash) && string.Equals(hash, key.HashOf(fiscal), StringComparison.Ordinal);
        var pendingFields = FiscalSettingKeys.All.Count(k => !Confirmed(k));
        // Os críticos de NF-e: os mesmos que a LIB-02 e o diálogo "Ligar a emissão com valor fiscal" cobram (FiscalProductionEvidence).
        var pendingCritical = FiscalSettingKeys.CriticalFor(FiscalDocumentType.Nfe).Count(k => !Confirmed(k));
        var nfseConfirmed = FiscalSettingKeys.All.Where(k => k.Section == "nfse").All(Confirmed);
        var cnaeConfirmed = FiscalSettingKeys.Find("cnaeMain") is { } cnae && Confirmed(cnae);
        var activeRules = await db.TaxRules.AsNoTracking().CountAsync(r => r.Status == TaxRuleStatus.Active, cancellationToken);
        var pendingRules = await db.TaxRules.AsNoTracking().CountAsync(r => r.Status == TaxRuleStatus.Active && r.ConfirmedAt == null, cancellationToken);
        var firstInvoice = await db.OutgoingInvoices.AsNoTracking().AnyAsync(i => i.Environment == FiscalEnvironment.Production && i.AuthorizedAt != null, cancellationToken);
        var facts = new FiscalIntegrationFacts(settings?.ApiKeyCipher is not null, settings?.Active ?? false, settings?.LastTestResult, settings?.Environment,
            fiscal.CertificateNotAfter, allowance, notes, pendingFields, nfseConfirmed, cnaeConfirmed, activeRules, pendingRules,
            fiscal.Environment, firstInvoice, pendingCritical);
        // A liberação só importa com a integração ativa (antes disso não há o que pedir).
        var release = facts.Active ? await releases.CurrentAsync(ProductionReleaseKinds.Fiscal, cancellationToken) : null;
        return [Status(facts, release, clock.GetUtcNow(), simulated: false)];
    }

    /// <summary>"Falta 1 campo a conferir com a contadora" ou "Faltam N campos…" (ITG-04 CA 2).</summary>
    public static string PendingFieldsText(int count) =>
        count == 1 ? "Falta 1 campo a conferir com a contadora" : "Faltam " + count.ToString(CultureInfo.InvariantCulture) + " campos a conferir com a contadora";

    /// <summary>
    /// Os passos do checklist (ITG-04 CA 1 a 4), regra pura: os de fora anotados (ou provados pelo dado), os de dentro do dado, quantos faltam e a situação
    /// dita em texto onde ajuda (a chave do Emissor, os campos e as regras a conferir, o pedido de liberação da LIB-02).
    /// </summary>
    public static IReadOnlyList<IntegrationStepState> Checklist(FiscalIntegrationFacts f, ProductionReleaseSnapshot? release, bool certificateOk)
    {
        ArgumentNullException.ThrowIfNull(f);
        var notes = f.Notes ?? new Dictionary<string, DateOnly>();
        var released = f.Allowance == FiscalEnvironmentAllowance.Production;
        var done = new Dictionary<string, bool?>(StringComparer.Ordinal)
        {
            // De fora (decisão 1 do PO): anotado, ou provado pelo dado (o A1 enviado prova o A1 comprado; nada a conferir prova as respostas da contadora;
            // a NFS-e e o CNAE conferidos provam os dados da prefeitura e o CNAE).
            [IntegrationCatalog.FiscalCertificateBought] = notes.ContainsKey(IntegrationCatalog.FiscalCertificateBought) || f.CertificateNotAfter is not null,
            [IntegrationCatalog.FiscalAccountant] = notes.ContainsKey(IntegrationCatalog.FiscalAccountant) || f.PendingFields == 0,
            [IntegrationCatalog.FiscalCityHall] = notes.ContainsKey(IntegrationCatalog.FiscalCityHall) || f.NfseConfirmed,
            [IntegrationCatalog.FiscalCnae] = notes.ContainsKey(IntegrationCatalog.FiscalCnae) || f.CnaeConfirmed,
            ["emitter_key"] = f.Configured,
            ["connection"] = f.Active,
            ["settings_confirmed"] = f.PendingFields == 0,
            ["certificate"] = certificateOk,
            ["tax_rules"] = f.ActiveRules > 0 && f.PendingRules == 0,
            ["release"] = released,
            ["production_on"] = released && f.ProductionOn,
            ["first_invoice"] = f.FirstInvoice,
        };
        var pending = new Dictionary<string, int>(StringComparer.Ordinal);
        if (f.PendingFields > 0)
        {
            pending[IntegrationCatalog.FiscalAccountant] = f.PendingFields;
            pending["settings_confirmed"] = f.PendingFields;
        }

        if (f.PendingRules > 0)
        {
            pending["tax_rules"] = f.PendingRules;
        }

        var texts = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["emitter_key"] = f.Configured
                ? "Chave recebida do suporte do BemAqui e salva."
                : "Aguardando a chave do suporte do BemAqui: peça pelo canal do suporte.",
        };
        if (f.PendingFields > 0)
        {
            texts["settings_confirmed"] = PendingFieldsText(f.PendingFields) + " em Configurações → Fiscal.";
        }

        if (f.ActiveRules == 0)
        {
            texts["tax_rules"] = "Nenhuma regra fiscal ativa: ative pelo menos uma em Fiscal → Regras fiscais.";
        }
        else if (f.PendingRules > 0)
        {
            texts["tax_rules"] = (f.PendingRules == 1 ? "Falta conferir 1 regra ativa" : "Faltam conferir " + f.PendingRules.ToString(CultureInfo.InvariantCulture) + " regras ativas")
                + " em Fiscal → Regras fiscais.";
        }

        if (f.IssuerAheadOfCompany)
        {
            texts["production_on"] = IssuerAheadText;
        }
        else if (f.CompanyAheadOfIssuer)
        {
            texts["production_on"] = CompanyAheadText;
        }

        if (!released && ReleaseNote(release) is { } releaseNote)
        {
            texts["release"] = releaseNote;
        }

        var steps = IntegrationCatalog.Steps(IntegrationCatalog.Fiscal, done, notes, pending: pending, notes: texts);

        // Revisão de segurança da ITG-06 (M1): a nota do passo traz o motivo livre da recusa ou da suspensão; o PDF repassado usa o texto fixo.
        return !released && IntegrationFileText.ForRelease(release) is { } fileNote
            ? [.. steps.Select(s => s.Code == "release" ? s with { FileNote = fileNote } : s)]
            : steps;
    }

    /// <summary>Emitente em produção e Configurações → Fiscal em homologação (crítico, para).</summary>
    public const string IssuerAheadText = "O Emissor está em produção, mas Configurações → Fiscal está em homologação: as notas saem com valor fiscal e não geram financeiro.";

    /// <summary>Configurações → Fiscal em produção e o emitente em homologação no Emissor (alerta).</summary>
    public const string CompanyAheadText = "O emitente ainda está em homologação no Emissor: as notas não têm valor fiscal.";

    /// <summary>A situação do pedido de liberação (LIB-02, ITG-04 CA 4), dita no passo.</summary>
    private static string? ReleaseNote(ProductionReleaseSnapshot? release) => release?.State switch
    {
        ProductionReleaseStateCodes.Pending => "Pedido enviado: aguardando o BemAqui conferir.",
        ProductionReleaseStateCodes.Refused => "Pedido recusado pelo BemAqui" + (release.Reason is { Length: > 0 } r ? ": " + r : ".") + " Corrija e peça de novo.",
        ProductionReleaseStateCodes.Suspended => "Emissão suspensa pelo BemAqui" + (release.Reason is { Length: > 0 } s ? ": " + s : "."),
        _ => null,
    };

    public static IntegrationStatus Status(FiscalIntegrationFacts f, ProductionReleaseSnapshot? release, DateTimeOffset now, bool simulated)
    {
        ArgumentNullException.ThrowIfNull(f);
        var key = IntegrationCatalog.Fiscal;
        if (simulated)
        {
            var simulatedSteps = IntegrationCatalog.Steps(key, new Dictionary<string, bool?>());
            return new IntegrationStatus(key, IntegrationTone.Ok, "Simulado", "Emissor simulado da empresa de teste: a nota não tem valor fiscal.", null, null, simulatedSteps, [], []);
        }

        var days = f.CertificateNotAfter is { } notAfter ? (int)Math.Floor((notAfter - now).TotalDays) : (int?)null;
        var certificateOk = days is >= 0;
        var released = f.Allowance == FiscalEnvironmentAllowance.Production;
        var steps = Checklist(f, release, certificateOk);
        // Revisão de segurança da ITG-06 (M1): fileNext é o texto fixo do PDF quando next traz o motivo livre da recusa ou da suspensão.
        IntegrationStatus Make(IntegrationTone tone, string label, string next, IntegrationAction? action, IntegrationStall? stall = null, string? fileNext = null) =>
            new(key, tone, label, next, days is { } d ? "Certificado A1 " + IntegrationOverviewRules.ExpiryText(d) : null, action, steps, [], stall is null ? [] : [stall], fileNext);

        if (!f.Configured)
        {
            return Make(IntegrationTone.NotStarted, "Não configurada", "Peça ao suporte do BemAqui a chave do Emissor e traga o certificado A1 e as respostas da contadora.",
                new IntegrationAction("Configurar", Link));
        }

        if (!f.Active)
        {
            return f.LastTestResult is { } result && result != FiscalTestResults.Ok
                ? Make(IntegrationTone.Critical, "Recusada no teste", "O Emissor recusou o último teste. Confira a chave e teste de novo.", new IntegrationAction("Testar conexão", Link))
                : Make(IntegrationTone.Warning, "Aguardando o teste", "Teste a conexão com o Emissor Fiscal.", new IntegrationAction("Testar conexão", Link));
        }

        if (days is null)
        {
            return Make(IntegrationTone.Warning, "Falta o certificado A1", "Envie o certificado digital A1 da empresa: sem ele nenhuma nota é emitida.",
                new IntegrationAction("Enviar certificado", CertificateLink));
        }

        if (days < 0)
        {
            var why = "O certificado digital A1 venceu: nenhuma nota é emitida até enviar o novo.";
            return Make(IntegrationTone.Critical, "Certificado A1 vencido", why, new IntegrationAction("Enviar certificado", CertificateLink),
                new IntegrationStall("fiscal_certificate", "Certificado digital A1 vencido", why, CertificateLink));
        }

        // Revisão de segurança da ITG-04: nota real (Emissor em produção) marcada como homologação não gera financeiro nem estoque. Vem antes do A1 vencendo
        // e da liberação, porque as notas já estão saindo assim.
        if (f.IssuerAheadOfCompany)
        {
            return Make(IntegrationTone.Critical, "Ambientes divergentes", IssuerAheadText, new IntegrationAction("Abrir Configurações → Fiscal", SettingsLink),
                new IntegrationStall("fiscal_environment_mismatch", "Emissor em produção e Configurações → Fiscal em homologação", IssuerAheadText, SettingsLink));
        }

        if (days <= IntegrationCatalog.ExpiringDays)
        {
            var why = "O certificado digital A1 " + IntegrationOverviewRules.ExpiryText(days.Value) + ". Envie o novo antes de vencer.";
            return Make(IntegrationTone.Warning, "Certificado A1 " + IntegrationOverviewRules.ExpiryText(days.Value), why, new IntegrationAction("Enviar certificado", CertificateLink),
                new IntegrationStall("fiscal_certificate", "Certificado digital A1 vencendo", why, CertificateLink));
        }

        switch (release?.State)
        {
            case ProductionReleaseStateCodes.Refused:
            {
                var why = "O BemAqui recusou a liberação da emissão com valor fiscal" + (release.Reason is { Length: > 0 } r ? ": " + r : ".") + " Corrija e peça de novo.";
                return Make(IntegrationTone.Critical, "Liberação recusada", why, new IntegrationAction("Pedir de novo", Link, OwnerOnly: true, RequestsRelease: true),
                    new IntegrationStall("fiscal_release_refused", "Liberação da emissão fiscal recusada", why, Link), IntegrationFileText.Refused);
            }

            case ProductionReleaseStateCodes.Suspended:
            {
                var why = "O BemAqui suspendeu a emissão com valor fiscal" + (release.Reason is { Length: > 0 } r ? ": " + r : ".");
                return Make(IntegrationTone.Critical, "Liberação suspensa", why, new IntegrationAction("Ver a liberação", Link),
                    new IntegrationStall("fiscal_release_suspended", "Emissão fiscal suspensa", why, Link), IntegrationFileText.Suspended);
            }

            case ProductionReleaseStateCodes.Pending:
                return Make(IntegrationTone.Info, "Liberação pedida", "Aguardando o BemAqui conferir o pedido de liberação da emissão com valor fiscal.", null);
        }

        if (!released)
        {
            // ITG-04 (propositivo): antes de pedir a liberação, o que falta conferir com a contadora leva direto a Configurações → Fiscal.
            // A ação segue a LIB-02 (só os críticos de NF-e travam o pedido); o texto diz o total que falta.
            return f.PendingCriticalFields > 0
                ? Make(IntegrationTone.Info, "Homologação", PendingFieldsText(f.PendingFields) + ". Confira em Configurações → Fiscal e depois peça a liberação da emissão com valor fiscal.",
                    new IntegrationAction("Conferir campos", SettingsLink))
                : Make(IntegrationTone.Info, "Homologação", f.PendingFields > 0
                        ? PendingFieldsText(f.PendingFields) + " (nenhum crítico para a NF-e): já dá para pedir a liberação da emissão com valor fiscal."
                        : "As notas saem sem valor fiscal. Confira com a contadora e peça a liberação da emissão com valor fiscal.",
                    new IntegrationAction("Pedir liberação", Link, OwnerOnly: true, RequestsRelease: true));
        }

        if (f.CompanyAheadOfIssuer)
        {
            return Make(IntegrationTone.Warning, "Emitente em homologação", CompanyAheadText + " Quem faz: o suporte do BemAqui.", null);
        }

        // "Ligar a emissão com valor fiscal" é o diálogo de Configurações → Fiscal (LIB-02 CA 2): o ambiente da empresa (o do emitente já foi conferido acima).
        if (!f.ProductionOn)
        {
            return Make(IntegrationTone.Info, "Liberada", "A emissão com valor fiscal foi liberada: ligue a emissão em produção.", new IntegrationAction("Ligar a emissão", SettingsLink));
        }

        return f.FirstInvoice
            ? Make(IntegrationTone.Ok, "Emitindo com valor fiscal", "Notas saem em produção, com valor fiscal.", null)
            : Make(IntegrationTone.Ok, "Emitindo com valor fiscal", "Emissão ligada em produção: emita a primeira nota real e acompanhe a resposta da SEFAZ.", null);
    }
}
