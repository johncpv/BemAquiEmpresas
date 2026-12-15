using BemAqui.Catalog.Application;
using BemAqui.Catalog.Domain;
using FluentAssertions;

namespace BemAqui.Architecture.Tests;

/// <summary>
/// CAT-10a: nome da marca (normalização, tamanho, controle), embalagem (as quatro ou nenhuma, faixas, realismo), prazo, herança da variação,
/// limpeza da descrição, detector de contato e as colunas novas da importação.
/// </summary>
public class CatalogSaleDataRulesTests
{
    [Fact]
    public void Marca_e_unica_sem_diferenca_de_maiuscula_acento_e_espaco()
    {
        BrandRules.Normalize("  Ferráx   Ferramentas ").Should().Be(BrandRules.Normalize("FERRAX ferramentas"));
        BrandRules.Clean("  Ferrax   Ferramentas ").Should().Be("Ferrax Ferramentas");
        new Brand { Name = "Tramontína" }.NormalizedName.Should().Be("tramontina");
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("Marca\u0007")]
    public void Marca_vazia_ou_com_controle_nao_vale(string name) => BrandRules.Validate(name).Should().NotBeNull();

    [Fact]
    public void Marca_vai_de_1_a_60_caracteres()
    {
        BrandRules.Validate("x").Should().BeNull();
        BrandRules.Validate(new string('x', 60)).Should().BeNull();
        BrandRules.Validate(new string('x', 61)).Should().NotBeNull();
    }

    [Fact]
    public void Embalagem_vazia_vale_e_incompleta_aponta_o_campo_que_falta()
    {
        PackageRules.Validate(null, null, null, null).Should().BeNull();
        PackageRules.Validate(1250, 15m, 20m, 30m).Should().BeNull();
        PackageRules.Validate(1250, null, 20m, 30m).Should().Be(("packageHeightCm", PackageRules.AllOrNoneMessage));
        PackageRules.Validate(null, 15m, 20m, 30m).Should().Be(("packageWeightG", PackageRules.AllOrNoneMessage));
        PackageRules.Validate(1250, 15m, 20m, null)!.Value.Field.Should().Be("packageLengthCm");
    }

    [Theory]
    [InlineData(0, 10, "packageWeightG")]
    [InlineData(1_000_001, 10, "packageWeightG")]
    [InlineData(500, 0.05, "packageHeightCm")]
    [InlineData(500, 1000.1, "packageHeightCm")]
    [InlineData(500, 10.25, "packageHeightCm")]
    public void Embalagem_fora_da_faixa_nao_vale(int weight, double height, string field) =>
        PackageRules.Validate(weight, (decimal)height, 10m, 10m)!.Value.Field.Should().Be(field);

    [Fact]
    public void Embalagem_irreal_so_avisa()
    {
        PackageRules.IsUnrealistic(31_000, 0.5m, 50m, 50m).Should().BeTrue("um lado menor que 1 cm com mais de 30 kg");
        PackageRules.IsUnrealistic(25_000, 10m, 10m, 10m).Should().BeTrue("25 g/cm³ passa de 20");
        PackageRules.IsUnrealistic(1250, 15m, 20m, 30m).Should().BeFalse();
        PackageRules.IsUnrealistic(null, 15m, 20m, 30m).Should().BeFalse();
    }

    [Fact]
    public void Prazo_de_0_a_365_dias_e_vazio_e_nao_informado()
    {
        PackageRules.IsValidDays(null).Should().BeTrue();
        PackageRules.IsValidDays(0).Should().BeTrue();
        PackageRules.IsValidDays(365).Should().BeTrue();
        PackageRules.IsValidDays(366).Should().BeFalse();
        PackageRules.IsValidDays(-1).Should().BeFalse();
    }

    [Fact]
    public void Variacao_herda_marca_e_descricao_do_pai_e_a_embalagem_quando_nao_tem_a_sua()
    {
        var parent = new Product { BrandId = Guid.NewGuid(), SaleDescription = "Panela", PackageWeightG = 900, PackageHeightCm = 10m, PackageWidthCm = 20m, PackageLengthCm = 30m, ManufacturingDays = 2 };
        var variant = new Product { VariantOfProductId = parent.Id };
        SaleDataInheritance.Root(variant, parent).Should().BeSameAs(parent);
        SaleDataInheritance.Package(variant, parent).Should().Be(new PackageDimensions(900, 10m, 20m, 30m));
        SaleDataInheritance.ManufacturingDays(variant, parent).Should().Be(2);

        variant.PackageWeightG = 1500;
        variant.PackageHeightCm = 12m;
        variant.PackageWidthCm = 22m;
        variant.PackageLengthCm = 32m;
        SaleDataInheritance.Package(variant, parent).Should().Be(new PackageDimensions(1500, 12m, 22m, 32m), "a variação preenchida vale a dela");
        SaleDataInheritance.Root(parent, null).Should().BeSameAs(parent);
    }

    [Fact]
    public void Descricao_tira_controle_mantem_quebra_de_linha_e_corta_as_pontas()
    {
        SaleDescriptionRules.Clean("  Linha 1\r\nLinha\u0007 2\t \n ").Should().Be("Linha 1\nLinha 2");
        SaleDescriptionRules.Clean("<b>forte</b>").Should().Be("<b>forte</b>", "guardada como digitada; nunca interpretada");
        SaleDescriptionRules.Clean("   ").Should().BeNull();
    }

    [Theory]
    [InlineData("Ligue (11) 98765-4321", ContactKind.Phone)]
    [InlineData("WhatsApp +55 11 987654321", ContactKind.Phone)]
    [InlineData("vendas@loja.com.br", ContactKind.Email)]
    [InlineData("Veja em https://loja.exemplo/x", ContactKind.Link)]
    [InlineData("www.loja.com.br", ContactKind.Link)]
    public void Detector_acha_contato(string text, ContactKind kind) => ContactDetector.Detect(text).Should().Equal(kind);

    [Theory]
    [InlineData("Caixa 30 x 20 x 15 cm, 1250 g")]
    [InlineData("Panela de pressão 4,5 L")]
    [InlineData("")]
    public void Detector_nao_acha_contato_em_medida(string text) => ContactDetector.Detect(text).Should().BeEmpty();

    [Fact]
    public void Avisos_de_contato_e_embalagem_nao_bloqueiam()
    {
        var warnings = ProductService.Warnings("Panela 11 98765-4321", "Fale com vendas@loja.com.br", new PackageDimensions(25_000, 10m, 10m, 10m));
        warnings.Select(w => w.Code).Should().Equal("contact_phone", "contact_email", "package_unrealistic");
        warnings[0].Message.Should().Be("O nome de venda tem um telefone. Os canais costumam moderar anúncio com contato: tire se for publicar.");
        warnings[1].Field.Should().Be("saleDescription");
    }

    [Fact]
    public void Importacao_confere_as_colunas_novas_por_linha()
    {
        string?[] Row(string? brand = null, string? weight = null, string? h = null, string? w = null, string? l = null, string? days = null) =>
            ["COD-1", "Panela", null, null, null, null, null, null, null, brand, weight, h, w, l, days];

        ProductImportRules.Validate(2, Row("Ferrax", "1250", "15", "20", "30", "2"), creating: true, pricesIgnored: false).Should().BeNull();
        ProductImportRules.Validate(2, Row("Sem marca"), creating: true, pricesIgnored: false).Should().BeNull();
        ProductImportRules.Validate(2, Row(new string('x', 61)), creating: true, pricesIgnored: false).Should().StartWith("Linha 2: marca inválida.");
        ProductImportRules.Validate(3, Row(weight: "1250"), creating: true, pricesIgnored: false).Should().Be("Linha 3: " + PackageRules.AllOrNoneMessage);
        ProductImportRules.Validate(4, Row(weight: "12,5", h: "15", w: "20", l: "30"), creating: true, pricesIgnored: false).Should().StartWith("Linha 4: peso inválido.");
        ProductImportRules.Validate(5, Row(weight: "1250", h: "0", w: "20", l: "30"), creating: true, pricesIgnored: false).Should().StartWith("Linha 5: medida da embalagem inválida.");
        ProductImportRules.Validate(6, Row(days: "400"), creating: true, pricesIgnored: false).Should().StartWith("Linha 6: prazo de fabricação inválido.");
        ProductImportRules.Package(Row(weight: "1250", h: "15,5", w: "20", l: "30")).Should().Be(new PackageDimensions(1250, 15.5m, 20m, 30m));
        ProductImportColumns.IndexOf("prazo de fabricacao (dias)").Should().Be(ProductImportColumns.ManufacturingDays);
        ProductImportRules.Validate(7, ["COD-1", "Panela", null, null, null, null, null, null, null], creating: true, pricesIgnored: false).Should().BeNull("a planilha antiga, de 9 colunas, continua valendo");
    }
}
