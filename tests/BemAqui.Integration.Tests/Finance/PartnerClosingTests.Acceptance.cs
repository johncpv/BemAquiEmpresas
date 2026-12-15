using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using BemAqui.BuildingBlocks.Identity;
using BemAqui.BuildingBlocks.Modules;
using BemAqui.BuildingBlocks.Persistence;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Commercial.Domain;
using BemAqui.Finance.Application;
using BemAqui.Finance.Contracts;
using BemAqui.Finance.Domain;
using BemAqui.Host.Persistence;
using BemAqui.Identity.Domain;
using BemAqui.Integration.Tests.Tenancy;
using BemAqui.Platform.Application.Modules;
using BemAqui.Platform.Domain;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Integration.Tests.Finance;

/// <summary>
/// INT-09b: aceite e recusa do fechamento pela tela (<c>finance.approve</c>, nunca pelo aplicativo), trava da competência, lançamentos no DRE e no resultado do contrato,
/// ajuste de competência anterior, avisos ao aplicativo (outbox), idempotência, concorrência, saldo de abertura dos adiantamentos e isolamento.
/// </summary>
public partial class PartnerClosingTests
{
    private const string Screen = "/api/v1/finance/partner-closings";

    /// <summary>Usuário do tenant: o Proprietário ou um grupo próprio com o Financeiro e as ações dadas.</summary>
    private async Task<HttpClient> UserAsync(Tenant tenant, string host, bool owner, params string[] financeActions)
    {
        var (id, stamp) = await tenancy.SeedUserAsync(tenant, "ace" + Guid.NewGuid().ToString("N")[..10] + "@teste.com");
        var info = (await Factory.Services.GetRequiredService<ITenantDirectory>().FindAsync(tenant.Id))!;
        await using (var scope = await Factory.Services.GetRequiredService<ITenantScopeFactory>().CreateScopeAsync(info))
        {
            var db = scope.ServiceProvider.GetRequiredService<TenantDbContext>();
            Guid groupId;
            if (owner)
            {
                groupId = await db.Groups.Where(g => g.SeedKey == Group.OwnerSeedKey).Select(g => g.Id).SingleAsync();
            }
            else
            {
                var group = new Group { Name = "Fechamentos " + Guid.NewGuid().ToString("N")[..6], Description = "INT-09b" };
                db.Groups.Add(group);
                db.GroupModules.Add(new GroupModule { GroupId = group.Id, ModuleCode = "finance", Enabled = true });
                foreach (var action in financeActions)
                {
                    db.GroupPermissions.Add(new GroupGrant { GroupId = group.Id, ModuleCode = "finance", Action = action });
                }

                groupId = group.Id;
            }

            db.UserGroups.Add(new UserGroup { UserId = id, GroupId = groupId });
            await db.SaveChangesAsync();
            await scope.ServiceProvider.GetRequiredService<IPermissionService>().BumpAsync([id]);
        }

        var client = Factory.CreateClient();
        client.DefaultRequestHeaders.Host = host;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", TestTokens.Create(tenant.Id, host, userId: id, stamp: stamp));
        return client;
    }

    private Task<HttpClient> OwnerAsync() => UserAsync(tenancy.TenantA, HostA, owner: true);

    private Task<Guid> ClosingIdAsync(string externalId) => QueryAsync(db => db.PartnerPeriodClosings.Where(c => c.ExternalId == externalId).Select(c => c.Id).SingleAsync());

    private static Task<HttpResponseMessage> AcceptAsync(HttpClient client, Guid id, decimal? result, bool confirm = false, string? key = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, $"{Screen}/{id}/accept") { Content = JsonContent.Create(new { result, confirmInactiveContracts = confirm }) };
        request.Headers.Add("Idempotency-Key", key ?? Guid.NewGuid().ToString());
        return client.SendAsync(request);
    }

    private static Task<HttpResponseMessage> RejectAsync(HttpClient client, Guid id, string? reason) =>
        SendAsync(client, HttpMethod.Post, $"{Screen}/{id}/reject", new { reason });

    private Task<int> OutboxAsync(string type, Guid closingId) => QueryAsync(async db =>
        (await db.OutboxMessages.AsNoTracking().Where(m => m.Type.EndsWith(type)).Select(m => m.Payload).ToListAsync())
        .Count(p => p.Contains(closingId.ToString(), StringComparison.OrdinalIgnoreCase)));

    private Task<Guid> ClosingAccountAsync(string clientId) =>
        QueryAsync(db => db.PartnerAccountRules.Where(r => r.ClientId == clientId && r.Path == PartnerMapPath.Closing && r.LineType == "receita").Select(r => r.AccountId).SingleAsync());

    private static string Day(DateOnly date) => date.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

    private static async Task<JsonElement> DreAsync(HttpClient client, int monthsAgo) =>
        await BodyAsync(await client.GetAsync($"/api/v1/finance/dre?from={Day(MonthStart(monthsAgo))}&to={Day(MonthStart(monthsAgo))}"), HttpStatusCode.OK);

    private static decimal AdvancesRow(JsonElement report) =>
        report.GetProperty("rows").EnumerateArray().Single(r => r.GetProperty("key").GetString() == "memo:Advances").GetProperty("values")[0].GetDecimal();

    [Fact]
    public async Task Aceite_pelo_financeiro_lanca_no_DRE_e_no_resultado_do_contrato_trava_a_competencia_e_avisa_o_aplicativo()
    {
        var clientId = NewId("aceite");
        var app = await AppAsync(clientId);
        var contract = await ContractAsync(app);
        var externalId = NewId("fechamento");
        (await PostAsync(app, Closing(externalId, Month(2), contract, revenue: 1000.10m, fee: 50.05m))).StatusCode.Should().Be(HttpStatusCode.Created);
        var id = await ClosingIdAsync(externalId);
        var owner = await OwnerAsync();
        var account = await ClosingAccountAsync(clientId);

        (await BodyAsync(await AcceptAsync(owner, id, 900m), HttpStatusCode.UnprocessableEntity)).GetProperty("errors").TryGetProperty("result", out _)
            .Should().BeTrue("o resultado confirmado precisa ser o do fechamento");
        var key = Guid.NewGuid().ToString();
        var accepted = await BodyAsync(await AcceptAsync(owner, id, 950.05m, key: key), HttpStatusCode.OK);
        accepted.GetProperty("status").GetString().Should().Be("Accepted");
        accepted.GetProperty("entries").GetInt32().Should().Be(2);

        // Idempotência: a mesma chave repete a resposta sem lançar de novo; outra chave é o aceite duplo (409 com quem decidiu).
        (await AcceptAsync(owner, id, 950.05m, key: key)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await BodyAsync(await AcceptAsync(owner, id, 950.05m), HttpStatusCode.Conflict)).GetProperty("code").GetString().Should().Be("concurrency_conflict");
        var entries = await QueryAsync(db => db.PartnerClosingEntries.AsNoTracking().Where(e => e.ClosingId == id).ToListAsync());
        entries.Should().HaveCount(2).And.OnlyContain(e => e.Kind == PartnerClosingEntryKind.Result && e.Competence == MonthStart(2) && e.AccountId == account);
        entries.Sum(e => e.Amount).Should().Be(950.05m, "receita menos taxa, em decimal e sem arredondar");
        var closing = await QueryAsync(db => db.PartnerPeriodClosings.AsNoTracking().SingleAsync(c => c.Id == id));
        (closing.Status, closing.AutoAccepted, closing.DecidedBy is not null).Should().Be((PartnerClosingStatus.Accepted, false, true));

        // Aviso ao aplicativo (outbox → period_closing.accepted só para ele) e a leitura dele já mostra aceito.
        (await OutboxAsync(nameof(PartnerPeriodClosingAccepted), id)).Should().Be(1);
        (await BodyAsync(await app.GetAsync(Closings + "/" + externalId), HttpStatusCode.OK)).GetProperty("status").GetString().Should().Be("accepted");

        // Trava da competência (CA 4): novo fechamento e lote no mês aceito respondem period_closed.
        (await BodyAsync(await PostAsync(app, Closing(NewId("fechamento"), Month(2), contract)), HttpStatusCode.Conflict)).GetProperty("code").GetString().Should().Be("period_closed");
        await using (var scope = await ScopeAsync())
        {
            var locks = scope.ServiceProvider.GetRequiredService<IPartnerPeriodLocks>();
            (await locks.IsClosedAsync(closing.AppId, MonthStart(2).AddDays(20))).Should().BeTrue();
            (await locks.IsClosedAsync(closing.AppId, MonthStart(1).AddDays(1))).Should().BeFalse("o mês seguinte segue aberto");
            (await locks.IsClosedAsync(Guid.NewGuid(), MonthStart(2))).Should().BeFalse("a trava é por aplicativo");
        }

        // DRE: a linha da conta do mapa mostra o resultado na competência e o drill-down leva ao fechamento.
        var dre = await DreAsync(owner, 2);
        dre.GetProperty("rows").EnumerateArray().Single(r => r.TryGetProperty("accountId", out var a) && a.ValueKind == JsonValueKind.String && a.GetGuid() == account)
            .GetProperty("total").GetDecimal().Should().Be(950.05m);
        var cell = await BodyAsync(await owner.GetAsync($"/api/v1/finance/dre/cells?accountId={account}&month={Day(MonthStart(2))}&from={Day(MonthStart(2))}&to={Day(MonthStart(2))}"),
            HttpStatusCode.OK);
        cell.GetProperty("total").GetDecimal().Should().Be(950.05m);
        var items = cell.GetProperty("items").EnumerateArray().ToList();
        items.Should().OnlyContain(i => i.GetProperty("kind").GetString() == "PartnerClosing" && i.GetProperty("link").GetString() == "/app/financeiro/fechamentos/" + id);
        items.Sum(i => i.GetProperty("amount").GetDecimal()).Should().Be(950.05m, "a soma dos itens é a célula");

        // Resultado do contrato (EXE-07): a parte do aplicativo, por competência.
        var contractId = await QueryAsync(db => db.PartnerPeriodClosingContracts.Where(c => c.ClosingId == id).Select(c => c.ContractId).SingleAsync());
        var result = await BodyAsync(await owner.GetAsync($"/api/v1/contracts/{contractId}/result"), HttpStatusCode.OK);
        var closings = result.GetProperty("closings");
        (closings.GetProperty("revenue").GetDecimal(), closings.GetProperty("fees").GetDecimal(), closings.GetProperty("result").GetDecimal()).Should().Be((1000.10m, 50.05m, 950.05m));
        closings.GetProperty("items")[0].GetProperty("competence").GetString().Should().Be(Month(2));
    }

    [Fact]
    public async Task Aplicativo_e_quem_so_ve_nao_aceitam_e_outro_tenant_recebe_404()
    {
        var app = await AppAsync(NewId("segrega"));
        var contract = await ContractAsync(app);
        var externalId = NewId("fechamento");
        (await PostAsync(app, Closing(externalId, Month(2), contract))).StatusCode.Should().Be(HttpStatusCode.Created);
        var id = await ClosingIdAsync(externalId);

        var byApp = await AcceptAsync(app, id, 950m);
        byApp.IsSuccessStatusCode.Should().BeFalse("o token do aplicativo nunca aceita o próprio fechamento");
        ((int)byApp.StatusCode).Should().BeOneOf(401, 403, 404);
        var viewer = await UserAsync(tenancy.TenantA, HostA, owner: false, "view");
        (await AcceptAsync(viewer, id, 950m)).StatusCode.Should().Be(HttpStatusCode.Forbidden, "aceitar é finance.approve");
        (await RejectAsync(viewer, id, "Não confere")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var approver = await UserAsync(tenancy.TenantA, HostA, owner: false, "view", "approve");
        (await AcceptAsync(approver, Guid.NewGuid(), 950m)).StatusCode.Should().Be(HttpStatusCode.NotFound);

        // Outro tenant: o mesmo id responde 404, igual ao inexistente.
        await using (var scope = Factory.Services.CreateAsyncScope())
        {
            (await scope.ServiceProvider.GetRequiredService<TenantModuleService>().SaveAsync(tenancy.TenantB.Id, [new ModuleReleaseChange("finance", true)], null, null))
                .IsSuccess.Should().BeTrue();
            Factory.Services.GetRequiredService<ITenantResolver>().Invalidate();
        }

        var other = await UserAsync(tenancy.TenantB, "b.localhost", owner: true);
        (await AcceptAsync(other, id, 950m)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await RejectAsync(other, id, "Não confere")).StatusCode.Should().Be(HttpStatusCode.NotFound);

        (await QueryAsync(db => db.PartnerPeriodClosings.Where(c => c.Id == id).Select(c => c.Status).SingleAsync())).Should().Be(PartnerClosingStatus.AwaitingAcceptance);
        (await QueryAsync(db => db.PartnerClosingEntries.CountAsync(e => e.ClosingId == id))).Should().Be(0);

        (await AcceptAsync(approver, id, 950m)).StatusCode.Should().Be(HttpStatusCode.OK, "quem tem finance.approve aceita, mesmo fora do Proprietário");
    }

    [Fact]
    public async Task Recusa_com_motivo_nao_lanca_avisa_o_aplicativo_e_libera_novo_envio_da_competencia()
    {
        var app = await AppAsync(NewId("recusa"));
        var contract = await ContractAsync(app);
        var externalId = NewId("fechamento");
        (await PostAsync(app, Closing(externalId, Month(2), contract))).StatusCode.Should().Be(HttpStatusCode.Created);
        var id = await ClosingIdAsync(externalId);
        var owner = await OwnerAsync();

        (await BodyAsync(await RejectAsync(owner, id, "  "), HttpStatusCode.UnprocessableEntity)).GetProperty("errors").TryGetProperty("reason", out _).Should().BeTrue();
        (await BodyAsync(await RejectAsync(owner, id, "Contato: fulano@email.com"), HttpStatusCode.UnprocessableEntity)).GetProperty("code").GetString()
            .Should().Be("personal_data_not_allowed", "o motivo vai para o aplicativo");
        (await BodyAsync(await RejectAsync(owner, id, "Receita de março diverge do extrato"), HttpStatusCode.OK)).GetProperty("status").GetString().Should().Be("Rejected");
        (await BodyAsync(await AcceptAsync(owner, id, 950m), HttpStatusCode.Conflict)).GetProperty("code").GetString().Should().Be("concurrency_conflict");

        (await QueryAsync(db => db.PartnerClosingEntries.CountAsync(e => e.ClosingId == id))).Should().Be(0, "recusado não entra no DRE");
        (await OutboxAsync(nameof(PartnerPeriodClosingRejected), id)).Should().Be(1);
        var read = await BodyAsync(await app.GetAsync(Closings + "/" + externalId), HttpStatusCode.OK);
        read.GetProperty("status").GetString().Should().Be("rejected");

        await using (var scope = await ScopeAsync())
        {
            var detail = (await scope.ServiceProvider.GetRequiredService<PartnerClosingService>().DetailAsync(id)).Value;
            detail.Decision!.RejectionReason.Should().Be("Receita de março diverge do extrato");
        }

        (await PostAsync(app, Closing(NewId("fechamento"), Month(2), contract))).StatusCode.Should().Be(HttpStatusCode.Created, "a competência recusada recebe novo envio");
    }

    [Fact]
    public async Task Aceite_duplo_simultaneo_tem_um_vencedor_e_aceite_contra_novo_envio_nunca_deixa_dois_fechamentos()
    {
        var app = await AppAsync(NewId("corrida"));
        var contract = await ContractAsync(app);
        var externalId = NewId("fechamento");
        (await PostAsync(app, Closing(externalId, Month(3), contract))).StatusCode.Should().Be(HttpStatusCode.Created);
        var id = await ClosingIdAsync(externalId);
        var one = await OwnerAsync();
        var two = await OwnerAsync();

        var both = await Task.WhenAll(AcceptAsync(one, id, 950m), AcceptAsync(two, id, 950m));
        both.Select(r => r.StatusCode).Should().BeEquivalentTo([HttpStatusCode.OK, HttpStatusCode.Conflict]);
        (await QueryAsync(db => db.PartnerClosingEntries.CountAsync(e => e.ClosingId == id))).Should().Be(2, "um aceite só lança uma vez");

        // Aceite × novo envio da mesma competência: um vence; nunca ficam dois fechamentos ativos no mês.
        var second = NewId("fechamento");
        (await PostAsync(app, Closing(second, Month(2), contract))).StatusCode.Should().Be(HttpStatusCode.Created);
        var secondId = await ClosingIdAsync(second);
        var race = await Task.WhenAll(AcceptAsync(one, secondId, 950m), PostAsync(app, Closing(NewId("fechamento"), Month(2), contract)));
        race[0].StatusCode.Should().Be(HttpStatusCode.OK);
        (await BodyAsync(race[1], HttpStatusCode.Conflict)).GetProperty("code").GetString().Should().BeOneOf("closing_pending", "period_closed");
        (await QueryAsync(db => db.PartnerPeriodClosings.CountAsync(c => c.ClientId == db.PartnerPeriodClosings.Where(x => x.Id == secondId).Select(x => x.ClientId).Single()
            && c.Competence == MonthStart(2)))).Should().Be(1);
    }

    [Fact]
    public async Task Contrato_cancelado_depois_do_envio_exige_confirmacao_e_ajuste_lanca_na_competencia_do_envio_com_a_origem()
    {
        var app = await AppAsync(NewId("inativo"));
        var contract = await ContractAsync(app);
        var owner = await OwnerAsync();
        var first = NewId("fechamento");
        (await PostAsync(app, Closing(first, Month(3), contract))).StatusCode.Should().Be(HttpStatusCode.Created);
        (await AcceptAsync(owner, await ClosingIdAsync(first), 950m)).StatusCode.Should().Be(HttpStatusCode.OK);

        var adjusting = NewId("fechamento");
        var body = new
        {
            externalId = adjusting,
            competence = Month(2),
            lines = new object[]
            {
                new { contractExternalId = contract, type = "receita", amount = 100m },
                new { contractExternalId = contract, type = "ajuste", amount = -20m, adjustsCompetence = Month(3) },
            },
            totals = new { byType = new Dictionary<string, decimal> { ["receita"] = 100m, ["ajuste"] = -20m }, contracts = 1, lines = 2, result = 80m },
        };
        (await PostAsync(app, body)).StatusCode.Should().Be(HttpStatusCode.Created);
        var id = await ClosingIdAsync(adjusting);
        var contractId = await QueryAsync(db => db.PartnerPeriodClosingContracts.Where(c => c.ClosingId == id).Select(c => c.ContractId).SingleAsync());
        await QueryAsync(db => db.Set<Contract>().Where(c => c.Id == contractId).ExecuteUpdateAsync(s => s.SetProperty(c => c.Status, ContractStatus.Cancelled)));

        var warned = await BodyAsync(await AcceptAsync(owner, id, 80m), HttpStatusCode.Conflict);
        warned.GetProperty("code").GetString().Should().Be("closing_contracts_inactive", "decisão do PO (pendente): sem a confirmação nada entra no contrato cancelado");
        warned.GetProperty("contracts")[0].GetProperty("status").GetString().Should().Be("cancelled");
        (await QueryAsync(db => db.PartnerClosingEntries.CountAsync(e => e.ClosingId == id))).Should().Be(0);

        (await AcceptAsync(owner, id, 80m, confirm: true)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await QueryAsync(db => db.PartnerPeriodClosings.Where(c => c.Id == id).Select(c => c.InactiveContractsConfirmed).SingleAsync())).Should().BeTrue();
        var adjustment = await QueryAsync(db => db.PartnerClosingEntries.SingleAsync(e => e.ClosingId == id && e.LineType == "ajuste"));
        (adjustment.Competence, adjustment.AdjustsCompetence, adjustment.Amount).Should().Be((MonthStart(2), MonthStart(3), -20m), "ajuste entra na competência do envio, com a origem");

        var result = await BodyAsync(await owner.GetAsync($"/api/v1/contracts/{contractId}/result"), HttpStatusCode.OK);
        var closings = result.GetProperty("closings");
        closings.GetProperty("result").GetDecimal().Should().Be(950m + 80m);
        closings.GetProperty("adjustments").GetDecimal().Should().Be(-20m);
        closings.GetProperty("items").EnumerateArray().Should().Contain(i => i.GetProperty("adjustsCompetences").EnumerateArray().Any(c => c.GetString() == Month(3)));
    }

    [Fact]
    public async Task Saldo_de_abertura_desconhecido_recusa_ate_ser_informado_e_o_aceite_baixa_os_adiantamentos()
    {
        var clientId = NewId("abertura");
        var app = await AppAsync(clientId);
        var contract = await ContractAsync(app);
        var owner = await OwnerAsync();
        object Advances(decimal opening) => new
        {
            opening, topups = 0m, consumed = 30m, closing = opening - 30m,
            byContract = new[] { new { contractExternalId = contract, opening, topups = 0m, consumed = 30m, closing = opening - 30m } },
        };

        var refused = await BodyAsync(await PostAsync(app, Closing(NewId("fechamento"), Month(2), contract, advances: Advances(100m))), HttpStatusCode.UnprocessableEntity);
        refused.GetProperty("contracts")[0].GetProperty("reasons")[0].GetProperty("code").GetString().Should().Be("advances_opening_missing", "decisão do PO: falha fechada");

        // Isolamento: contrato de outro aplicativo e aplicativo desconhecido respondem o mesmo 404.
        var otherApp = await AppAsync(NewId("outro"));
        var foreign = await ContractAsync(otherApp);
        var notMine = await SendAsync(owner, HttpMethod.Put, Screen + "/advance-openings", new { clientId, contractExternalId = foreign, amount = 100m, competence = Month(3) });
        var unknown = await SendAsync(owner, HttpMethod.Put, Screen + "/advance-openings", new { clientId = "nao-existe", contractExternalId = contract, amount = 100m, competence = Month(3) });
        (notMine.StatusCode, unknown.StatusCode).Should().Be((HttpStatusCode.NotFound, HttpStatusCode.NotFound));
        (await notMine.Content.ReadAsStringAsync()).Should().Contain("Aplicativo ou contrato não encontrado.");
        (await unknown.Content.ReadAsStringAsync()).Should().Contain("Aplicativo ou contrato não encontrado.");

        var saved = await BodyAsync(await SendAsync(owner, HttpMethod.Put, Screen + "/advance-openings", new { clientId, contractExternalId = contract, amount = 100m, competence = Month(3) }),
            HttpStatusCode.OK);
        saved.GetProperty("locked").GetBoolean().Should().BeFalse();
        (await PostAsync(app, Closing(NewId("fechamento"), Month(2), contract, advances: Advances(90m)))).StatusCode
            .Should().Be(HttpStatusCode.UnprocessableEntity, "o saldo informado pelo aplicativo precisa bater com o registrado");
        var externalId = NewId("fechamento");
        (await PostAsync(app, Closing(externalId, Month(2), contract, advances: Advances(100m)))).StatusCode.Should().Be(HttpStatusCode.Created);
        var id = await ClosingIdAsync(externalId);
        (await BodyAsync(await SendAsync(owner, HttpMethod.Put, Screen + "/advance-openings", new { clientId, contractExternalId = contract, amount = 90m, competence = Month(3) }),
            HttpStatusCode.Conflict)).GetProperty("code").GetString().Should().Be("advances_opening_pending", "revisão B1: o fechamento aguardando aceite já usou o saldo");

        var before = AdvancesRow(await DreAsync(owner, 2));
        (await AcceptAsync(owner, id, 950m)).StatusCode.Should().Be(HttpStatusCode.OK);
        var consumption = await QueryAsync(db => db.PartnerClosingEntries.SingleAsync(e => e.ClosingId == id && e.Kind == PartnerClosingEntryKind.AdvanceConsumption));
        consumption.Amount.Should().Be(-30m);
        consumption.AccountId.Should().BeNull("o consumo baixa o passivo; não é receita de novo");
        AdvancesRow(await DreAsync(owner, 2)).Should().Be(before - 30m, "o aceite baixa os adiantamentos do mês");

        (await BodyAsync(await SendAsync(owner, HttpMethod.Put, Screen + "/advance-openings", new { clientId, contractExternalId = contract, amount = 120m, competence = Month(3) }),
            HttpStatusCode.Conflict)).GetProperty("code").GetString().Should().Be("advances_opening_locked");
    }

    [Fact]
    public async Task Aceite_automatico_so_sem_aviso_e_so_o_proprietario_com_codigo_liga()
    {
        var approver = await UserAsync(tenancy.TenantA, HostA, owner: false, "view", "approve");
        (await BodyAsync(await approver.PutAsJsonAsync(Screen + "/auto-accept", new { enabled = true, seen = false }), HttpStatusCode.Forbidden)).GetProperty("code").GetString()
            .Should().Be("forbidden", "só o Proprietário liga");
        var owner = await OwnerAsync();
        (await BodyAsync(await owner.PutAsJsonAsync(Screen + "/auto-accept", new { enabled = true, seen = false }), HttpStatusCode.Forbidden)).GetProperty("code").GetString()
            .Should().Be(FinanceParametersService.TwoFactorRequiredCode, "exige o 2FA");

        await QueryAsync(async db =>
        {
            db.FinanceParameters.Add(new FinanceParameter { Key = PartnerClosingDecisionService.AutoAcceptKey, Value = 1, UpdatedAt = DateTimeOffset.UtcNow });
            return await db.SaveChangesAsync();
        });
        try
        {
            var clientId = NewId("auto");
            var app = await AppAsync(clientId);
            var contract = await ContractAsync(app);
            var appId = await AppIdAsync(clientId);
            var cash = new { received = 900m, passedThrough = 0m, fees = 50m };

            // Revisão M1: sem cashCheck não há conferência efetiva; omitir não pode levar ao aceite sozinho.
            var omitted = NewId("fechamento");
            (await BodyAsync(await PostAsync(app, Closing(omitted, Month(3), contract)), HttpStatusCode.Created)).GetProperty("status").GetString()
                .Should().Be("awaiting_acceptance", "sem cashCheck o aceite é de uma pessoa");
            (await RejectAsync(owner, await ClosingIdAsync(omitted), "Mande com a conferência de caixa")).StatusCode.Should().Be(HttpStatusCode.OK);

            // Caixa conferido com os lotes do mês, sem aviso: aceito na chegada.
            await AddBatchAsync(appId, clientId, MonthStart(3).AddDays(3), ("recebimento", 900m, null, false), ("taxa_gateway", 50m, null, false));
            var clean = NewId("fechamento");
            (await BodyAsync(await PostAsync(app, Closing(clean, Month(3), contract, cashCheck: cash)), HttpStatusCode.Created)).GetProperty("status").GetString().Should().Be("accepted");
            var closing = await QueryAsync(db => db.PartnerPeriodClosings.AsNoTracking().SingleAsync(c => c.ExternalId == clean));
            (closing.AutoAccepted, closing.DecidedBy).Should().Be((true, (Guid?)null));
            (await QueryAsync(db => db.PartnerClosingEntries.CountAsync(e => e.ClosingId == closing.Id))).Should().Be(2);
            (await OutboxAsync(nameof(PartnerPeriodClosingAccepted), closing.Id)).Should().Be(1);

            // Linha de ajuste (mexe em competência fechada): mesmo conferido, espera uma pessoa.
            await AddBatchAsync(appId, clientId, MonthStart(2).AddDays(3), ("recebimento", 900m, null, false), ("taxa_gateway", 50m, null, false));
            var adjusting = new
            {
                externalId = NewId("fechamento"),
                competence = Month(2),
                lines = new object[]
                {
                    new { contractExternalId = contract, type = "receita", amount = 100m },
                    new { contractExternalId = contract, type = "ajuste", amount = -20m, adjustsCompetence = Month(3) },
                },
                totals = new { byType = new Dictionary<string, decimal> { ["receita"] = 100m, ["ajuste"] = -20m }, contracts = 1, lines = 2, result = 80m },
                cashCheck = cash,
            };
            (await BodyAsync(await PostAsync(app, adjusting), HttpStatusCode.Created)).GetProperty("status").GetString()
                .Should().Be("awaiting_acceptance", "com ajuste, o aceite é de uma pessoa");
        }
        finally
        {
            await QueryAsync(db => db.FinanceParameters.Where(p => p.Key == PartnerClosingDecisionService.AutoAcceptKey).ExecuteDeleteAsync());
        }
    }
}
