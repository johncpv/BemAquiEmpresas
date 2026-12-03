using BemAqui.Configurator.Domain.Engine;
using FluentAssertions;

namespace BemAqui.Integration.Tests.Configurator;

/// <summary>Caracteres de formatação e separadores Unicode (bidirecional, linha, parágrafo) nunca entram em texto de fórmula (revisão M-1).</summary>
public class UnicodeControlTests
{
    [Theory]
    [InlineData(0x202E)]
    [InlineData(0x202A)]
    [InlineData(0x2066)]
    [InlineData(0x200B)]
    [InlineData(0xFEFF)]
    [InlineData(0x2028)]
    [InlineData(0x2029)]
    [InlineData(0x0085)]
    [InlineData(0x007F)]
    public void Texto_com_formatacao_ou_separador_unicode_e_recusado_no_analisador_e_no_impressor(int codePoint)
    {
        var bad = "a" + (char)codePoint + "b";
        FormulaParser.Parse("\"" + bad + "\"").Error.Should().NotBeNull();
        FormulaPrinter.Print(Formula.Text(bad)).Error!.Code.Should().Be(EngineErrorCodes.InvalidText);
        TextRules.Problem(bad).Should().NotBeNull();
    }

    [Fact]
    public void Caractere_de_formatacao_fora_de_texto_nao_vaza_na_mensagem()
    {
        var error = FormulaParser.Parse("a " + (char)0x202E + " b").Error!;
        error.Message.Should().Contain("U+202E");
        error.Message.Should().NotContain(((char)0x202E).ToString());
    }

    [Fact]
    public void Substituto_solto_utf16_e_recusado()
    {
        var bad = "a" + (char)0xD800 + "b";
        FormulaParser.Parse("\"" + bad + "\"").Error.Should().NotBeNull();
        FormulaPrinter.Print(Formula.Text(bad)).Error!.Code.Should().Be(EngineErrorCodes.InvalidText);
    }
}
