using BemAqui.Platform.Application.Provisioning;
using BemAqui.Platform.Domain;
using BemAqui.Platform.Infrastructure.Catalog;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Platform.Infrastructure.Provisioning;

public sealed class EfProvisioningCatalog(CatalogDbContext db, TimeProvider clock) : IProvisioningCatalog
{
    public const string DefaultPlan = "Piloto";

    public Task<Tenant?> FindByKeyAsync(string key, CancellationToken cancellationToken) =>
        db.Tenants.Include(t => t.Domains).FirstOrDefaultAsync(t => t.Key == key, cancellationToken);

    public Task<bool> HostInUseAsync(string host, CancellationToken cancellationToken) =>
        db.TenantDomains.AnyAsync(d => d.Host == host, cancellationToken);

    public async Task<Guid?> EnsurePlanAsync(string? name, CancellationToken cancellationToken)
    {
        var planName = string.IsNullOrWhiteSpace(name) ? DefaultPlan : name.Trim();
        var plan = await db.Plans.FirstOrDefaultAsync(p => p.Name == planName, cancellationToken);
        if (plan is null)
        {
            // Plano novo nasce completo (ADR 0010 item 4: a Konebras tem todos os módulos); o super admin restringe depois.
            plan = new Plan { Name = planName };
            db.Plans.Add(plan);
            db.PlanModules.AddRange(BemAqui.BuildingBlocks.Modules.ModuleCatalog.PlanEligible.Select(m => new PlanModule { PlanId = plan.Id, ModuleCode = m.Code }));
            await db.SaveChangesAsync(cancellationToken);
        }

        return plan.Id;
    }

    public async Task AddTenantAsync(Tenant tenant, CancellationToken cancellationToken)
    {
        db.Tenants.Add(tenant);
        await db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>Chave fixa da trava consultiva do teto de empresas de teste (INT-12a CA 6).</summary>
    public const long SandboxLimitLock = 0x0B0A_12A0;

    public async Task<bool> AddSandboxTenantAsync(Tenant tenant, int maxTenants, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(tenant);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock({SandboxLimitLock})", cancellationToken);
        if (await db.Tenants.CountAsync(t => t.IsSandbox, cancellationToken) >= maxTenants)
        {
            return false;
        }

        db.Tenants.Add(tenant);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    /// <summary>Nome do plano fixo das empresas de teste.</summary>
    public const string SandboxPlan = "Sandbox";

    public async Task<Guid> EnsureSandboxPlanAsync(IReadOnlyCollection<string> modules, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(modules);
        var plan = await db.Plans.FirstOrDefaultAsync(p => p.Name == SandboxPlan, cancellationToken);
        if (plan is null)
        {
            plan = new Plan { Name = SandboxPlan };
            db.Plans.Add(plan);
        }

        var current = await db.PlanModules.Where(m => m.PlanId == plan.Id).ToListAsync(cancellationToken);
        db.PlanModules.RemoveRange(current.Where(m => !modules.Contains(m.ModuleCode)));
        db.PlanModules.AddRange(modules.Where(code => current.All(m => m.ModuleCode != code)).Select(code => new PlanModule { PlanId = plan.Id, ModuleCode = code }));
        await db.SaveChangesAsync(cancellationToken);
        return plan.Id;
    }

    public Task SaveAsync(CancellationToken cancellationToken) => db.SaveChangesAsync(cancellationToken);

    public async Task<IReadOnlySet<string>> CompletedStepsAsync(Guid tenantId, CancellationToken cancellationToken) =>
        (await db.ProvisioningLogs.AsNoTracking()
            .Where(l => l.TenantId == tenantId && l.Status == ProvisioningStatus.Succeeded)
            .Select(l => l.Step)
            .ToListAsync(cancellationToken)).ToHashSet(StringComparer.Ordinal);

    public async Task LogAsync(Guid tenantId, string step, ProvisioningStatus status, string? message, CancellationToken cancellationToken)
    {
        db.ProvisioningLogs.Add(new ProvisioningLog { TenantId = tenantId, Step = step, Status = status, Message = message, At = clock.GetUtcNow() });
        await db.SaveChangesAsync(cancellationToken);
    }
}
