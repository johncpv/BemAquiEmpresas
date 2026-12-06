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

    [Theory]
    [InlineData("totals_mismatch", "totals_mismatch")]
    [InlineData("account_mapping_missing", "account_mapping_missing")]
    [InlineData(null, "error")]
    [InlineData("Código Livre", "error")]
    [InlineData("529.982.247-25", "error")]
    public void Codigo_fora_do_formato_vira_error(string? code, string expected) => PartnerApiRefusalStore.SafeCode(code).Should().Be(expected);
}
