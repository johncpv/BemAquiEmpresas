using BemAqui.Marketplaces.Domain;
using FluentAssertions;

namespace BemAqui.Integration.Tests.Marketplaces;

/// <summary>MKT-00l, unidade: saneamento das tarifas do canal (CA 5 e 7), conta do total (comissão dentro, crédito subtrai) e a data prevista do repasse (CA 9).</summary>
public class ChannelFeesRulesTests
{
    private static readonly DateOnly PaidOn = new(2026, 12, 8);

    private static ChannelFeeRaw Fee(string? kind, decimal amount, ChannelFeeDirection direction = ChannelFeeDirection.Charge, ChannelFeeSource source = ChannelFeeSource.OrderResource,
        string? reference = null) => new(kind, amount, direction, source, reference);

    private static ChannelFeesRaw Raw(IReadOnlyList<ChannelFeeRaw>? fees, decimal? total = 300m, string? currency = "BRL") => new(currency, total, fees, null, null);

    [Fact]
    public void Total_e_cobrancas_menos_creditos_com_a_comissao_dentro()
    {
        var (snapshot, rejection) = ChannelFeesInput.Sanitize(Raw([
            Fee(ChannelFeeKinds.Commission, 36m), Fee(ChannelFeeKinds.FixedFee, 6.5m), Fee(ChannelFeeKinds.SellerShipping, 20m, source: ChannelFeeSource.ShipmentResource),
            Fee(ChannelFeeKinds.Refund, 2.5m, ChannelFeeDirection.Credit)]), 300m);
        rejection.Should().BeNull();
        snapshot!.Total.Should().Be(60m);
        snapshot.UnknownKinds.Should().BeEmpty();
    }

    [Fact]
    public void Tipo_desconhecido_vira_outras_tarifas_com_o_codigo_na_referencia()
    {
        var (snapshot, _) = ChannelFeesInput.Sanitize(Raw([Fee("taxa nova!", 4m), Fee(null, 1m)]), 300m);
        snapshot!.Lines.Select(l => (l.Kind, l.ExternalRef)).Should().Equal((ChannelFeeKinds.Other, "tipo-taxanova"), (ChannelFeeKinds.Other, "tipo-sem-tipo"));
        snapshot.UnknownKinds.Should().Equal("taxanova", "sem-tipo");
    }

    [Fact]
    public void Tipos_desconhecidos_com_a_mesma_referencia_nao_colidem()
    {
        var (snapshot, rejection) = ChannelFeesInput.Sanitize(Raw([Fee("taxa_a", 1m, reference: "r1"), Fee("taxa_b", 2m, reference: "r1")]), 300m);
        rejection.Should().BeNull();
        snapshot!.Lines.Select(l => l.ExternalRef).Should().Equal("tipo-taxa_a:r1", "tipo-taxa_b:r1");
    }

    public static TheoryData<string, ChannelFeesRaw, decimal?> Refused => new()
    {
        { "fees_currency", Raw([Fee(ChannelFeeKinds.Commission, 1m)], currency: "USD"), 300m },
        { "fees_invalid", Raw(null), 300m },
        { "fees_invalid", Raw(Enumerable.Range(0, ChannelFeesInput.MaxFees + 1).Select(i => Fee(ChannelFeeKinds.Other, 1m, reference: "r" + i)).ToList()), 300m },
        { "fees_negative", Raw([Fee(ChannelFeeKinds.Commission, -1m)]), 300m },
        { "fees_amount_invalid", Raw([Fee(ChannelFeeKinds.Commission, 1.001m)]), 300m },
        { "fees_source_invalid", Raw([Fee(ChannelFeeKinds.Commission, 1m, source: ChannelFeeSource.PayoutReport)]), 300m },
        { "fees_ref_invalid", Raw([Fee(ChannelFeeKinds.Commission, 1m, reference: "<script>")]), 300m },
        { "fees_duplicated", Raw([Fee(ChannelFeeKinds.Commission, 1m), Fee(ChannelFeeKinds.Commission, 2m)]), 300m },
        { "fees_negative_total", Raw([Fee(ChannelFeeKinds.Commission, 1m), Fee(ChannelFeeKinds.Refund, 2m, ChannelFeeDirection.Credit)]), 300m },
        { "fees_total_differs", Raw([Fee(ChannelFeeKinds.Commission, 1m)], total: 299.99m), 300m },
        { "fees_total_differs", Raw([Fee(ChannelFeeKinds.Commission, 1m)], total: null), 300m },
        { "fees_above_gross", Raw([Fee(ChannelFeeKinds.Commission, 300m)]), 300m },
    };

    [Theory]
    [MemberData(nameof(Refused))]
    public void Valores_fora_do_esperado_recusam_todas_as_tarifas(string code, ChannelFeesRaw raw, decimal? gross)
    {
        var (snapshot, rejection) = ChannelFeesInput.Sanitize(raw, gross);
        snapshot.Should().BeNull();
        rejection!.Code.Should().Be(code);
    }

    [Fact]
    public void Sem_pedido_de_venda_o_total_nao_e_conferido()
    {
        var (snapshot, rejection) = ChannelFeesInput.Sanitize(Raw([Fee(ChannelFeeKinds.Commission, 30m)], total: null), null);
        rejection.Should().BeNull();
        snapshot!.Total.Should().Be(30m);
    }

    [Fact]
    public void Data_do_repasse_informada_depois_entrega_mais_prazo_e_por_fim_o_pagamento_a_confirmar()
    {
        ChannelPayoutDate.Choose(PaidOn.AddDays(10), PaidOn.AddDays(3), 7, PaidOn).Should().Be((PaidOn.AddDays(10), false), "a do canal vale primeiro");
        ChannelPayoutDate.Choose(null, PaidOn.AddDays(3), 7, PaidOn).Should().Be((PaidOn.AddDays(10), false), "entrega prevista mais o prazo da conta");
        ChannelPayoutDate.Choose(null, PaidOn.AddDays(3), null, PaidOn).Should().Be((PaidOn, true), "sem prazo na conta: a confirmar");
        ChannelPayoutDate.Choose(null, null, 7, PaidOn).Should().Be((PaidOn, true));
        ChannelPayoutDate.Choose(PaidOn.AddDays(-1), null, null, PaidOn).Should().Be((PaidOn, true), "antes do pagamento: descartada");
        ChannelPayoutDate.Choose(PaidOn.AddDays(ChannelPayoutDate.MaxDaysAhead + 1), null, null, PaidOn).Should().Be((PaidOn, true), "longe demais: descartada");
    }
}
