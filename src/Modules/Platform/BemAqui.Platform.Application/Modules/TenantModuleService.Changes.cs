using BemAqui.BuildingBlocks.Modules;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Platform.Application.Modules;

public sealed partial class TenantModuleService
{
    /// <summary>Módulos que uma empresa de teste pode ter liberados (M5): o plano fixo do ambiente de teste e o <c>partner_apps</c>.</summary>
    public static readonly IReadOnlySet<string> SandboxReleasable =
        new HashSet<string>(Provisioning.ProvisioningService.SandboxPlanModules.Append(ModuleCatalog.PartnerAppsCode), StringComparer.Ordinal);

    /// <summary>"Salvar liberação": diferente do herdado (plano e perfil) vira exceção; igual deixa de ser exceção. Auditado (CA 8).</summary>
    public async Task<Result> SaveAsync(Guid tenantId, IReadOnlyCollection<ModuleReleaseChange> changes, Guid? adminId, string? ip, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(changes);
        var unknown = changes.Where(c => ModuleCatalog.Find(c.Code) is null).Select(c => c.Code).ToList();
        if (unknown.Count > 0)
        {
            return Error.Validation(Error.Codes.Validation, "Módulo desconhecido: " + string.Join(", ", unknown) + ".");
        }

        var tenant = await db.Tenants.AsNoTracking().FirstOrDefaultAsync(t => t.Id == tenantId, cancellationToken);
        if (tenant is null)
        {
            return Error.NotFound(Error.Codes.NotFound, "Empresa não encontrada.");
        }

        // INT-12a CA 13: o Conecta (primeira parte) nunca é liberado para empresa de teste. Revisão de segurança (M5): exceção de módulo numa empresa de teste
        // só dentro do plano do ambiente de teste e do partner_apps; RH, PDV, Conecta e o resto ficam de fora.
        if (tenant.IsSandbox && changes.Where(c => c.Released).Select(c => c.Code).Where(code => !SandboxReleasable.Contains(code)).ToList() is { Count: > 0 } outside)
        {
            return BemAqui.BuildingBlocks.Sandbox.SandboxErrors.LiveOnly(outside.Contains(ModuleCatalog.ConectaCode, StringComparer.Ordinal)
                ? "O Conecta não é liberado para empresa de teste."
                : "Empresa de teste só libera os módulos do plano do ambiente de teste e o de aplicativos parceiros. Fora da lista: " + string.Join(", ", outside) + ".");
        }

        await ApplyPlanAsync(tenantId, tenant.PlanId, cancellationToken);
        var plan = await PlanModulesAsync(tenant.PlanId, cancellationToken);
        var profile = await ProfileModulesAsync(tenantId, cancellationToken);
        var rows = await db.TenantModules.Where(m => m.TenantId == tenantId).ToDictionaryAsync(m => m.ModuleCode, StringComparer.Ordinal, cancellationToken);
        var now = clock.GetUtcNow();
        foreach (var change in changes)
        {
            var row = rows[change.Code];
            if (row.Enabled == change.Released)
            {
                continue;
            }

            Audit(tenantId + ":" + change.Code, change.Released ? "ModuleReleased" : "ModuleBlocked", adminId, ip, new { before = row.Enabled, after = change.Released });
            row.Enabled = change.Released;
            // Exceção = diferente do herdado (plano E perfil, ADR 0046): liberar à mão um módulo fora do perfil vira exceção e aparece.
            row.IsException = change.Released != BusinessProfileCatalog.Inherited(plan.Contains(change.Code), BusinessProfileCatalog.InProfile(profile, change.Code));
            row.ReleasedAt = change.Released ? now : row.ReleasedAt;
            row.UpdatedAt = now;
        }

        await db.SaveChangesAsync(cancellationToken);
        resolver.Invalidate();
        return Result.Success();
    }

    /// <summary>Troca de plano: as linhas que não são exceção passam a seguir o plano novo (CA 7).</summary>
    public async Task<Result> ChangePlanAsync(Guid tenantId, Guid planId, Guid? adminId, CancellationToken cancellationToken = default)
    {
        var tenant = await db.Tenants.FirstOrDefaultAsync(t => t.Id == tenantId, cancellationToken);
        if (tenant is null || !await db.Plans.AnyAsync(p => p.Id == planId, cancellationToken))
        {
            return Error.NotFound(Error.Codes.NotFound, "Empresa ou plano não encontrado.");
        }

        // INT-12a P9: o plano da empresa de teste é fixo (o do ambiente de teste).
        if (tenant.IsSandbox)
        {
            return BemAqui.BuildingBlocks.Sandbox.SandboxErrors.LiveOnly("O plano da empresa de teste é fixo.");
        }

        var before = tenant.PlanId;
        tenant.PlanId = planId;
        Audit(tenantId.ToString(), "PlanChanged", adminId, null, new { before, after = planId });
        await ApplyPlanAsync(tenantId, planId, cancellationToken);
        return Result.Success();
    }
}
