using BemAqui.Commercial.Application;
using FluentAssertions;

namespace BemAqui.Integration.Tests.Commercial;

/// <summary>INT-07b: regras puras de entrada do contrato externo (sem banco).</summary>
public class PartnerContractRulesTests
{
    private static readonly DateOnly Start = new(2026, 1, 1);

    private static PartnerContractInput Valid(Func<PartnerContractInput, PartnerContractInput>? change = null)
    {
        var input = new PartnerContractInput("cli-1", "Contrato do cliente", Start, null, "marketplace", new PartnerAgreementInput("acordo-1", Start, null), "active",
            [new PartnerSubscriptionInput("lic-1", 10, Start, [new PartnerSubscriptionItemInput("LIC-ADM", 49.9m, 3)])]);
        return change is null ? input : change(input);
    }

    [Fact]
    public void Entrada_valida_passa() => PartnerContractService.ValidateInput(Valid(), creating: true).Should().BeNull();

    [Theory]
    [InlineData("contrato-001")]
    [InlineData("a:b.c_d-9")]
    public void ExternalId_valido_passa(string id) => PartnerContractService.ValidateExternalId(id).Should().BeNull();

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("com espaço")]
    [InlineData("barra/no/meio")]
    [InlineData("12345678909")]
    [InlineData("529.982.247-25")]
    [InlineData("11222333000181")]
    public void ExternalId_fora_do_formato_ou_documento_e_recusado(string? id) => PartnerContractService.ValidateExternalId(id).Should().NotBeNull();

    [Fact]
    public void Titulo_e_inicio_sao_obrigatorios_e_o_fim_nao_vem_antes()
    {
        PartnerContractService.ValidateInput(Valid(i => i with { Title = " " }), true)!.Fields!.Should().ContainKey("title");
        PartnerContractService.ValidateInput(Valid(i => i with { StartsOn = null }), true)!.Fields!.Should().ContainKey("startsOn");
        PartnerContractService.ValidateInput(Valid(i => i with { EndsOn = Start.AddDays(-1) }), true)!.Fields!.Should().ContainKey("endsOn");
    }

    [Fact]
    public void PartyExternalId_que_e_CPF_e_recusado() =>
        PartnerContractService.ValidateInput(Valid(i => i with { PartyExternalId = "52998224725" }), true)!.Fields!.Should().ContainKey("partyExternalId");

    [Fact]
    public void Contrato_nasce_active_e_status_so_active_ou_ended()
    {
        PartnerContractService.ValidateInput(Valid(i => i with { Status = "ended" }), creating: true)!.Fields!.Should().ContainKey("status");
        PartnerContractService.ValidateInput(Valid(i => i with { Status = "ended" }), creating: false).Should().BeNull();
        PartnerContractService.ValidateInput(Valid(i => i with { Status = "paused" }), creating: false)!.Fields!.Should().ContainKey("status");
    }

    [Fact]
    public void Acordo_exige_referencia_em_codigo_e_fim_depois_do_inicio()
    {
        PartnerContractService.ValidateInput(Valid(i => i with { Agreement = new PartnerAgreementInput("Maria da Silva", Start, null) }), true)!.Fields!.Should().ContainKey("agreement.reference");
        PartnerContractService.ValidateInput(Valid(i => i with { Agreement = new PartnerAgreementInput("acordo-2", Start, Start.AddDays(-1)) }), true)!.Fields!.Should().ContainKey("agreement.endsOn");
    }

    [Fact]
    public void Assinatura_exige_dia_1_a_28_itens_e_valores_validos()
    {
        PartnerSubscriptionInput Sub(int? day = 10, decimal? price = 10, int? qty = 1, string code = "LIC", DateOnly? startsOn = null, string id = "s1") =>
            new(id, day, startsOn, [new PartnerSubscriptionItemInput(code, price, qty)]);
        PartnerContractInput With(params PartnerSubscriptionInput[] subs) => Valid(i => i with { Subscriptions = subs });

        PartnerContractService.ValidateInput(With(Sub()), true).Should().BeNull();
        PartnerContractService.ValidateInput(With(Sub(day: 29)), true)!.Fields!.Keys.Should().Contain("subscriptions[0].billingDay");
        PartnerContractService.ValidateInput(With(Sub(day: 0)), true)!.Fields!.Keys.Should().Contain("subscriptions[0].billingDay");
        PartnerContractService.ValidateInput(With(Sub(price: 0)), true)!.Fields!.Keys.Should().Contain("subscriptions[0].items[0].unitPrice");
        PartnerContractService.ValidateInput(With(Sub(price: 1.234m)), true)!.Fields!.Keys.Should().Contain("subscriptions[0].items[0].unitPrice");
        PartnerContractService.ValidateInput(With(Sub(qty: 0)), true)!.Fields!.Keys.Should().Contain("subscriptions[0].items[0].quantity");
        PartnerContractService.ValidateInput(With(Sub(code: " ")), true)!.Fields!.Keys.Should().Contain("subscriptions[0].items[0].itemCode");
        PartnerContractService.ValidateInput(With(Sub(startsOn: Start.AddDays(-1))), true)!.Fields!.Keys.Should().Contain("subscriptions[0].startsOn");
        PartnerContractService.ValidateInput(With(Sub(), Sub()), true)!.Fields!.Keys.Should().Contain("subscriptions[1].externalId");
        PartnerContractService.ValidateInput(With(Sub(id: "52998224725")), true)!.Fields!.Keys.Should().Contain("subscriptions[0].externalId");
    }

    [Fact]
    public void Limites_de_assinaturas_e_itens()
    {
        var many = Enumerable.Range(0, PartnerContractService.MaxSubscriptions + 1)
            .Select(n => new PartnerSubscriptionInput("s" + n, 10, null, [new PartnerSubscriptionItemInput("LIC", 10, 1)])).ToList();
        PartnerContractService.ValidateInput(Valid(i => i with { Subscriptions = many }), true)!.Fields!.Should().ContainKey("subscriptions");
        var items = Enumerable.Range(0, PartnerContractService.MaxItemsPerSubscription + 1).Select(n => new PartnerSubscriptionItemInput("LIC" + n, 10, 1)).ToList();
        PartnerContractService.ValidateInput(Valid(i => i with { Subscriptions = [new PartnerSubscriptionInput("s1", 10, null, items)] }), true)!.Fields!.Keys.Should().Contain("subscriptions[0].items");
    }

    [Fact]
    public void Cliente_desconhecido_aponta_partyExternalId() => PartnerContractService.UnknownParty().Fields!.Should().ContainKey("partyExternalId");
}
