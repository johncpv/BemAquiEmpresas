using BemAqui.BuildingBlocks.Integration;
using FluentAssertions;

namespace BemAqui.BuildingBlocks.Tests;

/// <summary>INT-15 CA 4: a recusa guardada não leva dado pessoal nem texto sem limite, e o código só fica com o formato dos códigos da API.</summary>
public class PartnerApiRefusalTests
{
    [Theory]
    [InlineData("O CPF 529.982.247-25 já está em outro cadastro.")]
    [InlineData("Avise fulano@exemplo.com.br")]
    [InlineData("Telefone (11) 99999-8888 inválido")]
    public void Mensagem_com_dado_pessoal_vira_texto_fixo(string message) =>
        PartnerApiRefusalStore.SafeMessage(message).Should().Be(PartnerApiRefusalStore.OmittedMessage);

    [Fact]
    public void Mensagem_sem_dado_pessoal_fica_numa_linha_e_com_limite()
    {
        PartnerApiRefusalStore.SafeMessage("Envie o cabeçalho\nIdempotency-Key.").Should().Be("Envie o cabeçalho Idempotency-Key.");
        PartnerApiRefusalStore.SafeMessage(new string('a', 500)).Should().HaveLength(PartnerApiRefusalStore.MaxMessageLength);
        PartnerApiRefusalStore.SafeMessage(null).Should().BeEmpty();
    }

    /// <summary>M2: o corte não parte um par substituto UTF-16 (emoji na posição do corte).</summary>
    [Fact]
    public void Corte_nao_parte_par_substituto()
    {
        var text = new string('a', PartnerApiRefusalStore.MaxMessageLength - 2) + "\U0001F600" + "zzzz"; // o emoji ocupa os índices 198 e 199
        var result = PartnerApiRefusalStore.SafeMessage(text);

        result.Should().EndWith("…");
        result.Length.Should().BeLessThanOrEqualTo(PartnerApiRefusalStore.MaxMessageLength);
        result.Where(char.IsSurrogate).Should().BeEmpty("nem meio par substituto");
    }

    /// <summary>B4: controles (Cc), formatação (Cf, marcas bidi, largura zero) saem; U+2028/2029 viram espaço.</summary>
    [Fact]
    public void Controles_e_marcas_de_formatacao_saem_da_mensagem()
    {
        PartnerApiRefusalStore.SafeMessage("Campo\u202Einv\u200Bálido\u0000 agora\u2028fim\u2029ok\u0007").Should().Be("Campoinválido agora fim ok");
    }

    [Theory]
    [InlineData("totals_mismatch", "totals_mismatch")]
    [InlineData("account_mapping_missing", "account_mapping_missing")]
    [InlineData(null, "error")]
    [InlineData("Código Livre", "error")]
    [InlineData("529.982.247-25", "error")]
    public void Codigo_fora_do_formato_vira_error(string? code, string expected) => PartnerApiRefusalStore.SafeCode(code).Should().Be(expected);
}
