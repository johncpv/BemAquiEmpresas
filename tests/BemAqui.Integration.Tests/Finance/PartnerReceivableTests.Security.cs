using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using BemAqui.BuildingBlocks.Identity;
using BemAqui.Finance.Application;
using BemAqui.Finance.Application.PartnerReceivables;
using BemAqui.Finance.Contracts;
using BemAqui.Finance.Domain;
using BemAqui.Identity.Application;
using BemAqui.Identity.Domain;
using BemAqui.Integration.Tests.Tenancy;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Integration.Tests.Finance;

/// <summary>Revisão de segurança da INT-08b: boleto do título baixado (A1), pagamento em dobro na conferência (A2), valor e recebimento juntos (B1) e data retroativa (M2).</summary>
public partial class PartnerReceivableTests
{
    /// <summary>Pessoa de um grupo só com <c>finance.view</c> e <c>finance.edit</c> (sem <c>finance.approve</c>).</summary>
    private async Task<HttpClient> EditorAsync()
    {
        var (id, stamp) = await tenancy.SeedUserAsync(tenancy.TenantA, "ed" + Guid.NewGuid().ToString("N")[..10] + "@teste.com");
        await using (var scope = await ScopeAsync())
        {
            var db = scope.ServiceProvider.GetRequiredService<IIdentityDb>();
            var group = new Group { Name = "Conferência " + Guid.NewGuid().ToString("N")[..6], Description = "Teste" };
            db.Groups.Add(group);
            db.GroupModules.Add(new GroupModule { GroupId = group.Id, ModuleCode = "finance", Enabled = true });
            db.GroupPermissions.AddRange(new GroupGrant { GroupId = group.Id, ModuleCode = "finance", Action = "view" }, new GroupGrant { GroupId = group.Id, ModuleCode = "finance", Action = "edit" });
            db.UserGroups.Add(new UserGroup { UserId = id, GroupId = group.Id });
            await db.SaveChangesAsync();
            await scope.ServiceProvider.GetRequiredService<IPermissionService>().BumpAsync([id]);
        }

        var client = Factory.CreateClient();
        client.DefaultRequestHeaders.Host = HostA;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", TestTokens.Create(tenancy.TenantA.Id, HostA, userId: id, stamp: stamp));
        return client;
    }

    [Fact]
    public async Task Titulo_baixado_pelo_aplicativo_nao_entrega_boleto_e_o_pagamento_no_banco_cai_na_conferencia_que_pede_aprovacao()
    {
        var clientId = NewId("tit");
        var (app, _) = await AppAsync(clientId);
        var (party, contract) = await PartyAndContractAsync(app);
        var person = await PersonAsync();
        await AccountKeyAsync(clientId, person);
        var interClient = "tit-" + Guid.NewGuid().ToString("N")[..12];
        Inter.Account(interClient).ClientSecret = "segredo-titulo";
        var interAccount = await BankIntegrationFixture.BankAccountAsync(person);
        (await person.PutAsync($"{BankIntegrationFixture.Base}/{interAccount}", BankIntegrationFixture.Form(interClient, "segredo-titulo", TestInterCertificate.Create())))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        var id = NewId("fat");
        (await SendAsync(app, HttpMethod.Put, Base + id, Title(party, contract, 800m, collection: "erp"))).StatusCode.Should().Be(HttpStatusCode.Created);
        var receivable = await ReceivableAsync(id);
        var slip = await QueryAsync(db => db.BillingSlips.AsNoTracking().SingleAsync(s => s.ReceivableId == receivable.Id));
        await ProcessAsync(p => p.IssueAsync(slip.Id));
        (await BodyAsync(await app.GetAsync(Base + id), HttpStatusCode.OK)).GetProperty("slip").GetProperty("digitableLine").GetString().Should().NotBeNullOrEmpty();

        // B1: valor novo e recebimento no mesmo envio: 422, nada muda.
        var mixed = await BodyAsync(await SendAsync(app, HttpMethod.Put, Base + id, Title(party, contract, 900m, collection: "erp", settlement: Paid(900m))), HttpStatusCode.UnprocessableEntity);
        mixed.GetProperty("detail").GetString().Should().Be(PartnerReceivableService.SettlementWithAmountChangeMessage);
        (await ReceivableAsync(id)).Should().Match<Receivable>(r => r.Amount == 800m && r.PaidAmount == 0m);

        // B1: vencimento novo com o recebimento: o boleto é cancelado só como "pago por outro meio", sem reemissão.
        var settled = await BodyAsync(await SendAsync(app, HttpMethod.Put, Base + id, Title(party, contract, 800m, due: Today.AddDays(20), collection: "erp", settlement: Paid(800m))),
            HttpStatusCode.OK);
        settled.GetProperty("status").GetString().Should().Be("paid");
        (await QueryAsync(db => db.BillingSlips.AsNoTracking().SingleAsync(s => s.Id == slip.Id))).CancelReason.Should().Be(BillingSlipCancelReason.SettledOtherMeans);
        (await PartnerAsync(id)).ReissuePending.Should().BeFalse();

        // A1: título baixado pelo aplicativo: o GET não traz linha digitável, Pix nem PDF, e o PDF responde 404.
        var view = (await BodyAsync(await app.GetAsync(Base + id), HttpStatusCode.OK)).GetProperty("slip");
        view.GetProperty("digitableLine").ValueKind.Should().Be(JsonValueKind.Null);
        view.GetProperty("pixCopyPaste").ValueKind.Should().Be(JsonValueKind.Null);
        view.GetProperty("pdfUrl").ValueKind.Should().Be(JsonValueKind.Null);
        (await app.GetAsync(Base + id + "/pdf")).StatusCode.Should().Be(HttpStatusCode.NotFound);

        // A2: o boleto é pago no banco depois da baixa pelo aplicativo (aviso do Inter): conferência com a mensagem da baixa do aplicativo.
        await using (var scope = await ScopeAsync())
        {
            var paid = new BankSlip("req", null, BankSlipSituation.Paid, new BillingSlipBankData(null, null, null, null), "{}", 800m, Today);
            var result = await scope.ServiceProvider.GetRequiredService<BankPaymentService>().ApplyAsync(slip.Id, paid, BankPaymentOrigin.Reconcile);
            result.Outcome.Should().Be(BankPaymentOutcome.PendingReview);
        }

        var review = await QueryAsync(db => db.BillingSlips.AsNoTracking().SingleAsync(s => s.Id == slip.Id));
        review.Status.Should().Be(BillingSlipStatus.PaidPendingReview);
        review.ReviewReason.Should().Be(BankPaymentService.PartnerAppDivergence("Parceiro " + clientId, Today));
        (await QueryAsync(db => db.Notifications.CountAsync(n => n.Type == BankPaymentService.ReviewNotification && n.Link == BankPaymentService.ReviewLink(slip.Id)
            && n.Title.Contains("depois da baixa pelo aplicativo")))).Should().BeGreaterThan(0, "quem aprova também é avisado");

        // A2b: "Registrar só a entrada" sem finance.approve: 403; com, conferido.
        var editor = await EditorAsync();
        var draft = await BodyAsync(await editor.GetAsync($"/api/v1/finance/billing-slips/{slip.Id}/review"), HttpStatusCode.OK);
        var keepOpen = draft.GetProperty("options").EnumerateArray().Single();
        (keepOpen.GetProperty("decision").GetString(), keepOpen.GetProperty("requiresApproval").GetBoolean(), keepOpen.GetProperty("allowed").GetBoolean())
            .Should().Be((BankPaymentDecision.KeepOpen, true, false));
        var version = draft.GetProperty("payment").GetProperty("version").GetUInt32();
        (await editor.PostAsJsonAsync($"/api/v1/finance/billing-slips/{slip.Id}/review", new { decision = BankPaymentDecision.KeepOpen, version }))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await person.PostAsJsonAsync($"/api/v1/finance/billing-slips/{slip.Id}/review", new { decision = BankPaymentDecision.KeepOpen, version }))
            .StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Recebimento_retroativo_ou_acima_do_limite_do_dia_avisa_o_Proprietario()
    {
        var clientId = NewId("tit");
        var (app, _) = await AppAsync(clientId);
        var (party, contract) = await PartyAndContractAsync(app);
        var person = await PersonAsync();
        await AccountKeyAsync(clientId, person);
        var id = NewId("fat");

        // INT-18 CA 21: o aviso do volume do dia (M1b) vale com o teto de baixas desligado; ligado, a baixa de R$ 60.000,00 esperaria aprovação.
        await QueryAsync(db => db.PartnerAccountSettings.Where(s => s.ClientId == clientId).ExecuteUpdateAsync(u => u.SetProperty(s => s.LimitEnabled, false)));

        // M2: data paga mais antiga que o limite da FIN-01 (7 dias); M1b: R$ 60.000,00 no dia passa do padrão de R$ 50.000,00.
        var body = new
        {
            partyExternalId = party, contractExternalId = contract, category = "saas", issueDate = Iso(Today.AddDays(-15)), dueDate = Iso(Today.AddDays(10)), amount = 60_000m,
            collection = "none", settlement = Paid(60_000m, Today.AddDays(-10)),
        };
        (await SendAsync(app, HttpMethod.Put, Base + id, body)).StatusCode.Should().Be(HttpStatusCode.Created);
        var receivable = await ReceivableAsync(id);
        (await QueryAsync(db => db.Notifications.CountAsync(n => n.Type == ReceivableService.NotificationType && n.Link == "/app/financeiro/receber/" + receivable.Id
            && n.Title.Contains("informada pelo aplicativo")))).Should().BeGreaterThan(0, "baixa retroativa avisa o Proprietário, como a manual");
        (await QueryAsync(db => db.Notifications.CountAsync(n => n.Type == PartnerReceivableService.DailyVolumeNotification && n.Title.Contains("Parceiro " + clientId))))
            .Should().BeGreaterThan(0, "volume do dia acima do limite avisa o Proprietário");
    }
}
