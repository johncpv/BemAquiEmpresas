using BemAqui.Parties.Application;
using FluentAssertions;

namespace BemAqui.Integration.Tests.Parties;

/// <summary>INT-07a: regras puras do <c>externalId</c> do cliente pagador (sem banco).</summary>
public class PartnerPartyRulesTests
{
    [Theory]
    [InlineData("cli-001")]
    [InlineData("a:b.c_d-9")]
    [InlineData("X")]
    public void ExternalId_valido_passa(string id) => PartnerPartyService.ValidateExternalId(id).Should().BeNull();

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("com espaço")]
    [InlineData("barra/no/meio")]
    [InlineData("acentuação")]
    [InlineData("a?b")]
    public void ExternalId_fora_do_formato_e_recusado_com_422(string? id)
    {
        var error = PartnerPartyService.ValidateExternalId(id);
        error.Should().NotBeNull();
        error!.Fields.Should().ContainKey("externalId");
    }

    [Fact]
    public void ExternalId_aceita_80_caracteres_e_recusa_81()
    {
        PartnerPartyService.ValidateExternalId(new string('a', 80)).Should().BeNull();
        PartnerPartyService.ValidateExternalId(new string('a', 81)).Should().NotBeNull();
    }
}
