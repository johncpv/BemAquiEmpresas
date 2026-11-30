using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BemAqui.BuildingBlocks.Time;
using BemAqui.Commercial.Application;
using BemAqui.Commercial.Contracts;
using BemAqui.Commercial.Domain;
using BemAqui.Finance.Application;
using BemAqui.Finance.Contracts;
using BemAqui.Finance.Domain;
using BemAqui.Integration.Tests.Finance;
using BemAqui.Platform.Domain;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Integration.Tests.Commercial;

/// <summary>
/// REC-01e, integração (Testcontainers, dois tenants, Commercial e Finance reais): cancelamento com prévia, 2FA, versão e digitação, que cancela só os títulos
/// sem baixa e gera uma multa só (repetido e em paralelo); dispensa da multa com outra permissão; desfazer; suspender e retomar sem retroativo; troca de
/// plano como aditivo que vale na primeira competência sem título e substitui o reajuste; conclusão do contrato; IDOR; e a regressão do contrato sem
/// assinatura (Konebras).
/// </summary>
public sealed class SubscriptionLifecycleTests(SubscriptionAdjustmentFixture fixture) : IClassFixture<SubscriptionAdjustmentFixture>
{
    private const int DueDay = 10;

    private static DateOnly Today => BusinessTime.Today(TimeProvider.System);

    private static DateOnly Month(DateOnly d) => new(d.Year, d.Month, 1);

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response) => await response.Content.ReadFromJsonAsync<JsonElement>();

    private static string Code(JsonElement problem) => problem.GetProperty("code").GetString()!;

    private static string Base(Guid contract, Guid subscription) => $"/api/v1/contracts/{contract}/subscriptions/{subscription}";

    private sealed record Scenario(Tenant Tenant, HttpClient Owner, Guid Party, Guid Contract, Guid Subscription, Guid OwnerId);

    private static async Task<HttpResponseMessage> PostAsync(HttpClient client, string url, object? body = null, string? key = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(body ?? new { }) };
        request.Headers.Add("Idempotency-Key", key ?? Guid.NewGuid().ToString());
        return await client.SendAsync(request);
    }

    /// <summary>Contrato ativo com assinatura ativa desde <paramref name="started"/>, R$ 500,00 no dia 10, 12 meses de fidelidade, multa de 30%.</summary>
    private async Task<Scenario> ScenarioAsync(Tenant tenant, DateOnly started, int noticeDays = 0)
    {
        var (ownerId, owner) = await fixture.ActorAsync(tenant, owner: true, recentTwoFactor: true);
        var party = await BillingSlipFixture.CustomerAsync(owner);
        var settings = await owner.PutAsJsonAsync("/api/v1/finance/subscription-invoices/settings", new { leadDays = 10, autoBilling = false });
        settings.StatusCode.Should().Be(HttpStatusCode.OK, await settings.Content.ReadAsStringAsync());
        var (contract, subscription) = await fixture.QueryAsync(tenant, async db =>
        {
            var now = DateTimeOffset.UtcNow;
            var quote = new Quote { Number = "ORC-L-" + Guid.NewGuid().ToString("N")[..8], PartyId = party, Status = QuoteStatus.Approved, TotalPrice = 6_000m, CreatedAt = now };
            var row = new Contract
            {
                Number = "CTR-L-" + Guid.NewGuid().ToString("N")[..8], QuoteId = quote.Id, PartyId = party, SignedAt = started, TotalValue = 6_000m, RevenueAccountId = Guid.CreateVersion7(),
                CreatedAt = now,
            };
            var terms = SubscriptionTerms.Defaults(500m, DueDay) with { NoticeDays = noticeDays };
            var sub = ContractSubscription.From(row.Id, party, null, null, "Suporte mensal", terms, now);
            sub.Activate(started);
            db.AddRange(quote, row, sub);
            await db.SaveChangesAsync();
            return (row.Id, sub.Id);
        });
        return new Scenario(tenant, owner, party, contract, subscription, ownerId);
    }

    private Task<int> BillAsync(Tenant tenant, TimeProvider? clock = null) => fixture.RunAsync<SubscriptionInvoiceService, int>(tenant, s => s.GenerateAsync(), clock);

    private Task<List<SubscriptionInvoice>> InvoicesAsync(Scenario s) =>
        fixture.QueryAsync(s.Tenant, db => db.SubscriptionInvoices.AsNoTracking().Where(i => i.SubscriptionId == s.Subscription).OrderBy(i => i.Competence).ToListAsync());

    private Task<ContractSubscription> SubscriptionAsync(Scenario s) =>
        fixture.QueryAsync(s.Tenant, db => db.ContractSubscriptions.AsNoTracking().SingleAsync(x => x.Id == s.Subscription));

    private Task<List<string>> OwnerAlertsAsync(Scenario s) =>
        fixture.QueryAsync(s.Tenant, db => db.Notifications.AsNoTracking()
            .Where(n => n.UserId == s.OwnerId && n.Type == SubscriptionLifecycleService.OwnerAlertType && n.Link == SubscriptionAdjustmentService.Link(s.Contract))
            .Select(n => n.Title).ToListAsync());

    private static async Task<JsonElement> PreviewAsync(HttpClient client, Scenario s, DateOnly? requestedOn = null)
    {
        var preview = await PostAsync(client, Base(s.Contract, s.Subscription) + "/cancel/preview", new { requestedOn });
        preview.StatusCode.Should().Be(HttpStatusCode.OK, await preview.Content.ReadAsStringAsync());
        return await JsonAsync(preview);
    }

    [Fact]
    public async Task Cancelamento_cancela_so_titulos_sem_baixa_e_gera_uma_multa_so()
    {
        // Início há 2 meses (fidelidade até daqui a ~10 meses); a cobrança roda "no futuro" e gera também os 2 meses seguintes.
        var s = await ScenarioAsync(fixture.TenantA, Today.AddMonths(-2).AddDays(-1));
        await BillAsync(s.Tenant, new AdjustmentClock(TimeSpan.FromDays(62)));
        var generated = await InvoicesAsync(s);
        var later = generated.Where(i => i.Competence > Month(Today)).ToList();
        later.Should().HaveCountGreaterThanOrEqualTo(2);

        // Uma mensalidade futura com baixa: fica (e a prévia avisa).
        var paid = later[^1].ReceivableId!.Value;
        await fixture.QueryAsync(s.Tenant, db => db.Database.ExecuteSqlAsync($"UPDATE finance.receivables SET status = 'Paid', paid_amount = amount WHERE id = {paid}"));

        var preview = await PreviewAsync(s.Owner, s);
        DateOnly.Parse(preview.GetProperty("lastBilledCompetence").GetString()!, CultureInfo.InvariantCulture).Should().Be(Month(Today), "aviso prévio de 0 dias");
        var fee = preview.GetProperty("fee").GetDecimal();
        var remaining = preview.GetProperty("remainingFidelityMonths").GetInt32();
        remaining.Should().BeGreaterThan(0);
        fee.Should().Be(Math.Round(500m * remaining * 0.30m, 2));
        preview.GetProperty("toCancel").GetArrayLength().Should().Be(later.Count - 1);
        preview.GetProperty("kept").EnumerateArray().Single().GetProperty("receivableId").GetGuid().Should().Be(paid);

        var url = Base(s.Contract, s.Subscription) + "/cancel";
        var version = (await SubscriptionAsync(s)).Version;
        object Body(string typed = "CANCELAR", uint? v = null) => new { reason = "Cliente encerrou a operação", confirmation = typed, expectedFee = fee, version = v ?? version };

        // CA 6: digitação, versão, multa que mudou e 2FA.
        Code(await JsonAsync(await PostAsync(s.Owner, url, Body("cancelar")))).Should().Be(SubscriptionLifecycleService.TypedRequiredCode);
        (await PostAsync(s.Owner, url, Body(v: version + 1))).StatusCode.Should().Be(HttpStatusCode.Conflict);
        Code(await JsonAsync(await PostAsync(s.Owner, url, new { reason = "x", confirmation = "CANCELAR", expectedFee = fee + 1, version }))).Should()
            .Be(SubscriptionLifecycleService.FeeChangedCode);
        var (_, noOtp) = await fixture.ActorAsync(s.Tenant, owner: true, recentTwoFactor: false);
        Code(await JsonAsync(await PostAsync(noOtp, url, Body()))).Should().Be("two_factor_required");

        // CA 8: em paralelo (chaves diferentes), um só cancela e uma multa só.
        var results = await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => PostAsync(s.Owner, url, Body())));
        results.Count(r => r.StatusCode == HttpStatusCode.OK).Should().Be(1);
        results.Where(r => r.StatusCode != HttpStatusCode.OK).Should().OnlyContain(r => r.StatusCode == HttpStatusCode.Conflict);

        var after = await InvoicesAsync(s);
        var feeRow = after.Should().ContainSingle(i => i.Kind == SubscriptionInvoiceKind.Fee).Subject;
        feeRow.Amount.Should().Be(fee);
        feeRow.Competence.Should().Be(Month(Today));
        var titles = await fixture.QueryAsync(s.Tenant, db => db.Receivables.AsNoTracking().Where(r => after.Select(i => i.ReceivableId).Contains(r.Id)).ToListAsync());
        titles.Single(r => r.Id == feeRow.ReceivableId).Description.Should().StartWith("Multa por rescisão antecipada");
        titles.Single(r => r.Id == feeRow.ReceivableId).DueDate.Should().Be(Today.AddDays(SubscriptionLifecycleRules.FeeDueDays));
        titles.Single(r => r.Id == paid).Status.Should().Be(ReceivableStatus.Paid, "título com baixa nunca é cancelado");
        titles.Where(r => later.Select(l => l.ReceivableId).Contains(r.Id) && r.Id != paid).Should().OnlyContain(r => r.Status == ReceivableStatus.Cancelled);
        titles.Where(r => generated.Where(g => g.Competence <= Month(Today)).Select(g => g.ReceivableId).Contains(r.Id))
            .Should().OnlyContain(r => r.Status == ReceivableStatus.Open, "o que é do período cobrado fica");

        var sub = await SubscriptionAsync(s);
        sub.Status.Should().Be(SubscriptionStatus.Cancelled);
        sub.EndsOn.Should().Be(SubscriptionLifecycleRules.MonthEnd(Today));
        sub.FeeAmount.Should().Be(fee);

        // O job depois do cancelamento não gera nada além do fim.
        await BillAsync(s.Tenant, new AdjustmentClock(TimeSpan.FromDays(90)));
        (await InvoicesAsync(s)).Should().HaveCount(after.Count);

        // Evento sem dado pessoal.
        var payload = (await fixture.QueryAsync(s.Tenant, db => db.OutboxMessages.AsNoTracking().Where(m => m.Type.Contains(nameof(SubscriptionCancelled))).Select(m => m.Payload)
            .ToListAsync())).Single(p => p.Contains(s.Subscription.ToString(), StringComparison.Ordinal));
        payload.Should().NotContain("Suporte").And.NotContain("Cliente encerrou");

        // CA 9: com mensalidades canceladas pelo cancelamento, não desfaz.
        var undo = await PostAsync(s.Owner, url + "/undo", new { version = sub.Version });
        Code(await JsonAsync(undo)).Should().Be("subscription_undo_charges_cancelled");
    }

    [Fact]
    public async Task Dispensa_da_multa_exige_approve_e_desfazer_cancela_a_multa()
    {
        var s = await ScenarioAsync(fixture.TenantA, Today.AddMonths(-1), noticeDays: 30);
        var url = Base(s.Contract, s.Subscription) + "/cancel";
        var preview = await PreviewAsync(s.Owner, s);
        var fee = preview.GetProperty("fee").GetDecimal();
        fee.Should().BeGreaterThan(0);
        var version = (await SubscriptionAsync(s)).Version;

        // Quem só cancela não dispensa a multa.
        var (_, canceller) = await fixture.ActorAsync(s.Tenant, owner: false, recentTwoFactor: true, "subscriptions.view", "subscriptions.cancel");
        (await PreviewAsync(canceller, s)).GetProperty("canWaiveFee").GetBoolean().Should().BeFalse();
        var refused = await PostAsync(canceller, url, new { reason = "Pedido", confirmation = "CANCELAR", expectedFee = fee, feeAmount = 0m, feeReason = "Cortesia", version });
        refused.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        Code(await JsonAsync(refused)).Should().Be(SubscriptionLifecycleService.WaiverForbiddenCode);

        // Quem aprova reduz com motivo: "Multa dispensada" no histórico.
        (await PostAsync(s.Owner, url, new { reason = "Pedido", confirmation = "CANCELAR", expectedFee = fee, feeAmount = 100m, version })).StatusCode
            .Should().Be(HttpStatusCode.UnprocessableEntity, "sem o motivo da dispensa");
        var ok = await PostAsync(s.Owner, url, new { reason = "Pedido", confirmation = "CANCELAR", expectedFee = fee, feeAmount = 100m, feeReason = "Cliente antigo", version });
        ok.StatusCode.Should().Be(HttpStatusCode.OK, await ok.Content.ReadAsStringAsync());
        var history = await fixture.QueryAsync(s.Tenant, db => db.SubscriptionChanges.AsNoTracking().Where(c => c.SubscriptionId == s.Subscription).ToListAsync());
        var waived = history.Should().ContainSingle(c => c.Kind == SubscriptionChangeKind.FeeWaived).Subject;
        waived.ComputedFee.Should().Be(fee);
        waived.FeeAmount.Should().Be(100m);
        waived.Reason.Should().Be("Cliente antigo");
        (await InvoicesAsync(s)).Single(i => i.Kind == SubscriptionInvoiceKind.Fee).Amount.Should().Be(100m);
        (await OwnerAlertsAsync(s)).Should().ContainSingle(x => x.Contains("reduzida", StringComparison.Ordinal), "revisão M3: o Proprietário é avisado");

        // CA 9: desfazer exige approve + 2FA; volta a Active e a multa é cancelada.
        var sub = await SubscriptionAsync(s);
        (await PostAsync(canceller, url + "/undo", new { version = sub.Version })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var undone = await PostAsync(s.Owner, url + "/undo", new { version = sub.Version });
        undone.StatusCode.Should().Be(HttpStatusCode.OK, await undone.Content.ReadAsStringAsync());
        (await SubscriptionAsync(s)).Status.Should().Be(SubscriptionStatus.Active);
        var feeTitle = (await InvoicesAsync(s)).Single(i => i.Kind == SubscriptionInvoiceKind.Fee).ReceivableId;
        (await fixture.QueryAsync(s.Tenant, db => db.Receivables.AsNoTracking().SingleAsync(r => r.Id == feeTitle))).Status.Should().Be(ReceivableStatus.Cancelled);
    }

    [Fact]
    public async Task Suspensao_para_a_cobranca_e_retomada_nao_cobra_retroativo()
    {
        var s = await ScenarioAsync(fixture.TenantB, Today.AddMonths(-1));
        await BillAsync(s.Tenant);
        var before = (await InvoicesAsync(s)).Count;
        var url = Base(s.Contract, s.Subscription);
        var sub = await SubscriptionAsync(s);

        (await PostAsync(s.Owner, url + "/suspend", new { reason = " ", version = sub.Version })).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        var suspended = await PostAsync(s.Owner, url + "/suspend", new { reason = "Cliente pediu pausa", version = sub.Version });
        suspended.StatusCode.Should().Be(HttpStatusCode.OK, await suspended.Content.ReadAsStringAsync());
        (await JsonAsync(suspended)).GetProperty("openCharges").GetArrayLength().Should().Be(before > 0 ? (await InvoicesAsync(s)).Count(i => i.ReceivableId != null) : 0);

        // Suspensa: a cobrança "dois meses no futuro" não gera nada.
        await BillAsync(s.Tenant, new AdjustmentClock(TimeSpan.FromDays(60)));
        (await InvoicesAsync(s)).Should().HaveCount(before);

        var beforeIds = (await InvoicesAsync(s)).Select(i => i.Id).ToHashSet();
        sub = await SubscriptionAsync(s);
        var resumed = await PostAsync(s.Owner, url + "/resume", new { version = sub.Version });
        resumed.StatusCode.Should().Be(HttpStatusCode.OK, await resumed.Content.ReadAsStringAsync());
        sub = await SubscriptionAsync(s);
        sub.Status.Should().Be(SubscriptionStatus.Active);
        sub.BillingStartCompetence.Should().Be(SubscriptionLifecycleRules.ResumeFloor(Today, DueDay));
        await BillAsync(s.Tenant, new AdjustmentClock(TimeSpan.FromDays(40)));
        var generated = (await InvoicesAsync(s)).Where(i => !beforeIds.Contains(i.Id)).ToList();
        generated.Should().NotBeEmpty();
        generated.Should().OnlyContain(i => i.Competence >= sub.BillingStartCompetence!.Value, "os meses suspensos não são cobrados depois");
    }

    [Fact]
    public async Task Troca_de_plano_vira_aditivo_vale_na_primeira_competencia_sem_titulo_e_dispensa_o_reajuste()
    {
        var s = await ScenarioAsync(fixture.TenantA, Today.AddYears(-1).AddDays(20));
        await BillAsync(s.Tenant);
        await fixture.RunAsync<SubscriptionAdjustmentService, int>(s.Tenant, x => x.RunDailyAsync());
        var url = Base(s.Contract, s.Subscription);
        var sub = await SubscriptionAsync(s);

        // Proposta com subscriptions.edit; aprovar exige approve.
        var (_, editor) = await fixture.ActorAsync(s.Tenant, owner: false, recentTwoFactor: true, "subscriptions.view", "subscriptions.edit");
        var proposed = await PostAsync(editor, url + "/changes",
            new { monthlyAmount = 800m, autoRenew = true, restartFidelity = true, fidelityMonths = 12, chargeDifference = false, reason = "Upgrade para o plano premium", version = sub.Version });
        proposed.StatusCode.Should().Be(HttpStatusCode.OK, await proposed.Content.ReadAsStringAsync());
        var change = (await JsonAsync(proposed)).GetProperty("change");
        var changeId = change.GetProperty("id").GetGuid();
        var shown = change.GetProperty("effectiveIfApprovedToday").GetString();
        var approveUrl = $"/api/v1/contracts/{s.Contract}/subscriptions/changes/{changeId}/approve";
        var body = new { version = change.GetProperty("version").GetUInt32(), expectedEffectiveCompetence = shown };
        (await PostAsync(editor, approveUrl, body)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await PostAsync(s.Owner, $"/api/v1/contracts/{Guid.NewGuid()}/subscriptions/changes/{changeId}/approve", body)).StatusCode.Should().Be(HttpStatusCode.NotFound, "IDOR");

        var approved = await PostAsync(s.Owner, approveUrl, body);
        approved.StatusCode.Should().Be(HttpStatusCode.OK, await approved.Content.ReadAsStringAsync());
        var effective = DateOnly.Parse((await JsonAsync(approved)).GetProperty("change").GetProperty("effectiveCompetence").GetString()!, CultureInfo.InvariantCulture);
        (await PostAsync(s.Owner, approveUrl, body)).StatusCode.Should().Be(HttpStatusCode.Conflict, "já decidida");

        var amendment = await fixture.QueryAsync(s.Tenant, db => db.ContractAmendments.AsNoTracking().SingleAsync(a => a.ContractId == s.Contract));
        amendment.Kind.Should().Be(AmendmentKind.Subscription);
        amendment.Status.Should().Be(AmendmentStatus.Approved);
        (await fixture.QueryAsync(s.Tenant, db => db.SubscriptionAdjustments.AsNoTracking().Where(a => a.SubscriptionId == s.Subscription).ToListAsync()))
            .Should().OnlyContain(a => a.Status == AdjustmentStatus.Dismissed, "reajuste aberto dispensado na troca");
        sub = await SubscriptionAsync(s);
        sub.AdjustmentBaseDate.Should().Be(effective);
        sub.FidelityFrom.Should().Be(effective);

        // A cobrança: antes da vigência pelo valor antigo, a vigência pelo novo; nenhum título gerado muda.
        var reader = await fixture.RunAsync<ISubscriptionReader, BillableSubscription?>(s.Tenant, r => r.FindBillableAsync(s.Subscription));
        reader!.AmountFor(effective.AddMonths(-1)).Should().Be(500m);
        reader.AmountFor(effective).Should().Be(800m);
        var future = new AdjustmentClock(TimeSpan.FromDays(SubscriptionLifecycleRules.Due(effective, DueDay).AddDays(-5).DayNumber - Today.DayNumber));
        await BillAsync(s.Tenant, future);
        var invoices = await InvoicesAsync(s);
        invoices.Single(i => i.Competence == effective).Amount.Should().Be(800m);
        invoices.Where(i => i.Competence < effective && i.Kind == SubscriptionInvoiceKind.Regular).Should().OnlyContain(i => i.Amount == 500m);
    }

    [Fact]
    public async Task Idor_conclusao_do_contrato_e_regressao_sem_assinatura()
    {
        var s = await ScenarioAsync(fixture.TenantB, Today.AddMonths(-14));
        var other = await ScenarioAsync(fixture.TenantB, Today.AddMonths(-14));
        var sub = await SubscriptionAsync(s);

        // IDOR: a assinatura por outro contrato = 404; outro tenant = 404.
        (await PostAsync(s.Owner, Base(other.Contract, s.Subscription) + "/suspend", new { reason = "x", version = sub.Version })).StatusCode.Should().Be(HttpStatusCode.NotFound);
        var a = await ScenarioAsync(fixture.TenantA, Today.AddMonths(-3));
        (await a.Owner.GetAsync(Base(s.Contract, s.Subscription) + "/history")).StatusCode.Should().Be(HttpStatusCode.NotFound);

        // Contrato com assinatura viva não é cancelado inteiro (passa pela aba Assinatura).
        var contractVersion = await fixture.QueryAsync(s.Tenant, db => db.Contracts.AsNoTracking().Where(c => c.Id == s.Contract).Select(c => c.Version).SingleAsync());
        var whole = await PostAsync(s.Owner, $"/api/v1/contracts/{s.Contract}/cancel", new { reason = "Teste", version = contractVersion });
        whole.StatusCode.Should().Be(HttpStatusCode.Conflict);
        Code(await JsonAsync(whole)).Should().Be(ContractService.LiveSubscriptionCode);

        // Fidelidade cumprida: sem multa; o fim passou: o job conclui o contrato sem projeto.
        var preview = await PreviewAsync(s.Owner, s);
        preview.GetProperty("fee").GetDecimal().Should().Be(0m);
        var ok = await PostAsync(s.Owner, Base(s.Contract, s.Subscription) + "/cancel", new { reason = "Fim", confirmation = "CANCELAR", expectedFee = 0m, version = sub.Version });
        ok.StatusCode.Should().Be(HttpStatusCode.OK, await ok.Content.ReadAsStringAsync());
        (await InvoicesAsync(s)).Should().NotContain(i => i.Kind == SubscriptionInvoiceKind.Fee);
        await fixture.RunAsync<SubscriptionLifecycleDailyService, int>(s.Tenant, x => x.RunDailyAsync());
        (await fixture.QueryAsync(s.Tenant, db => db.Contracts.AsNoTracking().SingleAsync(c => c.Id == s.Contract))).Status.Should().Be(ContractStatus.Active, "ainda no fim");
        await fixture.RunAsync<SubscriptionLifecycleDailyService, int>(s.Tenant, x => x.RunDailyAsync(), new AdjustmentClock(TimeSpan.FromDays(40)));
        (await fixture.QueryAsync(s.Tenant, db => db.Contracts.AsNoTracking().SingleAsync(c => c.Id == s.Contract))).Status.Should().Be(ContractStatus.Completed);

        // Regressão (Konebras): contrato sem assinatura cancela como antes.
        var plain = await fixture.QueryAsync(s.Tenant, async db =>
        {
            var now = DateTimeOffset.UtcNow;
            var quote = new Quote { Number = "ORC-K-" + Guid.NewGuid().ToString("N")[..8], PartyId = s.Party, Status = QuoteStatus.Approved, TotalPrice = 1_000m, CreatedAt = now };
            var row = new Contract
            {
                Number = "CTR-K-" + Guid.NewGuid().ToString("N")[..8], QuoteId = quote.Id, PartyId = s.Party, SignedAt = Today, TotalValue = 1_000m, RevenueAccountId = Guid.CreateVersion7(),
                CreatedAt = now, Snapshot = """{"items":[]}""",
            };
            db.AddRange(quote, row);
            await db.SaveChangesAsync();
            return row;
        });
        var cancelled = await PostAsync(s.Owner, $"/api/v1/contracts/{plain.Id}/cancel", new { reason = "Cliente desistiu", version = plain.Version });
        cancelled.StatusCode.Should().Be(HttpStatusCode.OK, await cancelled.Content.ReadAsStringAsync());
        (await fixture.QueryAsync(s.Tenant, db => db.Contracts.AsNoTracking().SingleAsync(c => c.Id == plain.Id))).Status.Should().Be(ContractStatus.Cancelled);
        (await fixture.QueryAsync(s.Tenant, db => db.SubscriptionChanges.AnyAsync(c => c.ContractId == plain.Id))).Should().BeFalse();
    }
    [Fact]
    public async Task Cancelar_sem_titulo_da_ultima_competencia_o_job_gera_a_mensalidade()
    {
        // Revisão A1: a multa cai na última competência; ainda sem a mensalidade dela, o job precisa gerá-la (a multa não cobre a competência).
        var s = await ScenarioAsync(fixture.TenantA, Today.AddMonths(-1));
        var preview = await PreviewAsync(s.Owner, s);
        var fee = preview.GetProperty("fee").GetDecimal();
        fee.Should().BeGreaterThan(0);
        var last = DateOnly.Parse(preview.GetProperty("lastBilledCompetence").GetString()!, CultureInfo.InvariantCulture);
        (await InvoicesAsync(s)).Should().BeEmpty();
        var version = (await SubscriptionAsync(s)).Version;
        var ok = await PostAsync(s.Owner, Base(s.Contract, s.Subscription) + "/cancel", new { reason = "Fim", confirmation = "CANCELAR", expectedFee = fee, version });
        ok.StatusCode.Should().Be(HttpStatusCode.OK, await ok.Content.ReadAsStringAsync());

        await BillAsync(s.Tenant);
        var invoices = await InvoicesAsync(s);
        invoices.Should().ContainSingle(i => i.Competence == last && i.Kind == SubscriptionInvoiceKind.Fee);
        invoices.Should().ContainSingle(i => i.Competence == last && i.Kind == SubscriptionInvoiceKind.Regular, "a mensalidade da última competência ainda é cobrada");
    }

    [Fact]
    public async Task Desfazer_o_cancelamento_o_job_gera_a_mensalidade_da_competencia_da_multa()
    {
        // Revisão A1, depois do desfazer: o título da multa foi cancelado, mas a linha Fee fica; a mensalidade daquela competência sai normalmente.
        var s = await ScenarioAsync(fixture.TenantB, Today.AddMonths(-1), noticeDays: 30);
        var preview = await PreviewAsync(s.Owner, s);
        var fee = preview.GetProperty("fee").GetDecimal();
        var last = DateOnly.Parse(preview.GetProperty("lastBilledCompetence").GetString()!, CultureInfo.InvariantCulture);
        var url = Base(s.Contract, s.Subscription) + "/cancel";
        var ok = await PostAsync(s.Owner, url, new { reason = "Pedido", confirmation = "CANCELAR", expectedFee = fee, version = (await SubscriptionAsync(s)).Version });
        ok.StatusCode.Should().Be(HttpStatusCode.OK, await ok.Content.ReadAsStringAsync());
        var undone = await PostAsync(s.Owner, url + "/undo", new { version = (await SubscriptionAsync(s)).Version });
        undone.StatusCode.Should().Be(HttpStatusCode.OK, await undone.Content.ReadAsStringAsync());

        await BillAsync(s.Tenant, new AdjustmentClock(TimeSpan.FromDays(SubscriptionLifecycleRules.Due(last, DueDay).AddDays(-5).DayNumber - Today.DayNumber)));
        (await InvoicesAsync(s)).Should().ContainSingle(i => i.Competence == last && i.Kind == SubscriptionInvoiceKind.Regular);
    }

    [Fact]
    public async Task Cancelamento_retroativo_vencido_e_acima_do_limite_exige_finance_approve()
    {
        // Revisão A2 e M5. Vencido: o retroativo de quem aprova assinaturas, sem finance.approve, não cancela títulos vencidos.
        var start = Today.AddMonths(-2).AddDays(-1);
        var s = await ScenarioAsync(fixture.TenantA, start);
        await BillAsync(s.Tenant);
        var (_, approver) = await fixture.ActorAsync(s.Tenant, owner: false, recentTwoFactor: true, "subscriptions.view", "subscriptions.cancel", "subscriptions.approve");
        var back = await PreviewAsync(approver, s, start);
        back.GetProperty("overdueCount").GetInt32().Should().BeGreaterThan(0);
        back.GetProperty("overdueTotal").GetDecimal().Should().BeGreaterThan(0);
        back.GetProperty("requiresFinanceApproval").GetBoolean().Should().BeTrue();
        back.GetProperty("showsCharges").GetBoolean().Should().BeFalse("sem finance.view, só a quantidade e o total (M5)");
        back.GetProperty("toCancel").GetArrayLength().Should().Be(0);
        back.GetProperty("toCancelCount").GetInt32().Should().BeGreaterThan(0);
        var url = Base(s.Contract, s.Subscription) + "/cancel";
        var version = (await SubscriptionAsync(s)).Version;
        var refused = await PostAsync(approver, url,
            new { requestedOn = start, reason = "Retroativo", confirmation = "CANCELAR", expectedFee = back.GetProperty("fee").GetDecimal(), version });
        refused.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        Code(await JsonAsync(refused)).Should().Be(SubscriptionLifecycleService.OverdueApprovalCode);

        // Data do pedido: quem não aprova assinaturas volta no máximo 3 dias.
        var (_, canceller) = await fixture.ActorAsync(s.Tenant, owner: false, recentTwoFactor: true, "subscriptions.view", "subscriptions.cancel");
        (await PostAsync(canceller, Base(s.Contract, s.Subscription) + "/cancel/preview", new { requestedOn = Today.AddDays(-10) })).StatusCode
            .Should().Be(HttpStatusCode.UnprocessableEntity);
        await PreviewAsync(canceller, s, Today.AddDays(-SubscriptionLifecycleService.RequestedOnBackDays));

        // Acima do limite da FIN-01 (R$ 1.000,00): os títulos futuros somam mais; sem finance.approve, não cancela.
        var f = await ScenarioAsync(fixture.TenantA, Today.AddMonths(-1));
        await BillAsync(f.Tenant, new AdjustmentClock(TimeSpan.FromDays(100)));
        var preview = await PreviewAsync(canceller, f);
        preview.GetProperty("toCancelTotal").GetDecimal().Should().BeGreaterThan(1_000m);
        preview.GetProperty("requiresFinanceApproval").GetBoolean().Should().BeTrue();
        var fee = preview.GetProperty("fee").GetDecimal();
        var fUrl = Base(f.Contract, f.Subscription) + "/cancel";
        var fVersion = (await SubscriptionAsync(f)).Version;
        var over = await PostAsync(canceller, fUrl, new { reason = "Pedido", confirmation = "CANCELAR", expectedFee = fee, version = fVersion });
        over.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        Code(await JsonAsync(over)).Should().Be(SubscriptionLifecycleService.CancelApprovalCode);

        // Com finance.approve passa, e o Proprietário é avisado dos títulos cancelados.
        var ok = await PostAsync(f.Owner, fUrl, new { reason = "Pedido", confirmation = "CANCELAR", expectedFee = fee, version = fVersion });
        ok.StatusCode.Should().Be(HttpStatusCode.OK, await ok.Content.ReadAsStringAsync());
        (await OwnerAlertsAsync(f)).Should().ContainSingle(x => x.Contains("títulos cancelados", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Troca_proposta_em_paralelo_da_409_e_quem_propos_nao_aprova()
    {
        var s = await ScenarioAsync(fixture.TenantB, Today.AddMonths(-3));
        var url = Base(s.Contract, s.Subscription);
        var version = (await SubscriptionAsync(s)).Version;
        object Body() => new { monthlyAmount = 700m, autoRenew = true, restartFidelity = false, chargeDifference = false, reason = "Upgrade", version };

        // Revisão B3: em paralelo, uma proposta só; as outras 409 (nunca 500).
        var results = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => PostAsync(s.Owner, url + "/changes", Body())));
        results.Count(r => r.StatusCode == HttpStatusCode.OK).Should().Be(1);
        results.Where(r => r.StatusCode != HttpStatusCode.OK).Should().OnlyContain(r => r.StatusCode == HttpStatusCode.Conflict);

        // Revisão M4: quem propôs não aprova (há outro aprovador); outro Proprietário aprova.
        var change = (await JsonAsync(results.Single(r => r.StatusCode == HttpStatusCode.OK))).GetProperty("change");
        var (_, other) = await fixture.ActorAsync(s.Tenant, owner: true, recentTwoFactor: true);
        var approveUrl = $"/api/v1/contracts/{s.Contract}/subscriptions/changes/{change.GetProperty("id").GetGuid()}/approve";
        var body = new { version = change.GetProperty("version").GetUInt32(), expectedEffectiveCompetence = change.GetProperty("effectiveIfApprovedToday").GetString() };
        var self = await PostAsync(s.Owner, approveUrl, body);
        self.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        Code(await JsonAsync(self)).Should().Be(SubscriptionLifecycleService.SelfApprovalCode);

        // Revisão B2: a vigência mostrada é obrigatória.
        (await PostAsync(other, approveUrl, new { version = change.GetProperty("version").GetUInt32() })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var approved = await PostAsync(other, approveUrl, body);
        approved.StatusCode.Should().Be(HttpStatusCode.OK, await approved.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Versao_obrigatoria_motivo_ate_200_e_suspensa_com_prazo_vencido_encerra()
    {
        var s = await ScenarioAsync(fixture.TenantA, Today.AddMonths(-3));
        var url = Base(s.Contract, s.Subscription);
        var version = (await SubscriptionAsync(s)).Version;

        // Revisão B1: sem a versão, 400 (não vira 0 em silêncio).
        (await PostAsync(s.Owner, url + "/suspend", new { reason = "Pausa" })).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        // Revisão B5: motivo livre até 200 caracteres.
        var longReason = await PostAsync(s.Owner, url + "/suspend", new { reason = new string('a', 201), version });
        longReason.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await PostAsync(s.Owner, url + "/suspend", new { reason = new string('a', 200), version })).StatusCode.Should().Be(HttpStatusCode.OK);

        // Revisão B6: a suspensa com prazo final vencido é encerrada pela rodada diária.
        await fixture.QueryAsync(s.Tenant, db => db.Database.ExecuteSqlAsync(
            $"UPDATE commercial.contract_subscriptions SET auto_renew = false, ends_on = {Today.AddDays(-2)} WHERE id = {s.Subscription}"));
        await fixture.RunAsync<SubscriptionLifecycleDailyService, int>(s.Tenant, x => x.RunDailyAsync());
        var sub = await SubscriptionAsync(s);
        sub.Status.Should().Be(SubscriptionStatus.Ended);
        (await fixture.QueryAsync(s.Tenant, db => db.SubscriptionChanges.AsNoTracking().CountAsync(c => c.SubscriptionId == s.Subscription && c.Kind == SubscriptionChangeKind.End)))
            .Should().Be(1);
    }
}
