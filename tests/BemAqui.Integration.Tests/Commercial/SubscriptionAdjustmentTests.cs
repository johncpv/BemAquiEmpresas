using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BemAqui.BuildingBlocks.Time;
using BemAqui.Commercial.Application;
using BemAqui.Commercial.Contracts;
using BemAqui.Commercial.Domain;
using BemAqui.Finance.Application;
using BemAqui.Finance.Domain;
using BemAqui.Integration.Tests.Finance;
using BemAqui.Platform.Domain;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Integration.Tests.Commercial;

/// <summary>
/// REC-01d, integração (Testcontainers, dois tenants, Commercial e Finance reais, Banco Central falso): proposta idempotente (repetida e em paralelo),
/// índice indisponível não trava, confirmação com 2FA, versão e trava digitada, aditivo "Reajuste", aviso ao cliente sem dado pessoal, título gerado não muda
/// e a competência da vigência sai pelo valor novo, IDOR, vencida sem mudar valor e dispensa.
/// </summary>
public sealed class SubscriptionAdjustmentTests(SubscriptionAdjustmentFixture fixture) : IClassFixture<SubscriptionAdjustmentFixture>
{
    private const int DueDay = 10;

    private static DateOnly Today => BusinessTime.Today(TimeProvider.System);

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response) => await response.Content.ReadFromJsonAsync<JsonElement>();

    private static string Code(JsonElement problem) => problem.GetProperty("code").GetString()!;

    private static string Base(Guid contract) => $"/api/v1/contracts/{contract}/subscriptions/adjustments";

    private sealed record Scenario(Tenant Tenant, HttpClient Owner, Guid Party, Guid Contract, Guid Subscription);

    private static async Task<HttpResponseMessage> PostAsync(HttpClient client, string url, object? body = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(body ?? new { }) };
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        return await client.SendAsync(request);
    }

    /// <summary>Contrato ativo com uma assinatura ativa desde <paramref name="baseDate"/> (a data-base do reajuste), R$ 500,00 no dia 10.</summary>
    private async Task<Scenario> ScenarioAsync(Tenant tenant, DateOnly baseDate, AdjustmentIndex index = AdjustmentIndex.Ipca, decimal? fixedPct = null, bool email = true)
    {
        var (_, owner) = await fixture.ActorAsync(tenant, owner: true, recentTwoFactor: true);
        var party = await BillingSlipFixture.CustomerAsync(owner, email: email);
        var settings = await owner.PutAsJsonAsync("/api/v1/finance/subscription-invoices/settings", new { leadDays = 10, autoBilling = false });
        settings.StatusCode.Should().Be(HttpStatusCode.OK, await settings.Content.ReadAsStringAsync());
        var (contract, subscription) = await fixture.QueryAsync(tenant, async db =>
        {
            var now = DateTimeOffset.UtcNow;
            var quote = new Quote { Number = "ORC-R-" + Guid.NewGuid().ToString("N")[..8], PartyId = party, Status = QuoteStatus.Approved, TotalPrice = 6_000m, CreatedAt = now };
            var row = new Contract
            {
                Number = "CTR-R-" + Guid.NewGuid().ToString("N")[..8], QuoteId = quote.Id, PartyId = party, SignedAt = baseDate, TotalValue = 6_000m, RevenueAccountId = Guid.CreateVersion7(),
                CreatedAt = now,
            };
            var terms = SubscriptionTerms.Defaults(500m, DueDay) with { AdjustmentIndex = index, AdjustmentFixedPct = fixedPct };
            var sub = ContractSubscription.From(row.Id, party, null, null, "Suporte mensal", terms, now);
            sub.Activate(baseDate);
            db.AddRange(quote, row, sub);
            await db.SaveChangesAsync();
            return (row.Id, sub.Id);
        });
        return new Scenario(tenant, owner, party, contract, subscription);
    }

    private Task<int> DailyAsync(Tenant tenant, TimeProvider? clock = null) => fixture.RunAsync<SubscriptionAdjustmentService, int>(tenant, s => s.RunDailyAsync(), clock);

    private Task<int> BillAsync(Tenant tenant, TimeProvider? clock = null) => fixture.RunAsync<SubscriptionInvoiceService, int>(tenant, s => s.GenerateAsync(), clock);

    private Task<List<SubscriptionAdjustment>> AdjustmentsAsync(Scenario s) =>
        fixture.QueryAsync(s.Tenant, db => db.SubscriptionAdjustments.AsNoTracking().Where(a => a.SubscriptionId == s.Subscription).ToListAsync());

    private Task<List<SubscriptionInvoice>> InvoicesAsync(Scenario s) =>
        fixture.QueryAsync(s.Tenant, db => db.SubscriptionInvoices.AsNoTracking().Where(i => i.SubscriptionId == s.Subscription).OrderBy(i => i.Competence).ToListAsync());

    private static async Task<JsonElement> RowAsync(HttpClient client, Scenario s, Guid id)
    {
        var list = await client.GetAsync(Base(s.Contract));
        list.StatusCode.Should().Be(HttpStatusCode.OK, await list.Content.ReadAsStringAsync());
        return (await JsonAsync(list)).EnumerateArray().Single(a => a.GetProperty("id").GetGuid() == id);
    }

    private static DateOnly Date(JsonElement e, string name) => DateOnly.Parse(e.GetProperty(name).GetString()!, CultureInfo.InvariantCulture);

    [Fact]
    public async Task Proposta_unica_confirmacao_vira_aditivo_e_so_a_vigencia_em_diante_sai_pelo_valor_novo()
    {
        var s = await ScenarioAsync(fixture.TenantA, Today.AddYears(-1).AddDays(20));
        await BillAsync(s.Tenant);
        var before = await InvoicesAsync(s);
        before.Should().NotBeEmpty().And.OnlyContain(i => i.Amount == 500m || i.Kind != SubscriptionInvoiceKind.Regular);

        // CA 3: o job repetido e em paralelo cria uma proposta só.
        await Task.WhenAll(DailyAsync(s.Tenant), DailyAsync(s.Tenant), DailyAsync(s.Tenant));
        var proposal = (await AdjustmentsAsync(s)).Should().ContainSingle().Subject;
        proposal.Status.Should().Be(AdjustmentStatus.Pending);
        proposal.Anniversary.Should().Be(Today.AddDays(20));
        proposal.ComputedPct.Should().Be(6.17m, "IPCA falso de 0,5% ao mês, composto em 12 meses");
        proposal.OldAmount.Should().Be(500m);

        var row = await RowAsync(s.Owner, s, proposal.Id);
        row.GetProperty("proposedAmount").GetDecimal().Should().Be(530.85m);
        row.GetProperty("typedThreshold").GetDecimal().Should().Be(12.34m);
        var expectedEffective = Date(row, "effectiveIfConfirmedToday");
        Date(row, "confirmBy").Should().BeOnOrAfter(Today);

        // CA 6: versão antiga = 409, nada muda.
        var stale = await PostAsync(s.Owner, $"{Base(s.Contract)}/{proposal.Id}/confirm", new { appliedPct = 6.17m, version = proposal.Version + 1 });
        stale.StatusCode.Should().Be(HttpStatusCode.Conflict);

        var confirmed = await PostAsync(s.Owner, $"{Base(s.Contract)}/{proposal.Id}/confirm", new { appliedPct = 6.17m, version = proposal.Version });
        confirmed.StatusCode.Should().Be(HttpStatusCode.OK, await confirmed.Content.ReadAsStringAsync());
        var result = await JsonAsync(confirmed);
        result.GetProperty("message").GetString().Should().Contain("Aviso enviado ao cliente");
        var effective = Date(result.GetProperty("adjustment"), "effectiveCompetence");
        effective.Should().Be(expectedEffective);
        AdjustmentRules.DueDate(effective, DueDay).Should().BeOnOrAfter(Today.AddDays(AdjustmentRules.NoticeDays), "30 dias do aviso (CA 8)");
        before.Should().OnlyContain(i => i.Competence < effective, "nunca vale numa competência já titulada");

        // Outra confirmação (outra chave): já decidida.
        var again = await PostAsync(s.Owner, $"{Base(s.Contract)}/{proposal.Id}/confirm", new { appliedPct = 6.17m, version = proposal.Version });
        again.StatusCode.Should().Be(HttpStatusCode.Conflict);

        // CA 7: aditivo "Reajuste" aprovado no contrato, evento sem dado pessoal e o aviso na fila para o contato de cobrança.
        var amendment = await fixture.QueryAsync(s.Tenant, db => db.ContractAmendments.AsNoTracking().SingleAsync(a => a.ContractId == s.Contract));
        amendment.Kind.Should().Be(AmendmentKind.Adjustment);
        amendment.Status.Should().Be(AmendmentStatus.Approved);
        amendment.ValueDelta.Should().Be(0m);
        amendment.Description.Should().Contain("IPCA 6,17%").And.Contain("530,85");
        var payloads = await fixture.QueryAsync(s.Tenant, db => db.OutboxMessages.AsNoTracking().Where(m => m.Type.Contains(nameof(SubscriptionAdjusted))).Select(m => m.Payload).ToListAsync());
        var payload = payloads.Single(p => p.Contains(s.Subscription.ToString(), StringComparison.Ordinal));
        payload.Should().NotContain("Suporte").And.NotContain("cobranca@").And.Contain("530.85");
        var mail = await fixture.QueryAsync(s.Tenant, db => db.EmailLogs.AsNoTracking().SingleAsync(l => l.RelatedId == proposal.Id));
        mail.Template.Should().Be(SubscriptionAdjustmentService.NoticeTemplate);
        mail.To.Should().Be("cobranca@cliente-boleto.com.br");

        // CA 8: o título já gerado não muda; rodar a cobrança "no futuro" gera até a vigência pelo valor antigo e a vigência pelo novo, sem duplicar.
        var future = new AdjustmentClock(TimeSpan.FromDays(AdjustmentRules.DueDate(effective, DueDay).AddDays(-5).DayNumber - Today.DayNumber));
        await BillAsync(s.Tenant, future);
        await BillAsync(s.Tenant, future);
        var after = await InvoicesAsync(s);
        after.Select(i => i.Competence).Should().OnlyHaveUniqueItems();
        after.Where(i => before.Select(b => b.Id).Contains(i.Id)).Select(i => (i.Id, i.Competence, i.Amount, i.ReceivableId)).Should()
            .BeEquivalentTo(before.Select(i => (i.Id, i.Competence, i.Amount, i.ReceivableId)), "título gerado nunca muda");
        after.Where(i => i.Competence < effective && i.Kind == SubscriptionInvoiceKind.Regular).Should().OnlyContain(i => i.Amount == 500m);
        after.Single(i => i.Competence == effective).Amount.Should().Be(530.85m);
        var receivableId = after.Single(i => i.Competence == effective).ReceivableId;
        var receivable = await fixture.QueryAsync(s.Tenant, db => db.Receivables.AsNoTracking().SingleAsync(r => r.Id == receivableId));
        receivable.Amount.Should().Be(530.85m);
    }

    [Fact]
    public async Task Indice_fora_do_ar_nao_trava_aviso_sem_email_e_dois_tenants_isolados()
    {
        fixture.Bcb.Down[AdjustmentIndex.IgpM] = true;
        try
        {
            var s = await ScenarioAsync(fixture.TenantB, Today.AddYears(-1).AddDays(25), AdjustmentIndex.IgpM, email: false);
            var other = await ScenarioAsync(fixture.TenantB, Today.AddYears(-1).AddDays(26), AdjustmentIndex.IgpM);
            var a = await ScenarioAsync(fixture.TenantA, Today.AddYears(-1).AddDays(25));
            await Task.WhenAll(DailyAsync(fixture.TenantA), DailyAsync(fixture.TenantB), DailyAsync(fixture.TenantB));

            // CA 1: BCB fora do ar = "índice a informar"; nada bloqueado.
            var proposal = (await AdjustmentsAsync(s)).Should().ContainSingle().Subject;
            proposal.ComputedPct.Should().BeNull();
            var row = await RowAsync(s.Owner, s, proposal.Id);
            row.GetProperty("summary").GetString().Should().Contain("a informar");
            (await AdjustmentsAsync(a)).Should().ContainSingle().Which.ComputedPct.Should().Be(6.17m, "o outro tenant usa o IPCA, que respondeu");

            // Dois tenants: o contrato do B não existe no A.
            (await a.Owner.GetAsync(Base(s.Contract))).StatusCode.Should().Be(HttpStatusCode.NotFound);
            (await PostAsync(a.Owner, $"{Base(s.Contract)}/{proposal.Id}/confirm", new { appliedPct = 5m, reason = "x", version = proposal.Version })).StatusCode
                .Should().Be(HttpStatusCode.NotFound);

            // CA 4: percentual digitado pede o motivo.
            var noReason = await PostAsync(s.Owner, $"{Base(s.Contract)}/{proposal.Id}/confirm", new { appliedPct = 5m, version = proposal.Version });
            noReason.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
            var ok = await PostAsync(s.Owner, $"{Base(s.Contract)}/{proposal.Id}/confirm",
                new { appliedPct = 5m, reason = "IGP-M de outubro informado pela contabilidade", version = proposal.Version });
            ok.StatusCode.Should().Be(HttpStatusCode.OK, await ok.Content.ReadAsStringAsync());
            var result = await JsonAsync(ok);
            result.GetProperty("adjustment").GetProperty("newAmount").GetDecimal().Should().Be(525m);

            // CA 9: sem e-mail de cobrança, a proposta fica confirmada e a tela oferece "Reenviar"; reenviar sem e-mail continua recusado.
            result.GetProperty("message").GetString().Should().Contain("Aviso não enviado");
            result.GetProperty("adjustment").GetProperty("noticeError").GetString().Should().Be(SubscriptionAdjustmentService.NoEmailMessage);
            var resend = await PostAsync(s.Owner, $"{Base(s.Contract)}/{proposal.Id}/notice");
            resend.StatusCode.Should().Be(HttpStatusCode.Conflict);
            Code(await JsonAsync(resend)).Should().Be("adjustment_notice_failed");

            // O índice voltou: a rodada seguinte completa a proposta que estava "a informar" (IGP-M falso de 0,4% ao mês = 4,91%).
            fixture.Bcb.Down[AdjustmentIndex.IgpM] = false;
            await DailyAsync(fixture.TenantB);
            (await AdjustmentsAsync(other)).Should().ContainSingle().Which.ComputedPct.Should().Be(4.91m);
        }
        finally
        {
            fixture.Bcb.Down[AdjustmentIndex.IgpM] = false;
        }
    }

    [Fact]
    public async Task Acesso_2FA_trava_digitada_vencida_sem_mudar_valor_e_dispensa()
    {
        var s = await ScenarioAsync(fixture.TenantA, Today.AddYears(-1).AddDays(10));
        var fixedScenario = await ScenarioAsync(fixture.TenantA, Today.AddYears(-1).AddDays(12), AdjustmentIndex.Fixed, 5m);
        var none = await ScenarioAsync(fixture.TenantA, Today.AddYears(-1).AddDays(12), AdjustmentIndex.None);
        await DailyAsync(s.Tenant);
        var proposal = (await AdjustmentsAsync(s)).Should().ContainSingle().Subject;
        // CA 5: % fixo usa o do contrato, sem o BCB; "sem reajuste" não gera proposta.
        var fixedProposal = (await AdjustmentsAsync(fixedScenario)).Should().ContainSingle().Subject;
        fixedProposal.ComputedPct.Should().Be(5m);
        fixedProposal.IndexFrom.Should().BeNull();
        (await AdjustmentsAsync(none)).Should().BeEmpty();
        var confirm = $"{Base(s.Contract)}/{proposal.Id}/confirm";

        // CA 11: ver com subscriptions.view; confirmar só com approve; sem o módulo, nem ver.
        var (_, viewer) = await fixture.ActorAsync(s.Tenant, owner: false, recentTwoFactor: true, "subscriptions.view");
        (await viewer.GetAsync(Base(s.Contract))).StatusCode.Should().Be(HttpStatusCode.OK);
        (await PostAsync(viewer, confirm, new { appliedPct = 6.17m, version = proposal.Version })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var (_, outsider) = await fixture.ActorAsync(s.Tenant, owner: false, recentTwoFactor: true, "projects.view");
        (await outsider.GetAsync(Base(s.Contract))).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // IDOR: a proposta pelo contrato errado = 404.
        (await PostAsync(s.Owner, $"{Base(fixedScenario.Contract)}/{proposal.Id}/confirm", new { appliedPct = 6.17m, version = proposal.Version })).StatusCode
            .Should().Be(HttpStatusCode.NotFound);

        // CA 6: sem a prova recente do 2FA, 403 two_factor_required.
        var (_, noOtp) = await fixture.ActorAsync(s.Tenant, owner: true, recentTwoFactor: false);
        var refused = await PostAsync(noOtp, confirm, new { appliedPct = 6.17m, version = proposal.Version });
        refused.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        Code(await JsonAsync(refused)).Should().Be("two_factor_required");

        // CA 4: acima de 2× o índice, só digitando CONFIRMAR.
        var typed = await PostAsync(s.Owner, confirm, new { appliedPct = 20m, reason = "Combinado em reunião", version = proposal.Version });
        typed.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        Code(await JsonAsync(typed)).Should().Be(SubscriptionAdjustmentService.TypedRequiredCode);

        // CA 10: passou do aniversário sem confirmação: vencida, com alerta, e o valor não muda.
        await DailyAsync(s.Tenant, new AdjustmentClock(TimeSpan.FromDays(15)));
        var overdue = (await AdjustmentsAsync(s)).Single();
        overdue.Status.Should().Be(AdjustmentStatus.Overdue);
        var billable = await fixture.RunAsync<ISubscriptionReader, BillableSubscription?>(s.Tenant, r => r.FindActiveAsync(s.Subscription));
        billable!.AmountFor(Today.AddYears(2)).Should().Be(500m);

        // Dispensar exige motivo; dispensada, não confirma mais.
        (await PostAsync(s.Owner, $"{Base(s.Contract)}/{proposal.Id}/dismiss", new { reason = " ", version = overdue.Version })).StatusCode
            .Should().Be(HttpStatusCode.UnprocessableEntity);
        var dismissed = await PostAsync(s.Owner, $"{Base(s.Contract)}/{proposal.Id}/dismiss", new { reason = "Cliente estratégico: sem reajuste este ano", version = overdue.Version });
        dismissed.StatusCode.Should().Be(HttpStatusCode.OK, await dismissed.Content.ReadAsStringAsync());
        (await JsonAsync(dismissed)).GetProperty("adjustment").GetProperty("status").GetString().Should().Be("Dismissed");
        (await PostAsync(s.Owner, confirm, new { appliedPct = 6.17m, version = overdue.Version })).StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await fixture.QueryAsync(s.Tenant, db => db.ContractAmendments.CountAsync(a => a.ContractId == s.Contract))).Should().Be(0);
    }
}
