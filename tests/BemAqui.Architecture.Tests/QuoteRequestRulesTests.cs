using BemAqui.Commercial.Domain;
using FluentAssertions;

namespace BemAqui.Architecture.Tests;

/// <summary>ATD-03b CA 1 e 2: o texto do pedido de orçamento vira texto puro; observações com o prefixo da origem; espera do limite por cliente.</summary>
public class QuoteRequestRulesTests
{
    [Theory]
    [InlineData("  Elevador de 4 paradas  ", "Elevador de 4 paradas")]
    [InlineData("<b>Portão</b> automático", "Portão automático")]
    [InlineData("<script>alert(1)</script>oi", "alert(1) oi")]
    [InlineData("a < b > c", "a b c")]
    [InlineData("linha 1\r\nlinha 2\r\n\r\n\r\n\r\nlinha 3", "linha 1\nlinha 2\n\nlinha 3")]
    [InlineData("tab\taqui", "tab aqui")]
    [InlineData("<p> </p>", "")]
    [InlineData(null, "")]
    public void Sanitize_deixa_texto_puro(string? raw, string expected) => QuoteRequestRules.Sanitize(raw).Should().Be(expected);

    [Fact]
    public void Sanitize_remove_controle_e_invisiveis()
    {
        var raw = "abc" + (char)0x07 + (char)0x00 + "d" + (char)0x202E + "e" + (char)0x200B + "f" + (char)0x2028 + "g";
        QuoteRequestRules.Sanitize(raw).Should().Be("abcdefg");
    }

    [Fact]
    public void Sanitize_mantem_emoji_e_tira_substituto_solto_preenchimentos_e_normaliza_nfc()
    {
        var raw = "Obrigado \U0001F44D" + '\uD800' + "x" + '\uDC00' + "y" + 'ㅤ' + 'ᅟ' + 'ᅠ' + 'ﾠ' + '⠀' + "z" + "é";
        QuoteRequestRules.Sanitize(raw).Should().Be("Obrigado \U0001F44Dxyzé");
    }

    [Theory]
    [InlineData("atd-orc-0192a.b_c:1", true)]
    [InlineData("com espaço", false)]
    [InlineData("acentuação", false)]
    [InlineData("a/b", false)]
    [InlineData("", false)]
    public void Id_externo_so_com_caracteres_seguros(string id, bool valid) => QuoteRequestRules.IsValidExternalId(id).Should().Be(valid);

    [Fact]
    public void Id_externo_ate_80() => QuoteRequestRules.IsValidExternalId(new string('a', 81)).Should().BeFalse();

    [Fact]
    public void Texto_do_aplicativo_sai_do_contrato_e_vira_marcador_na_anonimizacao()
    {
        var notes = QuoteRequestRules.Notes(QuoteOrigin.Conecta, "Quero um elevador\nCPF 123");
        QuoteRequestRules.RequestTextOf(notes).Should().Be("Quero um elevador\nCPF 123");
        QuoteRequestRules.RedactRequest(notes, "Titular anonimizado LGPD-1").Should().Be("Pedido de orçamento pelo Conecta:\nTitular anonimizado LGPD-1");
        QuoteRequestRules.WithoutRequestText(notes).Should().BeNull();

        QuoteRequestRules.RedactRequest("Observação do Comercial", "X").Should().Be("Observação do Comercial");
        QuoteRequestRules.WithoutRequestText("Observação do Comercial").Should().Be("Observação do Comercial");
        QuoteRequestRules.HasRequestText("Pedido de orçamento pelo Conectado").Should().BeFalse();
        QuoteRequestRules.RequestTextOf(null).Should().BeNull();
    }

    [Fact]
    public void Notes_tem_o_prefixo_da_origem()
    {
        QuoteRequestRules.Notes(QuoteOrigin.Conecta, "Texto").Should().Be("Pedido de orçamento pelo Conecta:\nTexto");
        QuoteRequestRules.Notes(QuoteOrigin.Api, "Texto").Should().Be("Pedido de orçamento pelo aplicativo:\nTexto");
        (QuoteRequestRules.NotesPrefix.Length + 1 + QuoteRequestRules.RequestMaxLength).Should().BeLessThanOrEqualTo(QuoteRequestRules.NotesMaxLength);
    }

    [Fact]
    public void Espera_do_limite_por_cliente_conta_do_mais_antigo()
    {
        var now = new DateTimeOffset(2026, 11, 29, 12, 0, 0, TimeSpan.Zero);
        QuoteRequestRules.CustomerRetryAfter(now.AddHours(-20), now).Should().Be(TimeSpan.FromHours(4));
        QuoteRequestRules.CustomerRetryAfter(now.AddHours(-25), now).Should().Be(TimeSpan.FromSeconds(1));
    }
}
