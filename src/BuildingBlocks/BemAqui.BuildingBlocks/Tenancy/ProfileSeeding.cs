using BemAqui.BuildingBlocks.Modules;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace BemAqui.BuildingBlocks.Tenancy;

/// <summary>
/// Pacote de dados iniciais de um módulo para um perfil ou segmento (PERF-04). O módulo dono registra a implementação com a chave de
/// <see cref="BusinessProfileSeeds"/>. Regras: idempotente pela <c>seed_key</c>; não recria o que o tenant excluiu; nunca altera um valor
/// que já existe (o tenant pode ter mudado); roda dentro do escopo do tenant.
/// </summary>
public interface IProfileSeedPackage
{
    string Key { get; }

    Task SeedAsync(IServiceProvider tenantScope, CancellationToken cancellationToken);
}

/// <summary>Pacote previsto para o tenant e a implementação registrada (nula quando o módulo dono não está na composição).</summary>
public sealed record ProfileSeedStep(string Key, IProfileSeedPackage? Package);

/// <summary>
/// Roda os pacotes dos perfis e segmentos ativos do tenant (PERF-04). É um <see cref="ITenantSeeder"/> com ordem alta: roda no
/// provisionamento depois dos seeders básicos (grupos, unidades, plano de contas) e a cada <c>migrate</c>, o que cobre o perfil
/// adicionado depois. A aba "Perfis" e o <c>tenant seed</c> do CLI também o chamam. Tenant só com <c>factory</c> não roda nada (CA 5).
/// </summary>
public sealed class ProfileSeedRunner(IEnumerable<IProfileSeedPackage> packages, ILogger<ProfileSeedRunner> logger) : ITenantSeeder
{
    public int Order => 900;

    /// <summary>Pacotes previstos para o tenant do escopo, na ordem em que rodam. Vazio sem tenant resolvido.</summary>
    public IReadOnlyList<ProfileSeedStep> Plan(IServiceProvider tenantScope)
    {
        ArgumentNullException.ThrowIfNull(tenantScope);
        var tenant = tenantScope.GetRequiredService<TenantContextHolder>().Resolved;
        if (tenant is null)
        {
            return [];
        }

        var byKey = packages.ToDictionary(p => p.Key, StringComparer.Ordinal);
        return BusinessProfileSeeds.PackagesFor(tenant.Profiles, tenant.Segments).Select(k => new ProfileSeedStep(k, byKey.GetValueOrDefault(k))).ToList();
    }

    public async Task SeedAsync(IServiceProvider tenantScope, CancellationToken cancellationToken)
    {
        foreach (var step in Plan(tenantScope))
        {
            if (step.Package is null)
            {
                // Módulo que não registrou o pacote (composição parcial). O CLI compõe todos os donos de pacote (CliSeedServicesTests).
                LogMissing(logger, step.Key, null);
                continue;
            }

            await step.Package.SeedAsync(tenantScope, cancellationToken);
        }
    }

    private static readonly Action<ILogger, string, Exception?> LogMissing =
        LoggerMessage.Define<string>(LogLevel.Debug, new EventId(1, "ProfileSeedPackageMissing"), "Pacote de dados iniciais {Package} ainda sem implementação.");
}
