using BemAqui.BuildingBlocks.Integration;
using FluentAssertions;

namespace BemAqui.BuildingBlocks.Tests;

/// <summary>INT-14a CA 9: texto livre do aplicativo parceiro sem CPF, telefone, e-mail nem chave Pix.</summary>
public class PartnerFreeTextTests
{
    [Theory]
    [InlineData("repasse a 529.982.247-25")]
    [InlineData("cpf 52998224725")]
    [InlineData("loja 11.222.333/0001-81")]
    [InlineData("ligar (11) 99999-8888")]
    [InlineData("tel 11 3333-4444")]
    [InlineData("+55 21 98888 7777")]
    [InlineData("pix fulano@exemplo.com.br")]
    [InlineData("chave 123e4567-e89b-12d3-a456-426614174000")]
    [InlineData("12345678909/12")]
    [InlineData("123.456.789-09/2024")]
    [InlineData("123 456 789 09")]
    [InlineData("cnpj 11 222 333 0001 81")]
    [InlineData("(11) 9 9999-8888")]
    [InlineData("9999-8888")]
    [InlineData("ligar 99999-8888")]
    [InlineData("11999998888")]
    public void Recusa_dado_pessoal(string memo)
    {
        PartnerFreeText.HasPersonalData(memo).Should().BeTrue();
        PartnerFreeText.Validate(memo, "lines[0].memo")!.Code.Should().Be("personal_data_not_allowed");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Bônus de campanha de dezembro")]
    [InlineData("lote 2026-12-05, 38 repasses")]
    [InlineData("pedido 123456")]
    [InlineData("lote-2026-12-05")]
    [InlineData("NF 1234")]
    [InlineData("R$ 1.234.567,89 em 12/2026")]
    [InlineData("vencimento 05/12/2026 valor 2.026,12")]
    [InlineData("pedido 2026-1205-77")]
    [InlineData("taxa 3,49% cartão 12x")]
    public void Aceita_texto_sem_dado_pessoal(string? memo)
    {
        PartnerFreeText.HasPersonalData(memo).Should().BeFalse();
        PartnerFreeText.Validate(memo, "memo").Should().BeNull();
    }
}
