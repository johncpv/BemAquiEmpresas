using System.Net;
using System.Text.Json;
using BemAqui.BuildingBlocks.Time;
using BemAqui.Commercial.Domain;
using BemAqui.Finance.Contracts;
using BemAqui.Finance.Domain;
using BemAqui.Host.Persistence;
using BemAqui.Integration.Tests.Finance;
using BemAqui.Platform.Domain;
using BemAqui.SharedKernel;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Integration.Tests.Commercial;

/// <summary>
/// EXE-07 com PostgreSQL real: o resultado do contrato soma marcos e assinatura (título migrado conta uma vez), o custo do projeto pelo cálculo do DSH-02 e a margem
/// prevista × atual batem com a planilha abaixo; sem <c>projects.view_cost</c> não sai custo, sem <c>finance.view</c> 403, contrato de outro tenant 404 e o
/// contrato só de marcos da Konebras (tenant B) sai sem assinatura e sem MRR.
/// <code>
/// Marcos     contratada 100.000 + aditivo 10.000 = 110.000 · T1 50.000 pago · T2 30.000 com 10.000 pago, vencido · T3 30.000 previsto
///            faturada 80.000 · recebida 60.000 · a receber 20.000 · vencida 20.000
/// Assinatura S1 1.000 pago · S2 1.000 vencido · S3 1.000 cancelado · T1 migrado (conta como marco)
///            contratada 2.000 · faturada 2.000 · recebida 1.000 · a receber 1.000 · vencida 1.000
/// Custo      orçado Material 40.000 + Mão de obra 20.000 = 60.000 · realizado Material 30.000 + Mão de obra 25.000 = 55.000 · projetado 40.000 + 25.000 = 65.000
/// Margem     prevista 112.000 − 60.000 = 52.000 (46,4286%) · atual 112.000 − 65.000 = 47.000 (41,9643%) · desvio −4,4643 pp
/// </code>
/// </summary>
public sealed class ContractResultTests(SubscriptionAdjustmentFixture fixture) : IClassFixture<SubscriptionAdjustmentFixture>
{
    private static DateOnly Today => BusinessTime.Today(TimeProvider.System);

    private static async Task<JsonElement> OkAsync(HttpClient client, string url)
    {
        var response = await client.GetAsync(url);
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.OK, body);
        return JsonDocument.Parse(body).RootElement.Clone();
    }

    private static void Revenue(JsonElement block, decimal contracted, decimal billed, decimal received, decimal receivable, decimal overdue) =>
        (block.GetProperty("contracted").GetDecimal(), block.GetProperty("billed").GetDecimal(), block.GetProperty("received").GetDecimal(),
            block.GetProperty("receivable").GetDecimal(), block.GetProperty("overdue").GetDecimal())
        .Should().Be((contracted, billed, received, receivable, overdue));

    /// <summary>Orçamento aprovado e contrato do cliente; com <paramref name="project"/>, o projeto com orçado e razão do cabeçalho.</summary>
    private static (Contract Contract, Project? Project) Contract(TenantDbContext db, Guid party, decimal value, bool project)
    {
        var now = DateTimeOffset.UtcNow;
        var quote = new Quote { Number = "ORC-E7-" + Guid.NewGuid().ToString("N")[..8], PartyId = party, Status = QuoteStatus.Approved, TotalPrice = value, CreatedAt = now };
        var contract = new Contract
        {
            Number = "CTR-E7-" + Guid.NewGuid().ToString("N")[..8], QuoteId = quote.Id, PartyId = party, SignedAt = Today.AddMonths(-4), TotalValue = value,
            RevenueAccountId = Guid.CreateVersion7(), CreatedAt = now,
        };
        db.AddRange(quote, contract);
        if (!project)
        {
            return (contract, null);
        }

        var p = new Project { Number = "PRJ-E7-" + Guid.NewGuid().ToString("N")[..8], ContractId = contract.Id, PartyId = party, Name = "Resultado do contrato", Status = ProjectStatus.InProgress, CreatedAt = now };
        db.Add(p);
        return (contract, p);
    }

    private static async Task<Receivable> TitleAsync(
        TenantDbContext db, Guid party, DocumentOrigin origin, Guid? contractId, decimal amount, decimal paid, ReceivableStatus status, DateOnly? due, Guid? originId = null)
    {
        var account = await db.Accounts.Where(a => a.Code == "1.1").Select(a => a.Id).SingleAsync();
        var receivable = new Receivable
        {
            Number = "E7-" + Guid.NewGuid().ToString("N")[..10], PartyId = party, AccountId = account, ContractId = contractId, Description = "Título do teste", Amount = amount,
            IssueDate = Today.AddMonths(-2), DueDate = due, Status = status, Origin = origin, OriginId = originId ?? Guid.CreateVersion7(), CreatedAt = DateTimeOffset.UtcNow,
        };
        db.Add(receivable);
        db.Entry(receivable).Property(r => r.PaidAmount).CurrentValue = paid;
        return receivable;
    }

    [Fact]
    public async Task Resultado_soma_marcos_e_assinatura_custo_e_margem_com_acesso_por_permissao()
    {
        var (_, owner) = await fixture.ActorAsync(fixture.TenantA, owner: true, recentTwoFactor: false);
        var party = await BillingSlipFixture.CustomerAsync(owner);
        var month = new DateOnly(Today.Year, Today.Month, 1);
        var contractId = await fixture.QueryAsync(fixture.TenantA, async db =>
        {
            var now = DateTimeOffset.UtcNow;
            var (contract, project) = Contract(db, party, 100_000m, project: true);
            db.Add(new ContractAmendment
            {
                ContractId = contract.Id, Number = 1, Description = "Aditivo do teste", ValueDelta = 10_000m, Status = AmendmentStatus.Approved, BudgetDeltas = "{}", ApprovedAt = now, CreatedAt = now,
            });
            db.AddRange(
                new ProjectBudget { ProjectId = project!.Id, CostType = CostType.Material, BudgetedAmount = 40_000m },
                new ProjectBudget { ProjectId = project.Id, CostType = CostType.Labor, BudgetedAmount = 20_000m });
            db.AddRange(
                new ProjectCost { ProjectId = project.Id, CostType = CostType.Material, Source = ProjectCostSource.StockIssue, SourceId = Guid.CreateVersion7(), Seq = 1, Amount = 30_000m, OccurredOn = Today.AddDays(-20), RecordedAt = now },
                new ProjectCost { ProjectId = project.Id, CostType = CostType.Labor, Source = ProjectCostSource.Labor, SourceId = Guid.CreateVersion7(), Seq = 1, Amount = 25_000m, OccurredOn = Today.AddDays(-10), RecordedAt = now });

            var t1 = await TitleAsync(db, party, DocumentOrigin.Contract, contract.Id, 50_000m, 50_000m, ReceivableStatus.Paid, Today.AddDays(-40));
            await TitleAsync(db, party, DocumentOrigin.Contract, contract.Id, 30_000m, 10_000m, ReceivableStatus.PartiallyPaid, Today.AddDays(-5));
            await TitleAsync(db, party, DocumentOrigin.Contract, contract.Id, 30_000m, 0m, ReceivableStatus.Planned, null);

            var sub = ContractSubscription.From(contract.Id, party, null, null, "Plano do teste", SubscriptionTerms.Defaults(1_000m, 10), now);
            sub.Activate(Today.AddMonths(-3));
            db.Add(sub);
            async Task SubscriptionTitleAsync(DateOnly competence, decimal paid, ReceivableStatus status, DateOnly due)
            {
                var invoice = SubscriptionInvoice.Extra(sub.Id, party, competence, isFee: false, 1_000m, due, now);
                var title = await TitleAsync(db, party, DocumentOrigin.Subscription, null, 1_000m, paid, status, due, invoice.Id);
                invoice.ReceivableId = title.Id;
                db.Add(invoice);
            }

            await SubscriptionTitleAsync(month.AddMonths(-2), 1_000m, ReceivableStatus.Paid, Today.AddDays(-45));
            await SubscriptionTitleAsync(month.AddMonths(-1), 0m, ReceivableStatus.Open, Today.AddDays(-3));
            await SubscriptionTitleAsync(month, 0m, ReceivableStatus.Cancelled, Today.AddDays(20));
            // REC-01c: o título do contrato migrado para a assinatura conta uma vez só, como marco.
            db.Add(SubscriptionInvoice.Migrated(sub.Id, party, month.AddMonths(-3), t1.Id, 50_000m, Today.AddDays(-40), false, now));
            await db.SaveChangesAsync();
            return contract.Id;
        });

        // CA 1 a 6: o proprietário vê tudo.
        var url = $"/api/v1/contracts/{contractId}/result";
        var view = await OkAsync(owner, url);
        Revenue(view.GetProperty("milestones"), 110_000m, 80_000m, 60_000m, 20_000m, 20_000m);
        Revenue(view.GetProperty("subscriptionRevenue"), 2_000m, 2_000m, 1_000m, 1_000m, 1_000m);
        Revenue(view.GetProperty("total"), 112_000m, 82_000m, 61_000m, 21_000m, 21_000m);
        view.GetProperty("titles").GetInt32().Should().Be(6, "T1 migrado conta uma vez");
        var cost = view.GetProperty("cost");
        (cost.GetProperty("budgeted").GetDecimal(), cost.GetProperty("realized").GetDecimal(), cost.GetProperty("projected").GetDecimal()).Should().Be((60_000m, 55_000m, 65_000m));
        cost.GetProperty("hasProject").GetBoolean().Should().BeTrue();
        var margin = cost.GetProperty("margin");
        (margin.GetProperty("planned").GetDecimal(), margin.GetProperty("plannedPct").GetDecimal(), margin.GetProperty("current").GetDecimal(), margin.GetProperty("currentPct").GetDecimal(),
            margin.GetProperty("deviationPp").GetDecimal()).Should().Be((52_000m, 46.4286m, 47_000m, 41.9643m, -4.4643m));
        var mrr = view.GetProperty("mrr");
        mrr.GetProperty("mrr").GetDecimal().Should().Be(1_000m);
        mrr.GetProperty("arr").GetDecimal().Should().Be(12_000m);
        view.GetRawText().Should().NotContain("@").And.NotContain("document", "só números, sem dado pessoal");

        // CA 3 e 5: sem projects.view_cost nem subscriptions.view, nada de custo nem de MRR (nulos, não zero).
        var (_, finance) = await fixture.ActorAsync(fixture.TenantA, owner: false, recentTwoFactor: false, "projects.view", "finance.view");
        var limited = await OkAsync(finance, url);
        limited.GetProperty("cost").ValueKind.Should().Be(JsonValueKind.Null);
        limited.GetProperty("mrr").ValueKind.Should().Be(JsonValueKind.Null);
        // Revisão de segurança (M1): sem subscriptions.view, da assinatura só a contagem; o total soma tudo (finance.view).
        limited.GetProperty("subscriptionRevenue").ValueKind.Should().Be(JsonValueKind.Null);
        limited.GetProperty("subscriptions").GetInt32().Should().Be(1);
        Revenue(limited.GetProperty("total"), 112_000m, 82_000m, 61_000m, 21_000m, 21_000m);

        // CA 8 e 10: sem finance.view, 403; contrato de outro tenant (IDOR) ou inexistente, 404.
        var (_, viewer) = await fixture.ActorAsync(fixture.TenantA, owner: false, recentTwoFactor: false, "projects.view", "projects.view_cost");
        (await viewer.GetAsync(url)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var (_, ownerB) = await fixture.ActorAsync(fixture.TenantB, owner: true, recentTwoFactor: false);
        (await ownerB.GetAsync(url)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await owner.GetAsync($"/api/v1/contracts/{Guid.CreateVersion7()}/result")).StatusCode.Should().Be(HttpStatusCode.NotFound);

        // CA 12 (regressão Konebras, tenant B): contrato só de marcos, sem projeto: só a origem Marcos, sem assinatura e sem MRR; custo 0 com o aviso.
        var partyB = await BillingSlipFixture.CustomerAsync(ownerB);
        var contractB = await fixture.QueryAsync(fixture.TenantB, async db =>
        {
            var (contract, _) = Contract(db, partyB, 20_000m, project: false);
            await TitleAsync(db, partyB, DocumentOrigin.Contract, contract.Id, 20_000m, 5_000m, ReceivableStatus.PartiallyPaid, Today.AddDays(10));
            await db.SaveChangesAsync();
            return contract.Id;
        });
        var konebras = await OkAsync(ownerB, $"/api/v1/contracts/{contractB}/result");
        Revenue(konebras.GetProperty("milestones"), 20_000m, 20_000m, 5_000m, 15_000m, 0m);
        Revenue(konebras.GetProperty("subscriptionRevenue"), 0m, 0m, 0m, 0m, 0m);
        konebras.GetProperty("subscriptions").GetInt32().Should().Be(0);
        konebras.GetProperty("mrr").ValueKind.Should().Be(JsonValueKind.Null);
        konebras.GetProperty("cost").GetProperty("hasProject").GetBoolean().Should().BeFalse();
        konebras.GetProperty("cost").GetProperty("projected").GetDecimal().Should().Be(0m);
    }
}
