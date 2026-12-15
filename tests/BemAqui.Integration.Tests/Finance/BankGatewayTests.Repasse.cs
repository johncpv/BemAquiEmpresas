using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using static BemAqui.Integration.Tests.Finance.BankIntegrationFixture;

namespace BemAqui.Integration.Tests.Finance;

/// <summary>
/// BNK-04, o repasse do gateway para o banco de ponta a ponta: saldo das duas contas (CA 1), extrato por arquivo dos dois lados (CSV no
/// gateway, OFX no banco; CA 2), cada linha conciliada com o seu lado da transferência sem criar lançamento novo, e nada de dupla contagem:
/// o saldo consolidado e o do fluxo de caixa não mudam e a DRE fica igual (CA 3).
/// </summary>
public partial class BankGatewayTests
{
    private static string Iso(DateOnly d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static async Task<JsonElement> OkAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.OK, body);
        return JsonDocument.Parse(body).RootElement.Clone();
    }

    private static decimal BalanceOf(JsonElement balances, Guid account) =>
        balances.GetProperty("accounts").EnumerateArray().Single(a => a.GetProperty("id").GetGuid() == account).GetProperty("currentBalance").GetDecimal();

    private static IEnumerable<JsonElement> ReconLines(JsonElement view) =>
        view.GetProperty("pairs").EnumerateArray().Select(p => p.GetProperty("line")).Concat(view.GetProperty("bankOnly").EnumerateArray().Select(u => u.GetProperty("line")));

    private static IEnumerable<JsonElement> ReconTransactions(JsonElement view) =>
        view.GetProperty("pairs").EnumerateArray().Select(p => p.GetProperty("transaction")).Concat(view.GetProperty("systemOnly").EnumerateArray().Select(u => u.GetProperty("transaction")));

    private static object Ref(IEnumerable<JsonElement> items, Guid id) =>
        new { id, version = items.Single(i => i.GetProperty("id").GetGuid() == id).GetProperty("version").GetUInt32() };

    /// <summary>Quem não importou o extrato concilia a linha com a transação (segregação da BNK-03b).</summary>
    private static async Task ReconcileAsync(HttpClient client, Guid account, Guid line, Guid transaction)
    {
        var range = $"?from={Iso(DateOnly.FromDateTime(Hoje).AddDays(-5))}&to={Iso(DateOnly.FromDateTime(Hoje))}";
        var view = await OkAsync(await client.GetAsync($"{Accounts}/{account}/reconciliation{range}"));
        var response = await client.PostAsJsonAsync($"{Accounts}/{account}/reconciliations", new
        {
            lines = new[] { Ref(ReconLines(view), line) }, transactions = new[] { Ref(ReconTransactions(view), transaction) }, accepted = false,
        });
        response.StatusCode.Should().BeOneOf([HttpStatusCode.OK, HttpStatusCode.Created], await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Repasse_do_gateway_ao_banco_concilia_dos_dois_lados_sem_dupla_contagem_no_caixa_nem_na_DRE()
    {
        var (_, owner, _) = await fixture.ActorAsync(fixture.Tenancy.TenantA, HostA, owner: true, recentTwoFactor: false);
        var (_, editor, _) = await fixture.ActorAsync(fixture.Tenancy.TenantA, HostA, owner: false, recentTwoFactor: false, "finance.view", "finance.edit");
        var today = DateOnly.FromDateTime(Hoje);
        var gateway = await GatewayAsync(owner);
        var bank = await BankAccountAsync(owner, "341");

        // CA 1: a conta de gateway entra no saldo e no consolidado.
        var before = await OkAsync(await owner.GetAsync($"{Accounts}/balances"));
        BalanceOf(before, gateway).Should().Be(1000m);
        var bankBefore = BalanceOf(before, bank);
        var consolidatedBefore = before.GetProperty("consolidated").GetDecimal();
        var cashBefore = (await OkAsync(await owner.GetAsync("/api/v1/finance/cash-flow?view=daily&days=1"))).GetProperty("currentBalance").GetDecimal();
        var dreBefore = (await OkAsync(await owner.GetAsync("/api/v1/finance/dre"))).GetProperty("rows").GetRawText();

        // CA 3: o repasse é a transferência de sempre (par de lançamentos).
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/finance/transfers")
        {
            Content = JsonContent.Create(new { fromAccountId = gateway, toAccountId = bank, amount = 400m, date = Iso(today), description = "Repasse do gateway", backdateReason = (string?)null }),
        };
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        var created = await owner.SendAsync(request);
        created.StatusCode.Should().Be(HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
        var transferId = (await JsonAsync(created)).GetProperty("id").GetGuid();
        var sides = await fixture.QueryAsync(fixture.Tenancy.TenantA, db => db.FinancialTransactions.AsNoTracking().Where(t => t.TransferId == transferId)
            .Select(t => new { t.Id, t.BankAccountId, t.Amount }).ToListAsync());
        sides.Should().HaveCount(2);
        var outSide = sides.Single(s => s.BankAccountId == gateway);
        var inSide = sides.Single(s => s.BankAccountId == bank);
        outSide.Amount.Should().Be(-400m);
        inSide.Amount.Should().Be(400m);

        // CA 2: o extrato por arquivo dos dois lados (CSV no gateway, OFX no banco).
        var csv = $"data;descricao;valor;id\r\n{Hoje:dd/MM/yyyy};Repasse para conta bancária;-400,00;SAQ-1\r\n";
        (await owner.PostAsync(Lines(gateway) + "/import-csv", Csv(csv, "repasse.csv"))).StatusCode.Should().Be(HttpStatusCode.OK);
        var ofx = OfxSamples.Sgml("0341", "1234567-8", [new("rep-1", today, 400m, "TED RECEBIDA GATEWAY", "CREDIT")]);
        var imported = await owner.PostAsync(Lines(bank) + "/import-ofx", new MultipartFormDataContent { { new ByteArrayContent(ofx), "file", "extrato.ofx" } });
        imported.StatusCode.Should().Be(HttpStatusCode.OK, await imported.Content.ReadAsStringAsync());
        var gatewayLine = await fixture.QueryAsync(fixture.Tenancy.TenantA, db => db.BankStatementLines.Where(l => l.BankAccountId == gateway).Select(l => l.Id).SingleAsync());
        var bankLine = await fixture.QueryAsync(fixture.Tenancy.TenantA, db => db.BankStatementLines.Where(l => l.BankAccountId == bank).Select(l => l.Id).SingleAsync());

        // Cada linha concilia com o seu lado da transferência, sem lançamento novo.
        await ReconcileAsync(editor, gateway, gatewayLine, outSide.Id);
        await ReconcileAsync(editor, bank, bankLine, inSide.Id);
        (await fixture.QueryAsync(fixture.Tenancy.TenantA, db => db.FinancialTransactions.CountAsync(t => t.BankAccountId == gateway || t.BankAccountId == bank))).Should().Be(2);
        (await fixture.QueryAsync(fixture.Tenancy.TenantA, db => db.BankStatementLines.CountAsync(l => (l.Id == gatewayLine || l.Id == bankLine) && l.Status == BemAqui.Finance.Domain.StatementLineStatus.Reconciled)))
            .Should().Be(2);

        // Sem dupla contagem: cada conta muda pelo valor, o consolidado e o caixa não mudam, a DRE fica igual.
        var after = await OkAsync(await owner.GetAsync($"{Accounts}/balances"));
        BalanceOf(after, gateway).Should().Be(600m);
        BalanceOf(after, bank).Should().Be(bankBefore + 400m);
        after.GetProperty("consolidated").GetDecimal().Should().Be(consolidatedBefore);
        (await OkAsync(await owner.GetAsync("/api/v1/finance/cash-flow?view=daily&days=1"))).GetProperty("currentBalance").GetDecimal().Should().Be(cashBefore);
        (await OkAsync(await owner.GetAsync($"/api/v1/finance/cash-flow?view=daily&days=1&bankAccountId={gateway}"))).GetProperty("currentBalance").GetDecimal().Should().Be(600m);
        (await OkAsync(await owner.GetAsync("/api/v1/finance/dre"))).GetProperty("rows").GetRawText().Should().Be(dreBefore);
    }
}
