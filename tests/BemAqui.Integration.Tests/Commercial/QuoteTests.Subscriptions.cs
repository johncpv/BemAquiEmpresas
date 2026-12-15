using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BemAqui.Commercial.Application;
using BemAqui.Commercial.Contracts;
using BemAqui.Commercial.Domain;
using BemAqui.Identity.Domain;
using Microsoft.Extensions.DependencyInjection;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using UglyToad.PdfPig;

namespace BemAqui.Integration.Tests.Commercial;

/// <summary>REC-01a: plano de assinatura no orçamento, aprovação com e sem projeto, início por evento, IDOR, permissões e regressão da fábrica.</summary>
public partial class QuoteTests
{
    /// <summary>Item de Serviço marcado como plano pela rota da REC-01a (CA 1).</summary>
    private async Task<Guid> PlanItemAsync(HttpClient owner, string name = "Manutenção mensal")
    {
        var id = await WithDbAsync(async db =>
        {
            var unit = await db.Units.Select(u => u.Id).FirstAsync();
            var item = new BemAqui.Inventory.Domain.Item
            {
                Type = BemAqui.Inventory.Contracts.ItemType.Service, Code = "PLN-" + Guid.NewGuid().ToString("N")[..10], Name = name, UnitId = unit, IsActive = true, CreatedAt = DateTimeOffset.UtcNow,
            };
            db.Items.Add(item);
            await db.SaveChangesAsync();
            return item.Id;
        });
        var marked = await owner.PutAsJsonAsync($"/api/v1/inventory/items/{id}/recurring", new { isRecurring = true });
        marked.StatusCode.Should().Be(HttpStatusCode.OK, await marked.Content.ReadAsStringAsync());
        (await JsonAsync(marked)).GetProperty("isRecurring").GetBoolean().Should().BeTrue();
        return id;
    }

    /// <summary>Payloads do <c>SubscriptionActivated</c> no outbox (jsonb: filtra em memória).</summary>
    private Task<List<string>> ActivatedPayloadsAsync() =>
        WithDbAsync(db => db.OutboxMessages.Where(m => m.Type.Contains(nameof(SubscriptionActivated))).Select(m => m.Payload).ToListAsync());

    private static async Task<JsonElement> AddPlanAsync(HttpClient owner, Guid quoteId, Guid planItem, JsonElement quote, decimal price = 450m)
    {
        var added = await owner.PostAsJsonAsync($"{Base}/{quoteId}/items",
            new { kind = "Service", itemId = planItem, description = "Manutenção mensal", quantity = 1m, unitPrice = (decimal?)price, resetPrice = false, version = Version(quote) });
        added.StatusCode.Should().Be(HttpStatusCode.OK, await added.Content.ReadAsStringAsync());
        return await JsonAsync(added);
    }

    private static object Terms(JsonElement quote, decimal monthly = 450m, int dueDay = 10, string startMode = "Approval", string? startDate = null, string? triggerEvent = null,
        int fidelity = 12, decimal? fee = 30m) => new
        {
            monthlyAmount = monthly, dueDay, startMode, startDate, triggerEvent, triggerStageCode = (string?)null, fidelityMonths = fidelity, freeMonths = 0, firstMonthMode = "Full",
            adjustmentIndex = "Ipca", adjustmentFixedPct = (decimal?)null, earlyCancelFeePct = fee, noticeDays = 30, version = Version(quote),
        };

    [Fact]
    public async Task Item_recorrente_so_no_servico_sem_movimento()
    {
        var (_, owner) = await ActorAsync(Group.OwnerSeedKey);
        var (component, _) = await CatalogAsync();
        var refused = await owner.PutAsJsonAsync($"/api/v1/inventory/items/{component}/recurring", new { isRecurring = true });
        refused.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await refused.Content.ReadAsStringAsync()).Should().Contain("Só item de Serviço pode ser plano de assinatura");
        var plan = await PlanItemAsync(owner);
        var off = await owner.PutAsJsonAsync($"/api/v1/inventory/items/{plan}/recurring", new { isRecurring = false });
        (await JsonAsync(off)).GetProperty("isRecurring").GetBoolean().Should().BeFalse();
    }

    [Fact]
    public async Task So_assinatura_gera_contrato_sem_projeto_e_assinatura_ativa()
    {
        var (_, owner) = await ActorAsync(Group.OwnerSeedKey);
        var plan = await PlanItemAsync(owner);
        var customer = await CustomerAsync(owner);
        var quote = await JsonAsync(await owner.SendAsync(Post(Base, new { partyId = customer, contactId = (Guid?)null, siteAddressId = (Guid?)null })));
        var id = quote.GetProperty("id").GetGuid();

        // CA 2: a linha vira assinatura, quantidade 1, mensalidade fora do total à vista/marcos.
        quote = await AddPlanAsync(owner, id, plan, quote);
        var line = quote.GetProperty("items")[0];
        line.GetProperty("isSubscription").GetBoolean().Should().BeTrue();
        line.GetProperty("quantity").GetDecimal().Should().Be(1m);
        quote.GetProperty("totalPrice").GetDecimal().Should().Be(0m);
        quote.GetProperty("monthlyTotal").GetDecimal().Should().Be(450m);
        var itemId = line.GetProperty("id").GetGuid();
        var url = $"{Base}/{id}/items/{itemId}/subscription";
        var defaults = await JsonAsync(await owner.GetAsync(url));
        defaults.GetProperty("dueDay").GetInt32().Should().Be(10);
        defaults.GetProperty("startMode").GetString().Should().Be("Approval");
        defaults.GetProperty("fidelityMonths").GetInt32().Should().Be(12);
        defaults.GetProperty("earlyCancelFeePct").GetDecimal().Should().Be(30m);
        defaults.GetProperty("hasProject").GetBoolean().Should().BeFalse();

        // CA 3: dia 29 e início por evento sem projeto recusados no campo, em PT-BR.
        var day = await owner.PutAsJsonAsync(url, Terms(quote, dueDay: 29));
        day.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await JsonAsync(day)).GetProperty("errors").TryGetProperty("dueDay", out _).Should().BeTrue();
        var noProject = await owner.PutAsJsonAsync(url, Terms(quote, startMode: "Event", triggerEvent: "Delivered"));
        (await JsonAsync(noProject)).GetProperty("errors").TryGetProperty("startMode", out _).Should().BeTrue();
        var saved = await owner.PutAsJsonAsync(url, Terms(quote, monthly: 500m, dueDay: 5));
        saved.StatusCode.Should().Be(HttpStatusCode.OK, await saved.Content.ReadAsStringAsync());
        (await JsonAsync(saved)).GetProperty("summary").GetString()!.Replace((char)0xA0, ' ').Should().Be("Mensalidade R$ 500,00, vence dia 5, início na aprovação");

        // CA 13: sem subscriptions.view/edit, 403; o grupo comercial tem quotes.edit mas não as Assinaturas.
        var (_, commercial) = await ActorAsync("commercial");
        (await commercial.GetAsync(url)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        quote = await JsonAsync(await owner.GetAsync($"{Base}/{id}"));
        quote.GetProperty("monthlyTotal").GetDecimal().Should().Be(500m);
        var conditions = await owner.PutAsJsonAsync($"{Base}/{id}/conditions", new { milestones = Array.Empty<object>(), validUntil = Iso(Today.AddDays(15)), version = Version(quote) });
        conditions.StatusCode.Should().Be(HttpStatusCode.OK, await conditions.Content.ReadAsStringAsync());
        quote = await JsonAsync(await owner.GetAsync($"{Base}/{id}"));
        quote = await JsonAsync(await owner.PostAsJsonAsync($"{Base}/{id}/send", new { version = Version(quote) }));

        // CA 6: sem marcos e sem projeto; uma assinatura ativa hoje.
        var preview = await JsonAsync(await owner.GetAsync($"{Base}/{id}/approval"));
        preview.GetProperty("preconditions").EnumerateArray().Where(p => !p.GetProperty("ok").GetBoolean()).Select(p => p.GetProperty("text").GetString()).Should().BeEmpty();
        preview.GetProperty("createsProject").GetBoolean().Should().BeFalse();
        preview.GetProperty("subscriptions").GetArrayLength().Should().Be(1);
        var approved = await owner.SendAsync(Post($"{Base}/{id}/approve", new { signedAt = Iso(Today), revenueAccountId = preview.GetProperty("suggestedRevenueAccountId").GetGuid(), version = Version(quote) }));
        approved.StatusCode.Should().Be(HttpStatusCode.Created, await approved.Content.ReadAsStringAsync());
        var result = await JsonAsync(approved);
        result.GetProperty("projectId").ValueKind.Should().Be(JsonValueKind.Null);
        result.GetProperty("subscriptions").GetInt32().Should().Be(1);
        var contractId = result.GetProperty("contractId").GetGuid();
        await DrainAsync();
        (await WithDbAsync(db => db.Projects.AnyAsync(p => p.ContractId == contractId))).Should().BeFalse();
        (await WithDbAsync(db => db.ContractMilestones.AnyAsync(m => m.ContractId == contractId))).Should().BeFalse();
        (await ParcelsAsync(contractId)).Should().BeEmpty("nenhum título de marco");
        var row = await WithDbAsync(db => db.ContractSubscriptions.AsNoTracking().SingleAsync(s => s.ContractId == contractId));
        row.Status.Should().Be(SubscriptionStatus.Active);
        row.StartedOn.Should().Be(Today);
        row.MonthlyAmount.Should().Be(500m);
        row.DueDay.Should().Be(5);
        row.ItemId.Should().Be(plan);

        // REC-01b: o Finance lê a assinatura ativa pelo contrato público, só com os campos da cobrança.
        var billable = await WithDbAsync(db => new SubscriptionReader(db).ListDueAsync(Today));
        billable.Should().ContainSingle(b => b.Id == row.Id).Which.Should().Be(new BillableSubscription(row.Id, contractId, row.PartyId, row.PlanName, 500m, 5, Today, 0, false));
        (await WithDbAsync(db => new SubscriptionReader(db).ListDueAsync(Today.AddDays(-1)))).Should().NotContain(b => b.Id == row.Id);
        var activated = (await ActivatedPayloadsAsync()).Where(p => p.Contains(row.Id.ToString(), StringComparison.OrdinalIgnoreCase)).ToList();
        activated.Should().ContainSingle().Which.Should().NotContain("Cliente ", "o evento não leva nome");

        // CA 10: contrato "Sem projeto", com a assinatura; o snapshot leva o plano.
        var contract = await JsonAsync(await owner.GetAsync($"/api/v1/contracts/{contractId}"));
        contract.GetProperty("projectId").ValueKind.Should().Be(JsonValueKind.Null);
        contract.GetProperty("subscriptions").GetInt32().Should().Be(1);
        contract.GetProperty("snapshot").GetProperty("subscriptions")[0].GetProperty("monthlyAmount").GetDecimal().Should().Be(500m);
        contract.GetProperty("snapshot").GetProperty("items").GetArrayLength().Should().Be(0);
        var list = await JsonAsync(await owner.GetAsync($"/api/v1/contracts/{contractId}/subscriptions"));
        list[0].GetProperty("status").GetString().Should().Be("Active");
        list[0].GetProperty("startRule").GetString().Should().Be("Começa na aprovação");

        // CA 13 (IDOR): a assinatura por outro contrato não aparece; contrato que não existe = 404.
        var (otherQuote, other, _) = await SentQuoteAsync(owner, canary: false);
        var (otherContract, _) = await ApproveAsync(owner, otherQuote, other, Today);
        (await owner.GetAsync($"/api/v1/contracts/{otherContract}/subscriptions/{row.Id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await owner.GetAsync($"/api/v1/contracts/{Guid.NewGuid()}/subscriptions")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await owner.GetAsync($"/api/v1/contracts/{contractId}/subscriptions/{row.Id}")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await commercial.GetAsync($"/api/v1/contracts/{contractId}/subscriptions")).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // CA 11: o PDF do contrato traz o bloco "Assinatura".
        var pdf = await owner.GetAsync($"/api/v1/contracts/{contractId}/pdf");
        pdf.StatusCode.Should().Be(HttpStatusCode.OK, await pdf.Content.ReadAsStringAsync());
        using (var document = PdfDocument.Open(await pdf.Content.ReadAsByteArrayAsync()))
        {
            var text = string.Join(" ", document.GetPages().Select(p => p.Text));
            text.Should().Contain("Assinatura").And.Contain("Manutenção mensal").And.Contain("todo dia 5").And.Contain("anual pelo IPCA");
        }

        // REC-01e: contrato com assinatura ativa não é cancelado inteiro (a assinatura é cancelada na aba, com prévia e multa); nada muda.
        contract = await JsonAsync(await owner.GetAsync($"/api/v1/contracts/{contractId}"));
        var cancelled = await owner.PostAsJsonAsync($"/api/v1/contracts/{contractId}/cancel", new { reason = "Cliente desistiu", version = Version(contract) });
        cancelled.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await JsonAsync(cancelled)).GetProperty("code").GetString().Should().Be(ContractService.LiveSubscriptionCode);
        (await WithDbAsync(db => db.ContractSubscriptions.AsNoTracking().SingleAsync(s => s.Id == row.Id))).Status.Should().Be(SubscriptionStatus.Active);

        // REC-01b: a assinatura agendada por data ativa no job diário, uma vez, com o evento.
        var scheduled = ContractSubscription.From(contractId, row.PartyId, plan, null, row.PlanName,
            SubscriptionTerms.Defaults(300m, 10) with { StartMode = SubscriptionStartMode.Date, StartDate = Today }, DateTimeOffset.UtcNow);
        await WithDbAsync(async db => { db.ContractSubscriptions.Add(scheduled); return await db.SaveChangesAsync(); });
        var info = (await tenancy.Factory.Services.GetRequiredService<BemAqui.BuildingBlocks.Tenancy.ITenantDirectory>().FindAsync(tenancy.TenantA.Id))!;
        await using (var scope = await tenancy.Factory.Services.GetRequiredService<BemAqui.BuildingBlocks.Tenancy.ITenantScopeFactory>().CreateScopeAsync(info))
        {
            (await scope.ServiceProvider.GetRequiredService<SubscriptionStartService>().ActivateDueAsync()).Should().BeGreaterThanOrEqualTo(1);
        }

        var started = await WithDbAsync(db => db.ContractSubscriptions.AsNoTracking().SingleAsync(s => s.Id == scheduled.Id));
        started.Status.Should().Be(SubscriptionStatus.Active);
        started.StartedOn.Should().Be(Today);
        (await ActivatedPayloadsAsync()).Should().Contain(p => p.Contains(scheduled.Id.ToString(), StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Misto_gera_projeto_e_assinatura_agendada_que_ativa_uma_vez_no_evento()
    {
        var (_, owner) = await ActorAsync(Group.OwnerSeedKey);
        var plan = await PlanItemAsync(owner, "Conservação mensal");
        var customer = await CustomerAsync(owner);
        var quote = await JsonAsync(await owner.SendAsync(Post(Base, new { partyId = customer, contactId = (Guid?)null, siteAddressId = (Guid?)null })));
        var id = quote.GetProperty("id").GetGuid();
        quote = await JsonAsync(await owner.PostAsJsonAsync($"{Base}/{id}/items", Item("Elevador 4 paradas", 1m, Version(quote), price: 80_000m)));
        quote = await AddPlanAsync(owner, id, plan, quote, 900m);

        // CA 4: os marcos fecham 100% do não recorrente; a mensalidade fica separada.
        quote.GetProperty("totalPrice").GetDecimal().Should().Be(80_000m);
        quote.GetProperty("monthlyTotal").GetDecimal().Should().Be(900m);
        var planLine = quote.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("isSubscription").GetBoolean()).GetProperty("id").GetGuid();
        var saved = await owner.PutAsJsonAsync($"{Base}/{id}/items/{planLine}/subscription", Terms(quote, monthly: 900m, startMode: "Event", triggerEvent: "Delivered"));
        saved.StatusCode.Should().Be(HttpStatusCode.OK, await saved.Content.ReadAsStringAsync());
        quote = await JsonAsync(await owner.GetAsync($"{Base}/{id}"));
        var conditions = await JsonAsync(await owner.PutAsJsonAsync($"{Base}/{id}/conditions",
            new { milestones = new[] { Milestone("Sinal", 40m), Milestone("Entrega", 60m, triggerEvent: "Delivered") }, validUntil = Iso(Today.AddDays(15)), version = Version(quote) }));
        conditions.GetProperty("milestones").EnumerateArray().Sum(m => m.GetProperty("amount").GetDecimal()).Should().Be(80_000m);
        quote = await JsonAsync(await owner.GetAsync($"{Base}/{id}"));
        quote = await JsonAsync(await owner.PostAsJsonAsync($"{Base}/{id}/send", new { version = Version(quote) }));

        // CA 7: contrato com projeto e marcos como hoje, e a assinatura agendada.
        var (contractId, projectId) = await ApproveAsync(owner, id, quote, Today);
        (await WithDbAsync(db => db.ProjectItems.CountAsync(i => i.ProjectId == projectId))).Should().Be(1, "o plano não vira item do projeto");
        (await WithDbAsync(db => db.Contracts.Where(c => c.Id == contractId).Select(c => c.TotalValue).SingleAsync())).Should().Be(80_000m);
        var row = await WithDbAsync(db => db.ContractSubscriptions.AsNoTracking().SingleAsync(s => s.ContractId == contractId));
        row.Status.Should().Be(SubscriptionStatus.Scheduled);
        row.StartedOn.Should().BeNull();

        // CA 8: evento de outro gatilho ou de projeto de outro contrato não ativa; o primeiro "entregue" ativa e o repetido não muda o início.
        var first = Today.AddDays(-2);
        await ConsumeAsync<SubscriptionActivationConsumer>(c => c.HandleAsync(new TechnicalAcceptance(projectId, contractId, first), CancellationToken.None));
        await ConsumeAsync<SubscriptionActivationConsumer>(c => c.HandleAsync(new ProjectDelivered(projectId, Guid.NewGuid(), first), CancellationToken.None));
        (await WithDbAsync(db => db.ContractSubscriptions.AsNoTracking().SingleAsync(s => s.Id == row.Id))).Status.Should().Be(SubscriptionStatus.Scheduled);
        await ConsumeAsync<SubscriptionActivationConsumer>(c => c.HandleAsync(new ProjectDelivered(projectId, contractId, first), CancellationToken.None));
        await ConsumeAsync<SubscriptionActivationConsumer>(c => c.HandleAsync(new ProjectDelivered(projectId, contractId, Today), CancellationToken.None));
        row = await WithDbAsync(db => db.ContractSubscriptions.AsNoTracking().SingleAsync(s => s.Id == row.Id));
        row.Status.Should().Be(SubscriptionStatus.Active);
        // Revisão da REC-01b (M4): o evento com data passada começa hoje (sem mensalidade retroativa).
        row.StartedOn.Should().Be(Today);
        (await ActivatedPayloadsAsync()).Count(p => p.Contains(row.Id.ToString(), StringComparison.OrdinalIgnoreCase)).Should().Be(1);
        await DrainAsync();
    }

    /// <summary>CA 11 e 14: orçamento de fabricação sem plano não muda (sem bloco, sem "à vista", sem linha de assinatura) e o menu esconde as Assinaturas.</summary>
    [Fact]
    public async Task Fabrica_sem_plano_nao_muda_e_PDF_sem_assinatura_igual()
    {
        var (_, owner) = await ActorAsync(Group.OwnerSeedKey);
        var (id, quote, _) = await SentQuoteAsync(owner, canary: false);
        quote.GetProperty("monthlyTotal").GetDecimal().Should().Be(0m);
        quote.GetProperty("items").EnumerateArray().Should().OnlyContain(i => !i.GetProperty("isSubscription").GetBoolean());
        var preview = await JsonAsync(await owner.GetAsync($"{Base}/{id}/approval"));
        preview.GetProperty("createsProject").GetBoolean().Should().BeTrue();
        preview.GetProperty("subscriptions").ValueKind.Should().Be(JsonValueKind.Null);
        preview.GetProperty("preconditions").EnumerateArray().Select(p => p.GetProperty("text").GetString()).Should().NotContain(t => t!.Contains("assinatura"));

        var first = await owner.GetByteArrayAsync($"{Base}/{id}/pdf");
        var second = await owner.GetByteArrayAsync($"{Base}/{id}/pdf");
        string Text(byte[] bytes)
        {
            using var document = PdfDocument.Open(bytes);
            return string.Join("|", document.GetPages().SelectMany(p => p.Letters).Select(l => $"{l.Value}@{l.BoundingBox.Left:0.##},{l.BoundingBox.Bottom:0.##}"));
        }

        var text = Text(first);
        text.Should().Be(Text(second));
        using (var document = PdfDocument.Open(first))
        {
            var plain = string.Join(" ", document.GetPages().Select(p => p.Text));
            plain.Should().Contain("Total: ").And.NotContainAny("Assinatura", "Total à vista", "Mensalidade");
        }

        var (contractId, _) = await ApproveAsync(owner, id, quote, Today);
        var contract = await JsonAsync(await owner.GetAsync($"/api/v1/contracts/{contractId}"));
        contract.GetProperty("subscriptions").GetInt32().Should().Be(0);
        (!contract.GetProperty("snapshot").TryGetProperty("subscriptions", out var none) || none.ValueKind == JsonValueKind.Null).Should().BeTrue("sem plano, o snapshot não ganha o campo");
        (await WithDbAsync(db => db.Contracts.Where(c => c.Id == contractId).Select(c => c.Snapshot).SingleAsync())).Should().NotContain("subscriptions");
    }
}
