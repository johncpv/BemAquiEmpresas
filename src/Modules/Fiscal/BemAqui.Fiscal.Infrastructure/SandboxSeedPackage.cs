using BemAqui.BuildingBlocks.Sandbox;
using BemAqui.Fiscal.Application;
using BemAqui.Fiscal.Application.Emitter;
using BemAqui.Fiscal.Application.Settings;
using BemAqui.Fiscal.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Fiscal.Infrastructure;

/// <summary>
/// Pacote de exemplo da empresa de teste no Fiscal (INT-12b CA 7; INT-12a CA 8 e 9): a configuração fiscal com a série 999 do emissor simulado, ambiente de
/// homologação e os códigos de serviço da NFS-e de exemplo. Não grava integração com o Emissor: sem chave (<c>ApiKeyCipher</c> nulo), sem endereço e sem
/// certificado; a empresa de teste emite pelo <see cref="SimulatedFiscalEmitter"/>, que usa o CNPJ fictício do pacote. Sem dado pessoal.
/// </summary>
public sealed class FiscalSandboxSeedPackage : ISandboxSeedPackage
{
    public const string MunicipalCode = "07.02.01";
    public const string Ctn = "070201";
    public const string Nbs = "114032100";

    public int Order => 50;

    public async Task<string> SeedAsync(IServiceProvider services, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(services);
        var db = services.GetRequiredService<IFiscalDb>();
        var now = services.GetRequiredService<TimeProvider>().GetUtcNow();
        var settings = await db.FiscalSettings.FirstOrDefaultAsync(cancellationToken);
        if (settings is null)
        {
            settings = FiscalSettingsService.NewDefaults(now);
            db.FiscalSettings.Add(settings);
        }

        settings.NfeSeries = SimulatedFiscalRules.Series;
        settings.Environment = FiscalEnvironment.Homologation;
        settings.NfseMunicipalCode ??= MunicipalCode;
        settings.NfseCtn ??= Ctn;
        settings.NfseNbs ??= Nbs;
        settings.UpdatedAt = now;
        await db.SaveChangesAsync(cancellationToken);
        return "configuração fiscal de exemplo (série " + SimulatedFiscalRules.Series + ", homologação)";
    }
}
