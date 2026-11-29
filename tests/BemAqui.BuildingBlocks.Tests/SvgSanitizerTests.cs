using System.Text;
using BemAqui.BuildingBlocks.Attachments;
using FluentAssertions;

namespace BemAqui.BuildingBlocks.Tests;

/// <summary>UX-01 CA 9: SVG dos donos de logo lido sem DTD, recusado com conteúdo ativo e regravado só com a allowlist.</summary>
public class SvgSanitizerTests
{
    private const string Open = "<svg xmlns=\"http://www.w3.org/2000/svg\" xmlns:xlink=\"http://www.w3.org/1999/xlink\" viewBox=\"0 0 100 40\">";

    private static SvgSanitizeResult Run(string svg) => SvgSanitizer.Sanitize(Encoding.UTF8.GetBytes(svg));

    private static string Clean(string svg)
    {
        var result = Run(svg);
        result.Error.Should().BeNull();
        return Encoding.UTF8.GetString(result.Content!);
    }

    [Fact]
    public void Logo_comum_passa_e_metadados_de_editor_somem()
    {
        var svg = "<?xml version=\"1.0\"?><!-- Inkscape -->" + Open.Replace("viewBox", "xmlns:inkscape=\"http://www.inkscape.org/namespaces/inkscape\" inkscape:version=\"1.3\" viewBox", StringComparison.Ordinal)
            + "<metadata><rdf>autor</rdf></metadata><title>Logo ACME</title><defs><linearGradient id=\"g\"><stop offset=\"0\" stop-color=\"#123\"/></linearGradient></defs>"
            + "<g transform=\"translate(1,1)\" style=\"fill:url(#g);stroke:#000;font-variation-settings:normal\"><path d=\"M0 0h10v10z\" fill=\"url(#g)\" inkscape:label=\"x\"/>"
            + "<use xlink:href=\"#g\"/><text x=\"1\" y=\"30\" font-family=\"'Archivo'\">ACME</text></g></svg>";
        var clean = Clean(svg);
        clean.Should().Contain("<path d=\"M0 0h10v10z\" fill=\"url(#g)\"").And.Contain("ACME").And.Contain("Logo ACME").And.Contain("xlink:href=\"#g\"")
            .And.Contain("style=\"fill:url(#g);stroke:#000\"");
        clean.Should().NotContain("metadata").And.NotContain("inkscape").And.NotContain("autor").And.NotContain("<!--").And.NotContain("<?xml");
        SvgSanitizer.Sanitize(Encoding.UTF8.GetBytes(clean)).IsSuccess.Should().BeTrue("o resultado é um SVG válido");
    }

    [Theory]
    [InlineData("<script>alert(1)</script>")]
    [InlineData("<foreignObject><div>x</div></foreignObject>")]
    [InlineData("<image href=\"https://x.test/a.png\"/>")]
    [InlineData("<style>@import url(https://x.test/a.css);</style>")]
    [InlineData("<rect width=\"1\" height=\"1\" onclick=\"alert(1)\"/>")]
    [InlineData("<a href=\"javascript:alert(1)\"><rect width=\"1\" height=\"1\"/></a>")]
    [InlineData("<use xlink:href=\"https://x.test/s.svg#a\"/>")]
    [InlineData("<rect width=\"1\" height=\"1\" fill=\"url(https://x.test/p.svg#a)\"/>")]
    [InlineData("<rect width=\"1\" height=\"1\" style=\"fill:url(data:image/png;base64,AAAA)\"/>")]
    [InlineData("<metadata><script>alert(1)</script></metadata>")]
    [InlineData("<g><iframe src=\"https://x.test\"/></g>")]
    public void Conteudo_ativo_e_recusado(string inner) =>
        Run(Open + inner + "</svg>").Error.Should().Be(SvgSanitizer.ActiveContentMessage);

    [Fact]
    public void Dtd_e_entidades_sao_recusados()
    {
        var bomb = "<?xml version=\"1.0\"?><!DOCTYPE svg [<!ENTITY a \"aaaaaaaaaa\"><!ENTITY b \"&a;&a;&a;&a;&a;&a;&a;&a;\">]>" + Open + "<text>&b;</text></svg>";
        Run(bomb).Error.Should().Be(SvgSanitizer.InvalidMessage);
        var xxe = "<?xml version=\"1.0\"?><!DOCTYPE svg [<!ENTITY x SYSTEM \"file:///etc/passwd\">]>" + Open + "<text>&x;</text></svg>";
        Run(xxe).Error.Should().Be(SvgSanitizer.InvalidMessage);
    }

    [Fact]
    public void Raiz_sem_svg_sem_tamanho_ou_grande_demais_e_recusada()
    {
        Run("<html xmlns=\"http://www.w3.org/1999/xhtml\"><body/></html>").IsSuccess.Should().BeFalse();
        Run("<svg><rect/></svg>").Error.Should().Be(SvgSanitizer.InvalidMessage, "sem o namespace do SVG");
        Run("<svg xmlns=\"http://www.w3.org/2000/svg\"><rect width=\"1\" height=\"1\"/></svg>").Error.Should().Contain("viewBox");
        Run(Open + "<rect").IsSuccess.Should().BeFalse("XML quebrado");
        var deep = Open + string.Concat(Enumerable.Repeat("<g>", 40)) + string.Concat(Enumerable.Repeat("</g>", 40)) + "</svg>";
        Run(deep).Error.Should().Be(SvgSanitizer.InvalidMessage, "acima de 32 níveis");
        var many = Open + string.Concat(Enumerable.Repeat("<rect width=\"1\" height=\"1\"/>", SvgSanitizer.MaxElements + 1)) + "</svg>";
        Run(many).Error.Should().Be(SvgSanitizer.InvalidMessage, "acima de 5.000 elementos");
    }

    [Fact]
    public void Svg_so_entra_pelo_tipo_extra_do_dono()
    {
        var svg = Encoding.UTF8.GetBytes(Open + "<rect width=\"1\" height=\"1\"/></svg>");
        AttachmentPolicy.Match("logo.svg", svg).Should().BeNull("a allowlist geral não aceita SVG");
        AttachmentPolicy.Match("logo.svg", svg, [AttachmentPolicy.Svg])!.ContentType.Should().Be("image/svg+xml");
        AttachmentPolicy.Match("logo.png", svg, [AttachmentPolicy.Svg]).Should().BeNull("extensão e conteúdo precisam concordar");
        AttachmentPolicy.Match("logo.svg", Encoding.UTF8.GetBytes("<!doctype html><html><svg/></html>"), [AttachmentPolicy.Svg]).Should().BeNull();
    }
}
