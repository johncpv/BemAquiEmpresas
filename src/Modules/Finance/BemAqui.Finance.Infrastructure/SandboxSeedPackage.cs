using BemAqui.BuildingBlocks.Sandbox;
using BemAqui.Finance.Application;
using BemAqui.Finance.Contracts;
using BemAqui.Finance.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Finance.Infrastructure;

/// <summary>
/// Pacote de exemplo da empresa de teste no Financeiro (INT-12a CA 8): a conta bancária "Conta de exemplo", sem banco nem integração (a simulada é da INT-12b).
/// </summary>
public sealed class FinanceSandboxSeedPackage : ISandboxSeedPackage
{
    public const string SeedKey = "sandbox-conta-exemplo";
    public const string AccountName = "Conta de exemplo";

    public int Order => 20;

    public async Task<string> SeedAsync(IServiceProvider services, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(services);
        var db = services.GetRequiredService<IFinanceDb>();
        if (await db.BankAccounts.IgnoreQueryFilters().AnyAsync(a => a.SeedKey == SeedKey, cancellationToken))
        {
            return "conta de exemplo já existe";
        }

        db.BankAccounts.Add(new BankAccount
        {
            SeedKey = SeedKey, Name = AccountName, Kind = BankAccountKind.Bank, Provider = BankProvider.None, IsActive = true,
            CreatedAt = services.GetRequiredService<TimeProvider>().GetUtcNow(),
        });
        await db.SaveChangesAsync(cancellationToken);
        return "conta de exemplo";
    }
}
