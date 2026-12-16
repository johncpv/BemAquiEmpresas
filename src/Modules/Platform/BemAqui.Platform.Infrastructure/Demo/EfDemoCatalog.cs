using BemAqui.BuildingBlocks.Security;
using BemAqui.Platform.Application.Demo;
using BemAqui.Platform.Domain;
using BemAqui.Platform.Infrastructure.Catalog;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace BemAqui.Platform.Infrastructure.Demo;

/// <summary>Catálogo do motor de demonstração: o filtro <c>Kind == Demo</c> fica aqui, para nenhum comando do motor alcançar empresa real ou de teste.</summary>
public sealed class EfDemoCatalog(CatalogDbContext db, ISecretProtector protector) : IDemoCatalog
{
    public Task<Tenant?> FindDemoAsync(string key, CancellationToken cancellationToken) =>
        DemoTenants.IsReservedKey(key)
            ? db.Tenants.FirstOrDefaultAsync(t => t.Key == key && t.Kind == TenantKind.Demo, cancellationToken)
            : Task.FromResult<Tenant?>(null);

    public Task<Tenant?> FindDemoAsync(Guid tenantId, CancellationToken cancellationToken) =>
        db.Tenants.FirstOrDefaultAsync(t => t.Id == tenantId && t.Kind == TenantKind.Demo, cancellationToken);

    public async Task<IReadOnlyList<Tenant>> DemoTenantsAsync(CancellationToken cancellationToken) =>
        await db.Tenants.AsNoTracking().Where(t => t.Kind == TenantKind.Demo).OrderBy(t => t.DemoBranch).ThenBy(t => t.DemoRole).ToListAsync(cancellationToken);

    public DemoDatabase DatabaseOf(Tenant tenant)
    {
        ArgumentNullException.ThrowIfNull(tenant);
        if (!tenant.IsDemo)
        {
            throw new InvalidOperationException("Só tenant de demonstração.");
        }

        var connection = protector.Unprotect(SecretScope.ForTenant(tenant.Id), SecretKind.TenantConnection, tenant.ConnectionSecret).Reveal();
        var builder = new NpgsqlConnectionStringBuilder(connection);
        return new DemoDatabase(builder.Database ?? tenant.DbName, builder.Username ?? throw new InvalidOperationException("Connection string sem usuário."));
    }

    public Task<DemoModel?> ModelAsync(Guid tenantId, CancellationToken cancellationToken) =>
        db.DemoModels.FirstOrDefaultAsync(m => m.TenantId == tenantId, cancellationToken);

    public void Add(DemoModel model) => db.DemoModels.Add(model);

    public void RemoveModel(Tenant model)
    {
        ArgumentNullException.ThrowIfNull(model);
        if (model is not { Kind: TenantKind.Demo, DemoRole: DemoRole.Model })
        {
            throw new InvalidOperationException("Só o tenant-modelo de demonstração sai do catálogo.");
        }

        db.Tenants.Remove(model);
    }

    public void Add(DemoRun run) => db.DemoRuns.Add(run);

    public async Task<IReadOnlyList<DemoRun>> RecentRunsAsync(int take, CancellationToken cancellationToken) =>
        await db.DemoRuns.AsNoTracking().OrderByDescending(r => r.StartedAt).Take(take).ToListAsync(cancellationToken);

    public Task<DemoRun?> LastRunAsync(Guid tenantId, DemoRunKind kind, CancellationToken cancellationToken) =>
        db.DemoRuns.AsNoTracking().Where(r => r.TenantId == tenantId && r.Kind == kind).OrderByDescending(r => r.StartedAt).FirstOrDefaultAsync(cancellationToken);

    public Task<bool> BranchBusyAsync(string branch, DateTimeOffset since, CancellationToken cancellationToken) =>
        db.DemoRuns.AsNoTracking().AnyAsync(r => r.Status == DemoRunStatus.Running && (r.HeartbeatAt ?? r.StartedAt) > since
            && db.Tenants.Any(t => t.Id == r.TenantId && t.Kind == TenantKind.Demo && t.DemoBranch == branch), cancellationToken);

    public Task<int> CloseOrphanRunsAsync(string branch, DateTimeOffset now, CancellationToken cancellationToken) =>
        db.DemoRuns
            .Where(r => r.Status == DemoRunStatus.Running && db.Tenants.Any(t => t.Id == r.TenantId && t.Kind == TenantKind.Demo && t.DemoBranch == branch))
            .ExecuteUpdateAsync(s => s
                .SetProperty(r => r.Status, DemoRunStatus.Failed)
                .SetProperty(r => r.FinishedAt, now)
                .SetProperty(r => r.Error, DemoRun.InterruptedMessage), cancellationToken);

    public async Task<IReadOnlyList<DemoModel>> ModelsAsync(CancellationToken cancellationToken) =>
        await db.DemoModels.AsNoTracking().OrderBy(m => m.Branch).ToListAsync(cancellationToken);

    public Task SaveAsync(CancellationToken cancellationToken) => db.SaveChangesAsync(cancellationToken);
}
