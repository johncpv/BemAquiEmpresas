using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BemAqui.BuildingBlocks.Time;
using BemAqui.Commercial.Domain;
using BemAqui.Finance.Application;
using BemAqui.Finance.Contracts;
using BemAqui.Finance.Domain;
using BemAqui.Platform.Domain;
using BemAqui.SharedKernel;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Integration.Tests.Finance;

/// <summary>
/// REC-01c, integração (Testcontainers, dois tenants, Commercial e Finance reais): migrar e rodar o job sem cobrar em dobro, migração parcial, título
/// intacto (antes e depois), prévia exigida, IDOR por cliente e tenant, recusas em PT-BR, 2FA, concorrência (409), desfazer sem apagar título e "Gerar
/// competência agora" com a trava de cobertura.
/// </summary>
public sealed class SubscriptionMigrationTests(SubscriptionMigrationFixture fixture) : IClassFixture<SubscriptionMigrationFixture>
{
    /// <summary>Dia 1: o mês seguinte vence sempre em até 31 dias, dentro da antecedência de 45 (o teste não depende do dia de hoje).</summary>
    private const int DueDay = 1;

    private static DateOnly Today => BusinessTime.Today(TimeProvider.System);

    private static DateOnly Month(int offset) => SubscriptionSchedule.CompetenceOf(Today).AddMonths(offset);

    private static DateOnly Due(int offset) => Month(offset);

    private static string Iso(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response) => await response.Content.ReadFromJsonAsync<JsonElement>();

    private static string Code(JsonElement problem) => problem.GetProperty("code").GetString()!;

    private sealed record Scenario(Tenant Tenant, HttpClient Owner, Guid Party, Guid Contract, Guid Plan);

    /// <summary>Cliente, contrato ativo sem assinatura e plano recorrente; antecedência de 45 dias e sem boleto automático.</summary>
    private async Task<Scenario> ScenarioAsync(Tenant tenant)
    {
        var (_, owner) = await fixture.ActorAsync(tenant, owner: true, recentTwoFactor: true);
        var party = await BillingSlipFixture.CustomerAsync(owner);
        var settings = await owner.PutAsJsonAsync("/api/v1/finance/subscription-invoices/settings", new { leadDays = 45, autoBilling = false });
        settings.StatusCode.Should().Be(HttpStatusCode.OK, await settings.Content.ReadAsStringAsync());
        var (contract, item) = await fixture.QueryAsync(tenant, async db =>
        {
            var now = DateTimeOffset.UtcNow;
            var quote = new Quote { Number = "ORC-M-" + Guid.NewGuid().ToString("N")[..8], PartyId = party, Status = QuoteStatus.Approved, TotalPrice = 5_400m, CreatedAt = now };
            var row = new Contract { Number = "CTR-M-" + Guid.NewGuid().ToString("N")[..8], QuoteId = quote.Id, PartyId = party, SignedAt = Today.AddMonths(-6), TotalValue = 5_400m,
                RevenueAccountId = Guid.CreateVersion7(), CreatedAt = now };
            var unit = await db.Units.Select(u => u.Id).FirstAsync();
            var plan = new BemAqui.Inventory.Domain.Item
            {
                Type = BemAqui.Inventory.Contracts.ItemType.Service, Code = "PLN-" + Guid.NewGuid().ToString("N")[..10], Name = "Suporte mensal", UnitId = unit, IsActive = true, CreatedAt = now,
            };
            db.AddRange(quote, row, plan);
            await db.SaveChangesAsync();
            return (row.Id, plan.Id);
        });
        var marked = await owner.PutAsJsonAsync($"/api/v1/inventory/items/{item}/recurring", new { isRecurring = true });
        marked.StatusCode.Should().Be(HttpStatusCode.OK, await marked.Content.ReadAsStringAsync());
        return new Scenario(tenant, owner, party, contract, item);
    }

    /// <summary>Título lançado à mão (parcela de contrato ou manual do cliente), direto no banco como a BlockWay tem hoje.</summary>
    private Task<Guid> TitleAsync(Scenario s, int offset, decimal amount = 450m, ReceivableStatus status = ReceivableStatus.Open, bool fromContract = true,
        DocumentOrigin? origin = null, Guid? party = null) =>
        fixture.QueryAsync(s.Tenant, async db =>
        {
            var account = await db.Accounts.Where(a => a.DreGroup == DreGroup.GrossRevenue).Select(a => a.Id).FirstAsync();
            var receivable = new Receivable
            {
                Number = "CR-M-" + Guid.NewGuid().ToString("N")[..8], PartyId = party ?? s.Party, Description = "Mensalidade lançada à mão", AccountId = account, Amount = amount,
                IssueDate = Today.AddMonths(-6), DueDate = Due(offset), Status = status, Origin = origin ?? (fromContract ? DocumentOrigin.Contract : DocumentOrigin.Manual),
                OriginId = fromContract ? Guid.CreateVersion7() : null, ContractId = fromContract ? s.Contract : null,
                CreatedAt = DateTimeOffset.UtcNow,
            };
            db.Receivables.Add(receivable);
            await db.SaveChangesAsync();
            return receivable.Id;
        });

    private static object Body(Scenario s, IEnumerable<(Guid Id, int Offset)> links, DateOnly? confirmed = null, int startOffset = -6, bool collectManually = false) => new
    {
        terms = new { itemId = s.Plan, monthlyAmount = 450m, dueDay = DueDay, startDate = Iso(Month(startOffset)), fidelityMonths = 12 },
        links = links.Select(l => new { receivableId = l.Id, competence = Iso(Month(l.Offset)), collectManually }).ToList(),
        confirmedBillingStart = confirmed is { } c ? Iso(c) : null,
    };

    private static async Task<HttpResponseMessage> PostAsync(HttpClient client, string url, object body)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(body) };
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        return await client.SendAsync(request);
    }

    private static string Base(Scenario s) => $"/api/v1/contracts/{s.Contract}/subscriptions/migration";

    /// <summary>Prévia e criação (com o "a partir de" visto); devolve o id da assinatura e o piso.</summary>
    private static async Task<(Guid Subscription, DateOnly BillingStart)> MigrateAsync(Scenario s, IEnumerable<(Guid Id, int Offset)> links, int startOffset = -6)
    {
        var list = links.ToList();
        var preview = await s.Owner.PostAsJsonAsync(Base(s) + "/preview", Body(s, list, startOffset: startOffset));
        preview.StatusCode.Should().Be(HttpStatusCode.OK, await preview.Content.ReadAsStringAsync());
        var start = DateOnly.Parse((await JsonAsync(preview)).GetProperty("billingStart").GetString()!, CultureInfo.InvariantCulture);
        var created = await PostAsync(s.Owner, Base(s), Body(s, list, start, startOffset));
        created.StatusCode.Should().Be(HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
        var json = await JsonAsync(created);
        return (json.GetProperty("subscription").GetProperty("id").GetGuid(), start);
    }

    private Task<List<SubscriptionInvoice>> InvoicesAsync(Tenant tenant, Guid subscription) =>
        fixture.QueryAsync(tenant, db => db.SubscriptionInvoices.AsNoTracking().Where(i => i.SubscriptionId == subscription).OrderBy(i => i.Competence).ThenBy(i => i.Kind).ToListAsync());

    /// <summary>"Hash" dos títulos do cliente: todos os campos que a migração não pode mudar, mais o xmin (qualquer UPDATE muda).</summary>
    private Task<List<string>> SnapshotAsync(Scenario s) => fixture.QueryAsync(s.Tenant, async db =>
        (await db.Receivables.AsNoTracking().Where(r => r.PartyId == s.Party && r.Origin != DocumentOrigin.Subscription).OrderBy(r => r.Number).ToListAsync())
            .Select(r => string.Join('|', r.Id, r.Number, r.Amount, r.DueDate, r.Status, r.Origin, r.OriginId, r.ContractId, r.BillingSlipId, r.Description, r.Version)).ToList());

    private Task<int> GenerateAsync(Tenant tenant) => fixture.RunAsync<SubscriptionInvoiceService, int>(tenant, j => j.GenerateAsync());

    [Fact]
    public async Task Caso_real_migra_e_o_job_gera_so_o_que_nao_tem_titulo()
    {
        var s = await ScenarioAsync(fixture.TenantA);
        // 3 pagos e 2 abertos (um vencido); um título manual de outro valor no mesmo mês fica fora (sem sugestão).
        var paid = new[] { await TitleAsync(s, -4, status: ReceivableStatus.Paid), await TitleAsync(s, -3, status: ReceivableStatus.Paid), await TitleAsync(s, -2, status: ReceivableStatus.Paid) };
        var open = new[] { await TitleAsync(s, -1), await TitleAsync(s, 0) };
        var extra = await TitleAsync(s, 0, amount: 120m, fromContract: false);

        // CA 1 e 2: proposta preenchida (valor e dia mais comuns) e todos os títulos listados, com a sugestão por mês e valor.
        var proposal = await JsonAsync(await s.Owner.GetAsync(Base(s)));
        proposal.GetProperty("monthlyAmount").GetDecimal().Should().Be(450m);
        proposal.GetProperty("dueDay").GetInt32().Should().Be(DueDay);
        proposal.GetProperty("blocker").ValueKind.Should().Be(JsonValueKind.Null);
        var titles = proposal.GetProperty("titles").EnumerateArray().ToList();
        titles.Should().HaveCount(6);
        titles.Single(t => t.GetProperty("receivableId").GetGuid() == open[1]).GetProperty("suggestedCompetence").GetString().Should().Be(Iso(Month(0)));
        titles.Single(t => t.GetProperty("receivableId").GetGuid() == extra).GetProperty("suggestedCompetence").ValueKind.Should().Be(JsonValueKind.Null);
        titles.Single(t => t.GetProperty("receivableId").GetGuid() == paid[0]).GetProperty("status").GetString().Should().Be("Paid");

        var before = await SnapshotAsync(s);
        var links = paid.Select((id, i) => (id, i - 4)).Concat([(open[0], -1), (open[1], 0)]).ToList();

        // CA 6: sem a prévia vista, nada é criado.
        var blind = await PostAsync(s.Owner, Base(s), Body(s, links));
        blind.StatusCode.Should().Be(HttpStatusCode.Conflict);
        var blindJson = await JsonAsync(blind);
        Code(blindJson).Should().Be("confirmation_required");
        blindJson.GetProperty("detail").GetString().Should().Contain("O ERP vai gerar a partir de").And.Contain("vai respeitar");

        var (subscription, start) = await MigrateAsync(s, links);
        start.Should().Be(SubscriptionMigrationRules.BillingStart(Month(-6), DueDay, links.Select(l => Month(l.Item2)).ToHashSet(), Today));
        start.Should().Be(Month(1), "a competência seguinte à última lançada");

        // CA 3: assinatura migrada e ativa, com o piso; uma linha Migrated por título; os títulos não mudaram nada.
        var row = await fixture.QueryAsync(s.Tenant, db => db.ContractSubscriptions.AsNoTracking().SingleAsync(x => x.Id == subscription));
        row.Source.Should().Be(SubscriptionSource.Migration);
        row.Status.Should().Be(SubscriptionStatus.Active);
        row.BillingStartCompetence.Should().Be(start);
        (await SnapshotAsync(s)).Should().Equal(before);

        // CA 4 e 8: o job (duas vezes) gera só a partir do piso; nenhuma competência migrada ganha título.
        await GenerateAsync(s.Tenant);
        await GenerateAsync(s.Tenant);
        var invoices = await InvoicesAsync(s.Tenant, subscription);
        invoices.Where(i => i.Kind == SubscriptionInvoiceKind.Migrated).Select(i => i.Competence).Should().Equal(links.Select(l => Month(l.Item2)).OrderBy(c => c));
        invoices.Should().OnlyContain(i => i.Kind == SubscriptionInvoiceKind.Migrated || i.Competence >= start);
        invoices.GroupBy(i => i.Competence).Should().OnlyContain(g => g.Count() == 1, "uma cobrança por competência");
        var expected = SubscriptionSchedule.DueUntil(450m, DueDay, Month(-6), 0, false, Today, 45, start).Select(c => c.Competence).ToList();
        invoices.Where(i => i.Kind == SubscriptionInvoiceKind.Regular).Select(i => i.Competence).Should().Equal(expected);
        expected.Should().StartWith(Month(1), "o job gera a competência seguinte");
        (await SnapshotAsync(s)).Should().Equal(before, "o job também não toca nos títulos lançados à mão");

        // Auditoria registra o vínculo; o evento vai ao outbox sem dado pessoal.
        var ids = invoices.Where(i => i.Kind == SubscriptionInvoiceKind.Migrated).Select(i => i.Id.ToString()).ToList();
        (await fixture.QueryAsync(s.Tenant, db => db.AuditEntries.CountAsync(a => ids.Contains(a.EntityId)))).Should().Be(ids.Count);
        var payload = await fixture.QueryAsync(s.Tenant, db => db.OutboxMessages.Where(m => m.Type.Contains("SubscriptionMigrated")).Select(m => m.Payload).ToListAsync());
        payload.Should().Contain(p => p.Contains(subscription.ToString(), StringComparison.Ordinal));

        // CA 8: "Gerar competência agora" respeita a cobertura: competência migrada = 409 com o número do título.
        var covered = await PostAsync(s.Owner, "/api/v1/finance/subscription-invoices/generate", new { subscriptionId = subscription, competence = Iso(Month(0)) });
        covered.StatusCode.Should().Be(HttpStatusCode.Conflict);
        Code(await JsonAsync(covered)).Should().Be(SubscriptionInvoiceService.CoveredCode);

        // A lista de cobranças mostra a competência migrada.
        var list = await JsonAsync(await s.Owner.GetAsync($"/api/v1/finance/subscription-invoices?partyId={s.Party}&pageSize=50"));
        list.GetProperty("items").EnumerateArray().Count(i => i.GetProperty("kind").GetString() == "Migrated").Should().Be(5);
    }

    [Fact]
    public async Task Migracao_parcial_os_meses_sem_titulo_viram_cobranca_normal_e_o_passado_so_a_mao()
    {
        var s = await ScenarioAsync(fixture.TenantA);
        var past = await TitleAsync(s, -2);
        var future = await TitleAsync(s, 2);
        var (subscription, start) = await MigrateAsync(s, [(past, -2), (future, 2)], startOffset: -2);

        // -1 passou sem título: não é gerado sozinho (a prévia lista); o piso é o primeiro mês com vencimento de hoje em diante.
        start.Should().Be(SubscriptionMigrationRules.BillingStart(Month(-2), DueDay, [Month(-2), Month(2)], Today));
        await GenerateAsync(s.Tenant);
        var invoices = await InvoicesAsync(s.Tenant, subscription);
        invoices.Should().NotContain(i => i.Competence == Month(-1));
        invoices.Where(i => i.Competence == Month(2)).Should().ContainSingle().Which.Kind.Should().Be(SubscriptionInvoiceKind.Migrated);
        var regular = invoices.Where(i => i.Kind == SubscriptionInvoiceKind.Regular).ToList();
        regular.Should().NotBeEmpty("a competência seguinte sem título vira cobrança normal");
        regular.Should().OnlyContain(i => i.Competence >= start && i.Competence != Month(2) && i.ReceivableId != null);

        // CA 8: o mês passado sem título só sai pelo "Gerar competência agora" (finance.edit).
        var now = await PostAsync(s.Owner, "/api/v1/finance/subscription-invoices/generate", new { subscriptionId = subscription, competence = Iso(Month(-1)) });
        now.StatusCode.Should().Be(HttpStatusCode.OK, await now.Content.ReadAsStringAsync());
        (await InvoicesAsync(s.Tenant, subscription)).Where(i => i.Competence == Month(-1)).Should().ContainSingle().Which.Kind.Should().Be(SubscriptionInvoiceKind.Regular);
        var again = await PostAsync(s.Owner, "/api/v1/finance/subscription-invoices/generate", new { subscriptionId = subscription, competence = Iso(Month(-1)) });
        again.StatusCode.Should().Be(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task Dois_tenants_IDOR_e_recusas_em_portugues()
    {
        var a = await ScenarioAsync(fixture.TenantA);
        var b = await ScenarioAsync(fixture.TenantB);
        var titleA = await TitleAsync(a, 1);
        var titleB = await TitleAsync(b, 1);

        // Título de outro tenant: 404 (não existe para quem pede); contrato de outro tenant: 404.
        var cross = await a.Owner.PostAsJsonAsync(Base(a) + "/preview", Body(a, [(titleB, 1)]));
        cross.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await a.Owner.GetAsync(Base(b))).StatusCode.Should().Be(HttpStatusCode.NotFound);

        // Título de outro cliente do mesmo tenant: 404.
        var other = await BillingSlipFixture.CustomerAsync(a.Owner);
        var foreign = await TitleAsync(a, 2, fromContract: false, party: other);
        (await a.Owner.PostAsJsonAsync(Base(a) + "/preview", Body(a, [(foreign, 2)]))).StatusCode.Should().Be(HttpStatusCode.NotFound);

        // Cancelado e implantação: 422 em PT-BR.
        var cancelled = await TitleAsync(a, 3, status: ReceivableStatus.Cancelled);
        var refused = await a.Owner.PostAsJsonAsync(Base(a) + "/preview", Body(a, [(cancelled, 3)]));
        refused.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await JsonAsync(refused)).GetProperty("detail").GetString().Should().Contain(SubscriptionMigrationLedger.CancelledBlocker);
        var opening = await TitleAsync(a, 4, fromContract: false, origin: DocumentOrigin.Opening);
        (await JsonAsync(await a.Owner.PostAsJsonAsync(Base(a) + "/preview", Body(a, [(opening, 4)])))).GetProperty("detail").GetString()
            .Should().Contain(SubscriptionMigrationLedger.OpeningBlocker);

        // Os dois tenants migram o seu; o job de um não enxerga o outro.
        var (subA, _) = await MigrateAsync(a, [(titleA, 1)]);
        var (subB, _) = await MigrateAsync(b, [(titleB, 1)]);
        await GenerateAsync(fixture.TenantA);
        (await fixture.QueryAsync(fixture.TenantA, db => db.SubscriptionInvoices.AnyAsync(i => i.SubscriptionId == subB))).Should().BeFalse();
        (await InvoicesAsync(fixture.TenantB, subB)).Should().OnlyContain(i => i.Kind == SubscriptionInvoiceKind.Migrated);
        (await InvoicesAsync(fixture.TenantA, subA)).Where(i => i.Competence == Month(1)).Should().ContainSingle();

        // Título já ligado a uma assinatura: recusado numa segunda migração (outro contrato do mesmo cliente não o reaproveita).
        var again = await a.Owner.PostAsJsonAsync(Base(a) + "/preview", Body(a, [(titleA, 1)]));
        again.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await JsonAsync(again)).GetProperty("detail").GetString().Should().Contain(SubscriptionMigrationLedger.LinkedBlocker);
    }

    [Fact]
    public async Task Exige_2FA_aprovador_e_dois_usuarios_ao_mesmo_tempo_um_recebe_409()
    {
        var s = await ScenarioAsync(fixture.TenantA);
        var title = await TitleAsync(s, 1);
        var preview = await JsonAsync(await s.Owner.PostAsJsonAsync(Base(s) + "/preview", Body(s, [(title, 1)])));
        var start = DateOnly.Parse(preview.GetProperty("billingStart").GetString()!, CultureInfo.InvariantCulture);

        // Sem a prova recente do 2FA: 403 two_factor_required.
        var (_, noOtp) = await fixture.ActorAsync(s.Tenant, owner: true, recentTwoFactor: false);
        var refused = await PostAsync(noOtp, Base(s), Body(s, [(title, 1)], start));
        refused.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        Code(await JsonAsync(refused)).Should().Be("two_factor_required");

        // Quem edita Assinaturas mas não aprova vê a prévia, mas não cria; sem finance.view, nem a proposta.
        var (_, editor) = await fixture.ActorAsync(s.Tenant, owner: false, recentTwoFactor: true, "subscriptions.view", "subscriptions.edit", "finance.view");
        (await editor.PostAsJsonAsync(Base(s) + "/preview", Body(s, [(title, 1)]))).StatusCode.Should().Be(HttpStatusCode.OK);
        (await PostAsync(editor, Base(s), Body(s, [(title, 1)], start))).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var (_, blind) = await fixture.ActorAsync(s.Tenant, owner: false, recentTwoFactor: true, "subscriptions.view", "subscriptions.edit", "subscriptions.approve");
        (await blind.GetAsync(Base(s))).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // Dois aprovadores ao mesmo tempo: um cria, o outro recebe 409; nada duplicado.
        var (_, second) = await fixture.ActorAsync(s.Tenant, owner: true, recentTwoFactor: true);
        var results = await Task.WhenAll(PostAsync(s.Owner, Base(s), Body(s, [(title, 1)], start)), PostAsync(second, Base(s), Body(s, [(title, 1)], start)));
        results.Select(r => r.StatusCode).Should().BeEquivalentTo([HttpStatusCode.Created, HttpStatusCode.Conflict]);
        (await fixture.QueryAsync(s.Tenant, db => db.ContractSubscriptions.CountAsync(x => x.ContractId == s.Contract))).Should().Be(1);
        (await fixture.QueryAsync(s.Tenant, db => db.SubscriptionInvoices.CountAsync(i => i.ReceivableId == title))).Should().Be(1);
    }

    [Fact]
    public async Task Desfazer_a_migracao_nao_apaga_nem_muda_titulo_e_libera_nova_migracao()
    {
        var s = await ScenarioAsync(fixture.TenantA);
        var titles = new[] { await TitleAsync(s, 0, status: ReceivableStatus.Paid), await TitleAsync(s, 1), await TitleAsync(s, 2) };
        var before = await SnapshotAsync(s);
        var (subscription, _) = await MigrateAsync(s, [(titles[0], 0), (titles[1], 1), (titles[2], 2)]);

        var undone = await PostAsync(s.Owner, $"/api/v1/contracts/{s.Contract}/subscriptions/{subscription}/migration/undo", new { });
        undone.StatusCode.Should().Be(HttpStatusCode.OK, await undone.Content.ReadAsStringAsync());
        var json = await JsonAsync(undone);
        json.GetProperty("unlinked").GetInt32().Should().Be(3);
        json.GetProperty("subscription").GetProperty("status").GetString().Should().Be("Cancelled");

        // Nenhum título sumiu ou mudou; os vínculos ficam como histórico (Unlinked), fora da lista.
        (await SnapshotAsync(s)).Should().Equal(before);
        (await InvoicesAsync(s.Tenant, subscription)).Should().HaveCount(3).And.OnlyContain(i => i.Status == SubscriptionInvoiceStatus.Unlinked);
        await GenerateAsync(s.Tenant);
        (await InvoicesAsync(s.Tenant, subscription)).Should().HaveCount(3, "assinatura cancelada não cobra");

        // Os títulos ficam livres para uma nova migração do mesmo contrato.
        var (again, _) = await MigrateAsync(s, [(titles[1], 1), (titles[2], 2)]);
        again.Should().NotBe(subscription);
        (await SnapshotAsync(s)).Should().Equal(before);
    }

    [Fact]
    public async Task Desfazer_depois_da_primeira_cobranca_do_ERP_e_recusado()
    {
        var s = await ScenarioAsync(fixture.TenantA);
        var past = await TitleAsync(s, -1, status: ReceivableStatus.Paid);
        var (subscription, _) = await MigrateAsync(s, [(past, -1)], startOffset: -1);
        await GenerateAsync(s.Tenant);
        (await InvoicesAsync(s.Tenant, subscription)).Should().Contain(i => i.Kind == SubscriptionInvoiceKind.Regular, "a antecedência de 45 dias pega o mês seguinte");

        var refused = await PostAsync(s.Owner, $"/api/v1/contracts/{s.Contract}/subscriptions/{subscription}/migration/undo", new { });
        refused.StatusCode.Should().Be(HttpStatusCode.Conflict);
        Code(await JsonAsync(refused)).Should().Be("subscription_already_billed");
    }

    [Fact]
    public async Task Manter_e_nao_enviar_nada_tira_o_titulo_da_regua()
    {
        var s = await ScenarioAsync(fixture.TenantA);
        var title = await TitleAsync(s, 1);
        var preview = await JsonAsync(await s.Owner.PostAsJsonAsync(Base(s) + "/preview", Body(s, [(title, 1)], collectManually: true)));
        var start = DateOnly.Parse(preview.GetProperty("billingStart").GetString()!, CultureInfo.InvariantCulture);
        (await PostAsync(s.Owner, Base(s), Body(s, [(title, 1)], start, collectManually: true))).StatusCode.Should().Be(HttpStatusCode.Created);

        var reason = await fixture.RunAsync<CollectionEligibility, string?>(s.Tenant, e => e.ReasonAsync(title));
        reason.Should().Be(CollectionEligibility.ManualCollectionReason);
    }

    [Fact]
    public async Task Contrato_sem_titulos_mostra_o_vazio_e_contrato_com_assinatura_nao_migra_de_novo()
    {
        var s = await ScenarioAsync(fixture.TenantA);
        var empty = await JsonAsync(await s.Owner.GetAsync(Base(s)));
        empty.GetProperty("titles").GetArrayLength().Should().Be(0);
        empty.GetProperty("blocker").GetString().Should().Be(BemAqui.Commercial.Application.SubscriptionMigrationService.EmptyMessage);

        var title = await TitleAsync(s, 1);
        await MigrateAsync(s, [(title, 1)]);
        var other = await TitleAsync(s, 2);
        var preview = await JsonAsync(await s.Owner.PostAsJsonAsync(Base(s) + "/preview", Body(s, [(other, 2)])));
        var start = DateOnly.Parse(preview.GetProperty("billingStart").GetString()!, CultureInfo.InvariantCulture);
        var again = await PostAsync(s.Owner, Base(s), Body(s, [(other, 2)], start));
        again.StatusCode.Should().Be(HttpStatusCode.Conflict);
        Code(await JsonAsync(again)).Should().Be(BemAqui.Commercial.Application.SubscriptionMigrationService.HasSubscriptionCode);
    }
}
