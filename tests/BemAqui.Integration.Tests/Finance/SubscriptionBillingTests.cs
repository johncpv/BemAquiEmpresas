using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BemAqui.BuildingBlocks.Email;
using BemAqui.BuildingBlocks.Time;
using BemAqui.Finance.Application;
using BemAqui.Finance.Contracts;
using BemAqui.Finance.Domain;
using BemAqui.Host.Persistence;
using BemAqui.Production.Contracts;
using BemAqui.SharedKernel;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using static BemAqui.Integration.Tests.Finance.SubscriptionBillingFixture;

namespace BemAqui.Integration.Tests.Finance;

/// <summary>
/// REC-01b, integração (Testcontainers, dois tenants, Inter falso): geração idempotente (repetida, em paralelo e em dois tenants), cortesia, boleto e e-mail
/// pela BNK-01b, sem Inter o título fica e nada vai ao cliente, "Enviar sem boleto" só com confirmação, régua, fluxo de caixa sem duplicar, DRE na
/// competência e na conta própria, acesso e regressão do tenant sem assinatura.
/// </summary>
public sealed class SubscriptionBillingTests(SubscriptionBillingFixture fixture) : IClassFixture<SubscriptionBillingFixture>
{
    private const string Base = "/api/v1/finance/subscription-invoices";

    private static DateOnly Today => BusinessTime.Today(TimeProvider.System);

    /// <summary>Dia fixo que cai dentro da antecedência de 10 dias a partir de hoje (o 1º título vence em até 8 dias).</summary>
    private static int DueSoon => Math.Min(Today.Day + 5, 28);

    private Task<int> GenerateAsync(BemAqui.Platform.Domain.Tenant tenant) => fixture.RunAsync<SubscriptionInvoiceService, int>(tenant, s => s.GenerateAsync());

    private Task<List<SubscriptionInvoice>> InvoicesAsync(BemAqui.Platform.Domain.Tenant tenant, Guid subscriptionId) =>
        fixture.QueryAsync(tenant, db => db.SubscriptionInvoices.AsNoTracking().Where(i => i.SubscriptionId == subscriptionId).OrderBy(i => i.Competence).ToListAsync());

    private static int Expected(BillableSubscriptionShape s) =>
        SubscriptionSchedule.DueUntil(s.Monthly, s.DueDay, s.StartedOn, s.FreeMonths, s.Prorated, Today, SubscriptionSchedule.DefaultLeadDays).Count();

    /// <summary>O job da emissão (o consumidor só enfileira), rodado à mão no escopo do tenant.</summary>
    private Task<Result> BillJobAsync(BemAqui.Platform.Domain.Tenant tenant, Guid invoiceId) =>
        fixture.RunAsync<SubscriptionBillingService, Result>(tenant, s => s.BillAsync(invoiceId, manual: false));

    /// <summary>
    /// Espera os jobs da cobrança capturados neste host. O consumidor do outbox não entra aqui: o host base da TenancyFixture também despacha o outbox dos
    /// mesmos bancos (com o Hangfire sem servidor), então o teste roda o job à mão.
    /// </summary>
    private Task WaitJobsAsync(Guid invoiceId, int count) => WaitAsync(() => Task.FromResult(fixture.Jobs.Created.ToList()
        .Where(c => c.Job.Type == typeof(SubscriptionInvoiceBillingJob)).Select(c => c.Job.Args[1]).OfType<SubscriptionInvoiceJobArgs>().Count(a => a.InvoiceId == invoiceId) >= count),
        "Os jobs da cobrança não foram agendados.");

    private sealed record BillableSubscriptionShape(decimal Monthly, int DueDay, DateOnly StartedOn, int FreeMonths, bool Prorated);

    [Fact]
    public async Task Gera_titulo_da_competencia_uma_vez_com_cortesia_e_conta_propria()
    {
        var (_, owner) = await fixture.ActorAsync(fixture.TenantA, owner: true);
        var party = await BillingSlipFixture.CustomerAsync(owner);
        var start = Today.AddMonths(-2);
        var sub = fixture.Subscriptions.Add(fixture.TenantA.Id, party, start, monthly: 450m, dueDay: 10, freeMonths: 1);
        var expected = Expected(new(450m, 10, start, 1, false));

        await GenerateAsync(fixture.TenantA);
        await GenerateAsync(fixture.TenantA); // CA 2: reexecutar o dia não duplica

        var invoices = await InvoicesAsync(fixture.TenantA, sub.Id);
        invoices.Should().HaveCount(expected);
        invoices.Select(i => i.Competence).Should().OnlyHaveUniqueItems();
        // CA 4: carência vira cortesia, sem título.
        invoices[0].Kind.Should().Be(SubscriptionInvoiceKind.Waived);
        invoices[0].Status.Should().Be(SubscriptionInvoiceStatus.Waived);
        invoices[0].ReceivableId.Should().BeNull();
        var regular = invoices[1];
        regular.Kind.Should().Be(SubscriptionInvoiceKind.Regular);
        regular.Amount.Should().Be(450m);

        // CA 1 e 12: título Subscription com a descrição, emissão hoje, vencimento no dia fixo e a conta "Receita de assinaturas".
        var receivable = await fixture.QueryAsync(fixture.TenantA, db => db.Receivables.AsNoTracking().SingleAsync(r => r.Id == regular.ReceivableId));
        receivable.Origin.Should().Be(DocumentOrigin.Subscription);
        receivable.OriginId.Should().Be(regular.Id);
        receivable.Description.Should().Be($"Mensalidade Suporte mensal {regular.Competence:MM'/'yyyy}");
        receivable.IssueDate.Should().Be(Today);
        receivable.DueDate.Should().Be(regular.DueDate);
        receivable.Amount.Should().Be(450m);
        var account = await fixture.QueryAsync(fixture.TenantA, db => db.Accounts.AsNoTracking().SingleAsync(a => a.Id == receivable.AccountId));
        account.Name.Should().Be(SubscriptionSettingsService.RevenueAccountName);
        account.DreGroup.Should().Be(DreGroup.GrossRevenue);

        // O evento vai ao outbox sem dado pessoal (só ids).
        var payloads = await fixture.QueryAsync(fixture.TenantA, db => db.OutboxMessages.Where(m => m.Type.Contains(nameof(SubscriptionInvoiceIssued))).Select(m => m.Payload).ToListAsync());
        payloads.Should().Contain(p => p.Contains(regular.Id.ToString(), StringComparison.Ordinal));
        payloads.Should().OnlyContain(p => !p.Contains("Suporte", StringComparison.Ordinal) && !p.Contains("cobranca@", StringComparison.Ordinal));

        // CA 10: o título da assinatura entra na régua como os demais.
        CollectionEligibility.StateReason(receivable).Should().BeNull();
    }

    [Fact]
    public async Task Dois_jobs_em_paralelo_e_dois_tenants_geram_um_titulo_por_competencia()
    {
        var (_, ownerA) = await fixture.ActorAsync(fixture.TenantA, owner: true);
        var (_, ownerB) = await fixture.ActorAsync(fixture.TenantB, owner: true);
        var partyA = await BillingSlipFixture.CustomerAsync(ownerA);
        var partyB = await BillingSlipFixture.CustomerAsync(ownerB);
        var start = Today.AddMonths(-1);
        var subA = fixture.Subscriptions.Add(fixture.TenantA.Id, partyA, start, monthly: 100m, dueDay: 5);
        var subB = fixture.Subscriptions.Add(fixture.TenantB.Id, partyB, start, monthly: 200m, dueDay: 5);
        var expected = Expected(new(100m, 5, start, 0, false));

        // CA 2: dois jobs no mesmo tenant e os dois tenants ao mesmo tempo.
        await Task.WhenAll(GenerateAsync(fixture.TenantA), GenerateAsync(fixture.TenantA), GenerateAsync(fixture.TenantB), GenerateAsync(fixture.TenantB));

        var a = await InvoicesAsync(fixture.TenantA, subA.Id);
        var b = await InvoicesAsync(fixture.TenantB, subB.Id);
        a.Should().HaveCount(expected);
        b.Should().HaveCount(expected);
        (await InvoicesAsync(fixture.TenantA, subB.Id)).Should().BeEmpty();
        (await InvoicesAsync(fixture.TenantB, subA.Id)).Should().BeEmpty();
        var ids = a.Select(i => i.Id).ToList();
        (await fixture.QueryAsync(fixture.TenantA, db => db.Receivables.CountAsync(r => r.Origin == DocumentOrigin.Subscription && r.OriginId != null && ids.Contains(r.OriginId.Value))))
            .Should().Be(expected);
        b.Should().OnlyContain(i => i.Amount == 200m);
    }

    [Fact]
    public async Task Sem_Inter_o_titulo_fica_e_nada_vai_ao_cliente()
    {
        // Tenant B sem integração do Inter (a aprovação do Inter ainda não saiu).
        var (_, owner) = await fixture.ActorAsync(fixture.TenantB, owner: true);
        var party = await BillingSlipFixture.CustomerAsync(owner);
        var sub = fixture.Subscriptions.Add(fixture.TenantB.Id, party, Today, monthly: 321.45m, dueDay: DueSoon);
        await GenerateAsync(fixture.TenantB);
        var invoice = (await InvoicesAsync(fixture.TenantB, sub.Id))[0];

        // CA 8: o job da emissão (que o consumidor enfileira) tenta, o boleto fica pendente com o motivo e o recuo agendado; o título não muda.
        await BillJobAsync(fixture.TenantB, invoice.Id);
        var pending = (await InvoicesAsync(fixture.TenantB, sub.Id))[0];
        pending.Status.Should().Be(SubscriptionInvoiceStatus.BillingPending);
        pending.BillingError.Should().Be(SubscriptionBillingService.InterPendingMessage);
        pending.Attempts.Should().Be(1);
        await WaitJobsAsync(invoice.Id, 1);
        // Revisão da REC-01b (M1): com tentativas automáticas pela frente, "Enviar sem boleto" é recusado.
        var early = await owner.PostAsJsonAsync($"{Base}/{invoice.Id}/send-without-slip", new { confirm = true });
        early.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await JsonAsync(early)).GetProperty("code").GetString().Should().Be(SubscriptionBillingService.NotExhaustedCode);
        var receivable = await fixture.QueryAsync(fixture.TenantB, db => db.Receivables.AsNoTracking().SingleAsync(r => r.Id == invoice.ReceivableId));
        receivable.Status.Should().Be(ReceivableStatus.Open);
        receivable.Amount.Should().Be(321.45m);
        receivable.BillingSlipId.Should().BeNull();

        // Esgota as 3 tentativas (job de reenvio): aviso aos de finance.edit, alerta no resumo e nenhum e-mail ao cliente.
        await BillJobAsync(fixture.TenantB, invoice.Id);
        await BillJobAsync(fixture.TenantB, invoice.Id);
        await BillJobAsync(fixture.TenantB, invoice.Id);
        var exhausted = (await InvoicesAsync(fixture.TenantB, sub.Id))[0];
        exhausted.Attempts.Should().Be(SubscriptionInvoice.MaxAttempts);
        (await fixture.QueryAsync(fixture.TenantB, db => db.Notifications.CountAsync(n => n.Type == SubscriptionBillingService.NotificationType))).Should().BeGreaterThan(0);
        var summary = await JsonAsync(await owner.GetAsync(Base + "/summary"));
        summary.GetProperty("exhausted").GetInt32().Should().BeGreaterThanOrEqualTo(1);
        (await fixture.QueryAsync(fixture.TenantB, db => db.EmailLogs.CountAsync(l => l.To == "cobranca@cliente-boleto.com.br"))).Should().Be(0);

        // "Enviar sem boleto" só com confirmação e uma vez só; "Tentar de novo" zera as tentativas e mostra o motivo.
        var ask = await owner.PostAsJsonAsync($"{Base}/{invoice.Id}/send-without-slip", new { confirm = false });
        ask.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await JsonAsync(ask)).GetProperty("code").GetString().Should().Be(SubscriptionBillingService.ConfirmCode);
        var sent = await owner.PostAsJsonAsync($"{Base}/{invoice.Id}/send-without-slip", new { confirm = true });
        sent.StatusCode.Should().Be(HttpStatusCode.OK, await sent.Content.ReadAsStringAsync());
        (await JsonAsync(sent)).GetProperty("message").GetString().Should().Be("Enviado");
        var twice = await owner.PostAsJsonAsync($"{Base}/{invoice.Id}/send-without-slip", new { confirm = true });
        twice.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await JsonAsync(twice)).GetProperty("code").GetString().Should().Be(SubscriptionBillingService.NoticeAlreadySentCode);
        var retry = await owner.PostAsync($"{Base}/{invoice.Id}/retry", null);
        retry.StatusCode.Should().Be(HttpStatusCode.OK, await retry.Content.ReadAsStringAsync());
        (await JsonAsync(retry)).GetProperty("invoice").GetProperty("attempts").GetInt32().Should().Be(1);

        // CA 9: destinatário do cadastro, modelo de lista fixa, sem CPF/CNPJ no assunto nem no corpo.
        var log = await fixture.QueryAsync(fixture.TenantB, db => db.EmailLogs.AsNoTracking().SingleAsync(l => l.RelatedId == invoice.Id));
        log.Template.Should().Be(SubscriptionBillingService.NoticeTemplate);
        log.To.Should().Be("cobranca@cliente-boleto.com.br");
        var document = await fixture.QueryAsync(fixture.TenantB, db => db.Parties.AsNoTracking().Where(p => p.Id == party).Select(p => p.Document).SingleAsync());
        log.Model.Should().NotContain(document!).And.Contain("321,45");
        log.Subject.Should().NotContain(document!);
    }

    [Fact]
    public async Task Com_o_Inter_falso_emite_o_boleto_e_envia_ao_cliente()
    {
        var (_, owner) = await fixture.ActorAsync(fixture.TenantA, owner: true);
        await fixture.IntegrationAsync(fixture.TenantA, owner);
        var party = await BillingSlipFixture.CustomerAsync(owner);
        var sub = fixture.Subscriptions.Add(fixture.TenantA.Id, party, Today, monthly: 99.9m, dueDay: DueSoon, plan: "Plano Ouro");
        await GenerateAsync(fixture.TenantA);
        var invoice = (await InvoicesAsync(fixture.TenantA, sub.Id))[0];

        // CA 7: o job da emissão (que o consumidor enfileira) pede o boleto pela BNK-01b (o envio ao contato de cobrança sai quando o banco emite).
        await BillJobAsync(fixture.TenantA, invoice.Id);
        var slip = await fixture.QueryAsync(fixture.TenantA, db => db.BillingSlips.AsNoTracking().SingleAsync(s => s.ReceivableId == invoice.ReceivableId));
        slip.SendOnIssue.Should().BeTrue();
        slip.ClientRequestId.Should().Be(invoice.Id);
        slip.FinePct.Should().Be(2m);
        await using (var scope = await fixture.ScopeAsync(fixture.TenantA))
        {
            await Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.GetRequiredService<BillingSlipProcessor>(scope.ServiceProvider).IssueAsync(slip.Id);
        }

        await WaitAsync(async () => (await InvoicesAsync(fixture.TenantA, sub.Id))[0].Status == SubscriptionInvoiceStatus.Billed, "A cobrança não foi a Billed.");
        var log = await fixture.QueryAsync(fixture.TenantA, db => db.EmailLogs.AsNoTracking().SingleAsync(l => l.RelatedId == slip.Id));
        log.To.Should().Be("cobranca@cliente-boleto.com.br");
        log.AttachmentIds.Should().ContainSingle();

        // Reentrega do evento não pede outro boleto.
        await BillJobAsync(fixture.TenantA, invoice.Id);
        (await fixture.QueryAsync(fixture.TenantA, db => db.BillingSlips.CountAsync(s => s.ReceivableId == invoice.ReceivableId))).Should().Be(1);

        // A tela lista com o chip "Boleto enviado".
        var list = await JsonAsync(await owner.GetAsync($"{Base}?partyId={party}"));
        var row = list.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("id").GetGuid() == invoice.Id);
        row.GetProperty("chip").GetString().Should().Be("Billed");
        row.GetRawText().Should().NotContain("cobranca@");
    }

    [Fact]
    public async Task Fluxo_de_caixa_preve_as_competencias_sem_duplicar_e_DRE_na_competencia()
    {
        var (_, owner) = await fixture.ActorAsync(fixture.TenantA, owner: true);
        var party = await BillingSlipFixture.CustomerAsync(owner);
        var sub = fixture.Subscriptions.Add(fixture.TenantA.Id, party, Today.AddMonths(-1), monthly: 777.77m, dueDay: 15, plan: "Plano Fluxo");
        await GenerateAsync(fixture.TenantA);
        var titled = (await InvoicesAsync(fixture.TenantA, sub.Id)).Select(i => i.Competence).ToHashSet();

        // CA 11: previstas até 12 meses, sem as competências já tituladas.
        var forecasts = await fixture.RunAsync<CashFlowService, IReadOnlyList<SubscriptionForecast>>(fixture.TenantA, s => s.SubscriptionForecastsAsync(Today, Today.AddDays(365)));
        var mine = forecasts.Where(f => f.SubscriptionId == sub.Id).ToList();
        mine.Should().NotBeEmpty();
        mine.Should().OnlyContain(f => !titled.Contains(f.Competence) && f.Amount == 777.77m && f.DueDate >= Today && f.DueDate <= Today.AddMonths(12));
        mine.Select(f => f.Competence).Should().OnlyHaveUniqueItems();
        var day = mine[0].DueDate;
        var detail = await JsonAsync(await owner.GetAsync($"/api/v1/finance/cash-flow/day?date={day:yyyy-MM-dd}"));
        detail.GetProperty("items").EnumerateArray().Should().Contain(i => i.GetProperty("kind").GetString() == CashFlowService.SubscriptionForecastKind
            && i.GetProperty("amount").GetDecimal() == 777.77m);

        // CA 12: o DRE reconhece a mensalidade no mês da competência, na conta "Receita de assinaturas".
        var invoice = (await InvoicesAsync(fixture.TenantA, sub.Id)).First(i => i.ReceivableId != null);
        var receivable = await fixture.QueryAsync(fixture.TenantA, db => db.Receivables.AsNoTracking().SingleAsync(r => r.Id == invoice.ReceivableId));
        var monthEnd = invoice.Competence.AddMonths(1).AddDays(-1);
        var recognized = await fixture.RunAsync<IEnumerable<IRevenueRecognition>, RevenueRecognitionResult>(fixture.TenantA, s => s.First(r => r.Basis == RevenueBasis.Title).RecognizeAsync(invoice.Competence, monthEnd, null));
        recognized.Amounts.Should().Contain(a => a.AccountId == receivable.AccountId && a.Date == invoice.Competence && a.Amount >= 777.77m);
        if (receivable.IssueDate < invoice.Competence)
        {
            var before = await fixture.RunAsync<IEnumerable<IRevenueRecognition>, RevenueRecognitionResult>(fixture.TenantA, s => s.First(r => r.Basis == RevenueBasis.Title).RecognizeAsync(receivable.IssueDate, invoice.Competence.AddDays(-1), null));
            before.Amounts.Should().NotContain(a => a.AccountId == receivable.AccountId && a.Date == receivable.IssueDate && a.Amount == 777.77m);
        }
    }

    [Fact]
    public async Task Acesso_e_tenant_sem_assinatura_nao_muda()
    {
        // Tenant B com só finance.view: lista sim, ações não; a conta de receita exige finance.approve.
        var (_, viewer) = await fixture.ActorAsync(fixture.TenantB, owner: false, "finance.view");
        (await viewer.GetAsync(Base)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await viewer.PostAsync($"{Base}/{Guid.NewGuid()}/retry", null)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var (_, editor) = await fixture.ActorAsync(fixture.TenantB, owner: false, "finance.view", "finance.edit");
        var accountId = await fixture.QueryAsync(fixture.TenantB, db => db.Accounts.Where(a => a.Code == "1.1").Select(a => a.Id).SingleAsync());
        var denied = await editor.PutAsJsonAsync(Base + "/settings", new { leadDays = 15, autoBilling = true, revenueAccountId = accountId });
        denied.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await editor.PutAsJsonAsync(Base + "/settings", new { leadDays = 46, autoBilling = true, revenueAccountId = (Guid?)null })).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        var saved = await editor.PutAsJsonAsync(Base + "/settings", new { leadDays = 12, autoBilling = false, revenueAccountId = (Guid?)null });
        saved.StatusCode.Should().Be(HttpStatusCode.OK, await saved.Content.ReadAsStringAsync());
        (await JsonAsync(saved)).GetProperty("leadDays").GetInt32().Should().Be(12);
        (await editor.PutAsJsonAsync(Base + "/settings", new { leadDays = 10, autoBilling = true, revenueAccountId = (Guid?)null })).StatusCode.Should().Be(HttpStatusCode.OK);

        // CA 13: módulo de assinaturas desligado = 403 module_not_released.
        await fixture.SetModuleAsync(fixture.TenantB, "subscriptions", false);
        try
        {
            var blocked = await viewer.GetAsync(Base);
            blocked.StatusCode.Should().Be(HttpStatusCode.Forbidden);
            (await JsonAsync(blocked)).GetProperty("code").GetString().Should().Be("module_not_released");
        }
        finally
        {
            await fixture.SetModuleAsync(fixture.TenantB, "subscriptions", true);
        }
    }

    [Fact]
    public async Task Tenant_sem_assinatura_nao_ganha_conta_parametro_nem_previsao()
    {
        // Regressão Konebras (tenant sem assinatura): o job não grava nada, nem a conta de receita nem parâmetros, e o fluxo não muda.
        var tenant = await fixture.Tenancy.ProvisionAsync("empresa-c-" + Guid.NewGuid().ToString("N")[..6], "Empresa C Ltda", "c" + Guid.NewGuid().ToString("N")[..6] + ".localhost");
        (await GenerateAsync(tenant)).Should().Be(0);
        (await fixture.QueryAsync(tenant, db => db.Accounts.IgnoreQueryFilters().AnyAsync(a => a.SeedKey == SubscriptionSettingsService.RevenueSeedKey))).Should().BeFalse();
        (await fixture.QueryAsync(tenant, db => db.FinanceParameters.AnyAsync(p => p.Key.StartsWith("finance.subscription_")))).Should().BeFalse();
        (await fixture.QueryAsync(tenant, db => db.SubscriptionInvoices.AnyAsync())).Should().BeFalse();
        (await fixture.RunAsync<CashFlowService, IReadOnlyList<SubscriptionForecast>>(tenant, s => s.SubscriptionForecastsAsync(Today, Today.AddDays(365)))).Should().BeEmpty();
    }

    [Fact]
    [Trait(LoadTest.Trait, LoadTest.Value)]
    public async Task Carga_5_mil_assinaturas_num_dia()
    {
        var (_, owner) = await fixture.ActorAsync(fixture.TenantA, owner: true);
        var party = await BillingSlipFixture.CustomerAsync(owner);
        // Sem a emissão automática: a carga mede a geração (o boleto tem os seus próprios testes).
        await fixture.RunAsync<SubscriptionSettingsService, Result<SubscriptionSettings>>(fixture.TenantA, s => s.UpdateAsync(new SubscriptionSettingsInput(10, false, null)));
        try
        {
            var ids = Enumerable.Range(0, 5000).Select(_ => fixture.Subscriptions.Add(fixture.TenantA.Id, party, Today, monthly: 10m, dueDay: DueSoon, plan: "Carga").Id).ToHashSet();
            var watch = System.Diagnostics.Stopwatch.StartNew();
            await GenerateAsync(fixture.TenantA);
            watch.Elapsed.Should().BeLessThan(TimeSpan.FromMinutes(5));
            var list = ids.ToList();
            (await fixture.QueryAsync(fixture.TenantA, db => db.SubscriptionInvoices.CountAsync(i => list.Contains(i.SubscriptionId)))).Should().Be(5000);
        }
        finally
        {
            await fixture.RunAsync<SubscriptionSettingsService, Result<SubscriptionSettings>>(fixture.TenantA, s => s.UpdateAsync(new SubscriptionSettingsInput(10, true, null)));
        }
    }

    /// <summary>Calendário do tenant com todos os dias úteis (a régua roda em qualquer dia da semana).</summary>
    private async Task EveryDayAsync(BemAqui.Platform.Domain.Tenant tenant)
    {
        await using var scope = await fixture.ScopeAsync(tenant);
        var db = Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.GetRequiredService<TenantDbContext>(scope.ServiceProvider);
        var calendars = db.Set<BemAqui.Production.Domain.Calendar>();
        var all = Enum.GetValues<Weekday>().ToList();
        var calendar = await calendars.FirstOrDefaultAsync(c => c.IsDefault);
        if (calendar is null)
        {
            calendars.Add(new BemAqui.Production.Domain.Calendar { Name = "Padrão", IsDefault = true, WorkingDays = all, CreatedAt = DateTimeOffset.UtcNow });
        }
        else
        {
            calendar.WorkingDays = all;
        }

        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task Regua_nao_lembra_mensalidade_sem_boleto()
    {
        // Revisão da REC-01b (A1): Inter falso fora do ar; o título da mensalidade vence em 3 dias (passo -3 hoje) e não tem boleto emitido.
        var (_, owner) = await fixture.ActorAsync(fixture.TenantA, owner: true);
        await fixture.IntegrationAsync(fixture.TenantA, owner);
        await EveryDayAsync(fixture.TenantA);
        var rule = await owner.PutAsJsonAsync("/api/v1/settings/billing/collection-rule", new
        {
            isActive = true, sendTime = "07:00", steps = CollectionRules.DefaultSteps.Select(x => new { days = x.Days, text = x.Text }).ToArray(), replyTo = (string?)null,
            version = (uint?)null,
        });
        rule.StatusCode.Should().Be(HttpStatusCode.OK, await rule.Content.ReadAsStringAsync());
        var party = await BillingSlipFixture.CustomerAsync(owner);
        var sub = fixture.Subscriptions.Add(fixture.TenantA.Id, party, Today, monthly: 55.5m, dueDay: Today.Day, plan: "Plano Régua");
        await GenerateAsync(fixture.TenantA);
        var invoice = (await InvoicesAsync(fixture.TenantA, sub.Id))[0];
        invoice.DueDate.Should().Be(Today.AddDays(SubscriptionSchedule.FirstDueMinDays));

        fixture.Inter.Billing.ServerErrors = 100;
        try
        {
            await BillJobAsync(fixture.TenantA, invoice.Id);
            var slipId = await fixture.QueryAsync(fixture.TenantA, db => db.BillingSlips.Where(x => x.ReceivableId == invoice.ReceivableId).Select(x => x.Id).SingleAsync());
            await using (var scope = await fixture.ScopeAsync(fixture.TenantA))
            {
                await Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.GetRequiredService<BillingSlipProcessor>(scope.ServiceProvider).IssueAsync(slipId);
            }
        }
        finally
        {
            fixture.Inter.Billing.ServerErrors = 0;
        }

        (await fixture.QueryAsync(fixture.TenantA, db => db.BillingSlips.AnyAsync(x => x.ReceivableId == invoice.ReceivableId && x.Status == BillingSlipStatus.Issued))).Should().BeFalse();
        var evening = BusinessTime.StartOfDayUtc(Today).AddHours(20).AddMinutes(30);
        await fixture.RunAsync<CollectionReminderRunner, CollectionRunResult>(fixture.TenantA, r => r.RunAtAsync(evening));

        var notices = await fixture.QueryAsync(fixture.TenantA, db => db.CollectionNotices.AsNoTracking().Where(n => n.ReceivableId == invoice.ReceivableId).ToListAsync());
        notices.All(n => n.Status == CollectionNoticeStatus.Skipped && n.SkipReason == CollectionEligibility.NoSlipReason).Should().BeTrue();
        var receivableId = invoice.ReceivableId!.Value;
        (await fixture.QueryAsync(fixture.TenantA, db => db.EmailLogs.CountAsync(l => l.Template == EmailDispatchLimiter.CollectionReminderTemplate && l.RelatedId == receivableId)))
            .Should().Be(0, "nenhum lembrete sai sem boleto");
        (await fixture.RunAsync<CollectionEligibility, string?>(fixture.TenantA, e => e.ReasonAsync(invoice.ReceivableId!.Value))).Should().Be(CollectionEligibility.NoSlipReason);

        // O "Enviar sem boleto" já feito libera a régua (o cliente já sabe da mensalidade).
        await fixture.QueryAsync(fixture.TenantA, db => db.SubscriptionInvoices.Where(i => i.Id == invoice.Id).ExecuteUpdateAsync(x => x.SetProperty(i => i.NoticeSentAt, DateTimeOffset.UtcNow)));
        (await fixture.RunAsync<CollectionEligibility, string?>(fixture.TenantA, e => e.ReasonAsync(invoice.ReceivableId!.Value))).Should().BeNull();
    }

    [Fact]
    public async Task Cobranca_automatica_desligada_entra_no_alerta_e_emite_pelo_botao()
    {
        // Revisão da REC-01b (M2).
        var (_, owner) = await fixture.ActorAsync(fixture.TenantA, owner: true);
        await fixture.IntegrationAsync(fixture.TenantA, owner);
        var party = await BillingSlipFixture.CustomerAsync(owner);
        await fixture.RunAsync<SubscriptionSettingsService, Result<SubscriptionSettings>>(fixture.TenantA, s => s.UpdateAsync(new SubscriptionSettingsInput(10, false, null)));
        try
        {
            var sub = fixture.Subscriptions.Add(fixture.TenantA.Id, party, Today, monthly: 70m, dueDay: DueSoon, plan: "Plano Manual");
            await GenerateAsync(fixture.TenantA);
            var invoice = (await InvoicesAsync(fixture.TenantA, sub.Id))[0];
            await BillJobAsync(fixture.TenantA, invoice.Id);
            (await InvoicesAsync(fixture.TenantA, sub.Id))[0].Status.Should().Be(SubscriptionInvoiceStatus.Generated, "a emissão automática está desligada");

            var summary = await JsonAsync(await owner.GetAsync(Base + "/summary"));
            summary.GetProperty("awaitingManual").GetInt32().Should().BeGreaterThanOrEqualTo(1);
            var list = await JsonAsync(await owner.GetAsync($"{Base}?partyId={party}&pendingOnly=true"));
            var row = list.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("id").GetGuid() == invoice.Id);
            row.GetProperty("manualBilling").GetBoolean().Should().BeTrue();

            // "Emitir boleto" (a mesma rota do "Tentar de novo") pede o boleto já.
            var issued = await owner.PostAsync($"{Base}/{invoice.Id}/retry", null);
            issued.StatusCode.Should().Be(HttpStatusCode.OK, await issued.Content.ReadAsStringAsync());
            (await JsonAsync(issued)).GetProperty("message").GetString().Should().Be("Emissão pedida");
            (await fixture.QueryAsync(fixture.TenantA, db => db.BillingSlips.CountAsync(x => x.ReceivableId == invoice.ReceivableId))).Should().Be(1);
        }
        finally
        {
            await fixture.RunAsync<SubscriptionSettingsService, Result<SubscriptionSettings>>(fixture.TenantA, s => s.UpdateAsync(new SubscriptionSettingsInput(10, true, null)));
        }
    }

    [Fact]
    public async Task Dois_calculos_de_tipo_diferente_geram_um_titulo_por_competencia()
    {
        // Revisão da REC-01b (B1): a mesma assinatura lida com o 1º mês proporcional e cheio (dois jobs com versões diferentes): uma só cobrança com título.
        var (_, owner) = await fixture.ActorAsync(fixture.TenantA, owner: true);
        var party = await BillingSlipFixture.CustomerAsync(owner);
        var start = Today.Day == 1 ? Today.AddDays(1) : Today;
        var id = Guid.CreateVersion7();
        var full = new BemAqui.Commercial.Contracts.BillableSubscription(id, Guid.CreateVersion7(), party, "Plano Tipo", 300m, DueSoon, start, 0, false);
        fixture.Subscriptions.Add(fixture.TenantA.Id, full);
        fixture.Subscriptions.Add(fixture.TenantA.Id, full with { ProratedFirstMonth = true });

        await Task.WhenAll(GenerateAsync(fixture.TenantA), GenerateAsync(fixture.TenantA));

        var invoices = await InvoicesAsync(fixture.TenantA, id);
        invoices.Select(i => i.Competence).Should().OnlyHaveUniqueItems();
        var ids = invoices.Select(i => i.Id).ToList();
        (await fixture.QueryAsync(fixture.TenantA, db => db.Receivables.CountAsync(r => r.Origin == DocumentOrigin.Subscription && r.OriginId != null && ids.Contains(r.OriginId.Value))))
            .Should().Be(invoices.Count);
    }

    [Fact]
    public async Task Rodada_diaria_retoma_a_emissao_parada()
    {
        // Revisão da REC-01b (B3): a cobrança cujo job não entrou no Hangfire é retomada pela rodada diária; a recém-gerada e a esgotada não.
        var (_, owner) = await fixture.ActorAsync(fixture.TenantB, owner: true);
        var party = await BillingSlipFixture.CustomerAsync(owner);
        var stalled = fixture.Subscriptions.Add(fixture.TenantB.Id, party, Today, monthly: 41m, dueDay: DueSoon, plan: "Plano Parado");
        var fresh = fixture.Subscriptions.Add(fixture.TenantB.Id, party, Today, monthly: 42m, dueDay: DueSoon, plan: "Plano Novo");
        await GenerateAsync(fixture.TenantB);
        var old = (await InvoicesAsync(fixture.TenantB, stalled.Id))[0];
        var recent = (await InvoicesAsync(fixture.TenantB, fresh.Id))[0];
        await fixture.QueryAsync(fixture.TenantB, db => db.SubscriptionInvoices.Where(i => i.Id == old.Id).ExecuteUpdateAsync(x => x.SetProperty(i => i.CreatedAt, DateTimeOffset.UtcNow.AddHours(-3))));

        var resumed = await fixture.RunAsync<SubscriptionInvoiceService, IReadOnlyList<Guid>>(fixture.TenantB, s => s.ResumeStalledAsync());
        resumed.Should().Contain(old.Id).And.NotContain(recent.Id);
        await WaitJobsAsync(old.Id, 1);
    }

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response) => await response.Content.ReadFromJsonAsync<JsonElement>();
}
