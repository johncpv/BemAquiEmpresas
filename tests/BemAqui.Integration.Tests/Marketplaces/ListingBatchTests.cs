using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BemAqui.Integration.Tests.Tenancy;
using BemAqui.Marketplaces.Application.Listings;
using BemAqui.Marketplaces.Domain;
using BemAqui.Platform.Domain;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static BemAqui.Integration.Tests.Marketplaces.ListingDraftHarness;

namespace BemAqui.Integration.Tests.Marketplaces;

/// <summary>
/// Publicar em lote (MKT-06g) com o conector de teste "pub": criar as fichas pulando quem já tem, os tetos por envio e por dia (somando a publicação uma a uma),
/// o lote retido acima do limite de lote (fatiar não contorna; quem pediu não aprova; a aprovação refaz a prévia), o resultado, pausar o lote, o resumo diário aos
/// Proprietários e IDOR com lista mista.
/// </summary>
public class ListingBatchTests(TenancyFixture tenancy) : IClassFixture<TenancyFixture>
{
    private readonly ListingDraftHarness _h = new(tenancy);

    private readonly Dictionary<Guid, string> _codes = [];

    private Tenant A => tenancy.TenantA;

    private static string Batches(Guid account) => $"/api/v1/marketplaces/accounts/{account}/listing-batches";

    private static string Draft(Guid account, Guid draft) => $"/api/v1/marketplaces/accounts/{account}/drafts/{draft}";

    /// <summary>Conta "pub" com tabela (150), mínimo (100) e <paramref name="count"/> produtos com estoque. Devolve (conta, vendedor, tabela, produtos, cliente do dono).</summary>
    private async Task<(Guid Account, string Seller, Guid List, List<Guid> Products, HttpClient Owner)> ScenarioAsync(int count)
    {
        PublishTestConnector.Clock = _h.Clock;
        var products = new List<Guid>();
        foreach (var _ in Enumerable.Range(0, count))
        {
            var (product, item, code) = await _h.ProductAsync(A, 10m);
            TestMinimumPrices.Minimums[item] = 100m;
            products.Add(product);
            _codes[product] = code;
        }

        var list = await _h.PriceListAsync(A, products.ToDictionary(p => p, _ => 150m));
        // O conector "edt" publica como o "pub" e também pausa (06f), para "Pausar os publicados deste lote".
        var (account, seller) = await _h.AccountAsync(A, list, channel: EditTestConnector.ChannelCode);
        PublishTestConnector.Modes[seller] = PublishTestConnector.CreateMode.Ok;
        return (account, seller, list, products, await _h.ClientAsync(A));
    }

    /// <summary>Cria o lote pela rota, roda o job à mão e a fila (perfil lido): devolve o lote e as fichas criadas, na ordem.</summary>
    private async Task<(Guid Batch, List<Guid> Drafts)> BatchAsync(HttpClient client, Guid account, IEnumerable<Guid> products)
    {
        var created = await JsonAsync(await client.PostAsJsonAsync(Batches(account), new { productIds = products, listingType = "gold" }));
        created.GetProperty("state").GetString().Should().Be("Creating");
        var batch = created.GetProperty("id").GetGuid();
        _h.BatchDispatcher.Dispatched.Should().Contain(d => d.BatchId == batch && d.TenantId == A.Id, "o job vai para a fila com o tenant");
        await FillAsync(batch);
        await _h.RunAsync(A, account);
        var read = await JsonAsync(await client.GetAsync($"{Batches(account)}/{batch}"));
        return (batch, read.GetProperty("rows").EnumerateArray().Select(r => r.GetProperty("draftId").GetGuid()).ToList());
    }

    private async Task FillAsync(Guid batch)
    {
        await using var scope = await _h.ScopeAsync(A);
        await scope.ServiceProvider.GetRequiredService<ListingBatchFiller>().FillAsync(batch);
    }

    private static async Task<JsonElement> PreviewAsync(HttpClient client, Guid account, Guid batch, IEnumerable<Guid> drafts) =>
        await JsonAsync(await client.PostAsJsonAsync($"{Batches(account)}/{batch}/preview", new { draftIds = drafts }));

    private static async Task<HttpResponseMessage> PublishAsync(HttpClient client, Guid account, Guid batch, IReadOnlyCollection<Guid> drafts, JsonElement? seen = null)
    {
        var preview = seen ?? await PreviewAsync(client, account, batch, drafts);
        return await client.PostAsJsonAsync($"{Batches(account)}/{batch}/publish", new { draftIds = drafts, previewVersion = preview.GetProperty("previewVersion").GetString() });
    }

    private static async Task<HttpResponseMessage> PublishOneAsync(HttpClient client, Guid account, Guid draft)
    {
        var preview = await JsonAsync(await client.GetAsync(Draft(account, draft) + "/preview"));
        return await client.PostAsJsonAsync(Draft(account, draft) + "/publish",
            new { version = preview.GetProperty("version").GetUInt32(), previewVersion = preview.GetProperty("previewVersion").GetString() });
    }

    private static async Task SetCapsAsync(HttpClient owner, Guid account, int perSend, int perDay)
    {
        var caps = await JsonAsync(await owner.GetAsync($"/api/v1/marketplaces/accounts/{account}/publish-caps"));
        await JsonAsync(await owner.PutAsJsonAsync($"/api/v1/marketplaces/accounts/{account}/publish-caps",
            new { publishPerSendMax = perSend, publishPerDayMax = perDay, version = caps.GetProperty("version").GetUInt32() }));
    }

    private Task<int> SetBatchLimitAsync(Guid account, int limit) => _h.WithDbAsync(A, async db =>
    {
        var row = await db.ChannelAccounts.SingleAsync(a => a.Id == account);
        row.SetBreakerLimits(row.StockRiseLimitUnits, row.StockRiseLimitFactor, limit, 100000, 100m, 1000).IsSuccess.Should().BeTrue();
        await db.SaveChangesAsync();
        return 0;
    });

    private Task<List<ListingDraftStatus>> StatusesAsync(IEnumerable<Guid> drafts)
    {
        var ids = drafts.ToArray();
        return _h.WithDbAsync(A, db => db.ListingDrafts.AsNoTracking().Where(d => ids.Contains(d.Id)).OrderBy(d => d.CreatedAt).ThenBy(d => d.Id).Select(d => d.Status).ToListAsync());
    }

    [Fact]
    public async Task Cria_as_fichas_pulando_quem_ja_tem_e_publica_com_o_teto_por_envio()
    {
        var (account, seller, _, products, owner) = await ScenarioAsync(4);
        // CA 1: o produto com ficha aberta nesta conta fica de fora, com o motivo.
        await JsonAsync(await owner.PostAsJsonAsync($"/api/v1/marketplaces/accounts/{account}/drafts", new { productId = products[3], listingType = "gold" }));
        var candidates = await JsonAsync(await owner.GetAsync($"{Batches(account)}/candidates?term={_codes[products[3]]}"));
        candidates.GetProperty("items").GetArrayLength().Should().Be(0, "\"sem anúncio nesta conta\" vem marcado");
        var all = await JsonAsync(await owner.GetAsync($"{Batches(account)}/candidates?term={_codes[products[3]]}&withoutListing=false"));
        all.GetProperty("items").EnumerateArray().Single().GetProperty("reason").GetString().Should().Be(ListingBatchFiller.OpenDraftReason);

        var (batch, drafts) = await BatchAsync(owner, account, products);
        drafts.Should().HaveCount(3);
        var read = await JsonAsync(await owner.GetAsync($"{Batches(account)}/{batch}"));
        read.GetProperty("state").GetString().Should().Be("Open");
        var skipped = read.GetProperty("skipped").EnumerateArray().Single();
        (skipped.GetProperty("productId").GetGuid(), skipped.GetProperty("reason").GetString()).Should().Be((products[3], ListingBatchFiller.OpenDraftReason));
        read.GetProperty("tabs").EnumerateArray().Single(t => t.GetProperty("tab").GetString() == "Ready").GetProperty("count").GetInt32().Should().Be(3);

        // O job de novo (job repetido) não cria em dobro.
        await FillAsync(batch);
        (await _h.WithDbAsync(A, db => db.ListingDrafts.CountAsync(d => d.BatchId == batch))).Should().Be(3);

        // CA 5: teto por envio 2: a prévia agrupada e o botão "Publicar 2 agora; 1 fica para o próximo envio".
        await SetCapsAsync(owner, account, 2, 200);
        var preview = await PreviewAsync(owner, account, batch, drafts);
        preview.GetProperty("text").GetString().Should().Be("3 anúncios · preço médio R$ 150,00 · 27 unidades no canal"); // sem a leitura de tarifa, quanto sobra fica fora da frase
        (preview.GetProperty("now").GetInt32(), preview.GetProperty("later").GetInt32()).Should().Be((2, 1));
        preview.GetProperty("buttonLabel").GetString().Should().Be("Publicar 2 agora; 1 fica para o próximo envio");

        // CA 11: um id alheio (ficha de fora do lote) derruba o pedido inteiro: 404 e nada é publicado.
        var outside = await _h.WithDbAsync(A, db => db.ListingDrafts.Where(d => d.AccountId == account && d.BatchId == null).Select(d => d.Id).SingleAsync());
        (await PublishAsync(owner, account, batch, [drafts[0], outside], preview)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await StatusesAsync(drafts)).Should().AllBeEquivalentTo(ListingDraftStatus.Ready);
        // Sem a ação de publicar: 403.
        var viewer = await _h.ClientAsync(A, ["marketplaces.view", "marketplaces.edit"]);
        (await PublishAsync(viewer, account, batch, drafts, preview)).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var sent = await JsonAsync(await PublishAsync(owner, account, batch, drafts, preview));
        (sent.GetProperty("state").GetString(), sent.GetProperty("sent").GetInt32(), sent.GetProperty("later").GetInt32()).Should().Be(("Queued", 2, 1));
        (await StatusesAsync(drafts)).Should().Equal(ListingDraftStatus.Publishing, ListingDraftStatus.Publishing, ListingDraftStatus.Ready);

        // CA 7 e 8: a fila publica pela 06d (uma criação por ficha); o resultado e o histórico com quem confirmou.
        await _h.RunAsync(A, account);
        PublishTestConnector.Creates.Count(c => c.Seller == seller).Should().Be(2);
        read = await JsonAsync(await owner.GetAsync($"{Batches(account)}/{batch}"));
        read.GetProperty("result").GetProperty("text").GetString().Should().Be("2 publicados");
        read.GetProperty("result").GetProperty("nextSteps").EnumerateArray().Select(s => s.GetString()).Should().Contain("Ver os anúncios publicados");
        var history = read.GetProperty("sends").EnumerateArray().Single();
        (history.GetProperty("state").GetString(), history.GetProperty("sent").GetInt32()).Should().Be(("Queued", 2));
        history.GetProperty("requestedBy").GetString().Should().NotBeNullOrEmpty();

        // CA 8: "Pausar os publicados deste lote" vai pela 06f.
        var paused = await JsonAsync(await owner.PostAsync($"{Batches(account)}/{batch}/pause", null));
        (paused.GetProperty("state").GetString(), paused.GetProperty("accepted").GetInt32()).Should().Be(("Queued", 2));
    }

    [Fact]
    public async Task Teto_do_dia_soma_a_publicacao_uma_a_uma()
    {
        var (account, _, _, products, owner) = await ScenarioAsync(4);
        await SetCapsAsync(owner, account, 2, 2);
        var single = (await JsonAsync(await owner.PostAsJsonAsync($"/api/v1/marketplaces/accounts/{account}/drafts", new { productId = products[3], listingType = "gold" })))
            .GetProperty("id").GetGuid();
        var (batch, drafts) = await BatchAsync(owner, account, products.Take(3));

        // Uma publicada na ficha conta no dia: do lote, só 1 vai agora; as outras ficam para amanhã.
        await JsonAsync(await PublishOneAsync(owner, account, single));
        var preview = await PreviewAsync(owner, account, batch, drafts);
        (preview.GetProperty("now").GetInt32(), preview.GetProperty("later").GetInt32(), preview.GetProperty("dayCapReached").GetBoolean()).Should().Be((1, 2, true));
        preview.GetProperty("buttonLabel").GetString().Should().Be("Publicar 1 agora; 2 ficam para amanhã");
        (await JsonAsync(await PublishAsync(owner, account, batch, drafts, preview))).GetProperty("sent").GetInt32().Should().Be(1);

        // Teto atingido: nem o lote nem a ficha uma a uma passam (409 publish_day_cap), e nada muda.
        (await JsonAsync(await PublishAsync(owner, account, batch, drafts[1..]), HttpStatusCode.Conflict)).GetProperty("code").GetString().Should().Be(ListingBatchRules.DayCapCode);
        (await JsonAsync(await PublishOneAsync(owner, account, drafts[2]), HttpStatusCode.Conflict)).GetProperty("code").GetString().Should().Be(ListingBatchRules.DayCapCode);
        (await StatusesAsync(drafts)).Should().Equal(ListingDraftStatus.Publishing, ListingDraftStatus.Ready, ListingDraftStatus.Ready);

        // 24 h depois, a janela andou: o que saiu ontem não conta mais.
        (await JsonAsync(await owner.GetAsync($"/api/v1/marketplaces/accounts/{account}/publish-caps"))).GetProperty("sentInWindow").GetInt32().Should().Be(2);
        _h.Clock.Advance(ListingBatchRules.Window + TimeSpan.FromMinutes(1));
        (await JsonAsync(await owner.GetAsync($"/api/v1/marketplaces/accounts/{account}/publish-caps"))).GetProperty("sentInWindow").GetInt32().Should().Be(0);
    }

    [Fact]
    public async Task Lote_acima_do_limite_fica_retido_fatiar_nao_contorna_e_quem_pede_nao_aprova()
    {
        var (account, seller, list, products, owner) = await ScenarioAsync(4);
        await SetBatchLimitAsync(account, 2);
        var (publisher, publisherId) = await _h.ClientAndIdAsync(A, ["marketplaces.view", "marketplaces.edit", "marketplaces.publish"]);
        var (batch, drafts) = await BatchAsync(publisher, account, products);

        // Uma na ficha (1 em 24 h) passa; o lote de 3 soma 4 e fica retido, sem nada ir para a fila.
        await JsonAsync(await PublishOneAsync(publisher, account, drafts[0]));
        var preview = await PreviewAsync(publisher, account, batch, drafts[1..]);
        preview.GetProperty("buttonLabel").GetString().Should().Be("Pedir aprovação de 3");
        var held = await JsonAsync(await PublishAsync(publisher, account, batch, drafts[1..], preview));
        (held.GetProperty("state").GetString(), held.GetProperty("sent").GetInt32()).Should().Be(("Held", 0));
        (await StatusesAsync(drafts[1..])).Should().AllBeEquivalentTo(ListingDraftStatus.Ready);

        // Fatiar não contorna (revisão A1): a 2ª na ficha ainda cabe (2 em 24 h); a 3ª passa do limite e recebe 409 publish_over_batch.
        await JsonAsync(await PublishOneAsync(publisher, account, drafts[1]));
        (await JsonAsync(await PublishOneAsync(publisher, account, drafts[2]), HttpStatusCode.Conflict)).GetProperty("code").GetString()
            .Should().Be(ListingBatchRules.OverBatchCode);
        (await JsonAsync(await PublishAsync(publisher, account, batch, [drafts[2]]))).GetProperty("state").GetString().Should().Be("Held", "lote de 1 também soma a janela");

        // Quem aprova vê a prévia vista e a de agora; a aprovação é presa à prévia refeita: o preço mudou, 409 preview_stale.
        var (approver, approverId) = await _h.ClientAndIdAsync(A);
        var sends = await JsonAsync(await approver.GetAsync($"/api/v1/marketplaces/accounts/{account}/listing-batch-sends"));
        var first = sends.EnumerateArray().Single(s => s.GetProperty("count").GetInt32() == 3);
        first.GetProperty("seenPreview").GetString().Should().StartWith("3 anúncios");
        first.GetProperty("currentReady").GetInt32().Should().Be(2, "a ficha publicada na ficha saiu das prontas");
        var sendId = first.GetProperty("id").GetGuid();

        // Revisão B1: "quanto sobra" gravado na prévia por quem via custo não aparece para quem não tem sales.view_cost (retidos e histórico do lote).
        var withCost = "{\"count\":3,\"averagePrice\":150.00,\"lowLeftover\":2,\"units\":27}";
        await _h.WithDbAsync(A, db => db.Database.ExecuteSqlInterpolatedAsync($"UPDATE marketplaces.listing_batch_sends SET preview = {withCost} WHERE id = {sendId}"));
        var blind = await _h.ClientAsync(A, ["marketplaces.view", "marketplaces.approve"]);
        (await JsonAsync(await blind.GetAsync($"/api/v1/marketplaces/accounts/{account}/listing-batch-sends"))).EnumerateArray().Single(s => s.GetProperty("id").GetGuid() == sendId)
            .GetProperty("seenPreview").GetString().Should().Be("3 anúncios · preço médio R$ 150,00 · 27 unidades no canal");
        (await JsonAsync(await blind.GetAsync($"{Batches(account)}/{batch}"))).GetProperty("sends").EnumerateArray().Single(s => s.GetProperty("id").GetGuid() == sendId)
            .GetProperty("preview").GetString().Should().NotContain("quanto sobra");
        // O UPDATE acima mudou a versão (xmin) do envio: relê.
        first = (await JsonAsync(await approver.GetAsync($"/api/v1/marketplaces/accounts/{account}/listing-batch-sends"))).EnumerateArray().Single(s => s.GetProperty("id").GetGuid() == sendId);
        (await publisher.PostAsJsonAsync($"/api/v1/marketplaces/accounts/{account}/listing-batch-sends/{sendId}/approve",
            new { version = first.GetProperty("version").GetUInt32(), previewVersion = first.GetProperty("currentPreviewVersion").GetString() }))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden, "sem marketplaces.approve");
        await _h.SetPriceAsync(A, list, products[3], 160m);
        (await JsonAsync(await approver.PostAsJsonAsync($"/api/v1/marketplaces/accounts/{account}/listing-batch-sends/{sendId}/approve",
            new { version = first.GetProperty("version").GetUInt32(), previewVersion = first.GetProperty("currentPreviewVersion").GetString() }), HttpStatusCode.Conflict))
            .GetProperty("code").GetString().Should().Be(ListingPublishService.PreviewStaleCode);

        // Quem pediu não aprova o próprio lote (o aprovador como autor do pedido): 403 self_approval.
        await _h.WithDbAsync(A, db => db.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE marketplaces.listing_batch_sends SET requested_by = {approverId} WHERE id = {sendId}"));
        var mine = (await JsonAsync(await approver.GetAsync($"/api/v1/marketplaces/accounts/{account}/listing-batch-sends"))).EnumerateArray().First(s => s.GetProperty("id").GetGuid() == sendId);
        (await JsonAsync(await approver.PostAsJsonAsync($"/api/v1/marketplaces/accounts/{account}/listing-batch-sends/{sendId}/approve",
            new { version = mine.GetProperty("version").GetUInt32(), previewVersion = mine.GetProperty("currentPreviewVersion").GetString() }), HttpStatusCode.Forbidden))
            .GetProperty("code").GetString().Should().Be(ListingStatusRequest.SelfApprovalCode);
        await _h.WithDbAsync(A, db => db.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE marketplaces.listing_batch_sends SET requested_by = {publisherId} WHERE id = {sendId}"));

        // Outro aprovador, com a prévia de agora: publica só as que continuam prontas (a 2ª já foi pela ficha).
        mine = (await JsonAsync(await approver.GetAsync($"/api/v1/marketplaces/accounts/{account}/listing-batch-sends"))).EnumerateArray().First(s => s.GetProperty("id").GetGuid() == sendId);
        var approved = await JsonAsync(await approver.PostAsJsonAsync($"/api/v1/marketplaces/accounts/{account}/listing-batch-sends/{sendId}/approve",
            new { version = mine.GetProperty("version").GetUInt32(), previewVersion = mine.GetProperty("currentPreviewVersion").GetString() }));
        (approved.GetProperty("state").GetString(), approved.GetProperty("sent").GetInt32(), approved.GetProperty("notReady").GetInt32()).Should().Be(("Approved", 2, 1));
        await _h.RunAsync(A, account);
        PublishTestConnector.Creates.Count(c => c.Seller == seller).Should().Be(4, "cada ficha uma vez: nada em dobro");

        // CA 10: o histórico guarda quem confirmou e quem aprovou.
        var read = await JsonAsync(await approver.GetAsync($"{Batches(account)}/{batch}"));
        read.GetProperty("sends").EnumerateArray().Should().Contain(s => s.GetProperty("state").GetString() == "Approved" && s.GetProperty("decidedBy").GetString() != null);
    }

    [Fact]
    public async Task Resumo_diario_conta_o_dia_anterior_inteiro_ate_23_55_e_vai_tambem_da_conta_desconectada()
    {
        // Revisão M1: duas publicadas às 23:55 e uma às 00:01 do dia seguinte (a montagem às 23:50, com o perfil da conta lido há pouco).
        AdvanceToLocal(new TimeSpan(23, 50, 0));
        var (account, _, _, products, owner) = await ScenarioAsync(3);
        var (idle, _) = await _h.AccountAsync(A, channel: EditTestConnector.ChannelCode);
        var (batch, drafts) = await BatchAsync(owner, account, products);
        AdvanceToLocal(new TimeSpan(23, 55, 0));
        await JsonAsync(await PublishAsync(owner, account, batch, drafts[..2]));
        await _h.RunAsync(A, account);
        _h.Clock.Advance(TimeSpan.FromMinutes(6));
        await JsonAsync(await PublishOneAsync(owner, account, drafts[2]));
        await _h.RunAsync(A, account);

        // A conta desconectou depois de publicar: o resumo sai assim mesmo. Às 00:05, o dia anterior inteiro: as duas das 23:55, sem a das 00:01.
        await _h.WithDbAsync(A, async db =>
        {
            (await db.ChannelAccounts.SingleAsync(a => a.Id == account)).Disconnect(Guid.NewGuid(), _h.Clock.GetUtcNow()).IsSuccess.Should().BeTrue();
            await db.SaveChangesAsync();
            return 0;
        });
        _h.Clock.Advance(TimeSpan.FromMinutes(4));
        (await DigestAsync()).Should().BeGreaterThan(0);
        var mails = await MailsAsync(account);
        mails.Should().NotBeEmpty();
        mails.Should().AllSatisfy(m =>
        {
            JsonDocument.Parse(m.Model).RootElement.GetProperty("headline").GetString().Should().StartWith("Ontem foram publicados 2 anúncios");
            JsonDocument.Parse(m.Model).RootElement.EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo("headline", "people", "count", "account", "channel", "link");
            m.Model.Should().NotContain("R$", "o e-mail não leva preço nem custo");
        });
        (await MailsAsync(idle)).Should().BeEmpty("sem publicação, nada sai");

        // Uma vez por conta e dia; no dia seguinte, a das 00:01 entra (nada se perde nem entra em dois dias).
        await DigestAsync();
        (await MailsAsync(account)).Should().HaveCount(mails.Count);
        _h.Clock.Advance(TimeSpan.FromDays(1));
        await DigestAsync();
        var next = (await MailsAsync(account)).Where(m => mails.All(o => o.Id != m.Id)).ToList();
        next.Should().HaveCount(mails.Count);
        next.Should().AllSatisfy(m => JsonDocument.Parse(m.Model).RootElement.GetProperty("headline").GetString().Should().StartWith("Ontem foi publicado 1 anúncio"));
    }

    [Fact]
    public async Task Dois_envios_ao_mesmo_tempo_so_um_vai_e_a_fila_que_recusa_desfaz_tudo()
    {
        var (account, seller, _, products, owner) = await ScenarioAsync(4);
        var (batch, drafts) = await BatchAsync(owner, account, products);

        // B7: dois "Publicar" ao mesmo tempo com a mesma prévia: um vai, o outro recebe 409 e nada vai em dobro.
        var preview = await PreviewAsync(owner, account, batch, drafts[..2]);
        var both = await Task.WhenAll(PublishAsync(owner, account, batch, drafts[..2], preview), PublishAsync(owner, account, batch, drafts[..2], preview));
        both.Select(r => r.StatusCode).Should().BeEquivalentTo([HttpStatusCode.OK, HttpStatusCode.Conflict]);
        (await _h.WithDbAsync(A, db => db.ListingBatchSends.CountAsync(s => s.BatchId == batch))).Should().Be(1);
        await _h.RunAsync(A, account);
        PublishTestConnector.Creates.Count(c => c.Seller == seller).Should().Be(2);

        // B7: a fila cheia (429) desfaz o envio inteiro: nenhuma ficha fica "Publicando", nenhum envio no histórico, nada conta no teto.
        var now = _h.Clock.GetUtcNow();
        var later = now.AddDays(1);
        await _h.WithDbAsync(A, db => db.Database.ExecuteSqlAsync(
            $@"INSERT INTO marketplaces.sync_requests (id, account_id, kind, ""key"", payload, priority, origin, status, not_before, attempts, created_at, updated_at)
               SELECT gen_random_uuid(), {account}, 'listings.fetch', 'cheia' || g, '{{}}', 5, 'System', 'Pending', {later}, 0, {now}, {now} FROM generate_series(1, 1000) g"));
        (await PublishAsync(owner, account, batch, drafts[2..])).StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        (await StatusesAsync(drafts[2..])).Should().AllBeEquivalentTo(ListingDraftStatus.Ready);
        (await _h.WithDbAsync(A, db => db.ListingBatchSends.CountAsync(s => s.BatchId == batch))).Should().Be(1);
        (await JsonAsync(await owner.GetAsync($"/api/v1/marketplaces/accounts/{account}/publish-caps"))).GetProperty("sentInWindow").GetInt32().Should().Be(2);
    }

    [Fact]
    public async Task Retomar_so_o_lote_parado()
    {
        var (account, _, _, products, owner) = await ScenarioAsync(1);
        var created = await JsonAsync(await owner.PostAsJsonAsync(Batches(account), new { productIds = products }));
        var batch = created.GetProperty("id").GetGuid();
        created.GetProperty("stalled").GetBoolean().Should().BeFalse();

        // Revisão B2: o lote que ainda anda não é retomado (o job em dobro criaria fichas ao mesmo tempo).
        (await JsonAsync(await owner.PostAsync($"{Batches(account)}/{batch}/resume", null), HttpStatusCode.Conflict)).GetProperty("code").GetString()
            .Should().Be(ListingBatchService.BatchRunningCode);

        // Parado há mais de 15 minutos: "Retomar" põe o job de novo na fila, e ele termina sem criar em dobro.
        _h.Clock.Advance(ListingBatchService.StallAfter + TimeSpan.FromMinutes(1));
        (await JsonAsync(await owner.GetAsync($"{Batches(account)}/{batch}"))).GetProperty("stalled").GetBoolean().Should().BeTrue();
        var dispatched = _h.BatchDispatcher.Dispatched.Count(d => d.BatchId == batch);
        await JsonAsync(await owner.PostAsync($"{Batches(account)}/{batch}/resume", null));
        _h.BatchDispatcher.Dispatched.Count(d => d.BatchId == batch).Should().Be(dispatched + 1);
        await FillAsync(batch);
        await FillAsync(batch);
        var read = await JsonAsync(await owner.GetAsync($"{Batches(account)}/{batch}"));
        (read.GetProperty("state").GetString(), read.GetProperty("created").GetInt32()).Should().Be(("Open", 1));
        read.GetProperty("skipped").GetArrayLength().Should().Be(0);
    }

    private void AdvanceToLocal(TimeSpan timeOfDay)
    {
        var local = BemAqui.BuildingBlocks.Time.BusinessTime.ToBusiness(_h.Clock.GetUtcNow());
        var target = new DateTimeOffset(local.Date + timeOfDay, local.Offset);
        if (target <= local)
        {
            target = target.AddDays(1);
        }

        _h.Clock.Advance(target - local);
    }

    private async Task<int> DigestAsync()
    {
        await using var scope = await _h.ScopeAsync(A);
        return await scope.ServiceProvider.GetRequiredService<ListingBatchDigest>().RunAsync();
    }

    private Task<List<BemAqui.BuildingBlocks.Email.EmailLog>> MailsAsync(Guid account) =>
        _h.WithDbAsync(A, db => db.EmailLogs.AsNoTracking().Where(m => m.Template == ListingBatchDigest.Template && m.RelatedId == account).ToListAsync());

    [Fact]
    public async Task Outra_empresa_e_lista_mista_recebem_404()
    {
        var (account, _, _, products, owner) = await ScenarioAsync(1);
        var (batch, drafts) = await BatchAsync(owner, account, products);
        // CA 11: lote de outra empresa: 404 igual ao de inexistente.
        var other = await _h.ClientAsync(tenancy.TenantB);
        (await other.GetAsync($"{Batches(account)}/{batch}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await other.PostAsJsonAsync($"{Batches(account)}/{batch}/preview", new { draftIds = drafts })).StatusCode.Should().Be(HttpStatusCode.NotFound);
        // Produto inexistente na lista: o pedido inteiro cai (404) e nenhum lote nasce.
        var before = await _h.WithDbAsync(A, db => db.ListingBatches.CountAsync(b => b.AccountId == account));
        (await owner.PostAsJsonAsync(Batches(account), new { productIds = new[] { products[0], Guid.NewGuid() } })).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await _h.WithDbAsync(A, db => db.ListingBatches.CountAsync(b => b.AccountId == account))).Should().Be(before);
        // Edição comum com ficha de outro lote: 404.
        (await owner.PostAsJsonAsync($"{Batches(account)}/{batch}/bulk", new { draftIds = new[] { drafts[0], Guid.NewGuid() }, acceptSuggested = true })).StatusCode
            .Should().Be(HttpStatusCode.NotFound);
    }
}
