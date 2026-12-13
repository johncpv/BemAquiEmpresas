using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BemAqui.BuildingBlocks.Persistence;
using BemAqui.Catalog.Contracts;
using BemAqui.Catalog.Domain;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Integration.Tests.Catalog;

/// <summary>
/// CAT-10a: marca (tabela por empresa, P6-09), embalagem para envio e prazo (opcionais, P6-10) e descrição de venda em texto simples (P6-11).
/// Nomes únicos por teste: os testes compartilham o tenant A.
/// </summary>
public partial class CatalogTests
{
    private const string Brands = "/api/v1/catalog/brands";

    private static object SaleData(Guid? brandId = null, bool brandNone = false, int? weight = null, decimal? height = null, decimal? width = null, decimal? length = null,
        int? days = null, string? description = null) => new
        {
            brandId, brandNone, packageWeightG = weight, packageHeightCm = height, packageWidthCm = width, packageLengthCm = length, manufacturingDays = days,
            saleDescription = description,
        };

    private static object Update(JsonElement product, object? saleData, uint? version = null) => new
    {
        saleName = product.GetProperty("saleName").GetString(), categoryId = product.GetProperty("categoryId").GetGuid(), plu = (string?)null, isWeighable = false,
        sellablePos = true, sellableOnline = false, price = (decimal?)null, version = version ?? product.GetProperty("version").GetUInt32(), saleData,
    };

    private static async Task<JsonElement> OkAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.OK, body);
        return JsonDocument.Parse(body).RootElement.Clone();
    }

    /// <summary>CA 2 e 3: criar, achar sem acento, repetida com outra grafia (409 com a existente), renomear auditado e com aviso aos canais.</summary>
    [Fact]
    public async Task Marca_unica_por_grafia_busca_sem_acento_e_renomear_avisa_os_produtos()
    {
        var (_, owner) = await ActorAsync("owner");
        var tag = Guid.NewGuid().ToString("N")[..6];
        var brand = await CreatedAsync(await owner.PostAsJsonAsync(Brands, new { name = $"  Ferráx   {tag} " }));
        var brandId = brand.GetProperty("id").GetGuid();
        brand.GetProperty("name").GetString().Should().Be($"Ferráx {tag}");

        var duplicate = await owner.PostAsJsonAsync(Brands, new { name = $"FERRAX {tag.ToUpperInvariant()}" });
        duplicate.StatusCode.Should().Be(HttpStatusCode.Conflict);
        var problem = await JsonAsync(duplicate);
        Code(problem).Should().Be("brand_exists");
        problem.GetProperty("brandId").GetGuid().Should().Be(brandId, "a tela oferece \"Usar esta\"");

        var found = await owner.GetFromJsonAsync<JsonElement>($"{Brands}?q=ferrax {tag}");
        found.EnumerateArray().Select(b => b.GetProperty("id").GetGuid()).Should().Contain(brandId);
        (await owner.PostAsJsonAsync(Brands, new { name = "   " })).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);

        var unit = await UnitAsync(owner);
        var product = await CreatedAsync(await owner.PostAsJsonAsync(Products, NewProduct(Unique("Martelo"), unit)));
        var productId = product.GetProperty("id").GetGuid();
        var saved = await OkAsync(await owner.PutAsJsonAsync($"{Products}/{productId}", Update(product, SaleData(brandId))));
        saved.GetProperty("saleData").GetProperty("brandName").GetString().Should().Be($"Ferráx {tag}");

        var renamed = await OkAsync(await owner.PutAsJsonAsync($"{Brands}/{brandId}", new { name = $"Ferrax Pro {tag}" }));
        renamed.GetProperty("productCount").GetInt32().Should().Be(1);
        (await owner.GetFromJsonAsync<JsonElement>($"{Products}/{productId}")).GetProperty("saleData").GetProperty("brandName").GetString().Should().Be($"Ferrax Pro {tag}");
        await using (var scope = await ScopeAsync())
        {
            var db = scope.ServiceProvider.GetRequiredService<BemAquiDbContext>();
            var changed = (await db.OutboxMessages.AsNoTracking().Where(m => m.Type.EndsWith(nameof(ProductChanged))).Select(m => m.Payload).ToListAsync())
                .Count(p => p.Contains(productId.ToString(), StringComparison.Ordinal));
            changed.Should().BeGreaterThanOrEqualTo(3, "criar, gravar a marca e renomear a marca publicam ProductChanged");
            (await db.AuditEntries.AsNoTracking().CountAsync(a => a.Entity == nameof(Brand) && a.EntityId == brandId.ToString())).Should().BeGreaterThanOrEqualTo(2, "criar e renomear são auditados");
        }
    }

    /// <summary>CA 3: marca com produto não sai, só desativa; desativada some da escolha nova, continua no produto e não entra em produto novo.</summary>
    [Fact]
    public async Task Marca_com_produto_so_desativa_e_continua_no_produto()
    {
        var (_, owner) = await ActorAsync("owner");
        var name = Unique("Tramontina");
        var brandId = (await CreatedAsync(await owner.PostAsJsonAsync(Brands, new { name }))).GetProperty("id").GetGuid();
        var unit = await UnitAsync(owner);
        var product = await CreatedAsync(await owner.PostAsJsonAsync(Products, NewProduct(Unique("Panela"), unit)));
        var productId = product.GetProperty("id").GetGuid();
        product = await OkAsync(await owner.PutAsJsonAsync($"{Products}/{productId}", Update(product, SaleData(brandId))));

        var delete = await owner.DeleteAsync($"{Brands}/{brandId}");
        delete.StatusCode.Should().Be(HttpStatusCode.Conflict);
        Code(await JsonAsync(delete)).Should().Be("brand_in_use");
        (await OkAsync(await owner.PostAsync($"{Brands}/{brandId}/inactivate", null))).GetProperty("isActive").GetBoolean().Should().BeFalse();

        (await owner.GetFromJsonAsync<JsonElement>($"{Brands}?q={Uri.EscapeDataString(name)}")).EnumerateArray().Should().BeEmpty("desativada não aparece para escolha nova");
        (await owner.GetFromJsonAsync<JsonElement>($"{Brands}?includeInactive=true&q={Uri.EscapeDataString(name)}")).EnumerateArray().Should().ContainSingle();
        var kept = await OkAsync(await owner.PutAsJsonAsync($"{Products}/{productId}", Update(product, SaleData(brandId, description: "Panela de aço"))));
        kept.GetProperty("saleData").GetProperty("brandId").GetGuid().Should().Be(brandId, "continua no produto que já a usa");

        var other = await CreatedAsync(await owner.PostAsJsonAsync(Products, NewProduct(Unique("Frigideira"), unit)));
        var refused = await owner.PutAsJsonAsync($"{Products}/{other.GetProperty("id").GetGuid()}", Update(other, SaleData(brandId)));
        refused.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
    }

    /// <summary>
    /// CA 5, 6, 8, 10, 11 e 12: embalagem as quatro ou nenhuma (422 no campo), prazo, descrição limpa, avisos de contato e de realismo sem bloquear,
    /// concorrência pela versão e a variação herdando marca, descrição e embalagem do pai; o contrato com os canais já resolve a herança.
    /// </summary>
    [Fact]
    public async Task Embalagem_prazo_e_descricao_com_heranca_da_variacao_e_avisos()
    {
        var (_, owner) = await ActorAsync("owner");
        var unit = await UnitAsync(owner);
        var product = await CreatedAsync(await owner.PostAsJsonAsync(Products, NewProduct(Unique("Camiseta"), unit)));
        var id = product.GetProperty("id").GetGuid();

        var incomplete = await owner.PutAsJsonAsync($"{Products}/{id}", Update(product, SaleData(weight: 1250, height: 15m)));
        incomplete.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await JsonAsync(incomplete)).GetProperty("errors").GetProperty("packageWidthCm")[0].GetString().Should().Be(PackageRules.AllOrNoneMessage);
        (await owner.PutAsJsonAsync($"{Products}/{id}", Update(product, SaleData(days: 400)))).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);

        var saved = await OkAsync(await owner.PutAsJsonAsync($"{Products}/{id}", Update(product,
            SaleData(brandNone: true, weight: 25_000, height: 10m, width: 10m, length: 10m, days: 2, description: "  <b>Algodão</b>\r\nLigue (11) 98765-4321\u0007  "))));
        var sale = saved.GetProperty("saleData");
        sale.GetProperty("brandNone").GetBoolean().Should().BeTrue();
        sale.GetProperty("saleDescription").GetString().Should().Be("<b>Algodão</b>\nLigue (11) 98765-4321", "texto como digitado, sem controle e sem pontas");
        sale.GetProperty("effectiveManufacturingDays").GetInt32().Should().Be(2);
        saved.GetProperty("warnings").EnumerateArray().Select(w => w.GetProperty("code").GetString()).Should().BeEquivalentTo(["contact_phone", "package_unrealistic"], "aviso, não bloqueio");

        var stale = await owner.PutAsJsonAsync($"{Products}/{id}", Update(product, SaleData()));
        stale.StatusCode.Should().Be(HttpStatusCode.Conflict, "a versão do produto mudou");

        var graded = await OkAsync(await owner.PostAsJsonAsync($"{Products}/{id}/variants", new { attributes = new[] { new { name = "Tamanho", values = new[] { "P", "GG" } } }, price = (decimal?)null }));
        var variants = graded.GetProperty("variants").EnumerateArray().ToList();
        var small = variants.Single(v => v.GetProperty("attributes").GetProperty("Tamanho").GetString() == "P").GetProperty("id").GetGuid();
        var large = variants.Single(v => v.GetProperty("attributes").GetProperty("Tamanho").GetString() == "GG").GetProperty("id").GetGuid();
        var variant = await owner.GetFromJsonAsync<JsonElement>($"{Products}/{large}");
        variant.GetProperty("saleData").GetProperty("brandNone").GetBoolean().Should().BeTrue("a marca é a do pai");
        variant.GetProperty("saleData").GetProperty("package").ValueKind.Should().Be(JsonValueKind.Null);
        variant.GetProperty("saleData").GetProperty("effectivePackage").GetProperty("weightG").GetInt32().Should().Be(25_000, "vazia, vale a do pai");

        var own = await OkAsync(await owner.PutAsJsonAsync($"{Products}/{large}", Update(variant, SaleData(weight: 900, height: 5m, width: 30m, length: 40m, description: "ignorada"))));
        own.GetProperty("saleData").GetProperty("effectivePackage").GetProperty("weightG").GetInt32().Should().Be(900, "preenchida, vale a dela");
        own.GetProperty("saleData").GetProperty("saleDescription").GetString().Should().StartWith("<b>Algodão</b>", "a descrição da variação é a do pai");

        await using var scope = await ScopeAsync();
        var sellable = (await scope.ServiceProvider.GetRequiredService<ISellableProducts>().FindManyAsync([small, large])).ToDictionary(p => p.ProductId);
        sellable[small].Package.Should().Be(new SellablePackage(25_000, 10m, 10m, 10m));
        sellable[large].Package.Should().Be(new SellablePackage(900, 5m, 30m, 40m));
        sellable[large].BrandNone.Should().BeTrue();
        sellable[large].ManufacturingDays.Should().Be(2);
        sellable[large].SaleDescription.Should().StartWith("<b>Algodão</b>");
    }

    /// <summary>CA 13: marca de outra empresa é 404 igual à inexistente, na rota da marca e no produto.</summary>
    [Fact]
    public async Task Marca_de_outra_empresa_e_404_igual_a_inexistente()
    {
        var (_, owner) = await ActorAsync("owner");
        var foreign = new Brand { Name = Unique("Marca de fora"), CreatedAt = DateTimeOffset.UtcNow };
        await using (var scope = await ScopeAsync(tenancy.TenantB))
        {
            var db = scope.ServiceProvider.GetRequiredService<BemAqui.Host.Persistence.TenantDbContext>();
            db.ProductBrands.Add(foreign);
            await db.SaveChangesAsync();
        }

        var get = await owner.GetAsync($"{Brands}/{foreign.Id}");
        get.StatusCode.Should().Be(HttpStatusCode.NotFound);
        Code(await JsonAsync(get)).Should().Be("brand_not_found");
        (await owner.PutAsJsonAsync($"{Brands}/{foreign.Id}", new { name = "Outra" })).StatusCode.Should().Be(HttpStatusCode.NotFound);

        var unit = await UnitAsync(owner);
        var product = await CreatedAsync(await owner.PostAsJsonAsync(Products, NewProduct(Unique("Alicate"), unit)));
        var used = await owner.PutAsJsonAsync($"{Products}/{product.GetProperty("id").GetGuid()}", Update(product, SaleData(foreign.Id)));
        used.StatusCode.Should().Be(HttpStatusCode.NotFound);
        Code(await JsonAsync(used)).Should().Be("brand_not_found");
    }
}
