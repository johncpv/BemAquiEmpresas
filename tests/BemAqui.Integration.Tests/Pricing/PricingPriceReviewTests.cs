using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using BemAqui.BuildingBlocks.Messaging;
using BemAqui.BuildingBlocks.Modules;
using BemAqui.BuildingBlocks.Persistence;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Host.Persistence;
using BemAqui.Identity.Application;
using BemAqui.Identity.Domain;
using BemAqui.Integration.Tests.Tenancy;
using BemAqui.Inventory.Contracts;
using BemAqui.Pricing.Application;
using BemAqui.Pricing.Contracts;
using BemAqui.Pricing.Domain;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Integration.Tests.Pricing;

/// <summary>
/// PRC-05: custo mudou → evento → fila → job → <c>item_prices</c> e "Preços a revisar"; aplicar e manter em lote. O tenant A recebe o perfil
/// Comércio; o tenant B fica como a Konebras (fábrica, sem política) para a regressão. A classe divide o banco: cada teste do tenant A começa sem
/// política nem resultado (<see cref="ResetAsync"/>) e cria os próprios produtos.
/// </summary>
public class PricingPriceReviewTests(TenancyFixture tenancy) : IClassFixture<TenancyFixture>
{
    private const string Host = "a.localhost";
    private const string Reviews = "/api/v1/pricing/price-reviews";
    private bool _retail;

    private async Task<AsyncServiceScope> ScopeAsync(Guid? tenantId = null)
    {
        var info = (await tenancy.Factory.Services.GetRequiredService<ITenantDirectory>().FindAsync(tenantId ?? tenancy.TenantA.Id))!;
        return await tenancy.Factory.Services.GetRequiredService<ITenantScopeFactory>().CreateScopeAsync(info);
    }

    private async Task<T> WithAsync<T>(Func<IServiceProvider, Task<T>> action, Guid? tenantId = null)
    {
        await using var scope = await ScopeAsync(tenantId);
        return await action(scope.ServiceProvider);
    }

    private Task<int> ResetAsync() => WithAsync(async sp =>
    {
        var db = sp.GetRequiredService<TenantDbContext>();
        await db.PriceReviews.ExecuteDeleteAsync();
        await db.PriceRecalcRequests.ExecuteDeleteAsync();
        await db.PriceRecalcSchedules.ExecuteDeleteAsync();
        await db.ItemPrices.ExecuteDeleteAsync();
        await db.CostSheetLines.ExecuteDeleteAsync();
        await db.CostSheets.ExecuteDeleteAsync();
        await db.PricingCategoryRules.IgnoreQueryFilters().ExecuteDeleteAsync();
        await db.PricingPolicies.ExecuteDeleteAsync();
        return 0;
    });

    private async Task RetailAsync()
    {
        if (_retail)
        {
            return;
        }

        await using var scope = tenancy.Factory.Services.CreateAsyncScope();
        var service = scope.ServiceProvider.GetRequiredService<BemAqui.Platform.Application.Modules.TenantModuleService>();
        (await service.ApplyProfileAsync(tenancy.TenantA.Id, BusinessProfileCatalog.Retail, "counter", null)).IsSuccess.Should().BeTrue();
        tenancy.Factory.Services.GetRequiredService<ITenantResolver>().Invalidate();
        _retail = true;
    }

    /// <summary>Proprietário (<c>owner</c>) ou um grupo com as permissões dadas.</summary>
    private async Task<HttpClient> ActorAsync(string grants)
    {
        await RetailAsync();
        var (id, stamp) = await tenancy.SeedUserAsync(tenancy.TenantA, "prc05" + Guid.NewGuid().ToString("N")[..10] + "@teste.com");
        await using (var scope = await ScopeAsync())
        {
            var db = scope.ServiceProvider.GetRequiredService<IIdentityDb>();
            Guid groupId;
            if (grants == "owner")
            {
                groupId = await db.Groups.Where(g => g.SeedKey == Group.OwnerSeedKey).Select(g => g.Id).SingleAsync();
            }
            else
            {
                var group = new Group { Name = "PRC-05 " + Guid.NewGuid().ToString("N")[..6], Description = "Teste" };
                db.Groups.Add(group);
                var pairs = grants.Split(',').Select(g => g.Split('.')).ToList();
                db.GroupModules.AddRange(pairs.Select(p => p[0]).Distinct().Select(m => new GroupModule { GroupId = group.Id, ModuleCode = m, Enabled = true }));
                db.GroupPermissions.AddRange(pairs.Select(p => new GroupGrant { GroupId = group.Id, ModuleCode = p[0], Action = p[1] }));
                groupId = group.Id;
            }

            db.UserGroups.Add(new UserGroup { UserId = id, GroupId = groupId });
            await db.SaveChangesAsync();
        }

        var client = tenancy.Factory.CreateClient();
        client.DefaultRequestHeaders.Host = Host;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", TestTokens.Create(tenancy.TenantA.Id, Host, userId: id, stamp: stamp));
        return client;
    }

    /// <summary>Margem 40%, despesas 10% por dentro, margem mínima 15%: custo 100 → sugerido 200, mínimo 133,33; limite do aviso 5%.</summary>
    private static async Task ConfigureAsync(HttpClient owner)
    {
        var saved = await owner.PutAsJsonAsync("/api/v1/pricing/policy", new
        {
            costBasis = "AverageCost", mode = "Margin", defaultPct = 40m, taxPct = 6m, commissionPct = 3m, expensesPct = 1m, rounding = "Cent", minMarginPct = 15m,
            costAlertPct = 5m, version = (uint?)null,
        });
        saved.StatusCode.Should().Be(HttpStatusCode.OK, await saved.Content.ReadAsStringAsync());
    }

    /// <summary>Produto novo (item de revenda criado junto) com o preço na tabela padrão e o custo médio do item ajustado (sem saldo).</summary>
    private async Task<(Guid Id, Guid ItemId)> ProductAsync(HttpClient owner, decimal price, decimal averageCost)
    {
        var unit = (await owner.GetFromJsonAsync<JsonElement>("/api/v1/catalog/units")).EnumerateArray().First(u => u.GetProperty("code").GetString() == "UN").GetProperty("id").GetGuid();
        var created = await owner.PostAsJsonAsync("/api/v1/catalog/products", new
        {
            saleName = "Produto PRC-05 " + Guid.NewGuid().ToString("N")[..6], categoryId = (Guid?)null, itemId = (Guid?)null,
            newItem = new { code = (string?)null, unitId = unit, ncm = (string?)null },
            plu = (string?)null, isWeighable = false, sellablePos = true, sellableOnline = false, price, barcodes = Array.Empty<object>(),
        });
        var body = await created.Content.ReadAsStringAsync();
        created.StatusCode.Should().Be(HttpStatusCode.Created, body);
        var product = JsonDocument.Parse(body).RootElement;
        var itemId = product.GetProperty("itemId").GetGuid();
        await WithAsync(async sp =>
        {
            var db = sp.GetRequiredService<TenantDbContext>();
            (await db.Items.SingleAsync(i => i.Id == itemId)).ApplyAverageCost(averageCost);
            return await db.SaveChangesAsync();
        });
        return (product.GetProperty("id").GetGuid(), itemId);
    }

    /// <summary>Entrada de estoque pelo motor (o único caminho que muda o custo médio): sem saldo, o custo médio vira o custo da entrada.</summary>
    private Task<int> ReceiveAsync(Guid itemId, decimal unitCost, Guid? tenantId = null) => WithAsync(async sp =>
    {
        var db = sp.GetRequiredService<TenantDbContext>();
        var location = await db.Locations.Select(l => l.Id).FirstAsync();
        await using var transaction = await db.Database.BeginTransactionAsync();
        var posted = await sp.GetRequiredService<IStockMovements>()
            .PostAsync(new StockPosting(StockMovementType.Receipt, itemId, location, null, 10m, unitCost, StockSources.GoodsReceipt, Guid.NewGuid()));
        posted.IsSuccess.Should().BeTrue(posted.Error?.Message);
        await transaction.CommitAsync();
        return 0;
    }, tenantId);

    private async Task DrainOutboxAsync(Guid? tenantId = null)
    {
        var info = (await tenancy.Factory.Services.GetRequiredService<ITenantDirectory>().FindAsync(tenantId ?? tenancy.TenantA.Id))!;
        for (var round = 0; round < 40; round++)
        {
            await using (var scope = await ScopeAsync(tenantId))
            {
                await scope.ServiceProvider.GetRequiredService<OutboxProcessor>().ProcessBatchAsync(info);
            }

            var pending = await WithAsync(sp => sp.GetRequiredService<BemAquiDbContext>().OutboxMessages
                .CountAsync(m => m.ProcessedAt == null && m.DeadLetteredAt == null && m.NextAttemptAt <= DateTimeOffset.UtcNow.AddSeconds(1)), tenantId);
            if (pending == 0)
            {
                return;
            }

            await Task.Delay(200);
        }
    }

    private Task<int> RecalculateAsync(Guid? tenantId = null) => WithAsync(sp => sp.GetRequiredService<PriceRecalcProcessor>().RunAsync(), tenantId);

    private Task<List<PriceReview>> ReviewsOfAsync(Guid itemId) =>
        WithAsync(sp => sp.GetRequiredService<TenantDbContext>().PriceReviews.AsNoTracking().Where(r => r.ItemId == itemId).OrderBy(r => r.OpenedAt).ToListAsync());

    private Task<ItemPrice?> ItemPriceOfAsync(Guid itemId) =>
        WithAsync(sp => sp.GetRequiredService<TenantDbContext>().ItemPrices.AsNoTracking().FirstOrDefaultAsync(p => p.ItemId == itemId));

    private Task<decimal?> ListPriceOfAsync(Guid productId) => WithAsync(sp =>
    {
        var db = sp.GetRequiredService<TenantDbContext>();
        return db.PriceListItems.AsNoTracking().Where(i => i.ProductId == productId && i.MinQuantity == 1m
                && db.PriceLists.Any(l => l.Id == i.PriceListId && l.SeedKey == BemAqui.Catalog.Domain.PriceList.DefaultSeedKey))
            .Select(i => (decimal?)i.Price).FirstOrDefaultAsync();
    });

    private static async Task<JsonElement> ReviewRowAsync(HttpClient client, Guid itemId)
    {
        var page = await client.GetFromJsonAsync<JsonElement>($"{Reviews}?pageSize=200");
        return page.GetProperty("items").EnumerateArray().Single(r => r.GetProperty("itemId").GetGuid() == itemId);
    }

    [Fact]
    public async Task Regressao_factory_sem_politica_o_custo_muda_e_nada_e_gravado_na_precificacao()
    {
        var b = tenancy.TenantB.Id;
        var itemId = await WithAsync(async sp =>
        {
            var db = sp.GetRequiredService<TenantDbContext>();
            var unit = await db.Units.Where(u => u.Code == "UN").Select(u => u.Id).SingleAsync();
            var item = new BemAqui.Inventory.Domain.Item
            {
                Type = ItemType.Finished, Ncm = "84313110", Code = "PRC05-" + Guid.NewGuid().ToString("N")[..6], Name = "Chapa PRC-05", UnitId = unit,
                CreatedAt = DateTimeOffset.UtcNow,
            };
            db.Items.Add(item);
            await db.SaveChangesAsync();
            return item.Id;
        }, b);

        await ReceiveAsync(itemId, 80m, b);
        // CA 2: o motor publica o evento mesmo sem Precificação; a Precificação é que não faz nada (CA 1).
        (await WithAsync(sp => sp.GetRequiredService<BemAquiDbContext>().OutboxMessages.AsNoTracking()
            .Where(m => m.Type.Contains("ItemAverageCostChanged")).Select(m => m.Payload).ToListAsync(), b))
            .Count(payload => payload.Contains(itemId.ToString(), StringComparison.OrdinalIgnoreCase)).Should().Be(1);
        await DrainOutboxAsync(b);
        (await RecalculateAsync(b)).Should().Be(0);

        await WithAsync(async sp =>
        {
            var db = sp.GetRequiredService<TenantDbContext>();
            (await db.PricingPolicies.AnyAsync()).Should().BeFalse();
            (await db.PriceRecalcRequests.AnyAsync()).Should().BeFalse();
            (await db.PriceRecalcSchedules.AnyAsync()).Should().BeFalse();
            (await db.ItemPrices.AnyAsync()).Should().BeFalse();
            (await db.PriceReviews.AnyAsync()).Should().BeFalse();
            var list = await sp.GetRequiredService<PriceReviewService>().ListAsync(null, 1, 50);
            list.IsFailure.Should().BeTrue();
            list.Error!.Code.Should().Be("pricing_not_configured");
            return 0;
        }, b);
    }

    [Fact]
    public async Task Entrada_de_nota_recalcula_pela_fila_abre_a_revisao_e_e_idempotente()
    {
        await ResetAsync();
        var owner = await ActorAsync("owner");
        await ConfigureAsync(owner);
        var (_, itemId) = await ProductAsync(owner, 200m, 100m);
        var (_, parentItem) = await ProductAsync(owner, 500m, 1m);
        // A ficha do "pai" usa 2 unidades do item como material: o recálculo do item sobe para ela (CA 5).
        var sheet = await owner.PutAsJsonAsync($"/api/v1/pricing/items/{parentItem}/cost-sheet", new
        {
            lines = new[] { new { costType = "Material", description = (string?)null, itemId = (Guid?)itemId, workCenterId = (Guid?)null, positionId = (Guid?)null, partyId = (Guid?)null, quantity = 2m, unitCost = (decimal?)null } },
        });
        sheet.StatusCode.Should().Be(HttpStatusCode.OK, await sheet.Content.ReadAsStringAsync());
        (await ItemPriceOfAsync(parentItem))!.SuggestedPrice.Should().Be(400m);

        // Linha de base: o item recalculado no preço do sugerido não abre revisão.
        await WithAsync(async sp => { await sp.GetRequiredService<PriceRecalcTrigger>().RequestAsync([itemId]); return 0; });
        await RecalculateAsync();
        (await ItemPriceOfAsync(itemId))!.SuggestedPrice.Should().Be(200m);
        (await ReviewsOfAsync(itemId)).Should().BeEmpty();

        await ReceiveAsync(itemId, 150m);
        await DrainOutboxAsync();
        await WithAsync(async sp =>
        {
            var db = sp.GetRequiredService<TenantDbContext>();
            (await db.PriceRecalcRequests.AnyAsync(r => r.ItemId == itemId)).Should().BeTrue("o consumidor põe o item na fila");
            (await db.PriceRecalcSchedules.SingleAsync()).ScheduledFor.Should().BeAfter(DateTimeOffset.UtcNow);
            return 0;
        });

        (await RecalculateAsync()).Should().BeGreaterThan(0);
        var price = (await ItemPriceOfAsync(itemId))!;
        price.ReferenceCost.Should().Be(150m);
        price.SuggestedPrice.Should().Be(300m);
        price.MinimumPrice.Should().Be(200m);
        (await ItemPriceOfAsync(parentItem))!.SuggestedPrice.Should().Be(600m);
        var reviews = await ReviewsOfAsync(itemId);
        reviews.Should().ContainSingle();
        reviews[0].Status.Should().Be(PriceReviewStatus.Open);
        reviews[0].Reason.Should().Be(PriceReviewReason.BelowTarget);
        reviews[0].PreviousSuggestedPrice.Should().Be(200m);
        reviews[0].SuggestedPrice.Should().Be(300m);
        reviews[0].ListPrice.Should().Be(200m);
        (await ReviewsOfAsync(parentItem)).Should().ContainSingle(r => r.Reason == PriceReviewReason.BelowTarget && r.PreviousSuggestedPrice == 400m);

        // Idempotente (CA 4): o mesmo item de novo não muda nada nem duplica a revisão.
        await WithAsync(async sp => { await sp.GetRequiredService<PriceRecalcTrigger>().RequestAsync([itemId, itemId]); return 0; });
        (await RecalculateAsync()).Should().Be(0);
        (await ReviewsOfAsync(itemId)).Should().ContainSingle();
        (await WithAsync(sp => sp.GetRequiredService<TenantDbContext>().PriceRecalcRequests.CountAsync())).Should().Be(0);

        // A lista mostra o preço atual, o sugerido e as margens (CA 10).
        var row = await ReviewRowAsync(owner, itemId);
        row.GetProperty("listPrice").GetDecimal().Should().Be(200m);
        row.GetProperty("suggestedPrice").GetDecimal().Should().Be(300m);
        row.GetProperty("marginAtListPrice").GetDecimal().Should().Be(15m);
        row.GetProperty("marginAtSuggestedPrice").GetDecimal().Should().Be(40m);
        row.GetProperty("canApply").GetBoolean().Should().BeTrue();
    }

    [Fact]
    public async Task Aplicar_em_lote_grava_na_tabela_e_conflito_ou_sem_permissao_nao_grava_nada()
    {
        await ResetAsync();
        var owner = await ActorAsync("owner");
        await ConfigureAsync(owner);
        var (productA, itemA) = await ProductAsync(owner, 200m, 100m);
        var (productB, itemB) = await ProductAsync(owner, 210m, 100m);
        await ReceiveAsync(itemA, 150m);
        await ReceiveAsync(itemB, 150m);
        await DrainOutboxAsync();
        await RecalculateAsync();
        var rowA = await ReviewRowAsync(owner, itemA);
        var rowB = await ReviewRowAsync(owner, itemB);
        object Item(JsonElement row, decimal? list = null) => new
        {
            reviewId = row.GetProperty("id").GetGuid(), expectedSuggestedPrice = row.GetProperty("suggestedPrice").GetDecimal(),
            expectedListPrice = list ?? row.GetProperty("listPrice").GetDecimal(),
        };

        // Sem catalog.edit_price: 403 e nada muda (CA 11).
        var viewer = await ActorAsync("pricing.view");
        (await viewer.PostAsJsonAsync($"{Reviews}/apply", new { items = new[] { Item(rowA) } })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await viewer.PostAsJsonAsync($"{Reviews}/keep", new { reviewIds = new[] { rowA.GetProperty("id").GetGuid() } })).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // Lote acima de 500: 422.
        var tooMany = Enumerable.Range(0, PriceReviewRules.MaxBatch + 1).Select(_ => Guid.NewGuid()).ToArray();
        (await owner.PostAsJsonAsync($"{Reviews}/keep", new { reviewIds = tooMany })).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);

        // O preço da tabela que a pessoa viu mudou: 409 e nada é gravado, nem o outro item do lote (CA 12).
        var stale = await owner.PostAsJsonAsync($"{Reviews}/apply", new { items = new[] { Item(rowA), Item(rowB, list: 199m) } });
        stale.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await stale.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString().Should().Be(PriceReviewService.ChangedCode);
        (await ListPriceOfAsync(productA)).Should().Be(200m);
        (await ReviewsOfAsync(itemA)).Single().Status.Should().Be(PriceReviewStatus.Open);

        var applied = await owner.PostAsJsonAsync($"{Reviews}/apply", new { items = new[] { Item(rowA), Item(rowB) } });
        applied.StatusCode.Should().Be(HttpStatusCode.OK, await applied.Content.ReadAsStringAsync());
        (await ListPriceOfAsync(productA)).Should().Be(300m);
        (await ListPriceOfAsync(productB)).Should().Be(300m);
        var decided = (await ReviewsOfAsync(itemA)).Single();
        decided.Status.Should().Be(PriceReviewStatus.Applied);
        decided.AppliedPrice.Should().Be(300m);
        decided.DecidedBy.Should().NotBeNull();

        // Já decidida: aplicar de novo dá 409.
        (await owner.PostAsJsonAsync($"{Reviews}/apply", new { items = new[] { Item(rowA) } })).StatusCode.Should().Be(HttpStatusCode.Conflict);

        // Depois de aplicar, o mesmo custo não reabre (CA 8).
        await WithAsync(async sp => { await sp.GetRequiredService<PriceRecalcTrigger>().RequestAsync([itemA]); return 0; });
        await RecalculateAsync();
        (await ReviewsOfAsync(itemA)).Should().ContainSingle();
    }

    [Fact]
    public async Task Manter_preco_fecha_a_revisao_sem_mexer_na_tabela()
    {
        await ResetAsync();
        var owner = await ActorAsync("owner");
        await ConfigureAsync(owner);
        var (product, itemId) = await ProductAsync(owner, 200m, 100m);
        await ReceiveAsync(itemId, 150m);
        await DrainOutboxAsync();
        await RecalculateAsync();
        var row = await ReviewRowAsync(owner, itemId);

        var kept = await owner.PostAsJsonAsync($"{Reviews}/keep", new { reviewIds = new[] { row.GetProperty("id").GetGuid() } });
        kept.StatusCode.Should().Be(HttpStatusCode.OK, await kept.Content.ReadAsStringAsync());
        (await ReviewsOfAsync(itemId)).Single().Status.Should().Be(PriceReviewStatus.Kept);
        (await ListPriceOfAsync(product)).Should().Be(200m);
        var page = await owner.GetFromJsonAsync<JsonElement>(Reviews);
        page.GetProperty("items").EnumerateArray().Any(r => r.GetProperty("itemId").GetGuid() == itemId).Should().BeFalse();
    }

    private Task<int> RequestAsync(params Guid[] itemIds) =>
        WithAsync(async sp => { await sp.GetRequiredService<PriceRecalcTrigger>().RequestAsync(itemIds); return 0; });

    private Task<int> SetAverageCostAsync(Guid itemId, decimal cost) => WithAsync(async sp =>
    {
        var db = sp.GetRequiredService<TenantDbContext>();
        (await db.Items.SingleAsync(i => i.Id == itemId)).ApplyAverageCost(cost);
        return await db.SaveChangesAsync();
    });

    /// <summary>Processador com um gancho depois de cada cálculo de item (o lote ainda não fez commit).</summary>
    private async Task<int> RecalculateWithHookAsync(Func<Guid, Task> afterItem)
    {
        await using var scope = await ScopeAsync();
        var sp = scope.ServiceProvider;
        var hooked = new HookedPricing(sp.GetRequiredService<IItemPricing>(), afterItem);
        return await ActivatorUtilities.CreateInstance<PriceRecalcProcessor>(sp, hooked).RunAsync();
    }

    [Fact]
    public async Task A1_gatilho_durante_o_lote_entra_como_linha_nova_e_o_item_e_recalculado_de_novo()
    {
        await ResetAsync();
        var owner = await ActorAsync("owner");
        await ConfigureAsync(owner);
        var (_, itemId) = await ProductAsync(owner, 200m, 100m);
        await RequestAsync(itemId);

        Task? concurrent = null;
        await RecalculateWithHookAsync(async id =>
        {
            if (concurrent is not null || id != itemId)
            {
                return;
            }

            // O custo muda e o gatilho chega por outra conexão, enquanto o lote (que já calculou com 100) ainda não fez commit.
            await SetAverageCostAsync(itemId, 150m);
            concurrent = RequestAsync(itemId);
            await Task.WhenAny(concurrent, Task.Delay(1000));
        });
        concurrent.Should().NotBeNull();
        await concurrent!;

        await RecalculateAsync();
        (await ItemPriceOfAsync(itemId))!.ReferenceCost.Should().Be(150m, "o gatilho que chegou durante o lote não pode se perder");
        (await WithAsync(sp => sp.GetRequiredService<TenantDbContext>().PriceRecalcRequests.CountAsync())).Should().Be(0);
    }

    [Fact]
    public async Task M1_revisao_por_sugerido_mudou_continua_aberta_em_recalculos_sem_mudanca()
    {
        await ResetAsync();
        var owner = await ActorAsync("owner");
        await ConfigureAsync(owner);
        // Preço 400 acima do sugerido: o custo 100 → 150 muda o sugerido de 200 para 300 (motivo "sugerido mudou").
        var (_, itemId) = await ProductAsync(owner, 400m, 100m);
        await RequestAsync(itemId);
        await RecalculateAsync();
        await ReceiveAsync(itemId, 150m);
        await DrainOutboxAsync();
        await RecalculateAsync();
        (await ReviewsOfAsync(itemId)).Should().ContainSingle(r => r.Reason == PriceReviewReason.SuggestedChanged && r.Status == PriceReviewStatus.Open);

        for (var round = 0; round < 2; round++)
        {
            await RequestAsync(itemId);
            await RecalculateAsync();
        }

        var review = (await ReviewsOfAsync(itemId)).Single();
        review.Status.Should().Be(PriceReviewStatus.Open);
        review.Reason.Should().Be(PriceReviewReason.SuggestedChanged);
        review.PreviousSuggestedPrice.Should().Be(200m);
    }

    [Fact]
    public async Task B1_conflito_de_versao_no_lote_refaz_o_lote_uma_vez()
    {
        await ResetAsync();
        var owner = await ActorAsync("owner");
        await ConfigureAsync(owner);
        var (_, itemId) = await ProductAsync(owner, 200m, 100m);
        await ReceiveAsync(itemId, 150m);
        await DrainOutboxAsync();
        await RecalculateAsync();
        var before = (await ReviewsOfAsync(itemId)).Single();

        await SetAverageCostAsync(itemId, 160m);
        await RequestAsync(itemId);
        var touched = false;
        var run = () => RecalculateWithHookAsync(async id =>
        {
            if (touched || id != itemId)
            {
                return;
            }

            touched = true;
            // Outra gravação muda a revisão (xmin) depois que o lote a leu.
            await WithAsync(sp => sp.GetRequiredService<TenantDbContext>().PriceReviews.Where(r => r.Id == before.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(r => r.UpdatedAt, DateTimeOffset.UtcNow)));
        });
        await run.Should().NotThrowAsync();

        touched.Should().BeTrue();
        (await ReviewsOfAsync(itemId)).Single().SuggestedPrice.Should().Be(320m);
        (await WithAsync(sp => sp.GetRequiredService<TenantDbContext>().PriceRecalcRequests.CountAsync())).Should().Be(0);
    }

    [Fact]
    public async Task M2_varredura_agenda_a_fila_parada_e_nao_faz_nada_com_a_fila_vazia()
    {
        await ResetAsync();
        var owner = await ActorAsync("owner");
        await ConfigureAsync(owner);
        var now = DateTimeOffset.UtcNow;
        await WithAsync(async sp =>
        {
            var db = sp.GetRequiredService<TenantDbContext>();
            db.PriceRecalcRequests.Add(new PriceRecalcRequest { ItemId = Guid.NewGuid(), RequestedAt = now.AddHours(-1) });
            db.PriceRecalcSchedules.Add(new PriceRecalcSchedule { ScheduledFor = now.AddHours(-1) });
            return await db.SaveChangesAsync();
        });

        (await WithAsync(sp => sp.GetRequiredService<PriceRecalcTrigger>().SweepAsync())).Should().BeTrue();
        (await WithAsync(sp => sp.GetRequiredService<TenantDbContext>().PriceRecalcSchedules.AsNoTracking().SingleAsync())).ScheduledFor
            .Should().BeAfter(now.AddMinutes(-1), "o job perdido é agendado de novo");

        await WithAsync(sp => sp.GetRequiredService<TenantDbContext>().PriceRecalcRequests.ExecuteDeleteAsync());
        (await WithAsync(sp => sp.GetRequiredService<PriceRecalcTrigger>().SweepAsync())).Should().BeFalse();
    }

    [Fact]
    public async Task M4_custo_medio_coalescido_um_evento_por_item_por_transacao()
    {
        var owner = await ActorAsync("owner");
        var (_, itemId) = await ProductAsync(owner, 200m, 100m);
        await WithAsync(async sp =>
        {
            var db = sp.GetRequiredService<TenantDbContext>();
            var location = await db.Locations.Select(l => l.Id).FirstAsync();
            var movements = sp.GetRequiredService<IStockMovements>();
            await using var transaction = await db.Database.BeginTransactionAsync();
            foreach (var cost in new[] { 120m, 180m, 90m })
            {
                (await movements.PostAsync(new StockPosting(StockMovementType.Receipt, itemId, location, null, 5m, cost, StockSources.GoodsReceipt, Guid.NewGuid())))
                    .IsSuccess.Should().BeTrue();
            }

            await transaction.CommitAsync();
            return 0;
        });

        (await WithAsync(sp => sp.GetRequiredService<BemAquiDbContext>().OutboxMessages.AsNoTracking()
                .Where(m => m.Type.Contains("ItemAverageCostChanged")).Select(m => m.Payload).ToListAsync()))
            .Count(payload => payload.Contains(itemId.ToString(), StringComparison.OrdinalIgnoreCase)).Should().Be(1);
    }

    [Fact]
    public async Task M5_contrato_do_catalogo_recusa_gravar_preco_sem_catalog_edit_price()
    {
        var result = await WithAsync(async sp =>
        {
            var db = sp.GetRequiredService<TenantDbContext>();
            await using var transaction = await db.Database.BeginTransactionAsync();
            var contract = ActivatorUtilities.CreateInstance<BemAqui.Catalog.Application.ItemListPricesContract>(
                sp, new FixedUser(Guid.NewGuid()), new BemAqui.BuildingBlocks.Authorization.DenyAllPermissionChecker());
            return await contract.ApplyToDefaultAsync([new BemAqui.Catalog.Contracts.ListPriceUpdate(Guid.NewGuid(), null, 10m)]);
        });

        result.IsFailure.Should().BeTrue();
        result.Error!.Code.Should().Be(BemAqui.SharedKernel.Error.Codes.Forbidden);
    }

    [Fact]
    public async Task M6_B5_B2_lista_sem_ver_custo_esconde_custo_e_margem_e_lote_invalido_da_422()
    {
        await ResetAsync();
        var owner = await ActorAsync("owner");
        await ConfigureAsync(owner);
        var (_, itemId) = await ProductAsync(owner, 200m, 100m);
        await ReceiveAsync(itemId, 150m);
        await DrainOutboxAsync();
        await RecalculateAsync();

        // M6 e B5: só pricing.view → sem custo, sem margem e sem "Aplicar".
        var viewer = await ReviewRowAsync(await ActorAsync("pricing.view"), itemId);
        viewer.GetProperty("referenceCost").ValueKind.Should().Be(JsonValueKind.Null);
        viewer.GetProperty("marginAtListPrice").ValueKind.Should().Be(JsonValueKind.Null);
        viewer.GetProperty("marginAtSuggestedPrice").ValueKind.Should().Be(JsonValueKind.Null);
        viewer.GetProperty("canApply").GetBoolean().Should().BeFalse();
        viewer.GetProperty("suggestedPrice").GetDecimal().Should().Be(300m);

        var costViewer = await ReviewRowAsync(await ActorAsync("pricing.view,catalog.view_cost"), itemId);
        costViewer.GetProperty("referenceCost").GetDecimal().Should().Be(150m);
        costViewer.GetProperty("marginAtListPrice").GetDecimal().Should().Be(15m);
        costViewer.GetProperty("canApply").GetBoolean().Should().BeFalse("sem catalog.edit_price");
        (await ReviewRowAsync(owner, itemId)).GetProperty("canApply").GetBoolean().Should().BeTrue();

        // B2: elemento nulo ou valor negativo no lote → 422.
        var reviewId = (await ReviewsOfAsync(itemId)).Single().Id;
        (await owner.PostAsJsonAsync($"{Reviews}/apply", new { items = new object?[] { null } })).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await owner.PostAsJsonAsync($"{Reviews}/apply", new { items = new[] { new { reviewId, expectedSuggestedPrice = -1m, expectedListPrice = (decimal?)200m } } }))
            .StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await owner.PostAsJsonAsync($"{Reviews}/apply", new { items = new[] { new { reviewId, expectedSuggestedPrice = 300m, expectedListPrice = (decimal?)-5m } } }))
            .StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await ReviewsOfAsync(itemId)).Single().Status.Should().Be(PriceReviewStatus.Open);
    }

    [Fact]
    public async Task B6_M4_consumidor_sai_cedo_sem_o_modulo_liberado_e_custo_hora_sem_politica_nao_enfileira()
    {
        await ResetAsync();
        var owner = await ActorAsync("owner");
        await ConfigureAsync(owner);
        var itemId = Guid.NewGuid();
        await WithAsync(async sp =>
        {
            var holder = new TenantContextHolder();
            holder.Set(sp.GetRequiredService<TenantContextHolder>().Resolved! with { ReleasedModules = new HashSet<string>(StringComparer.Ordinal) });
            var consumers = ActivatorUtilities.CreateInstance<PriceRecalcConsumers>(sp, holder);
            await consumers.HandleAsync(new ItemAverageCostChanged(itemId), CancellationToken.None);
            await consumers.HandleAsync(new BemAqui.HR.Contracts.HourlyCostChanged(Guid.NewGuid()), CancellationToken.None);
            return 0;
        });
        (await WithAsync(sp => sp.GetRequiredService<TenantDbContext>().PriceRecalcRequests.AnyAsync())).Should().BeFalse("módulo não liberado: nada na fila");

        // Com o módulo liberado e a política, o mesmo evento enfileira; sem política, o custo-hora sai antes de consultar.
        await WithAsync(async sp => { await sp.GetRequiredService<PriceRecalcConsumers>().HandleAsync(new ItemAverageCostChanged(itemId), CancellationToken.None); return 0; });
        (await WithAsync(sp => sp.GetRequiredService<TenantDbContext>().PriceRecalcRequests.AnyAsync(r => r.ItemId == itemId))).Should().BeTrue();
        await ResetAsync();
        await WithAsync(async sp => { await sp.GetRequiredService<PriceRecalcConsumers>().HandleAsync(new BemAqui.HR.Contracts.HourlyCostChanged(Guid.NewGuid()), CancellationToken.None); return 0; });
        (await WithAsync(sp => sp.GetRequiredService<TenantDbContext>().PriceRecalcRequests.AnyAsync())).Should().BeFalse();
    }

    private sealed class FixedUser(Guid id) : BemAqui.BuildingBlocks.Identity.ICurrentUser
    {
        public Guid? UserId => id;

        public string? IpAddress => null;
    }

    /// <summary><see cref="IItemPricing"/> real, com um gancho depois de cada <see cref="IItemPricing.ResultForItemAsync"/>.</summary>
    private sealed class HookedPricing(IItemPricing inner, Func<Guid, Task> afterItem) : IItemPricing
    {
        public Task<BemAqui.Pricing.Contracts.ItemPricingSnapshot?> ForItemAsync(Guid itemId, CancellationToken cancellationToken = default) =>
            inner.ForItemAsync(itemId, cancellationToken);

        public async Task<BemAqui.Pricing.Contracts.ItemPriceResult?> ResultForItemAsync(Guid itemId, CancellationToken cancellationToken = default)
        {
            var result = await inner.ResultForItemAsync(itemId, cancellationToken);
            await afterItem(itemId);
            return result;
        }

        public Task<IReadOnlyList<BemAqui.Pricing.Contracts.LiveUnitCost>> LiveUnitCostsAsync(IReadOnlyCollection<Guid> itemIds, CancellationToken cancellationToken = default) =>
            inner.LiveUnitCostsAsync(itemIds, cancellationToken);
    }
}

