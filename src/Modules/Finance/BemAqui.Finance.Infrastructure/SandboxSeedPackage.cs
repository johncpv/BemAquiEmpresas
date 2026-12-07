using BemAqui.BuildingBlocks.Sandbox;
using BemAqui.Finance.Application;
using BemAqui.Finance.Contracts;
using BemAqui.Finance.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Finance.Infrastructure;

/// <summary>
/// Pacote de exemplo da empresa de teste no Financeiro (INT-12a CA 8, INT-12b CA 1): a conta "Banco simulado" (banco fictício <c>999</c>) com a
/// integração Simulada (<c>Provider</c> e <c>Environment</c> <c>Simulated</c>, sem client id, segredo nem certificado). A empresa de teste criada antes da
/// INT-12b ("Conta de exemplo", sem banco) é atualizada no <c>migrate</c> pelo <see cref="UpgradeAsync"/> (o <c>TenantMigrationRunner</c> chama só em empresa de
/// teste); com a integração já gravada, nada muda.
/// </summary>
public sealed class FinanceSandboxSeedPackage : ISandboxSeedPackage
{
    public const string SeedKey = "sandbox-conta-exemplo";
    public const string AccountName = SimulatedBankRules.AccountName;
    public const string AlreadySeeded = "banco simulado já existe";

    public int Order => 20;

    /// <inheritdoc />
    public async Task<string?> UpgradeAsync(IServiceProvider services, CancellationToken cancellationToken = default)
    {
        var applied = await SeedAsync(services, cancellationToken);
        return applied == AlreadySeeded ? null : applied;
    }

    public async Task<string> SeedAsync(IServiceProvider services, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(services);
        var db = services.GetRequiredService<IFinanceDb>();
        var now = services.GetRequiredService<TimeProvider>().GetUtcNow();
        var account = await db.BankAccounts.IgnoreQueryFilters().FirstOrDefaultAsync(a => a.SeedKey == SeedKey, cancellationToken);
        if (account is null)
        {
            account = new BankAccount { SeedKey = SeedKey, Kind = BankAccountKind.Bank, IsActive = true, CreatedAt = now };
            db.BankAccounts.Add(account);
        }
        else if (await db.BankIntegrations.AnyAsync(i => i.BankAccountId == account.Id, cancellationToken))
        {
            return AlreadySeeded;
        }

        account.Name = AccountName;
        account.BankCode = SimulatedBankRules.BankCode;
        account.Provider = BankProvider.Simulated;
        db.BankIntegrations.Add(BankIntegration.SimulatedFor(account.Id, now));
        await db.SaveChangesAsync(cancellationToken);
        return "banco simulado";
    }
}
