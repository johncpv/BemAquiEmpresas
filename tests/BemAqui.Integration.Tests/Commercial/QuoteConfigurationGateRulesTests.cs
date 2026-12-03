using BemAqui.Commercial.Application;
using BemAqui.Commercial.Domain;
using BemAqui.Configurator.Contracts;
using FluentAssertions;

namespace BemAqui.Integration.Tests.Commercial;

/// <summary>CFG-03b: a regra pura da trava (aplicado no item x situação do memorial na fonte) e a leitura do parâmetro (sem banco).</summary>
public class QuoteConfigurationGateRulesTests
{
    private static readonly Guid Root = Guid.NewGuid();

    private static QuoteItem Item(int revision = 1, string result = "r1", string? content = "c1", Guid? root = null) => new()
    {
        ConfigurationRootId = root ?? Root, AppliedConfigurationRevision = revision, AppliedResultHash = result, AppliedContentHash = content,
    };

    private static ConfigurationGate Gate(bool validated, int revision = 1, string result = "r1", string? validatedHash = "c1", int latest = 1, string latestStatus = "Validated") =>
        new(Root, "CFG-2026-0001", revision, validated ? "Validated" : "Suggested", validated, result, validatedHash, false, null, null, latest, latestStatus);

    [Fact]
    public void Validado_e_igual_ao_aplicado_passa()
    {
        QuoteConfigurationGate.Evaluate(Item(), Gate(true)).Should().Be(ConfigurationVerdict.Ok);
    }

    [Fact]
    public void Sem_memorial_na_fonte_ou_de_outra_raiz_nao_passa()
    {
        QuoteConfigurationGate.Evaluate(Item(), null).Should().Be(ConfigurationVerdict.NotValidated);
        QuoteConfigurationGate.Evaluate(Item(root: Guid.NewGuid()), Gate(true)).Should().Be(ConfigurationVerdict.NotValidated);
    }

    [Fact]
    public void Memorial_nao_validado_pede_validar()
    {
        QuoteConfigurationGate.Evaluate(Item(), Gate(false, latestStatus: "Suggested")).Should().Be(ConfigurationVerdict.NotValidated);
    }

    [Theory]
    [InlineData(2, "r1", "c1")]
    [InlineData(1, "r2", "c1")]
    [InlineData(1, "r1", "c2")]
    public void Validado_mas_diferente_do_aplicado_pede_atualizar_o_item(int revision, string result, string content)
    {
        var verdict = QuoteConfigurationGate.Evaluate(Item(), Gate(true, revision, result, content, latest: revision));
        verdict.Should().Be(ConfigurationVerdict.NotApplied);
    }

    [Theory]
    [InlineData(null, "BeforeSend")]
    [InlineData("", "BeforeSend")]
    [InlineData("Qualquer", "BeforeSend")]
    [InlineData("BeforeApprove", "BeforeApprove")]
    [InlineData("BeforeBom", "BeforeBom")]
    public void Parametro_da_trava_cai_no_padrao_quando_invalido(string? stored, string expected)
    {
        QuoteConfigurationGateModes.ModeText(stored).Should().Be(expected);
        QuoteConfigurationGateModes.Parse(stored).ToString().Should().Be(expected);
    }
}
