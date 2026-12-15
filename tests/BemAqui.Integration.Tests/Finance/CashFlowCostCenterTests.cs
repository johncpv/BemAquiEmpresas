using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.BuildingBlocks.Time;
using BemAqui.Finance.Contracts;
using BemAqui.Finance.Domain;
using BemAqui.Host.Persistence;
using BemAqui.Identity.Application;
using BemAqui.Identity.Domain;
using BemAqui.Integration.Tests.Tenancy;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Integration.Tests.Finance;

/// <summary>
/// FIN-11 CA 3 e 4: fluxo de caixa por centro de custo (banco desta classe). O realizado vem do centro do documento de origem (título recebido,
/// lançamento bancário); transferência não entra; sem documento é "Sem centro de custo"; com o filtro, o saldo parte de zero e só a base.
/// </summary>
public class CashFlowCostCenterTests(TenancyFixture tenancy) : IClassFixture<TenancyFixture>
{
    private const string Base = "/api/v1/finance/cash-flow";

    private static DateOnly Today => BusinessTime.Today(TimeProvider.System);

    private static string Iso(DateOnly d) => d.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

    private async Task<T> WithDbAsync<T>(Func<TenantDbContext, Task<T>> action)
    {
        var info = (await tenancy.Factory.Services.GetRequiredService<ITenantDirectory>().FindAsync(tenancy.TenantA.Id))!;
        await using var scope = await tenancy.Factory.Services.GetRequiredService<ITenantScopeFactory>().CreateScopeAsync(info);
        return await action(scope.ServiceProvider.GetRequiredService<TenantDbContext>());
    }

    private async Task<HttpClient> OwnerAsync()
    {
        var (id, stamp) = await tenancy.SeedUserAsync(tenancy.TenantA, "cc" + Guid.NewGuid().ToString("N")[..10] + "@teste.com");
        var info = (await tenancy.Factory.Services.GetRequiredService<ITenantDirectory>().FindAsync(tenancy.TenantA.Id))!;
        await using (var scope = await tenancy.Factory.Services.GetRequiredService<ITenantScopeFactory>().CreateScopeAsync(info))
        {
            var db = scope.ServiceProvider.GetRequiredService<IIdentityDb>();
            db.UserGroups.Add(new UserGroup { UserId = id, GroupId = await db.Groups.Where(g => g.SeedKey == Group.OwnerSeedKey).Select(g => g.Id).SingleAsync() });
            await db.SaveChangesAsync();
        }

        var client = tenancy.Factory.CreateClient();
        client.DefaultRequestHeaders.Host = "a.localhost";
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", TestTokens.Create(tenancy.TenantA.Id, "a.localhost", userId: id, stamp: stamp));
        return client;
    }

    private sealed record Data(Guid A, Guid B);

    private Task<Data> SeedAsync() => WithDbAsync(async db =>
    {
        var party = Guid.CreateVersion7();
        var revenue = await db.Accounts.Where(a => a.Code == "1.1").Select(a => a.Id).SingleAsync();
        var expense = await db.Accounts.Where(a => a.Code == "3.3").Select(a => a.Id).SingleAsync();
        var fee = await db.Accounts.Where(a => a.Code == "3.5").Select(a => a.Id).SingleAsync();
        var a = new CostCenter { Code = "71", Name = "Obras", CreatedAt = DateTimeOffset.UtcNow };
        var b = new CostCenter { Code = "72", Name = "Peças", CreatedAt = DateTimeOffset.UtcNow };
        db.CostCenters.AddRange(a, b);
        var bank = new BankAccount { Name = "Banco CC", Kind = BankAccountKind.Bank, OpeningBalance = 10_000m, OpeningDate = Today.AddDays(-30), IsActive = true };
        var other = new BankAccount { Name = "Caixa CC", Kind = BankAccountKind.Cash, OpeningBalance = 0m, OpeningDate = Today.AddDays(-30), IsActive = true };
        db.BankAccounts.AddRange(bank, other);

        Receivable Rec(string number, decimal amount, DateOnly due, Guid? center, ReceivableStatus status = ReceivableStatus.Open) => new()
        {
            Number = number, PartyId = party, AccountId = revenue, Description = "Venda " + number, Amount = amount, IssueDate = Today.AddDays(-20), DueDate = due, Status = status,
            CostCenterId = center, CreatedAt = DateTimeOffset.UtcNow,
        };

        var paidA = Rec("CC-R0", 500m, Today.AddDays(-2), a.Id, ReceivableStatus.Paid);
        db.Receivables.AddRange(paidA, Rec("CC-R1", 1_000m, Today.AddDays(5), a.Id), Rec("CC-R2", 700m, Today.AddDays(5), b.Id), Rec("CC-R3", 300m, Today.AddDays(5), null));
        db.Payables.Add(new Payable
        {
            Number = "CC-P1", PartyId = party, AccountId = expense, Description = "Compra da obra", Amount = 400m, IssueDate = Today.AddDays(-20), DueDate = Today.AddDays(10),
            Status = PayableStatus.Open, CostCenterId = a.Id, CreatedAt = DateTimeOffset.UtcNow,
        });
        var entry = new BankEntry { BankAccountId = bank.Id, AccountId = fee, Kind = BankEntryKind.BankFee, Amount = -50m, Date = Today.AddDays(-1), Reason = "Tarifa", CostCenterId = b.Id, CreatedAt = DateTimeOffset.UtcNow };
        db.BankEntries.Add(entry);
        var transfer = Guid.CreateVersion7();
        db.FinancialTransactions.AddRange(
            new FinancialTransaction { BankAccountId = bank.Id, Date = Today.AddDays(-2), Amount = 500m, Type = TransactionType.Receipt, Description = "Recebimento CC-R0", ReceivableId = paidA.Id, CreatedAt = DateTimeOffset.UtcNow },
            new FinancialTransaction { BankAccountId = bank.Id, Date = Today.AddDays(-1), Amount = -50m, Type = TransactionType.BankEntry, Description = "Tarifa", BankEntryId = entry.Id, CreatedAt = DateTimeOffset.UtcNow },
            new FinancialTransaction { BankAccountId = bank.Id, Date = Today.AddDays(-3), Amount = -1_000m, Type = TransactionType.Transfer, Description = "Transferência", TransferId = transfer, CreatedAt = DateTimeOffset.UtcNow },
            new FinancialTransaction { BankAccountId = other.Id, Date = Today.AddDays(-3), Amount = 1_000m, Type = TransactionType.Transfer, Description = "Transferência", TransferId = transfer, CreatedAt = DateTimeOffset.UtcNow },
            new FinancialTransaction { BankAccountId = bank.Id, Date = Today.AddDays(-4), Amount = 80m, Type = TransactionType.Receipt, Description = "Entrada sem documento", CreatedAt = DateTimeOffset.UtcNow });
        await db.SaveChangesAsync();
        return new Data(a.Id, b.Id);
    });

    private static async Task<JsonElement> GetOkAsync(HttpClient client, string url)
    {
        var response = await client.GetAsync(url);
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static (decimal In, decimal Out) Sums(JsonElement flow) => (
        flow.GetProperty("periods").EnumerateArray().Sum(p => p.GetProperty("inflow").GetDecimal()),
        flow.GetProperty("periods").EnumerateArray().Sum(p => p.GetProperty("outflow").GetDecimal()));

    [Fact]
    public async Task O_filtro_vale_para_o_realizado_e_o_projetado_e_o_dia()
    {
        var c = await SeedAsync();
        var owner = await OwnerAsync();
        var query = $"{Base}?days=30&from={Iso(Today.AddDays(-10))}";

        // Sem filtro (CA 5): o saldo das contas e a transferência como antes; os dois cenários.
        var all = await GetOkAsync(owner, query);
        all.GetProperty("currentBalance").GetDecimal().Should().Be(10_000m + 500m - 50m + 80m);
        all.GetProperty("adjusted").ValueKind.Should().Be(JsonValueKind.Object);

        // CA 3: centro A — o recebido (500) e o projetado (1.000 a receber, 400 a pagar); o saldo parte de zero; só a base.
        var a = await GetOkAsync(owner, $"{query}&costCenters={c.A}");
        a.GetProperty("currentBalance").GetDecimal().Should().Be(500m);
        Sums(a).Should().Be((1_500m, 400m));
        (a.TryGetProperty("adjusted", out var adjusted) ? adjusted.ValueKind : JsonValueKind.Null).Should().Be(JsonValueKind.Null);
        a.GetProperty("costCenterLabel").GetString().Should().Be("71 Obras");

        // Centro B: a tarifa do lançamento bancário e o projetado de B.
        var b = await GetOkAsync(owner, $"{query}&costCenters={c.B}");
        b.GetProperty("currentBalance").GetDecimal().Should().Be(-50m);
        Sums(b).Should().Be((700m, 50m));

        // "Sem centro de custo": a entrada sem documento e o título sem centro; a transferência não entra.
        var none = await GetOkAsync(owner, $"{query}&costCenters=none");
        Sums(none).Should().Be((80m + 300m, 0m));

        // CA 4: o dia respeita o filtro.
        var dayA = await GetOkAsync(owner, $"{Base}/day?date={Iso(Today.AddDays(-2))}&costCenters={c.A}");
        dayA.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("amount").GetDecimal()).Should().Equal(500m);
        var dayB = await GetOkAsync(owner, $"{Base}/day?date={Iso(Today.AddDays(-2))}&costCenters={c.B}");
        dayB.GetProperty("items").EnumerateArray().Should().BeEmpty();
        var projectedA = await GetOkAsync(owner, $"{Base}/day?date={Iso(Today.AddDays(5))}&costCenters={c.A}");
        projectedA.GetProperty("total").GetDecimal().Should().Be(1_000m);

        // CA 6: a exportação leva o filtro.
        (await owner.GetAsync($"{query}&costCenters={c.A}".Replace(Base + "?", Base + "/export?format=xlsx&", StringComparison.Ordinal))).StatusCode.Should().Be(HttpStatusCode.OK);
    }
}
