using BemAqui.Catalog.Domain;
using FluentAssertions;

namespace BemAqui.Architecture.Tests;

/// <summary>CAT-10b: escolha da foto pela variação (CA 8), formato e tamanho para os canais (CA 6 e 7).</summary>
public class ProductPhotoRulesTests
{
    private sealed record Photo(string Name, int Position, string? Attribute = null, string? Value = null);

    private static readonly Photo[] Gallery =
    [
        new("capa", 0),
        new("preta", 1, "Cor", "Preto"),
        new("azul", 2, "Cor", "Azul"),
        new("detalhe", 3),
        new("velha", 4, "Cor", "Verde"),
    ];

    private static List<string> For(IReadOnlyDictionary<string, string>? attributes) =>
        ProductPhotoRules.ForVariant(Gallery, p => (p.Position, p.Attribute, p.Value), attributes).Select(p => p.Name).ToList();

    [Fact]
    public void Variacao_ve_primeiro_as_fotos_do_valor_dela_e_depois_as_sem_marca()
    {
        For(new Dictionary<string, string> { ["Cor"] = "Azul", ["Tamanho"] = "M" }).Should().Equal("azul", "capa", "detalhe");
        For(new Dictionary<string, string> { ["Cor"] = "Branco" }).Should().Equal("capa", "detalhe");
    }

    [Fact]
    public void Produto_sem_variacao_ve_a_galeria_inteira_na_ordem()
    {
        For(null).Should().Equal("capa", "preta", "azul", "detalhe", "velha");
    }

    [Theory]
    [InlineData("image/jpeg", true)]
    [InlineData("image/png", true)]
    [InlineData("image/webp", false)]
    public void Canal_aceita_so_jpeg_e_png(string type, bool accepted) => ProductPhotoRules.ChannelFormat(type).Should().Be(accepted);

    [Theory]
    [InlineData(499, 2000, true)]
    [InlineData(500, 500, false)]
    [InlineData(null, null, false)]
    public void Pequena_e_o_menor_lado_abaixo_de_500(int? width, int? height, bool small) => ProductPhotoRules.TooSmall(width, height).Should().Be(small);
}
