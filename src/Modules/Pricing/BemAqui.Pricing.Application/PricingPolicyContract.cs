using BemAqui.BuildingBlocks.Modules;
using BemAqui.Pricing.Contracts;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Pricing.Application;

/// <summary>
/// <see cref="IPricingPolicy"/> para o Commercial e o Catálogo e o estado "aguardando configuração" do menu (<see cref="IModuleSetupState"/>,
/// ADR 0055 §2): configurado = a política existe. Só leitura.
/// </summary>
public sealed class PricingPolicyContract(IPricingDb db) : IPricingPolicy, IModuleSetupState
{
    public const string Module = "pricing";

    public string ModuleCode => Module;

    public async Task<PricingPolicySnapshot?> CurrentAsync(CancellationToken cancellationToken = default) =>
        (await db.PricingPolicies.AsNoTracking().OrderBy(p => p.Id).FirstOrDefaultAsync(cancellationToken))?.ToSnapshot();

    public Task<bool> IsConfiguredAsync(CancellationToken cancellationToken = default) => db.PricingPolicies.AnyAsync(cancellationToken);
}
