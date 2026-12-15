using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BemAqui.Catalog.Contracts;
using BemAqui.Integration.Tests.Tenancy;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Application.Listings;
using BemAqui.Marketplaces.Domain;
using BemAqui.Platform.Domain;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static BemAqui.Integration.Tests.Marketplaces.ListingDraftHarness;

namespace BemAqui.Integration.Tests.Marketplaces;

/// <summary>
/// Categoria e ficha técnica (MKT-06b), com o conector de teste "spc": o cache de categorias é da plataforma (um pedido por canal e categoria, escrito só pelo job de
/// plataforma com o acesso do aplicativo), a ficha técnica vem do produto, do lembrado e do digitado, tipos de anúncio e conferência são por conta, e a ficha
/// de outra conta ou empresa é 404.
/// </summary>
public class ListingDraftSpecsTests(TenancyFixture tenancy) : IClassFixture<TenancyFixture>
{
    private readonly ListingSpecsHarness _s = new(tenancy);

    private ListingDraftHarness H => _s.Drafts;

    private Tenant A => tenancy.TenantA;

    private Tenant B => tenancy.TenantB;

    private static string Drafts(Guid account) => $"/api/v1/marketplaces/accounts/{account}/drafts";

    private static string Draft(Guid account, Guid draft) => $"{Drafts(account)}/{draft}";

    private static string[] Codes(JsonElement specs) => specs.GetProperty("issues").EnumerateArray().Select(i => i.GetProperty("code").GetString()!).ToArray();

    private static JsonElement Field(JsonElement specs, string id) => specs.GetProperty("fields").EnumerateArray().Single(f => f.GetProperty("id").GetString() == id);

    private static async Task<JsonElement> CategoryAsync(HttpClient client, Guid account, Guid draft, string category, bool confirm = false, HttpStatusCode status = HttpStatusCode.OK)
    {
        var version = (await JsonAsync(await client.GetAsync(Draft(account, draft)))).GetProperty("version").GetUInt32();
        return await JsonAsync(await client.PutAsJsonAsync(Draft(account, draft) + "/category", new { categoryId = category, version, confirmDrop = confirm }), status);
    }

    [Fact]
    public async Task Cache_e_da_plataforma_um_pedido_para_duas_empresas_escrito_so_com_o_acesso_do_aplicativo_e_categoria_migrada_vira_pendencia()
    {
        await _s.AppAsync();
        var leaf = SpecTestConnector.Leaf();
        var a = await _s.ScenarioAsync(A);
        var b = await _s.ScenarioAsync(B);
        var clientA = await H.ClientAsync(A);
        var clientB = await H.ClientAsync(B);
        var draftA = (await JsonAsync(await clientA.PostAsJsonAsync(Drafts(a.Account), new { productId = a.Product }))).GetProperty("id").GetGuid();
        var draftB = (await JsonAsync(await clientB.PostAsJsonAsync(Drafts(b.Account), new { productId = b.Product }))).GetProperty("id").GetGuid();

        // M1: id que o cache não conhece (inventado ou ainda não visto na árvore) não vira pedido: nem pela árvore nem ao escolher.
        var fake = "FAKE" + Guid.NewGuid().ToString("N")[..8];
        var children = await JsonAsync(await clientA.GetAsync($"/api/v1/marketplaces/accounts/{a.Account}/categories?parent={fake}"));
        (children.GetProperty("nodes").GetArrayLength(), children.GetProperty("loading").GetBoolean()).Should().Be((0, false));
        (await CategoryAsync(clientA, a.Account, draftA, fake, status: HttpStatusCode.UnprocessableEntity)).GetProperty("code").GetString().Should().Be(ListingSpecService.CategoryNotChoosableCode);
        (await CategoryAsync(clientA, a.Account, draftA, leaf, status: HttpStatusCode.UnprocessableEntity)).GetProperty("code").GetString().Should().Be(ListingSpecService.CategoryNotChoosableCode);
        (await _s.WithCatalogAsync(db => db.ChannelCategoryRequests.CountAsync(r => r.Channel == ListingSpecsHarness.Channel && (r.CategoryId == fake || r.CategoryId == leaf)))).Should().Be(0);

        // O canal mostra o galho (como numa sugestão): o job lê e a folha passa a ser conhecida, ainda sem o detalhe.
        await _s.RequestAsync(SpecTestConnector.Branch(leaf));
        await _s.RunPlatformJobAsync();

        // Folha conhecida sem detalhe: as duas empresas recebem "chegando" e geram um pedido só (coalescido), sem chamar o canal.
        var callsBefore = SpecTestConnector.CategoryCallers.Count;
        (await CategoryAsync(clientA, a.Account, draftA, leaf, status: HttpStatusCode.Conflict)).GetProperty("code").GetString().Should().Be(ListingSpecService.CategoryLoadingCode);
        await CategoryAsync(clientB, b.Account, draftB, leaf, status: HttpStatusCode.Conflict);
        (await _s.WithCatalogAsync(db => db.ChannelCategoryRequests.CountAsync(r => r.Channel == ListingSpecsHarness.Channel && r.CategoryId == leaf))).Should().Be(1);
        SpecTestConnector.CategoryCallers.Count.Should().Be(callsBefore, "a empresa nunca chama o canal para ler categoria");

        // O job de plataforma lê com o acesso do aplicativo e grava no catálogo (sem dado de empresa); a raiz chega limpa, sem o id malformado.
        (await _s.RunPlatformJobAsync()).Outcome.Should().Be(ChannelCategoryRunResult.Done);
        SpecTestConnector.CategoryCallers.Skip(callsBefore).Should().NotBeEmpty().And.OnlyContain(c => c == "app");
        var cached = await _s.WithCatalogAsync(db => db.ChannelCategories.AsNoTracking().SingleAsync(c => c.Channel == ListingSpecsHarness.Channel && c.CategoryId == leaf));
        (cached.IsLeaf, cached.DetailAt is not null, cached.Path).Should().Be((true, true, "Casa > Ferramentas > Furadeiras"));
        (await _s.WithCatalogAsync(db => db.ChannelCategoryAttributes.CountAsync(x => x.Channel == ListingSpecsHarness.Channel && x.CategoryId == leaf))).Should().Be(11);
        (await _s.WithCatalogAsync(db => db.ChannelCategories.AnyAsync(c => c.Channel == ListingSpecsHarness.Channel && c.CategoryId == "bad id!"))).Should().BeFalse();
        (await _s.WithCatalogAsync(db => db.ChannelCategoryRequests.AnyAsync(r => r.Channel == ListingSpecsHarness.Channel && r.CategoryId == leaf))).Should().BeFalse();

        var specs = await CategoryAsync(clientA, a.Account, draftA, leaf);
        specs.GetProperty("category").GetProperty("path").GetString().Should().Be("Casa > Ferramentas > Furadeiras");
        (await CategoryAsync(clientB, b.Account, draftB, leaf)).GetProperty("category").GetProperty("id").GetString().Should().Be(leaf, "a mesma categoria serve às duas empresas");
        var search = await JsonAsync(await clientB.GetAsync($"/api/v1/marketplaces/accounts/{b.Account}/categories/search?q=furadeir"));
        search.GetProperty("nodes").EnumerateArray().Should().Contain(n => n.GetProperty("id").GetString() == leaf && n.GetProperty("choosable").GetBoolean());

        // O canal migra a categoria: relida pelo job, vira pendência na ficha, com o texto da story.
        var other = SpecTestConnector.Leaf("Parafusadeiras");
        SpecTestConnector.Categories[leaf] = SpecTestConnector.Categories[leaf] with { Enabled = false, MigratedTo = other };
        await _s.RequestAsync(leaf);
        await _s.RunPlatformJobAsync();
        var migrated = await JsonAsync(await clientA.GetAsync(Draft(a.Account, draftA) + "/specs"));
        migrated.GetProperty("issues").EnumerateArray().Should().Contain(i => i.GetProperty("code").GetString() == "category_changed"
            && i.GetProperty("message").GetString() == $"A categoria mudou no canal (Migrada para {other}): escolha de novo.");

        // M2: lida há menos de 7 dias (inclusive a marcada como migrada) e ramo sem mudança não são pedidos de novo a cada abertura.
        var branch = SpecTestConnector.Branch(leaf);
        await clientA.GetAsync(Draft(a.Account, draftA) + "/specs");
        var listed = await JsonAsync(await clientA.GetAsync($"/api/v1/marketplaces/accounts/{a.Account}/categories?parent={branch}"));
        (listed.GetProperty("loading").GetBoolean(), listed.GetProperty("nodes").EnumerateArray().Any(n => n.GetProperty("id").GetString() == leaf)).Should().Be((false, true));
        (await _s.WithCatalogAsync(db => db.ChannelCategoryRequests.CountAsync(r => r.Channel == ListingSpecsHarness.Channel && (r.CategoryId == leaf || r.CategoryId == branch))))
            .Should().Be(0);
    }

    [Fact]
    public async Task Empresa_com_pedidos_pendentes_demais_nao_pede_mais_e_recebe_a_resposta_clara()
    {
        await _s.AppAsync();
        var leaf = SpecTestConnector.Leaf("Serras");
        await _s.RequestAsync(SpecTestConnector.Branch(leaf));
        await _s.RunPlatformJobAsync();
        var (account, _, product, _) = await _s.ScenarioAsync(A);
        var client = await H.ClientAsync(A);
        var draft = (await JsonAsync(await client.PostAsJsonAsync(Drafts(account), new { productId = product }))).GetProperty("id").GetGuid();
        var prefix = "CAP" + Guid.NewGuid().ToString("N")[..6];
        await _s.WithCatalogAsync(db =>
        {
            var later = DateTimeOffset.UtcNow.AddDays(30);
            db.ChannelCategoryRequests.AddRange(Enumerable.Range(0, BemAqui.Platform.Application.Marketplaces.ChannelCategoryCatalog.TenantPendingCap).Select(i =>
                new ChannelCategoryRequest { Channel = ListingSpecsHarness.Channel, CategoryId = prefix + i, RequestedAt = later, NextAttemptAt = later, TenantId = A.Id }));
            return db.SaveChangesAsync();
        });
        try
        {
            (await CategoryAsync(client, account, draft, leaf, status: HttpStatusCode.Conflict)).GetProperty("code").GetString().Should().Be(ListingSpecService.CategoryRequestsLimitCode);
            (await _s.WithCatalogAsync(db => db.ChannelCategoryRequests.AnyAsync(r => r.Channel == ListingSpecsHarness.Channel && r.CategoryId == leaf))).Should().BeFalse();

            // A outra empresa não é afetada pelo teto da primeira.
            var (accountB, _, productB, _) = await _s.ScenarioAsync(B);
            var clientB = await H.ClientAsync(B);
            var draftB = (await JsonAsync(await clientB.PostAsJsonAsync(Drafts(accountB), new { productId = productB }))).GetProperty("id").GetGuid();
            (await CategoryAsync(clientB, accountB, draftB, leaf, status: HttpStatusCode.Conflict)).GetProperty("code").GetString().Should().Be(ListingSpecService.CategoryLoadingCode);
        }
        finally
        {
            await _s.WithCatalogAsync(async db =>
            {
                db.ChannelCategoryRequests.RemoveRange(await db.ChannelCategoryRequests.Where(r => r.CategoryId.StartsWith(prefix)).ToListAsync());
                return await db.SaveChangesAsync();
            });
        }
    }

    [Fact]
    public async Task Job_de_categorias_para_o_lote_no_primeiro_acesso_do_aplicativo_recusado()
    {
        var ids = Enumerable.Range(0, 3).Select(_ => "SPR" + Guid.NewGuid().ToString("N")[..8]).ToArray();
        foreach (var id in ids)
        {
            SpecTestConnector.AppRefusedCategories[id] = 0;
            await _s.RequestAsync(id);
        }

        try
        {
            // B4: a primeira recusa do acesso do aplicativo para o lote; o resto fica para depois, sem chamada (a cota é de todas as empresas).
            (await _s.RunPlatformJobAsync()).Outcome.Should().Be(ChannelCategoryRunResult.AppUnavailable);
            ids.Sum(id => SpecTestConnector.AppRefusedCategories[id]).Should().Be(1);
            (await _s.WithCatalogAsync(db => db.ChannelCategoryRequests.AsNoTracking()
                .CountAsync(r => r.Channel == ListingSpecsHarness.Channel && ids.Contains(r.CategoryId!) && r.NextAttemptAt > DateTimeOffset.UtcNow))).Should().Be(3);
        }
        finally
        {
            foreach (var id in ids)
            {
                SpecTestConnector.AppRefusedCategories.TryRemove(id, out _);
            }

            await _s.WithCatalogAsync(async db =>
            {
                db.ChannelCategoryRequests.RemoveRange(await db.ChannelCategoryRequests.Where(r => ids.Contains(r.CategoryId!)).ToListAsync());
                return await db.SaveChangesAsync();
            });
        }
    }

    [Fact]
    public async Task Sugestao_recusada_pelo_canal_nao_volta_a_fila_a_cada_leitura_ate_o_fim_da_espera()
    {
        await _s.CachedLeafAsync();
        var (account, _, product, _) = await _s.ScenarioAsync(A);
        var client = await H.ClientAsync(A);
        var created = await JsonAsync(await client.PostAsJsonAsync(Drafts(account), new { productId = product }));
        var draft = created.GetProperty("id").GetGuid();
        var title = created.GetProperty("title").GetString()!;
        SpecTestConnector.RefusedPredictions[title] = 0;
        var key = draft.ToString();
        Task<int> PredictRequestsAsync() => H.WithDbAsync(A, db => db.SyncRequests.AsNoTracking().CountAsync(r => r.AccountId == account && r.Key == key && r.Kind == ListingSpecSyncKinds.Predict));

        try
        {
            // 1ª leitura pede; o canal recusa (o pedido termina como falha, sem leitura gravada).
            (await JsonAsync(await client.GetAsync(Draft(account, draft) + "/specs"))).GetProperty("suggestionsPending").GetBoolean().Should().BeTrue();
            await H.RunAsync(A, account);
            SpecTestConnector.RefusedPredictions[title].Should().Be(1);
            (await H.WithDbAsync(A, db => db.SyncRequests.AsNoTracking().SingleAsync(r => r.AccountId == account && r.Key == key && r.Kind == ListingSpecSyncKinds.Predict)))
                .Status.Should().Be(SyncRequestStatus.Failed);

            // M1: leituras repetidas dentro da espera não criam pedido novo nem chamam o canal (a cota do aplicativo é de todas as empresas).
            for (var i = 0; i < 5; i++)
            {
                (await JsonAsync(await client.GetAsync(Draft(account, draft) + "/specs"))).GetProperty("suggestionsPending").GetBoolean().Should().BeFalse();
            }

            await H.RunAsync(A, account);
            (await PredictRequestsAsync()).Should().Be(1);
            SpecTestConnector.RefusedPredictions[title].Should().Be(1);

            // Passada a espera (15 min por padrão), a leitura pede de novo.
            await H.WithDbAsync(A, db => db.SyncRequests.Where(r => r.AccountId == account && r.Key == key && r.Kind == ListingSpecSyncKinds.Predict)
                .ExecuteUpdateAsync(u => u.SetProperty(r => r.UpdatedAt, DateTimeOffset.UtcNow.AddMinutes(-16))));
            await client.GetAsync(Draft(account, draft) + "/specs");
            (await PredictRequestsAsync()).Should().Be(2);
        }
        finally
        {
            SpecTestConnector.RefusedPredictions.TryRemove(title, out _);
        }
    }

    [Fact]
    public async Task Ficha_tecnica_vem_do_produto_do_lembrado_e_do_digitado_e_recalcula_quando_o_produto_muda()
    {
        var leaf = await _s.CachedLeafAsync();
        var (account, _, product, _) = await _s.ScenarioAsync(A);
        var client = await H.ClientAsync(A);
        var created = await JsonAsync(await client.PostAsJsonAsync(Drafts(account), new { productId = product }));
        var draft = created.GetProperty("id").GetGuid();
        SpecTestConnector.Predictions[created.GetProperty("title").GetString()!] = [new(leaf, "Furadeiras", "Casa > Ferramentas > Furadeiras"), new("bad id!", "x", null)];

        // Sem categoria: a pendência e o pedido de sugestões pela fila da conta (prioridade baixa); a leitura não grava nada além do pedido.
        var first = await JsonAsync(await client.GetAsync(Draft(account, draft) + "/specs"));
        Codes(first).Should().Contain("category_missing");
        first.GetProperty("suggestionsPending").GetBoolean().Should().BeTrue();
        await H.RunAsync(A, account);
        var suggested = await JsonAsync(await client.GetAsync(Draft(account, draft) + "/specs"));
        suggested.GetProperty("suggestions").EnumerateArray().Select(s => s.GetProperty("id").GetString()).Should().Equal(leaf);
        suggested.GetProperty("suggestions")[0].GetProperty("source").GetString().Should().Be("channel");

        // Escolhe: os dados do produto preenchem ("Do produto"); sem marca e sem embalagem, a pendência leva ao produto.
        var specs = await CategoryAsync(client, account, draft, leaf);
        Field(specs, "ITEM_CONDITION").GetProperty("valueId").GetString().Should().Be("c-new");
        Field(specs, "ITEM_CONDITION").GetProperty("originLabel").GetString().Should().Be("Do produto");
        Field(specs, "INF_X").GetProperty("locked").GetBoolean().Should().BeTrue();
        specs.GetProperty("fields").EnumerateArray().Select(f => f.GetProperty("id").GetString()).Should().NotContain(["HIDDEN_X", "RO_X"]);
        specs.GetProperty("issues").EnumerateArray().Should().Contain(i => i.GetProperty("message").GetString() == "Falta o peso da embalagem."
            && i.GetProperty("action").GetString() == "open_product");
        (await H.WithDbAsync(A, db => db.CategoryMemories.AsNoTracking().CountAsync(m => m.AccountId == account && m.ChannelCategoryId == leaf))).Should().Be(1);

        // Digita: cor e modelo viram "Digitado"; valor fora da lista é recusado com a mensagem.
        var saved = await JsonAsync(await client.PutAsJsonAsync(Draft(account, draft) + "/attributes", new
        {
            values = new object[] { new { attributeId = "COLOR", valueId = "red" }, new { attributeId = "MODEL", value = "<b>FX-200</b>" }, new { attributeId = "BRAND", valueId = "b-bosch" } },
            version = specs.GetProperty("version").GetUInt32(),
        }));
        Field(saved, "COLOR").GetProperty("originLabel").GetString().Should().Be("Digitado");
        Field(saved, "MODEL").GetProperty("value").GetString().Should().Be("FX-200", "texto entra limpo");
        (await JsonAsync(await client.PutAsJsonAsync(Draft(account, draft) + "/attributes", new
        {
            values = new object[] { new { attributeId = "COLOR", valueId = "green" } }, version = saved.GetProperty("version").GetUInt32(),
        }), HttpStatusCode.UnprocessableEntity)).GetProperty("errors").ValueKind.Should().Be(JsonValueKind.Object);
        (await H.WithDbAsync(A, db => db.AuditEntries.AsNoTracking().CountAsync(e => e.Entity == nameof(ListingDraftSpecValue)))).Should().BeGreaterThan(0);

        // O produto ganha embalagem: o aviso do catálogo recalcula a ficha e a pendência some, sem chamar o canal.
        await H.WithDbAsync(A, async db =>
        {
            var p = await db.Products.SingleAsync(x => x.Id == product);
            (p.PackageWeightG, p.PackageHeightCm, p.PackageWidthCm, p.PackageLengthCm) = (1250, 12.5m, 20m, 30m);
            return await db.SaveChangesAsync();
        });
        await using (var scope = await H.ScopeAsync(A))
        {
            await ActivatorUtilities.CreateInstance<ListingDraftConsumers>(scope.ServiceProvider).HandleAsync(new ProductChanged(product), CancellationToken.None);
        }

        (await H.WithDbAsync(A, db => db.ListingDraftIssues.AsNoTracking().Where(i => i.DraftId == draft).Select(i => i.Message).ToListAsync()))
            .Should().NotContain("Falta o peso da embalagem.");
        var refreshed = await JsonAsync(await client.GetAsync(Draft(account, draft) + "/specs"));
        Field(refreshed, "PKG_WEIGHT").GetProperty("value").GetString().Should().Be("1250");
        (Field(refreshed, "PKG_HEIGHT").GetProperty("value").GetString(), Field(refreshed, "PKG_HEIGHT").GetProperty("unit").GetString()).Should().Be(("12.5", "cm"));

        // Outro produto da mesma categoria do ERP na mesma conta: a memória sugere a categoria e, ao escolher, a cor vem "Lembrado" (o modelo identifica: não vem).
        var (product2, _, _) = await H.ProductAsync(A, 5m);
        var draft2 = (await JsonAsync(await client.PostAsJsonAsync(Drafts(account), new { productId = product2 }))).GetProperty("id").GetGuid();
        var before = await JsonAsync(await client.GetAsync(Draft(account, draft2) + "/specs"));
        before.GetProperty("suggestions").EnumerateArray().Should().Contain(s => s.GetProperty("source").GetString() == "memory" && s.GetProperty("id").GetString() == leaf);
        var remembered = await CategoryAsync(client, account, draft2, leaf);
        Field(remembered, "COLOR").GetProperty("originLabel").GetString().Should().Be("Lembrado");
        Field(remembered, "MODEL").GetProperty("value").ValueKind.Should().Be(JsonValueKind.Null);

        // Trocar para uma categoria sem "cor" apaga o valor: pede confirmação antes.
        var smaller = await _s.CachedLeafAsync("Lixadeiras", attributes: [new("BRAND", "Marca", ChannelAttributeType.Text, [], null, [], [])]);
        (await CategoryAsync(client, account, draft, smaller, status: HttpStatusCode.Conflict)).GetProperty("code").GetString().Should().Be(ListingSpecService.CategoryDropsValuesCode);
        (await CategoryAsync(client, account, draft, smaller, confirm: true)).GetProperty("category").GetProperty("id").GetString().Should().Be(smaller);
        (await H.WithDbAsync(A, db => db.ListingDraftAttributes.AsNoTracking().Where(v => v.DraftId == draft).Select(v => v.AttributeId).ToListAsync())).Should().Equal("BRAND");
    }

    [Fact]
    public async Task Tipos_e_conferencia_sao_da_conta_catalogo_aponta_o_canal_e_ficha_de_outra_conta_ou_empresa_e_404()
    {
        var leaf = await _s.CachedLeafAsync();
        var (account, seller, product, _) = await _s.ScenarioAsync(A);
        SpecTestConnector.ListingTypes[seller] = [new("gold", "Ouro", "<a href='x'>Mais</a> exposição")];
        var client = await H.ClientAsync(A);
        var draft = (await JsonAsync(await client.PostAsJsonAsync(Drafts(account), new { productId = product }))).GetProperty("id").GetGuid();
        var specs = await CategoryAsync(client, account, draft, leaf);
        specs.GetProperty("listingTypesPending").GetBoolean().Should().BeTrue();
        await H.RunAsync(A, account);
        var types = await JsonAsync(await client.GetAsync(Draft(account, draft) + "/specs"));
        types.GetProperty("listingTypes").EnumerateArray().Select(t => (t.GetProperty("id").GetString(), t.GetProperty("note").GetString())).Should().Equal(("gold", "Mais exposição"));
        Codes(types).Should().Contain("listing_type_missing");

        // Tipo que a conta não tem vira pendência; a conferência com o canal leva o conteúdo da ficha, separa erro de aviso e só vale para o conteúdo conferido.
        var current = await JsonAsync(await client.GetAsync(Draft(account, draft)));
        var saved = await JsonAsync(await client.PutAsJsonAsync(Draft(account, draft), new
        {
            title = current.GetProperty("title").GetString(), groupName = (string?)null, condition = "New", warrantyMonths = 12, manufacturingDays = 5, listingType = "classic",
            description = "Texto", version = current.GetProperty("version").GetUInt32(),
        }));
        saved.GetProperty("issues").EnumerateArray().Select(i => i.GetProperty("code").GetString()).Should().Contain("listing_type_unavailable");

        // Com pendência local, o canal não é chamado (só repetiria o que a ficha diz).
        (await JsonAsync(await client.PostAsJsonAsync(Draft(account, draft) + "/check", new { version = saved.GetProperty("version").GetUInt32() }), HttpStatusCode.Conflict))
            .GetProperty("code").GetString().Should().Be(ListingSpecService.CheckBlockedCode);

        // Completa a ficha técnica e escolhe o tipo da conta: a ficha fica Pronta e a conferência com o canal é pedida.
        var sheet = await JsonAsync(await client.GetAsync(Draft(account, draft) + "/specs"));
        sheet = await JsonAsync(await client.PutAsJsonAsync(Draft(account, draft) + "/attributes", new
        {
            values = new object[]
            {
                new { attributeId = "BRAND", valueId = "b-ferrax" }, new { attributeId = "MODEL", value = "FX-200" }, new { attributeId = "VOLTAGE", valueId = "v220" },
                new { attributeId = "PKG_WEIGHT", value = "1200" }, new { attributeId = "PKG_HEIGHT", value = "10", unit = "cm" },
            },
            version = sheet.GetProperty("version").GetUInt32(),
        }));
        SpecTestConnector.Causes[seller] = [new("COLOR", "invalid_value", "<b>Cor</b> inválida para esta categoria", true), new(null, "warning", "Fotos com fundo branco vendem mais", false)];
        current = await JsonAsync(await client.GetAsync(Draft(account, draft)));
        saved = await JsonAsync(await client.PutAsJsonAsync(Draft(account, draft), new
        {
            title = current.GetProperty("title").GetString(), groupName = (string?)null, condition = "New", warrantyMonths = 12, manufacturingDays = 5, listingType = "gold",
            description = "Texto", version = current.GetProperty("version").GetUInt32(),
        }));
        saved.GetProperty("issues").GetArrayLength().Should().Be(0, saved.GetProperty("issues").ToString());
        var check = await JsonAsync(await client.PostAsJsonAsync(Draft(account, draft) + "/check", new { version = saved.GetProperty("version").GetUInt32() }));
        check.GetProperty("checkPending").GetBoolean().Should().BeTrue();
        await H.RunAsync(A, account);
        SpecTestConnector.Validated[seller].Price.Should().Be(150m);
        var checkedSpecs = await JsonAsync(await client.GetAsync(Draft(account, draft) + "/specs"));
        checkedSpecs.GetProperty("issues").EnumerateArray().Should().Contain(i => i.GetProperty("code").GetString() == "channel_check"
            && i.GetProperty("message").GetString() == "Cor inválida para esta categoria");
        checkedSpecs.GetProperty("warnings").EnumerateArray().Select(w => w.GetProperty("message").GetString()).Should().Equal("Fotos com fundo branco vendem mais");
        checkedSpecs.GetProperty("checkedAt").ValueKind.Should().NotBe(JsonValueKind.Null);
        var other = await H.RequestsAsync(A, account);
        other.Where(r => r.Kind.StartsWith("listing.", StringComparison.Ordinal)).Should().NotBeEmpty();

        // Só de catálogo (P6-03): pode escolher, mas a pendência aponta o canal, com o endereço de anunciar por lá.
        var catalog = await _s.CachedLeafAsync("Celulares", catalogOnly: true);
        var onlyCatalog = await CategoryAsync(client, account, draft, catalog);
        Codes(onlyCatalog).Should().Contain("category_catalog_only");
        onlyCatalog.GetProperty("catalogOnlyUrl").GetString().Should().Be("https://canal.teste.com.br/anunciar");

        // IDOR (CA 14): a ficha só existe na conta da rota e na empresa dela.
        var (otherAccount, _) = await H.AccountAsync(A, channel: ListingSpecsHarness.Channel);
        (await client.GetAsync(Draft(otherAccount, draft) + "/specs")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        var clientB = await H.ClientAsync(B);
        (await clientB.GetAsync(Draft(account, draft) + "/specs")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await clientB.PutAsJsonAsync(Draft(account, draft) + "/category", new { categoryId = leaf, version = 1u })).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await clientB.GetAsync($"/api/v1/marketplaces/accounts/{account}/categories")).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }
}
