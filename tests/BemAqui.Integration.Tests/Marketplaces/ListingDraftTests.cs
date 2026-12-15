using System.Net;
using System.Net.Http.Json;
using BemAqui.Catalog.Contracts;
using BemAqui.Integration.Tests.Tenancy;
using BemAqui.Inventory.Contracts;
using BemAqui.Marketplaces.Application.Listings;
using BemAqui.Marketplaces.Domain;
using BemAqui.Platform.Domain;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static BemAqui.Integration.Tests.Marketplaces.ListingDraftHarness;

namespace BemAqui.Integration.Tests.Marketplaces;

/// <summary>
/// Ficha do anúncio (MKT-06a), com o conector de teste: nasce do produto, uma por (conta, produto, tipo), avisa o produto já vinculado, calcula e recalcula as
/// pendências do núcleo, lê o perfil da conta pela fila (só ids no pedido), exclui só o rascunho e responde 404 a ficha, conta ou produto de outra conta ou empresa.
/// </summary>
public class ListingDraftTests(TenancyFixture tenancy) : IClassFixture<TenancyFixture>
{
    private readonly ListingDraftHarness _h = new(tenancy);

    private Tenant A => tenancy.TenantA;

    private Tenant B => tenancy.TenantB;

    private static string Drafts(Guid account) => $"/api/v1/marketplaces/accounts/{account}/drafts";

    /// <summary>Produto com estoque, preço 150 na tabela da conta e mínimo 100: tudo certo para a ficha ficar Pronta.</summary>
    private async Task<(Guid Account, string Seller, Guid Product, Guid Item, string Code, Guid List)> ReadyScenarioAsync(PublishProfile? profile = null)
    {
        var (product, item, code) = await _h.ProductAsync(A, 10m);
        TestMinimumPrices.Minimums[item] = 100m;
        var list = await _h.PriceListAsync(A, new Dictionary<Guid, decimal> { [product] = 150m });
        var (account, seller) = await _h.AccountAsync(A, list, profile: profile);
        return (account, seller, product, item, code, list);
    }

    [Fact]
    public async Task Ficha_nasce_do_produto_auditada_e_sem_pendencia_fica_Pronta()
    {
        var (account, _, product, _, code, _) = await ReadyScenarioAsync();
        var client = await _h.ClientAsync(A);

        var draft = await JsonAsync(await client.PostAsJsonAsync(Drafts(account), new { productId = product }));
        draft.GetProperty("title").GetString().Should().Be("Mesa de jantar " + code);
        draft.GetProperty("sku").GetString().Should().Be(code);
        draft.GetProperty("condition").GetString().Should().Be("New");
        draft.GetProperty("warrantyMonths").GetInt32().Should().Be(12);
        draft.GetProperty("manufacturingDays").GetInt32().Should().Be(5);
        draft.GetProperty("description").GetString().Should().Be("Mesa de madeira maciça.\nSeis lugares.");
        draft.GetProperty("listingType").ValueKind.Should().Be(System.Text.Json.JsonValueKind.Null);
        draft.GetProperty("nextStep").GetString().Should().Be("Escolher a categoria");
        draft.GetProperty("issues").GetArrayLength().Should().Be(0);
        draft.GetProperty("statusLabel").GetString().Should().Be("Pronta para publicar");
        draft.TryGetProperty("price", out _).Should().BeFalse("a ficha não tem preço (R-11)");

        var id = draft.GetProperty("id").GetGuid();
        (await _h.WithDbAsync(A, db => db.AuditEntries.AsNoTracking().CountAsync(e => e.Entity == nameof(ListingDraft) && e.EntityId == id.ToString()))).Should().BeGreaterThan(0);
        var list = await JsonAsync(await client.GetAsync(Drafts(account)));
        list.EnumerateArray().Should().ContainSingle(d => d.GetProperty("id").GetGuid() == id && d.GetProperty("issueCount").GetInt32() == 0);
    }

    [Fact]
    public async Task Pendencias_do_nucleo_e_recalculo_por_evento_de_preco_e_de_estoque()
    {
        var (product, item, _) = await _h.ProductAsync(A, 10m);
        var (scarce, scarceItem, _) = await _h.ProductAsync(A, 1m);
        TestMinimumPrices.Minimums[item] = 100m;
        TestMinimumPrices.Minimums[scarceItem] = 100m;
        var list = await _h.PriceListAsync(A, new Dictionary<Guid, decimal> { [product] = 150m, [scarce] = 150m });
        var (account, _) = await _h.AccountAsync(A, list);
        var client = await _h.ClientAsync(A);
        var id = (await JsonAsync(await client.PostAsJsonAsync(Drafts(account), new { productId = product }))).GetProperty("id").GetGuid();

        // O preço cai abaixo do mínimo: o evento recalcula, a ficha volta a Rascunho com a pendência.
        await _h.SetPriceAsync(A, list, product, 90m);
        await using (var scope = await _h.ScopeAsync(A))
        {
            await ActivatorUtilities.CreateInstance<ListingDraftConsumers>(scope.ServiceProvider)
                .HandleAsync(new PriceChanged(list, product, 150m, 90m, 2, DateTimeOffset.UtcNow), CancellationToken.None);
        }

        (await _h.WithDbAsync(A, db => db.ListingDraftIssues.AsNoTracking().Where(i => i.DraftId == id).Select(i => i.Code).ToListAsync())).Should().Equal("below_minimum");
        (await _h.DraftAsync(A, id)).Status.Should().Be(ListingDraftStatus.Draft);

        // Saldo 1 com reserva de segurança 1: sem estoque para publicar, com a ação que leva ao estoque.
        var scarceId = (await JsonAsync(await client.PostAsJsonAsync(Drafts(account), new { productId = scarce }))).GetProperty("id").GetGuid();
        var pending = await JsonAsync(await client.GetAsync(Drafts(account) + "/" + scarceId + "/issues"));
        pending.EnumerateArray().Select(i => i.GetProperty("code").GetString()).Should().Equal("stock_missing");
        pending[0].GetProperty("action").GetString().Should().Be("open_stock");
        pending[0].GetProperty("section").GetString().Should().Be("preview");

        // Chega mercadoria: o aviso de disponível alcança a ficha (o interesse inclui o item dela) e ela fica Pronta, sem chamar o canal.
        var location = await _h.ReadyAsync(A);
        await using (var scope = await _h.ScopeAsync(A))
        {
            (await scope.ServiceProvider.GetServices<IStockAvailabilityInterest>().OfType<BemAqui.Marketplaces.Application.Stock.MarketplacesStockInterest>().Single().WantsAsync([scarceItem])).Should().Contain(scarceItem);
            var db = scope.ServiceProvider.GetRequiredService<BemAqui.Host.Persistence.TenantDbContext>();
            await using var transaction = await db.Database.BeginTransactionAsync();
            (await scope.ServiceProvider.GetRequiredService<IStockMovements>()
                .PostAsync(new StockPosting(StockMovementType.Receipt, scarceItem, location, null, 5m, 40m, StockSources.GoodsReceipt, Guid.NewGuid()))).IsSuccess.Should().BeTrue();
            await db.SaveChangesAsync();
            await transaction.CommitAsync();
            await ActivatorUtilities.CreateInstance<BemAqui.Marketplaces.Application.Stock.StockAvailabilityConsumer>(scope.ServiceProvider)
                .HandleAsync(new StockAvailabilityChanged(scarceItem, location), CancellationToken.None);
        }

        (await _h.DraftAsync(A, scarceId)).Status.Should().Be(ListingDraftStatus.Ready);
        (await _h.RequestsAsync(A, account)).Should().OnlyContain(r => r.Kind == ListingDraftSyncKinds.Profile, "recalcular nunca chama o canal");

        // Conta sem tabela e sem as chaves (P6-02): as pendências da conta aparecem; título vazio ao salvar vira pendência.
        var (bare, _) = await _h.AccountAsync(A, priceList: null, switches: false);
        var created = await JsonAsync(await client.PostAsJsonAsync(Drafts(bare), new { productId = product }));
        created.GetProperty("issues").EnumerateArray().Select(i => i.GetProperty("code").GetString()).Should()
            .Contain(["price_list_missing", "orders_import_off", "stock_publish_off"]);
        var saved = await JsonAsync(await client.PutAsJsonAsync(Drafts(bare) + "/" + created.GetProperty("id").GetGuid(), new
        {
            title = "", groupName = (string?)null, condition = "New", warrantyMonths = (int?)null, manufacturingDays = 5, listingType = (string?)null,
            description = "Texto", version = created.GetProperty("version").GetUInt32(),
        }));
        saved.GetProperty("issues").EnumerateArray().Select(i => i.GetProperty("code").GetString()).Should().Contain("title_missing");
        saved.GetProperty("status").GetString().Should().Be("Draft");
    }

    [Fact]
    public async Task Uma_ficha_por_tipo_duplicada_409_e_outro_tipo_so_com_confirmacao()
    {
        var (account, _, product, _, _, _) = await ReadyScenarioAsync();
        var client = await _h.ClientAsync(A);
        var first = (await JsonAsync(await client.PostAsJsonAsync(Drafts(account), new { productId = product, listingType = "gold_special" }))).GetProperty("id").GetGuid();

        var again = await JsonAsync(await client.PostAsJsonAsync(Drafts(account), new { productId = product, listingType = "gold_special" }), HttpStatusCode.Conflict);
        again.GetProperty("code").GetString().Should().Be("draft_exists");
        again.GetProperty("draftId").GetGuid().Should().Be(first);

        var other = await JsonAsync(await client.PostAsJsonAsync(Drafts(account), new { productId = product, listingType = "gold_pro" }), HttpStatusCode.Conflict);
        other.GetProperty("code").GetString().Should().Be("other_type_exists");
        other.GetProperty("listingType").GetString().Should().Be("gold_special");
        await JsonAsync(await client.PostAsJsonAsync(Drafts(account), new { productId = product, listingType = "gold_pro", confirmOtherType = true }));
        (await _h.WithDbAsync(A, db => db.ListingDrafts.CountAsync(d => d.AccountId == account))).Should().Be(2);
    }

    [Fact]
    public async Task Produto_ja_vinculado_a_anuncio_importado_avisa_e_cria_so_com_confirmacao()
    {
        var (account, _, product, _, _, _) = await ReadyScenarioAsync();
        var listing = await _h.LinkedListingAsync(A, account, product, "Mesa no canal");
        var client = await _h.ClientAsync(A);

        var warned = await JsonAsync(await client.PostAsJsonAsync(Drafts(account), new { productId = product }), HttpStatusCode.Conflict);
        warned.GetProperty("code").GetString().Should().Be("already_linked");
        warned.GetProperty("detail").GetString().Should().Be("Este produto já tem anúncio nesta conta: Mesa no canal (vinculado)");
        warned.GetProperty("listingId").GetGuid().Should().Be(listing);
        await JsonAsync(await client.PostAsJsonAsync(Drafts(account), new { productId = product, confirmDespiteLinked = true }));

        // Nada muda no anúncio importado nem no vínculo; a origem dele é "importado".
        var stored = await _h.WithDbAsync(A, db => db.Listings.AsNoTracking().SingleAsync(l => l.Id == listing));
        (stored.Origin, stored.DraftId).Should().Be((ListingOrigin.Imported, (Guid?)null));
    }

    [Fact]
    public async Task Perfil_lido_pela_fila_so_com_ids_troca_titulo_por_nome_do_grupo_e_e_relido_depois_de_24h()
    {
        var (account, seller, product, _, _, _) = await ReadyScenarioAsync(new PublishProfile(VariationShape.ListingPerVariation, true, 60));
        var client = await _h.ClientAsync(A);
        var created = await JsonAsync(await client.PostAsJsonAsync(Drafts(account), new { productId = product }));
        created.GetProperty("profile").ValueKind.Should().Be(System.Text.Json.JsonValueKind.Null, "a leitura está na fila");
        var id = created.GetProperty("id").GetGuid();

        var requests = await _h.RequestsAsync(A, account);
        var request = requests.Should().ContainSingle(r => r.Kind == ListingDraftSyncKinds.Profile).Subject;
        request.Key.Should().Be(ListingDraftSyncKinds.ProfileKey);
        request.Payload.Should().NotContain("Mesa", "a fila leva só ids (R-17)");

        await _h.RunAsync(A, account);
        DraftTestConnector.ProfileCalls[seller].Should().Be(1);
        var read = await JsonAsync(await client.GetAsync(Drafts(account) + "/" + id));
        read.GetProperty("profile").GetProperty("channelAssignsTitle").GetBoolean().Should().BeTrue();
        read.GetProperty("profile").GetProperty("variationShape").GetString().Should().Be("ListingPerVariation");
        read.GetProperty("issues").EnumerateArray().Select(i => i.GetProperty("code").GetString()).Should().Equal("group_name_missing");
        (await _h.RequestsAsync(A, account)).Count(r => r.Kind == ListingDraftSyncKinds.Profile && r.Status == SyncRequestStatus.Pending).Should().Be(0, "perfil novo não é relido");

        _h.Clock.Advance(TimeSpan.FromHours(25));
        await JsonAsync(await client.GetAsync(Drafts(account) + "/" + id));
        (await _h.RequestsAsync(A, account)).Should().Contain(r => r.Kind == ListingDraftSyncKinds.Profile && r.Status == SyncRequestStatus.Pending, "perfil com mais de 24 h é relido");
    }

    [Fact]
    public async Task Excluir_rascunho_e_logico_e_ficha_que_ja_publicou_nao_e_excluida()
    {
        var (account, _, product, _, _, _) = await ReadyScenarioAsync();
        var client = await _h.ClientAsync(A);
        var created = await JsonAsync(await client.PostAsJsonAsync(Drafts(account), new { productId = product }));
        var id = created.GetProperty("id").GetGuid();
        var version = (await JsonAsync(await client.GetAsync(Drafts(account) + "/" + id))).GetProperty("version").GetUInt32();

        (await client.PostAsJsonAsync(Drafts(account) + "/" + id + "/delete", new { version })).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await _h.DraftAsync(A, id)).IsDeleted.Should().BeTrue();
        (await client.GetAsync(Drafts(account) + "/" + id)).StatusCode.Should().Be(HttpStatusCode.NotFound);

        var publishing = (await JsonAsync(await client.PostAsJsonAsync(Drafts(account), new { productId = product }))).GetProperty("id").GetGuid();
        var current = await _h.WithDbAsync(A, async db =>
        {
            var draft = await db.ListingDrafts.SingleAsync(d => d.Id == publishing);
            draft.TransitionTo(ListingDraftStatus.Publishing, DateTimeOffset.UtcNow).IsSuccess.Should().BeTrue();
            await db.SaveChangesAsync();
            return draft.Version;
        });
        var refused = await JsonAsync(await client.PostAsJsonAsync(Drafts(account) + "/" + publishing + "/delete", new { version = current }), HttpStatusCode.Conflict);
        refused.GetProperty("code").GetString().Should().Be("draft_published");
    }

    [Fact]
    public async Task Ficha_conta_e_produto_de_outra_conta_ou_empresa_respondem_404()
    {
        var (account, _, product, _, _, _) = await ReadyScenarioAsync();
        var (otherAccount, _) = await _h.AccountAsync(A);
        var client = await _h.ClientAsync(A);
        var id = (await JsonAsync(await client.PostAsJsonAsync(Drafts(account), new { productId = product }))).GetProperty("id").GetGuid();

        (await client.GetAsync(Drafts(otherAccount) + "/" + id)).StatusCode.Should().Be(HttpStatusCode.NotFound, "ficha de outra conta da mesma empresa");
        (await client.PutAsJsonAsync(Drafts(otherAccount) + "/" + id, new { title = "x", condition = "New", version = 1u })).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await client.PostAsJsonAsync(Drafts(otherAccount) + "/" + id + "/delete", new { version = 1u })).StatusCode.Should().Be(HttpStatusCode.NotFound);

        var (productB, _, _) = await _h.ProductAsync(B, 0m);
        var (accountB, _) = await _h.AccountAsync(B);
        var clientB = await _h.ClientAsync(B);
        (await clientB.GetAsync(Drafts(accountB) + "/" + id)).StatusCode.Should().Be(HttpStatusCode.NotFound, "ficha de outra empresa");
        (await clientB.GetAsync(Drafts(account))).StatusCode.Should().Be(HttpStatusCode.NotFound, "conta de outra empresa");
        (await client.PostAsJsonAsync(Drafts(account), new { productId = productB })).StatusCode.Should().Be(HttpStatusCode.NotFound, "produto de outra empresa");
    }

    [Fact]
    public async Task Ler_com_view_e_criar_so_com_edit()
    {
        var (account, _, product, _, _, _) = await ReadyScenarioAsync();
        var viewer = await _h.ClientAsync(A, ["marketplaces.view"]);
        (await viewer.GetAsync(Drafts(account))).StatusCode.Should().Be(HttpStatusCode.OK);
        (await viewer.PostAsJsonAsync(Drafts(account), new { productId = product })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var editor = await _h.ClientAsync(A, ["marketplaces.view", "marketplaces.edit"]);
        (await editor.PostAsJsonAsync(Drafts(account), new { productId = product })).StatusCode.Should().Be(HttpStatusCode.OK, "criar e editar a ficha seguem com edit; publish é da 06d");
    }

    [Fact]
    public async Task Recalculo_sem_mudanca_nao_grava_e_leituras_simultaneas_nao_dao_conflito()
    {
        var (account, _, product, _, _, _) = await ReadyScenarioAsync();
        var client = await _h.ClientAsync(A);
        var id = (await JsonAsync(await client.PostAsJsonAsync(Drafts(account), new { productId = product }))).GetProperty("id").GetGuid();
        var before = await _h.DraftAsync(A, id);
        var audits = await _h.WithDbAsync(A, db => db.AuditEntries.AsNoTracking().CountAsync(e => e.Entity == nameof(ListingDraft) && e.EntityId == id.ToString()));

        // M1: a conferência e o evento sem mudança não mexem na ficha (versão, auditoria e marca do recálculo iguais).
        await using (var scope = await _h.ScopeAsync(A))
        {
            var calculator = scope.ServiceProvider.GetRequiredService<ListingDraftIssueCalculator>();
            await calculator.RecalculateForAccountsAsync(null);
            await calculator.RecalculateForProductsAsync([product]);
        }

        var after = await _h.DraftAsync(A, id);
        after.Version.Should().Be(before.Version);
        after.IssuesAt.Should().Be(before.IssuesAt);
        (await _h.WithDbAsync(A, db => db.AuditEntries.AsNoTracking().CountAsync(e => e.Entity == nameof(ListingDraft) && e.EntityId == id.ToString()))).Should().Be(audits);

        // M2: a leitura calcula em memória e não grava: duas ao mesmo tempo, nenhum 409, e a versão não muda.
        var reads = await Task.WhenAll(client.GetAsync(Drafts(account) + "/" + id), client.GetAsync(Drafts(account) + "/" + id + "/issues"), client.GetAsync(Drafts(account) + "/" + id));
        reads.Select(r => r.StatusCode).Should().AllBeEquivalentTo(HttpStatusCode.OK);
        (await _h.DraftAsync(A, id)).Version.Should().Be(before.Version);
    }

    [Fact]
    public async Task Ficha_reprovada_ou_com_erro_tem_saida_corrigir_encerrar_ou_excluir()
    {
        var (account, _, product, _, _, _) = await ReadyScenarioAsync();
        var client = await _h.ClientAsync(A);
        var id = (await JsonAsync(await client.PostAsJsonAsync(Drafts(account), new { productId = product }))).GetProperty("id").GetGuid();
        await MoveAsync(id, ListingDraftStatus.Publishing, ListingDraftStatus.UnderReview, ListingDraftStatus.Rejected);

        // Corrigir: volta a Rascunho e as pendências são recalculadas (sem pendência, Pronta).
        var reopened = await JsonAsync(await client.PostAsJsonAsync(Drafts(account) + "/" + id + "/reopen", new { version = (await _h.DraftAsync(A, id)).Version }));
        reopened.GetProperty("statusLabel").GetString().Should().Be("Pronta para publicar");

        // Encerrar a ficha com erro: Encerrado, e o produto fica livre para uma ficha nova.
        await MoveAsync(id, ListingDraftStatus.Publishing, ListingDraftStatus.Failed);
        var closed = await JsonAsync(await client.PostAsJsonAsync(Drafts(account) + "/" + id + "/close", new { version = (await _h.DraftAsync(A, id)).Version }));
        closed.GetProperty("statusLabel").GetString().Should().Be("Encerrado");
        (await client.PostAsJsonAsync(Drafts(account), new { productId = product })).StatusCode.Should().Be(HttpStatusCode.OK);

        // Encerrar só vale para a reprovada ou com erro.
        var open = (await _h.WithDbAsync(A, db => db.ListingDrafts.AsNoTracking().Where(d => d.ProductId == product && d.Status != ListingDraftStatus.Closed).Select(d => new { d.Id, d.Version }).SingleAsync()));
        (await client.PostAsJsonAsync(Drafts(account) + "/" + open.Id + "/close", new { version = open.Version })).StatusCode.Should().Be(HttpStatusCode.Conflict);

        // Excluir a reprovada: permitido.
        await MoveAsync(open.Id, ListingDraftStatus.Publishing, ListingDraftStatus.Failed);
        (await client.PostAsJsonAsync(Drafts(account) + "/" + open.Id + "/delete", new { version = (await _h.DraftAsync(A, open.Id)).Version })).IsSuccessStatusCode.Should().BeTrue();
    }

    /// <summary>Leva a ficha pelas transições das histórias de publicar (06d), direto no domínio.</summary>
    private Task<bool> MoveAsync(Guid id, params ListingDraftStatus[] steps) => _h.WithDbAsync(A, async db =>
    {
        var draft = await db.ListingDrafts.SingleAsync(d => d.Id == id);
        foreach (var step in steps)
        {
            draft.TransitionTo(step, DateTimeOffset.UtcNow).IsSuccess.Should().BeTrue();
        }

        await db.SaveChangesAsync();
        return true;
    });
}
