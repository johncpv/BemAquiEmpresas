using BemAqui.BuildingBlocks.Integration;
using BemAqui.BuildingBlocks.Integration.Overview;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Fiscal.Domain;
using BemAqui.Platform.Contracts;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Fiscal.Application;

/// <summary>O que a Central precisa saber do fiscal: a integração com o Emissor, o A1 guardado (sem chamar o Emissor) e a liberação. Sem chave, titular nem URL.</summary>
public sealed record FiscalIntegrationFacts(
    bool Configured,
    bool Active,
    string? LastTestResult,
    FiscalEnvironment? Environment,
    DateTimeOffset? CertificateNotAfter,
    FiscalEnvironmentAllowance Allowance);

/// <summary>
/// Cartão "Emissor fiscal e certificado A1" da Central (ITG-02): integração salva e testada, o A1 (o valor guardado no envio, nunca o "atualizar" que chama o
/// Emissor), a liberação da emissão com valor fiscal (LIB-02) e o ligar da produção. Certificado "vencendo" em 30 dias (decisão 3 do PO).
/// </summary>
public sealed class FiscalIntegrationStatusSource(IFiscalDb db, ITenantContext tenant, ITenantProfile profile, IProductionReleaseSnapshots releases, TimeProvider clock)
    : IIntegrationStatusSource
{
    public const string Link = "/app/configuracoes/integracoes/emissor-fiscal";
    public const string CertificateLink = "/app/configuracoes/fiscal/certificado";

    public IReadOnlyList<string> Keys { get; } = [IntegrationCatalog.Fiscal];

    public async Task<IReadOnlyList<IntegrationStatus>> StatusAsync(IntegrationStatusRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Simulated)
        {
            return [Status(new FiscalIntegrationFacts(false, false, null, null, null, FiscalEnvironmentAllowance.None), null, clock.GetUtcNow(), simulated: true)];
        }

        var settings = await db.FiscalIntegrationSettings.AsNoTracking().FirstOrDefaultAsync(cancellationToken);
        var certificate = await db.FiscalSettings.AsNoTracking().Select(s => s.CertificateNotAfter).FirstOrDefaultAsync(cancellationToken);
        var tenantId = tenant.Tenant?.Id ?? throw new InvalidOperationException("Central de integrações fora do escopo de um tenant.");
        var allowance = await profile.FiscalEnvironmentAllowedAsync(tenantId, cancellationToken);
        var facts = new FiscalIntegrationFacts(settings?.ApiKeyCipher is not null, settings?.Active ?? false, settings?.LastTestResult, settings?.Environment, certificate, allowance);
        // A liberação só importa com a integração ativa (antes disso não há o que pedir).
        var release = facts.Active ? await releases.CurrentAsync(ProductionReleaseKinds.Fiscal, cancellationToken) : null;
        return [Status(facts, release, clock.GetUtcNow(), simulated: false)];
    }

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
        var steps = IntegrationCatalog.Steps(key, new Dictionary<string, bool?>
        {
            ["emitter_key"] = f.Configured,
            ["connection"] = f.Active,
            ["certificate"] = certificateOk,
            ["release"] = released,
        });
        IntegrationStatus Make(IntegrationTone tone, string label, string next, IntegrationAction? action, IntegrationStall? stall = null) =>
            new(key, tone, label, next, days is { } d ? "Certificado A1 " + IntegrationOverviewRules.ExpiryText(d) : null, action, steps, [], stall is null ? [] : [stall]);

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
                    new IntegrationStall("fiscal_release_refused", "Liberação da emissão fiscal recusada", why, Link));
            }

            case ProductionReleaseStateCodes.Suspended:
            {
                var why = "O BemAqui suspendeu a emissão com valor fiscal" + (release.Reason is { Length: > 0 } r ? ": " + r : ".");
                return Make(IntegrationTone.Critical, "Liberação suspensa", why, new IntegrationAction("Ver a liberação", Link),
                    new IntegrationStall("fiscal_release_suspended", "Emissão fiscal suspensa", why, Link));
            }

            case ProductionReleaseStateCodes.Pending:
                return Make(IntegrationTone.Info, "Liberação pedida", "Aguardando o BemAqui conferir o pedido de liberação da emissão com valor fiscal.", null);
        }

        if (!released)
        {
            return Make(IntegrationTone.Info, "Homologação", "As notas saem sem valor fiscal. Confira com a contadora e peça a liberação da emissão com valor fiscal.",
                new IntegrationAction("Pedir liberação", Link, OwnerOnly: true, RequestsRelease: true));
        }

        if (f.Environment != FiscalEnvironment.Production)
        {
            return Make(IntegrationTone.Info, "Liberada", "A emissão com valor fiscal foi liberada: ligue a emissão em produção.", new IntegrationAction("Ligar a emissão", Link));
        }

        return Make(IntegrationTone.Ok, "Emitindo com valor fiscal", "Notas saem em produção, com valor fiscal.", null);
    }
}
