using System.Net;
using System.Text.Json;
using BemAqui.Finance.Contracts;
using BemAqui.Finance.Domain;
using BemAqui.Identity.Domain;
using FluentAssertions;

namespace BemAqui.Integration.Tests.Finance;

/// <summary>
/// FIN-11: DRE por centro de custo (ano de 2015, só deste teste; os testes de corte e de centro excluído usam 2013 e 2014 para não somar no Total da empresa). Centro A com o filho A1, centro B e documentos sem centro; cada fonte do DRE
/// (título a receber, título a pagar, lançamento bancário, juros e desconto das baixas) com o centro dela.
/// </summary>
public partial class DreTests
{
    private sealed record CenterData(Guid A, Guid A1, Guid B);

    private Task<CenterData> SeedCentersAsync() => WithDbAsync(async db =>
    {
        DateOnly D(int month, int day) => new(2015, month, day);
        var suffix = Guid.NewGuid().ToString("N")[..4];
        var a = new CostCenter { Code = "8" + suffix[..2], Name = "Linha A " + suffix, CreatedAt = DateTimeOffset.UtcNow };
        var a1 = new CostCenter { Code = a.Code + ".1", Name = "Linha A1 " + suffix, ParentId = a.Id, CreatedAt = DateTimeOffset.UtcNow };
        var b = new CostCenter { Code = "9" + suffix[..2], Name = "Linha B " + suffix, CreatedAt = DateTimeOffset.UtcNow };
        db.CostCenters.AddRange(a, a1, b);
        var bank = new BankAccount { Name = "Banco CC " + suffix, Kind = BankAccountKind.Bank, OpeningBalance = 0m, IsActive = true };
        db.BankAccounts.Add(bank);

        var a11 = await AccountAsync("1.1");
        var a33 = await AccountAsync("3.3");
        var a35 = await AccountAsync("3.5");
        var recA1 = Rec(a11, 1_000m, D(1, 5));
        recA1.CostCenterId = a1.Id;
        var recB = Rec(a11, 500m, D(1, 6));
        recB.CostCenterId = b.Id;
        var recNone = Rec(a11, 300m, D(2, 7));
        db.Receivables.AddRange(recA1, recB, recNone);
        var payA = Pay(a33, 200m, D(1, 8));
        payA.CostCenterId = a.Id;
        db.Payables.AddRange(payA, Pay(a33, 100m, D(2, 9)));
        db.BankEntries.Add(new BankEntry
        {
            BankAccountId = bank.Id, AccountId = a35, Kind = BankEntryKind.BankFee, Amount = -10m, Date = D(2, 10), Reason = "Tarifa do centro B", CreatedAt = DateTimeOffset.UtcNow.AddDays(-1), CostCenterId = b.Id,
        });
        db.ReceivableSettlements.Add(new ReceivableSettlement { ReceivableId = recA1.Id, BankAccountId = bank.Id, Date = D(2, 2), Principal = 1_000m, Interest = 20m, Total = 1_020m, BalanceBefore = 1_000m, CreatedAt = DateTimeOffset.UtcNow });
        db.PayableSettlements.Add(new PayableSettlement { PayableId = payA.Id, PaymentOrderId = Guid.CreateVersion7(), BankAccountId = bank.Id, Date = D(2, 3), Principal = 200m, Discount = 5m, Total = 195m, CreatedAt = DateTimeOffset.UtcNow });
        await db.SaveChangesAsync();
        return new CenterData(a.Id, a1.Id, b.Id);
    });

    private static async Task<JsonElement> GetOkAsync(HttpClient client, string url)
    {
        var response = await client.GetAsync(url);
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return await JsonAsync(response);
    }

    [Fact]
    public async Task Filtra_compara_e_abre_o_drill_down_por_centro_de_custo()
    {
        var c = await SeedCentersAsync();
        var (_, viewer) = await ActorAsync("view");
        const string period = "from=2015-01-01&to=2015-02-01";
        var gross = DreBuilder.GroupKey(DreGroup.GrossRevenue);
        var expenses = DreBuilder.GroupKey(DreGroup.OperatingExpenses);
        var financial = DreBuilder.GroupKey(DreGroup.FinancialResult);

        // CA 1: o centro pai leva o filho (A1); juros da baixa e desconto do pagamento vão para o centro do título.
        var a = await GetOkAsync(viewer, $"{Base}?{period}&costCenters={c.A}");
        Values(Row(a, gross)).Should().Equal(1_000m, 0m);
        Values(Row(a, expenses)).Should().Equal(200m, 0m);
        Values(Row(a, financial)).Should().Equal(0m, 25m);
        Row(a, DreBuilder.PeriodResult).GetProperty("total").GetDecimal().Should().Be(825m);
        a.GetProperty("costCenterLabel").GetString().Should().StartWith("8").And.Contain("Linha A ");

        // "Sem centro de custo" é uma opção, sozinha ou junto com um centro.
        var none = await GetOkAsync(viewer, $"{Base}?{period}&costCenters=none");
        Values(Row(none, gross)).Should().Equal(0m, 300m);
        Values(Row(none, expenses)).Should().Equal(0m, 100m);
        var bAndNone = await GetOkAsync(viewer, $"{Base}?{period}&costCenters={c.B},none");
        Values(Row(bAndNone, gross)).Should().Equal(500m, 300m);
        Values(Row(bAndNone, financial)).Should().Equal(0m, -10m);

        // CA 5: sem filtro, nada muda (a soma de todos).
        var all = await GetOkAsync(viewer, $"{Base}?{period}");
        Values(Row(all, gross)).Should().Equal(1_500m, 300m);
        (all.TryGetProperty("costCenterLabel", out var label) ? label.ValueKind : JsonValueKind.Null).Should().Be(JsonValueKind.Null);

        // CA 2: uma coluna por centro e o total sem contar duas vezes (A e o filho A1 escolhidos juntos).
        var compare = await GetOkAsync(viewer, $"{Base}/compare?{period}&costCenters={c.A},{c.A1},{c.B},none");
        compare.GetProperty("columns").EnumerateArray().Select(x => x.GetProperty("key").GetString()).Should().Equal(c.A.ToString(), c.A1.ToString(), c.B.ToString(), "none");
        var compareGross = Row(compare, gross);
        Values(compareGross).Should().Equal(1_000m, 1_000m, 500m, 300m);
        compareGross.GetProperty("total").GetDecimal().Should().Be(1_800m);
        Row(compare, DreBuilder.PeriodResult).GetProperty("total").GetDecimal().Should().Be(825m + 490m + 200m);

        // CA 4: o drill-down respeita o filtro e soma o valor da célula.
        var cell = await GetOkAsync(viewer, $"{Base}/cells?group=GrossRevenue&{period}&costCenters={c.B}");
        cell.GetProperty("total").GetDecimal().Should().Be(500m);
        cell.GetProperty("items").EnumerateArray().Should().ContainSingle();
        var financialA = await GetOkAsync(viewer, $"{Base}/cells?group=FinancialResult&month=2015-02-01&{period}&costCenters={c.A}");
        financialA.GetProperty("total").GetDecimal().Should().Be(25m);
        financialA.GetProperty("items").EnumerateArray().Select(x => x.GetProperty("kind").GetString()).Should().BeEquivalentTo(["ReceivableSettlement", "PayableSettlement"]);

        // CA 6: a exportação aceita o filtro (planilha do DRE e da comparação).
        (await viewer.GetAsync($"{Base}/export?format=xlsx&{period}&costCenters={c.A}")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await viewer.GetAsync($"{Base}/pdf?{period}&costCenters={c.A}")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await viewer.GetAsync($"{Base}/compare/export?format=xlsx&{period}&costCenters={c.A},none")).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Comparacao_sem_escolha_com_muitos_centros_mostra_so_os_primeiros_e_avisa()
    {
        await WithDbAsync(async db =>
        {
            var suffix = Guid.NewGuid().ToString("N")[..4];
            for (var i = 0; i < 13; i++)
            {
                db.CostCenters.Add(new CostCenter { Code = $"7{i:00}{suffix}", Name = $"Muitos {i} {suffix}", CreatedAt = DateTimeOffset.UtcNow });
            }

            await db.SaveChangesAsync();
            return 0;
        });
        var (_, viewer) = await ActorAsync("view");
        var compare = await GetOkAsync(viewer, $"{Base}/compare?from=2013-01-01&to=2013-02-01");
        var keys = compare.GetProperty("columns").EnumerateArray().Select(x => x.GetProperty("key").GetString()).ToList();
        keys.Should().HaveCount(12);
        keys[^1].Should().Be("none");
        compare.GetProperty("truncatedRoots").GetInt32().Should().BeGreaterThanOrEqualTo(13);
    }

    [Fact]
    public async Task Comparacao_sem_escolha_inclui_centro_excluido_com_movimento_no_periodo()
    {
        var deleted = await WithDbAsync(async db =>
        {
            // Código "000..." fica na frente na ordem do plano, longe do corte dos 11 primeiros.
            var center = new CostCenter { Code = "000" + Guid.NewGuid().ToString("N")[..4], Name = "Centro excluído", CreatedAt = DateTimeOffset.UtcNow };
            db.CostCenters.Add(center);
            var receivable = Rec(await AccountAsync("1.1"), 777m, new DateOnly(2014, 1, 15));
            receivable.CostCenterId = center.Id;
            db.Receivables.Add(receivable);
            await db.SaveChangesAsync();
            center.MarkDeleted(DateTimeOffset.UtcNow);
            await db.SaveChangesAsync();
            return center.Id;
        });
        var (_, viewer) = await ActorAsync("view");
        var compare = await GetOkAsync(viewer, $"{Base}/compare?from=2014-01-01&to=2014-02-01");
        var index = compare.GetProperty("columns").EnumerateArray().Select(x => x.GetProperty("key").GetString()).ToList().IndexOf(deleted.ToString());
        index.Should().BeGreaterThanOrEqualTo(0);
        Values(Row(compare, DreBuilder.GroupKey(DreGroup.GrossRevenue)))[index].Should().Be(777m);
    }

    [Fact]
    public async Task Centro_de_custo_invalido_ou_de_fora_do_plano_e_422()
    {
        var (_, owner) = await ActorAsync(Group.OwnerSeedKey);
        foreach (var value in new[] { "abc", Guid.CreateVersion7().ToString() })
        {
            var response = await owner.GetAsync($"{Base}?from=2015-01-01&to=2015-02-01&costCenters={value}");
            response.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, value);
            var cell = await owner.GetAsync($"{Base}/cells?group=GrossRevenue&from=2015-01-01&to=2015-02-01&costCenters={value}");
            cell.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, value);
        }

        var many = string.Join(',', Enumerable.Range(0, 13).Select(_ => Guid.CreateVersion7()));
        (await owner.GetAsync($"{Base}/compare?from=2015-01-01&to=2015-02-01&costCenters={many}")).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
    }
}
