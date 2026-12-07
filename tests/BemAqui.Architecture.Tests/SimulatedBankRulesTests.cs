using System.Globalization;
using System.Text;
using BemAqui.BuildingBlocks.Sandbox;
using BemAqui.Finance.Application;
using BemAqui.Finance.Domain;
using FluentAssertions;

namespace BemAqui.Architecture.Tests;

/// <summary>
/// INT-12b CA 1, 3 e 5, unidade: a linha digitável e o texto do Pix simulados são reprovados pelos validadores de verdade (que aprovam um boleto e um BR Code
/// bem formados), os centavos que forçam erro e a tabela do <see cref="BankEffectGuard"/> (tipo de empresa × integração).
/// </summary>
public sealed class SimulatedBankRulesTests
{
    [Fact]
    public void Linha_digitavel_simulada_e_reprovada_e_uma_bem_formada_e_aprovada()
    {
        var line = SimulatedBankRules.DigitableLine("sim-abc", 150.25m, new DateOnly(2026, 12, 20));
        line.Should().HaveLength(47).And.StartWith("000");
        SimulatedBankRules.IsValidDigitableLine(line).Should().BeFalse();

        // A mesma linha com os quatro dígitos verificadores certos passa: o validador é o de verdade.
        var field1 = line[..9];
        var field2 = line[10..20];
        var field3 = line[21..31];
        var general = SimulatedBankRules.GeneralDigit(line[..4] + line[33..47] + field1[4..] + field2 + field3);
        var valid = field1 + SimulatedBankRules.Mod10(field1) + field2 + SimulatedBankRules.Mod10(field2) + field3 + SimulatedBankRules.Mod10(field3) + general + line[33..47];
        SimulatedBankRules.IsValidDigitableLine(valid).Should().BeTrue();
    }

    [Fact]
    public void Texto_no_lugar_do_Pix_nao_e_BR_Code_e_um_BR_Code_bem_formado_e_aprovado()
    {
        var text = SimulatedBankRules.PixText("sim-abc");
        text.Should().StartWith("SIMULADO-");
        SimulatedBankRules.IsValidPixBrCode(text).Should().BeFalse();

        var body = "00020126330014br.gov.bcb.pix0111123456789095204000053039865406150.005802BR5913EXEMPLO TESTE6009SAO PAULO62070503***6304";
        SimulatedBankRules.IsValidPixBrCode(body + Crc(body)).Should().BeTrue();
        SimulatedBankRules.IsValidPixBrCode(body + "0000").Should().BeFalse();
    }

    [Theory]
    [InlineData("10.91", 91)]
    [InlineData("10.92", 92)]
    [InlineData("1000.00", 0)]
    public void Centavos_decidem_o_resultado(string amount, int cents) =>
        SimulatedBankRules.Cents(decimal.Parse(amount, CultureInfo.InvariantCulture)).Should().Be(cents);

    [Theory]
    [InlineData(true, true, null)]
    [InlineData(false, true, BankEffectGuard.Inactive)]
    [InlineData(true, false, SandboxErrors.LiveOnlyCode)]
    [InlineData(false, false, null)]
    public void Simulada_so_em_empresa_de_teste_e_Inter_so_em_empresa_real(bool sandboxTenant, bool simulated, string? refusal)
    {
        var integration = simulated ? BankIntegration.SimulatedFor(Guid.NewGuid(), DateTimeOffset.UtcNow) : BankIntegration.For(Guid.NewGuid());
        if (!simulated)
        {
            integration.Environment = BankEnvironment.Sandbox;
        }

        BankEffectGuard.Check(integration, productionAllowed: true, DateTimeOffset.UtcNow, sandboxTenant)?.Code.Should().Be(refusal);
        if (refusal is null)
        {
            BankEffectGuard.Check(integration, productionAllowed: true, DateTimeOffset.UtcNow, sandboxTenant).Should().BeNull();
        }
    }

    [Fact]
    public void Simulada_nao_olha_a_flag_de_producao_e_meio_simulada_fica_desligada()
    {
        var simulated = BankIntegration.SimulatedFor(Guid.NewGuid(), DateTimeOffset.UtcNow);
        BankEffectGuard.Check(simulated, productionAllowed: false, DateTimeOffset.UtcNow, sandboxTenant: true).Should().BeNull();

        var half = BankIntegration.For(Guid.NewGuid());
        half.Environment = BankEnvironment.Simulated;
        BankEffectGuard.Check(half, productionAllowed: true, DateTimeOffset.UtcNow, sandboxTenant: true)!.Code.Should().Be(BankEffectGuard.Inactive);
    }

    private static string Crc(string text)
    {
        var crc = 0xFFFF;
        foreach (var b in Encoding.ASCII.GetBytes(text))
        {
            crc ^= b << 8;
            for (var i = 0; i < 8; i++)
            {
                crc = (crc & 0x8000) != 0 ? (crc << 1) ^ 0x1021 : crc << 1;
                crc &= 0xFFFF;
            }
        }

        return crc.ToString("X4", CultureInfo.InvariantCulture);
    }
}
