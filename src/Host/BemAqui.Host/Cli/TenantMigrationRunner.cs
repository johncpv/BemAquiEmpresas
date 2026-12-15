using System.Diagnostics;
using BemAqui.BuildingBlocks.Sandbox;
using BemAqui.BuildingBlocks.Security;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Platform.Application.Provisioning;
using BemAqui.Platform.Domain;
using BemAqui.Platform.Infrastructure.Catalog;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Host.Cli;

/// <summary>Resultado por tenant; <paramref name="Sandbox"/>: empresa de teste (INT-12a CA 31: falha dela não falha a rodada).</summary>
public sealed record TenantMigrationReport(string Tenant, string? From, string? To, bool Success, TimeSpan Duration, string? Error, bool Sandbox = false);

/// <summary>
/// Migra todos os tenants (ativos e suspensos) do catálogo. Falha em um não impede os outros; o relatório
/// marca cada um e a versão aplicada fica no catálogo (FND-03a CA 9 e 10). Depois da migração, os seeders
/// idempotentes rodam de novo, para o banco acompanhar o catálogo de módulos do código (FND-06 CA 1). Na empresa de teste, em seguida, a atualização do pacote
/// de exemplo (<see cref="ISandboxSeedPackage.UpgradeAsync"/>, revisão B1 da INT-12b): a empresa de teste criada antes ganha o banco simulado e a série 999.
/// Empresa real nunca passa por ela.
/// </summary>
public sealed class TenantMigrationRunner(CatalogDbContext catalog, ITenantDatabaseMigrator migrator, ISecretProtector protector, ITenantResolver resolver, ITenantScopeFactory scopes, IEnumerable<ITenantSeeder> seeders, TimeProvider clock, IEnumerable<ISandboxSeedPackage> sandboxPackages)
{
    public async Task<IReadOnlyList<TenantMigrationReport>> MigrateAllAsync(CancellationToken cancellationToken)
    {
        var tenants = await catalog.Tenants
            .Where(t => t.Status != TenantLifecycle.Provisioning)
            .OrderBy(t => t.Kind != BemAqui.SharedKernel.TenantKind.Live) // INT-12a CA 31 e DEMO-02: empresas reais primeiro; as de teste e de demonstração depois
            .ThenBy(t => t.Key)
            .ToListAsync(cancellationToken);

        var reports = new List<TenantMigrationReport>();
        foreach (var tenant in tenants)
        {
            var started = Stopwatch.GetTimestamp();
            try
            {
                var connection = protector.Unprotect(SecretScope.ForTenant(tenant.Id), SecretKind.TenantConnection, tenant.ConnectionSecret).Reveal();
                var (from, to) = await migrator.MigrateAsync(connection, cancellationToken);
                tenant.SchemaVersion = to;
                tenant.MigratedAt = clock.GetUtcNow();
                await catalog.SaveChangesAsync(cancellationToken);
                resolver.Invalidate();
                await using (var scope = await scopes.CreateScopeAsync(new TenantInfo(tenant.Id, tenant.Key, TenantStatus.Active), cancellationToken))
                {
                    foreach (var seeder in seeders.OrderBy(s => s.Order))
                    {
                        await seeder.SeedAsync(scope.ServiceProvider, cancellationToken);
                    }

                    if (tenant.IsSandbox)
                    {
                        foreach (var package in sandboxPackages.OrderBy(p => p.Order))
                        {
                            await package.UpgradeAsync(scope.ServiceProvider, cancellationToken);
                        }
                    }
                }

                reports.Add(new TenantMigrationReport(tenant.Key, from, to, true, Stopwatch.GetElapsedTime(started), null, tenant.IsSandbox || tenant.IsDemo));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                reports.Add(new TenantMigrationReport(tenant.Key, tenant.SchemaVersion, null, false, Stopwatch.GetElapsedTime(started), ex.Message, tenant.IsSandbox || tenant.IsDemo));
            }
        }

        resolver.Invalidate();
        return reports;
    }
}
