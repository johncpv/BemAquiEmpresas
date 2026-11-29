using BemAqui.BuildingBlocks.Authorization;
using BemAqui.Finance.Contracts;
using BemAqui.Finance.Domain;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Finance.Application;

/// <summary>Parâmetros da cobrança das assinaturas (REC-01b CA 1, 7 e 12) e a conta de receita escolhida (com o nome, para a tela).</summary>
public sealed record SubscriptionSettings(int LeadDays, bool AutoBilling, Guid? RevenueAccountId, string? RevenueAccountName);

/// <summary>Troca dos parâmetros: antecedência e auto-cobrança com <c>finance.edit</c>; a conta de receita também com <c>finance.approve</c> (CA 13).</summary>
public sealed record SubscriptionSettingsInput(int LeadDays, bool AutoBilling, Guid? RevenueAccountId);

/// <summary>
/// Parâmetros <c>finance.subscription_*</c> (REC-01b): sem seed (o tenant sem assinatura, como a Konebras, não ganha linha nem conta nova); faltando, valem
/// os padrões (10 dias, auto-cobrança ligada). A conta "Receita de assinaturas" nasce na primeira cobrança, em "Receitas", e fica trocável.
/// </summary>
public sealed class SubscriptionSettingsService(IFinanceDb db, IPermissionChecker permissions, TimeProvider clock)
{
    public const string LeadDaysKey = "finance.subscription_lead_days";
    public const string AutoBillingKey = "finance.subscription_auto_billing";
    public const string RevenueAccountKey = "finance.subscription_revenue_account_id";
    public const string RevenueSeedKey = "rec-assinaturas";
    public const string RevenueAccountName = "Receita de assinaturas";

    private static readonly string[] Keys = [LeadDaysKey, AutoBillingKey, RevenueAccountKey];

    public async Task<SubscriptionSettings> GetAsync(CancellationToken cancellationToken = default)
    {
        var stored = await db.FinanceParameters.AsNoTracking().Where(p => Keys.Contains(p.Key)).ToDictionaryAsync(p => p.Key, cancellationToken);
        var lead = stored.TryGetValue(LeadDaysKey, out var l) ? (int)l.Value : SubscriptionSchedule.DefaultLeadDays;
        var auto = !stored.TryGetValue(AutoBillingKey, out var a) || a.Value != 0;
        var account = await ConfiguredAccountAsync(stored.GetValueOrDefault(RevenueAccountKey)?.Text, cancellationToken)
            ?? await RevenueAccounts().Where(x => x.SeedKey == RevenueSeedKey).Select(x => new NamedAccount(x.Id, x.Name)).FirstOrDefaultAsync(cancellationToken);
        return new SubscriptionSettings(Math.Clamp(lead, SubscriptionSchedule.MinLeadDays, SubscriptionSchedule.MaxLeadDays), auto, account?.Id, account?.Name);
    }

    public async Task<Result<SubscriptionSettings>> UpdateAsync(SubscriptionSettingsInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (input.LeadDays is < SubscriptionSchedule.MinLeadDays or > SubscriptionSchedule.MaxLeadDays)
        {
            return ReceivableService.Invalid("leadDays", $"A antecedência vai de {SubscriptionSchedule.MinLeadDays} a {SubscriptionSchedule.MaxLeadDays} dias.");
        }

        var current = await GetAsync(cancellationToken);
        if (input.RevenueAccountId is { } wanted && wanted != current.RevenueAccountId)
        {
            if (!await permissions.HasPermissionAsync("finance", "approve", cancellationToken))
            {
                return Error.Forbidden(Error.Codes.Forbidden, "Trocar a conta de receita das assinaturas exige a permissão de aprovar no Financeiro.");
            }

            if (!await RevenueAccounts().AnyAsync(x => x.Id == wanted, cancellationToken))
            {
                return ReceivableService.Invalid("revenueAccountId", "Escolha uma conta de receita analítica ativa.");
            }

            await SetAsync(RevenueAccountKey, 0, wanted.ToString(), cancellationToken);
        }

        await SetAsync(LeadDaysKey, input.LeadDays, null, cancellationToken);
        await SetAsync(AutoBillingKey, input.AutoBilling ? 1 : 0, null, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        return await GetAsync(cancellationToken);
    }

    /// <summary>
    /// Conta do título da mensalidade (CA 12): a do parâmetro, se ainda é receita analítica ativa; senão a "Receita de assinaturas" do seed, criada na hora em
    /// "Receitas" (trava por tenant: dois jobs não criam duas). Nulo só sem nenhum lugar no plano para ela.
    /// </summary>
    public async Task<Guid?> RevenueAccountAsync(CancellationToken cancellationToken = default)
    {
        var configured = await db.FinanceParameters.AsNoTracking().Where(p => p.Key == RevenueAccountKey).Select(p => p.Text).FirstOrDefaultAsync(cancellationToken);
        if (await ConfiguredAccountAsync(configured, cancellationToken) is { } chosen)
        {
            return chosen.Id;
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await db.Database.SqlQuery<int>($"SELECT 1 AS \"Value\" FROM (SELECT pg_advisory_xact_lock(hashtextextended({"finance.subscription-revenue"}, 0))) AS l").ToListAsync(cancellationToken);
        var seeded = await db.Accounts.IgnoreQueryFilters().Where(a => a.SeedKey == RevenueSeedKey).Select(a => new { a.Id, a.IsDeleted, a.IsActive, a.AcceptsEntries }).FirstOrDefaultAsync(cancellationToken);
        if (seeded is { IsDeleted: false, IsActive: true, AcceptsEntries: true })
        {
            return seeded.Id;
        }

        if (seeded is not null)
        {
            // O tenant excluiu ou desativou a conta do seed: não recria; vai para "Receitas a classificar" (ou a primeira receita bruta).
            return await RevenueAccounts().Where(a => a.SeedKey == "1.9").Select(a => (Guid?)a.Id).FirstOrDefaultAsync(cancellationToken)
                ?? await RevenueAccounts().Where(a => a.DreGroup == DreGroup.GrossRevenue).OrderBy(a => a.Code).Select(a => (Guid?)a.Id).FirstOrDefaultAsync(cancellationToken);
        }

        var parent = await db.Accounts.Where(a => a.SeedKey == "1" && a.Type == AccountType.Revenue && !a.IsDeleted).Select(a => new { a.Id, a.Code }).FirstOrDefaultAsync(cancellationToken);
        if (parent is null)
        {
            return await RevenueAccounts().Where(a => a.DreGroup == DreGroup.GrossRevenue).OrderBy(a => a.Code).Select(a => (Guid?)a.Id).FirstOrDefaultAsync(cancellationToken);
        }

        var codes = (await db.Accounts.IgnoreQueryFilters().Select(a => a.Code).ToListAsync(cancellationToken)).ToHashSet(StringComparer.Ordinal);
        var code = Enumerable.Range(5, 95).Select(n => $"{parent.Code}.{n}").First(c => !codes.Contains(c));
        var account = new Account
        {
            SeedKey = RevenueSeedKey, Code = code, Name = RevenueAccountName, Type = AccountType.Revenue, DreGroup = DreGroup.GrossRevenue, ParentId = parent.Id, AcceptsEntries = true,
            CreatedAt = clock.GetUtcNow(),
        };
        db.Accounts.Add(account);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return account.Id;
    }

    private IQueryable<Account> RevenueAccounts() => db.Accounts.AsNoTracking().Where(a => a.Type == AccountType.Revenue && a.AcceptsEntries && a.IsActive && !a.IsDeleted);

    private async Task<NamedAccount?> ConfiguredAccountAsync(string? text, CancellationToken ct) =>
        Guid.TryParse(text, out var id) ? await RevenueAccounts().Where(a => a.Id == id).Select(a => new NamedAccount(a.Id, a.Name)).FirstOrDefaultAsync(ct) : null;

    private async Task SetAsync(string key, decimal value, string? text, CancellationToken ct)
    {
        var row = await db.FinanceParameters.FirstOrDefaultAsync(p => p.Key == key, ct);
        if (row is null)
        {
            db.FinanceParameters.Add(new FinanceParameter { Key = key, Value = value, Text = text, UpdatedAt = clock.GetUtcNow() });
            return;
        }

        if (row.Value != value || row.Text != text)
        {
            row.Value = value;
            row.Text = text;
            row.UpdatedAt = clock.GetUtcNow();
        }
    }

    private sealed record NamedAccount(Guid Id, string Name);
}
