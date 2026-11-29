using BemAqui.BuildingBlocks.Terms;
using FluentAssertions;

namespace BemAqui.BuildingBlocks.Tests;

/// <summary>Marcação dos termos (COM-10a CA 6 a 10): blocos, numeração, negrito, campos, recusas e o valor do campo sempre literal.</summary>
public class TermsMarkupTests
{
    private static readonly string[] Fields = ["cliente", "valor", "mensalidade"];

    [Fact]
    public void Le_titulo_clausulas_numeradas_listas_e_negrito()
    {
        const string text = "# Contrato\n## Objeto\nTexto **forte** aqui.\n## Preço\n- um\n- dois\n9. primeiro\n3. segundo\n\n1. de novo";

        var blocks = TermsMarkup.Parse(text, Fields);

        blocks.Select(b => b.Kind).Should().Equal(
            TermsBlockKind.Title, TermsBlockKind.Clause, TermsBlockKind.Paragraph, TermsBlockKind.Clause, TermsBlockKind.Bullet, TermsBlockKind.Bullet,
            TermsBlockKind.Numbered, TermsBlockKind.Numbered, TermsBlockKind.Numbered);
        blocks.Where(b => b.Kind == TermsBlockKind.Clause).Select(b => b.Number).Should().Equal(1, 2);
        blocks.Where(b => b.Kind == TermsBlockKind.Numbered).Select(b => b.Number).Should().Equal(1, 2, 1);
        blocks[2].Spans.Should().Equal(new TermsSpan("Texto "), new TermsSpan("forte", Bold: true), new TermsSpan(" aqui."));
    }

    [Theory]
    [InlineData("Olá {senha}", "campo {senha} não existe")]
    [InlineData("Olá {Cliente}", "campo {Cliente} não existe")]
    [InlineData("Chave { solta", "chave solta")]
    [InlineData("Negrito **aberto", "negrito (**) abriu")]
    [InlineData("<script>alert(1)</script>", "não aceita HTML")]
    [InlineData("Texto <b>negrito</b>", "não aceita HTML")]
    [InlineData("Imagem < img src=x onerror=y>", "não aceita HTML")]
    [InlineData("Invisível ‮abc", "caractere invisível")]
    [InlineData("Controle \u0007 aqui", "caractere invisível")]
    [InlineData("Valor {valor} e {x-y}", "campo {x-y} não existe")]
    public void Recusa_texto_invalido_com_a_linha(string text, string message)
    {
        var issues = TermsMarkup.Validate("Primeira linha\n" + text, Fields);

        issues.Should().ContainSingle();
        issues[0].Line.Should().Be(2);
        issues[0].Message.Should().Contain(message).And.StartWith("Linha 2:");
    }

    [Fact]
    public void Recusa_texto_grande_demais_e_aceita_menor_que_o_sinal()
    {
        TermsMarkup.Validate(new string('a', TermsMarkup.MaxLength + 1), Fields).Should().ContainSingle(i => i.Message.Contains("limite", StringComparison.Ordinal));
        TermsMarkup.Validate("Se o valor for 3 < 5, ok.", Fields).Should().BeEmpty();
    }

    [Fact]
    public void Valor_do_campo_entra_literal_sem_virar_marcacao()
    {
        var values = new Dictionary<string, string?> { ["cliente"] = "**ACME** {valor} <b>x</b>\n## Falsa", ["valor"] = "R$ 10,00" };

        var rendered = TermsMarkup.Render("Cliente: **{cliente}** paga {valor}.", Fields, values);

        rendered.Blocks.Should().ContainSingle();
        rendered.Blocks[0].Spans.Should().Equal(
            new TermsSpan("Cliente: "), new TermsSpan("**ACME** {valor} <b>x</b> ## Falsa", Bold: true), new TermsSpan(" paga R$ 10,00."));
        rendered.MissingFields.Should().BeEmpty();
    }

    [Fact]
    public void Campo_sem_valor_vira_travessao_e_entra_nos_faltantes()
    {
        var rendered = TermsMarkup.Render("Mensalidade: {mensalidade}", Fields, new Dictionary<string, string?> { ["mensalidade"] = " " });

        rendered.Blocks[0].Spans.Should().Equal(new TermsSpan("Mensalidade: " + TermsMarkup.MissingValue));
        rendered.MissingFields.Should().Equal("mensalidade");
    }

    [Fact]
    public void Congelado_vai_e_volta_pelo_json_sem_campo()
    {
        var rendered = TermsMarkup.Render("## Preço\n- **{valor}**", Fields, new Dictionary<string, string?> { ["valor"] = "R$ 1,00" });

        var json = TermsMarkup.Serialize(rendered.Blocks);

        json.Should().NotContain("field");
        TermsMarkup.Deserialize(json).Should().BeEquivalentTo(rendered.Blocks, o => o.WithStrictOrdering());
        TermsMarkup.Deserialize(null).Should().BeEmpty();
    }

    [Fact]
    public void Texto_vazio_nao_tem_bloco_e_normaliza_quebras()
    {
        TermsMarkup.Normalize("  \r\n ").Should().BeNull();
        TermsMarkup.Normalize("\r\nA  \r\nB\r\n\r\n").Should().Be("A\nB");
        TermsMarkup.Render(null, Fields, new Dictionary<string, string?>()).Blocks.Should().BeEmpty();
    }

    [Fact]
    public void Sugestoes_usam_so_campos_do_tipo_e_sao_validas()
    {
        foreach (var suggestion in TermsSuggestions.All)
        {
            var type = TermsDocumentTypes.Find(suggestion.DocumentType);
            type.Should().NotBeNull(suggestion.Key);
            TermsMarkup.Validate(suggestion.Text, type!.FieldCodes).Should().BeEmpty(suggestion.Key);
        }
    }
}
