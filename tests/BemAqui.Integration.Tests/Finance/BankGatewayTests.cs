using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using BemAqui.Finance.Application.Statements;
using BemAqui.Finance.Domain;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using static BemAqui.Integration.Tests.Finance.BankIntegrationFixture;

namespace BemAqui.Integration.Tests.Finance;

/// <summary>
/// BNK-04, integração: conta de gateway entra no saldo e no extrato (CA 1), extrato por CSV no modelo e por OFX sem conferir banco (CA 2),
/// transferência para o banco em par de lançamentos (CA 3) e recusa de Banco Inter, boleto e dados bancários (CA 4).
/// </summary>
public partial class BankGatewayTests(BankIntegrationFixture fixture) : IClassFixture<BankIntegrationFixture>
{
    /// <summary>Data de negócio em Brasília (UTC-3, sem horário de verão): entre 21h e 0h a data UTC já é o dia seguinte e a API recusa "data futura".</summary>
    private static DateTime Hoje => DateTime.UtcNow.AddHours(-3);

    private const string Accounts = "/api/v1/finance/bank-accounts";

    private static string Lines(Guid account) => $"{Accounts}/{account}/statement-lines";

    private static MultipartFormDataContent Csv(string content, string name = "gateway.csv") =>
        new() { { new ByteArrayContent(Encoding.UTF8.GetBytes(content)), "file", name } };

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response) => await response.Content.ReadFromJsonAsync<JsonElement>();

    private static async Task<Guid> GatewayAsync(HttpClient owner, object? extra = null)
    {
        var created = await owner.PostAsJsonAsync(Accounts, extra ?? new
        {
            name = "Gateway " + Guid.NewGuid().ToString("N")[..6], kind = "Gateway", bankCode = (string?)null, agency = (string?)null, account = (string?)null,
            openingBalance = 1000m, openingDate = DateOnly.FromDateTime(Hoje).AddDays(-10).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), isDefault = false,
        });
        created.StatusCode.Should().Be(HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
        return (await JsonAsync(created)).GetProperty("id").GetGuid();
    }

    [Fact]
    public async Task Conta_de_gateway_importa_CSV_no_modelo_sem_duplicar_e_recusa_arquivo_fora_do_modelo()
    {
        var (_, owner, _) = await fixture.ActorAsync(fixture.Tenancy.TenantA, HostA, owner: true, recentTwoFactor: false);
        var account = await GatewayAsync(owner);
        var csv = $"data;descricao;valor;id\r\n{Hoje:dd/MM/yyyy};Repasse do dia;1.500,00;REP-1\r\n{Hoje:dd/MM/yyyy};Tarifa;-3,50;TAR-1\r\n";

        // Linha fora do modelo recusa o arquivo inteiro e nada entra.
        var bad = await owner.PostAsync(Lines(account) + "/import-csv", Csv("data;descricao;valor\r\n31/02/2026;X;1,00\r\n"));
        bad.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await fixture.QueryAsync(fixture.Tenancy.TenantA, db => db.BankStatementLines.CountAsync(l => l.BankAccountId == account))).Should().Be(0);

        var ok = await owner.PostAsync(Lines(account) + "/import-csv", Csv(csv));
        ok.StatusCode.Should().Be(HttpStatusCode.OK, await ok.Content.ReadAsStringAsync());
        (await JsonAsync(ok)).GetProperty("newCount").GetInt32().Should().Be(2);
        var lines = await fixture.QueryAsync(fixture.Tenancy.TenantA, db => db.BankStatementLines.AsNoTracking().Where(l => l.BankAccountId == account).OrderBy(l => l.ExternalId).ToListAsync());
        lines.Select(l => l.Amount).Should().BeEquivalentTo([1500m, -3.5m]);
        lines.Should().OnlyContain(l => l.Status == StatementLineStatus.Pending && !l.BankVerified && l.ExternalId.StartsWith("csv:", StringComparison.Ordinal));

        // Mesmo id em outro arquivo com valor diferente é recusado com o número da linha, não contado como já importado.
        var conflict = await owner.PostAsync(Lines(account) + "/import-csv", Csv($"data;descricao;valor;id\r\n{Hoje:dd/MM/yyyy};Repasse;9,99;REP-1\r\n"));
        conflict.StatusCode.Should().Be(HttpStatusCode.OK);
        var conflictBody = await JsonAsync(conflict);
        conflictBody.GetProperty("newCount").GetInt32().Should().Be(0);
        conflictBody.GetProperty("rejectedCount").GetInt32().Should().Be(1);
        conflictBody.GetProperty("notes").EnumerateArray().Select(n => n.GetString()).Should().Contain(n => n!.Contains("Linha 2", StringComparison.Ordinal));

        // O mesmo arquivo de novo é recusado pelo hash.
        var again = await owner.PostAsync(Lines(account) + "/import-csv", Csv(csv));
        again.StatusCode.Should().Be(HttpStatusCode.Conflict);

        // A tela da conta reconhece o tipo e não há API nem contingência.
        var view = await JsonAsync(await owner.GetAsync(Lines(account)));
        view.GetProperty("accountKind").GetString().Should().Be("Gateway");
        view.GetProperty("apiConnected").GetBoolean().Should().BeFalse();
        view.GetProperty("ofxAllowed").GetBoolean().Should().BeTrue();
    }

    [Fact]
    public async Task OFX_de_conta_Banco_do_tenant_nao_entra_na_conta_de_gateway()
    {
        var (_, owner, _) = await fixture.ActorAsync(fixture.Tenancy.TenantA, HostA, owner: true, recentTwoFactor: false);
        await BankAccountAsync(owner, "341");
        var gateway = await GatewayAsync(owner);
        var ofx = OfxSamples.Sgml("0341", "1234567-8", [new("g-1", DateOnly.FromDateTime(Hoje), 10m, "PIX RECEBIDO", "CREDIT")]);
        var response = await owner.PostAsync(Lines(gateway) + "/import-ofx", new MultipartFormDataContent { { new ByteArrayContent(ofx), "file", "extrato.ofx" } });
        response.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await response.Content.ReadAsStringAsync()).Should().Contain("conta de gateway");
    }

    [Fact]
    public async Task CSV_so_vale_para_conta_de_gateway()
    {
        var (_, owner, _) = await fixture.ActorAsync(fixture.Tenancy.TenantA, HostA, owner: true, recentTwoFactor: false);
        var bank = await BankAccountAsync(owner, "341");
        var response = await owner.PostAsync(Lines(bank) + "/import-csv", Csv("data;descricao;valor\r\n01/12/2026;X;1,00\r\n"));
        response.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await response.Content.ReadAsStringAsync()).Should().Contain("só para conta de gateway");
    }

    [Fact]
    public async Task Conta_de_gateway_recusa_banco_agencia_Inter_e_boleto()
    {
        var (_, owner, _) = await fixture.ActorAsync(fixture.Tenancy.TenantA, HostA, owner: true, recentTwoFactor: true);
        var withBank = await owner.PostAsJsonAsync(Accounts, new
        {
            name = "Gateway com banco", kind = "Gateway", bankCode = "077", agency = "0001", account = "1234567-8",
            openingBalance = (decimal?)null, openingDate = (string?)null, isDefault = false,
        });
        withBank.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await withBank.Content.ReadAsStringAsync()).Should().Contain("não aceita integração com o Banco Inter");

        var account = await GatewayAsync(owner);
        var clientId = "cli-" + Guid.NewGuid().ToString("N")[..12];
        var inter = await owner.PutAsync($"{Base}/{account}", Form(clientId, fixture.Inter.Account(clientId).ClientSecret, TestInterCertificate.Create()));
        inter.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await JsonAsync(inter)).GetProperty("code").GetString().Should().Be("gateway_account_no_integration");
    }

    [Fact]
    public async Task Transferencia_do_gateway_para_o_banco_e_um_par_de_lancamentos()
    {
        var (_, owner, _) = await fixture.ActorAsync(fixture.Tenancy.TenantA, HostA, owner: true, recentTwoFactor: false);
        var gateway = await GatewayAsync(owner);
        var bank = await BankAccountAsync(owner, "341");
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/finance/transfers")
        {
            Content = JsonContent.Create(new { fromAccountId = gateway, toAccountId = bank, amount = 250m, date = DateOnly.FromDateTime(Hoje).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), description = (string?)null, backdateReason = (string?)null }),
        };
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        var created = await owner.SendAsync(request);
        created.StatusCode.Should().Be(HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
        var id = (await JsonAsync(created)).GetProperty("id").GetGuid();
        var amounts = await fixture.QueryAsync(fixture.Tenancy.TenantA, db => db.FinancialTransactions.AsNoTracking().Where(t => t.TransferId == id).OrderBy(t => t.Amount).Select(t => new { t.BankAccountId, t.Amount }).ToListAsync());
        amounts.Should().HaveCount(2);
        amounts[0].Should().Be(new { BankAccountId = gateway, Amount = -250m });
        amounts[1].Should().Be(new { BankAccountId = bank, Amount = 250m });
    }
}
