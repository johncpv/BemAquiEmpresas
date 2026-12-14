using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Application.Orders;
using BemAqui.Marketplaces.Domain;
using FluentAssertions;

namespace BemAqui.Integration.Tests.Marketplaces;

/// <summary>MKT-00j1, unidade: resolução de linha (caixa de 6, rateio do centavo), chave externa, saneamento das entradas, pendência e máscara do comprador.</summary>
public class ChannelOrderRulesTests
{
    private static readonly DateTimeOffset At = new(2026, 12, 8, 12, 0, 0, TimeSpan.Zero);

    private static ChannelOrderRaw Raw(string id = "123", string currency = "BRL", IReadOnlyList<ChannelOrderRawLine>? lines = null, decimal shipping = 0m, decimal? total = null,
        string? nickname = "APELIDO")
    {
        lines ??= [new ChannelOrderRawLine("L1", null, "Mesa", 2m, 50m, 100m)];
        return new ChannelOrderRaw(id, ChannelOrderStatus.Paid, ChannelOrderFulfillment.Seller, currency, "B1", nickname, lines, shipping, total ?? lines.Sum(l => l.LineTotal) + shipping,
            At, At, null, null, null, null, null);
    }

    // ---- MKT-00k1, revisão B4: origem desconhecida vira "sem origem"; datas do canal não ficam antes do pedido (nem o prazo antes da abertura).

    [Fact]
    public void Cancelamento_e_ocorrencia_saneiam_origem_e_datas()
    {
        var cancelled = Raw() with { Status = ChannelOrderStatus.Cancelled, CancelOrigin = (ChannelCancelOrigin)99, CancelledAt = At.AddDays(-3) };
        var (snapshot, _) = ChannelOrderInput.Sanitize(cancelled, "123");
        (snapshot!.CancelOrigin, snapshot.CancelledAt).Should().Be(((ChannelCancelOrigin?)null, (DateTimeOffset?)At), "origem fora do enum é nula e a data não fica antes do pedido");
        ChannelOrderInput.Sanitize(cancelled with { CancelOrigin = ChannelCancelOrigin.Buyer, CancelledAt = At.AddHours(1) }, "123").Snapshot!.CancelledAt.Should().Be(At.AddHours(1));

        var (incident, _) = ChannelIncidentInput.Sanitize(new ChannelIncidentRaw(ChannelIncidentKinds.Claim, "R1", "Open", null, null, At.AddDays(-5), null, At.AddDays(-6), null), At);
        (incident!.OpenedAt, incident.RespondBy).Should().Be((At, (DateTimeOffset?)At), "abertura não antes do pedido; prazo não antes da abertura");
        var (closed, _) = ChannelIncidentInput.Sanitize(new ChannelIncidentRaw(ChannelIncidentKinds.Claim, "R2", "Closed", null, null, At.AddHours(2), At.AddHours(1), null, null), At);
        closed!.ClosedAt.Should().Be(At.AddHours(2));
    }

    [Fact]
    public void Caixa_de_6_multiplica_a_quantidade_e_divide_o_preco_com_a_sobra_do_centavo_no_desconto()
    {
        var (quantity, unit, discount) = ChannelOrderLineMath.Resolve(1m, 6, 100m);
        (quantity, unit, discount).Should().Be((6m, 16.67m, 0.02m));
        (quantity * unit - discount).Should().Be(100m);

        ChannelOrderLineMath.Resolve(2m, 1, 199.98m).Should().Be((2m, 99.99m, 0m));
        FluentActions.Invoking(() => ChannelOrderLineMath.Resolve(1m, 0, 10m)).Should().Throw<ArgumentOutOfRangeException>();
    }

    [Fact]
    public void Chave_externa_leva_canal_conta_e_pedido_e_nunca_e_cortada()
    {
        ChannelOrderKey.Build("ord", "S1", "123").Should().Be("ord:S1:123");
        var longKey = ChannelOrderKey.Build("ord", new string('9', 40), new string('7', 40));
        ChannelOrderKey.Fits(longKey).Should().BeFalse();
        longKey.Length.Should().BeGreaterThan(ChannelOrderKey.Max);
    }

    [Theory]
    [InlineData("moeda")]
    [InlineData("negativo")]
    [InlineData("linhas")]
    [InlineData("soma")]
    [InlineData("id")]
    [InlineData("fracionado")]
    public void Entrada_malformada_e_recusada_inteira(string caso)
    {
        var raw = caso switch
        {
            "moeda" => Raw(currency: "USD"),
            "negativo" => Raw(lines: [new ChannelOrderRawLine("L1", null, null, 1m, -10m, -10m)]),
            "linhas" => Raw(lines: [.. Enumerable.Range(0, 201).Select(_ => new ChannelOrderRawLine("L1", null, null, 1m, 1m, 1m))]),
            "soma" => Raw(total: 150m),
            "id" => Raw(lines: [new ChannelOrderRawLine("L 1<", null, null, 1m, 1m, 1m)]),
            _ => Raw(lines: [new ChannelOrderRawLine("L1", null, null, 1.5m, 10m, 15m)]),
        };
        var (snapshot, rejection) = ChannelOrderInput.Sanitize(raw, "123");
        snapshot.Should().BeNull();
        rejection.Should().NotBeNull();
        rejection!.Message.Should().NotContain("APELIDO");
    }

    [Fact]
    public void Numero_diferente_do_pedido_e_recusado_e_texto_com_html_e_limpo()
    {
        ChannelOrderInput.Sanitize(Raw(id: "999"), "123").Rejection.Should().NotBeNull();
        var (snapshot, _) = ChannelOrderInput.Sanitize(Raw(lines: [new ChannelOrderRawLine("L1", null, "<b>Mesa</b>‮<script>", 1m, 10m, 10m)], nickname: "<i>APE</i>"), "123");
        snapshot!.Lines.Single().Title.Should().Be("Mesa");
        snapshot.BuyerNickname.Should().Be("APE");
        snapshot.Hash().Should().Be(ChannelOrderInput.Sanitize(Raw(lines: [new ChannelOrderRawLine("L1", null, "<b>Mesa</b>‮<script>", 1m, 10m, 10m)], nickname: "<i>APE</i>"), "123").Snapshot!.Hash());
    }

    [Fact]
    public void Tipo_de_pendencia_desconhecido_e_recusado_no_dominio()
    {
        FluentActions.Invoking(() => ChannelOrderPending.Open(Guid.NewGuid(), "Inventado", null, null, At)).Should().Throw<ArgumentOutOfRangeException>();
        ChannelOrderPendingKinds.IsKnown(ChannelOrderPendingKinds.SoldWithoutStock).Should().BeTrue();
    }

    [Fact]
    public void Comprador_sai_mascarado_e_o_dado_do_canal_nao_aparece_no_texto_do_objeto()
    {
        ChannelOrderService.MaskNickname("COMPRADOR").Should().Be("CO***");
        ChannelOrderService.MaskNickname(null).Should().BeNull();
        new ChannelBuyerData("B1", "APE", "Nome Completo", "52998224725", new ChannelBuyerAddressData("01001000", "Rua X", "10", null, "Centro", "São Paulo", "SP", "3550308"), "11999998888", "a@b.c")
            .ToString().Should().NotContainAny("Nome Completo", "52998224725", "Rua X", "APE", "01001000", "11999998888", "a@b.c");
    }

    [Fact]
    public void Cupom_ate_o_valor_dos_itens_vira_desconto_e_total_zero_e_recusado()
    {
        var (coupon, rejected) = ChannelOrderInput.Sanitize(Raw(shipping: 10m, total: 90m), "123");
        rejected.Should().BeNull();
        coupon!.OrderDiscount.Should().Be(20m, "itens 100 + frete 10 − total 90");

        ChannelOrderInput.Sanitize(Raw(total: 0m), "123").Rejection!.Code.Should().Be("order_total_zero");
        ChannelOrderInput.Sanitize(Raw(lines: [new ChannelOrderRawLine("L1", null, null, 1m, 0m, 0m)]), "123").Rejection!.Code.Should().Be("order_total_zero");
        ChannelOrderInput.Sanitize(Raw(shipping: 10m, total: 5m), "123").Rejection!.Code.Should().Be("order_total_mismatch", "o desconto passa do valor dos itens");
        ChannelOrderInput.Sanitize(Raw(shipping: 10_000_000m), "123").Rejection.Should().NotBeNull("frete acima do teto do Vendas");
        ChannelOrderInput.Sanitize(Raw(lines: [new ChannelOrderRawLine("L1", null, null, 1_000_000m, 1m, 1_000_000m)]), "123").Rejection.Should().NotBeNull("quantidade acima do teto do Vendas");
    }

    [Fact]
    public void Texto_do_retrato_e_da_resposta_nao_leva_o_comprador()
    {
        var raw = Raw(nickname: "APELIDOX");
        raw.ToString().Should().NotContainAny("APELIDOX", "B1");
        ChannelOrderInput.Sanitize(raw, "123").Snapshot!.ToString().Should().NotContainAny("APELIDOX", "B1");
    }

    [Theory]
    [InlineData(null, 0, null)]
    [InlineData("abc", 0, "abc")]
    [InlineData("3|abc", 3, "abc")]
    [InlineData("x|abc", 0, "x|abc")]
    public void Posicao_da_varredura_guarda_as_paginas_lidas(string? stored, int pages, string? position) =>
        OrdersSweepExecutor.ReadRun(stored).Should().Be((pages, position));

    // ---- MKT-00j2: mapa das pendências e das saídas, carrinho, dado fiscal do comprador, prazo e aviso agrupado.

    [Theory]
    [InlineData(ChannelOrderPendingKinds.AwaitingLink, false, "link")]
    [InlineData(ChannelOrderPendingKinds.AwaitingLink, true, "link,use_generic")]
    [InlineData(ChannelOrderPendingKinds.SoldWithoutStock, false, "adjust_stock,buy,reserve_other,cancel_in_channel,done,view_order")]
    [InlineData(ChannelOrderPendingKinds.SoldBelowMinimum, false, "mark_seen,price_table,view_order")]
    [InlineData(ChannelOrderPendingKinds.BuyerDataMissing, false, "complete_buyer,view_order")]
    [InlineData(ChannelOrderPendingKinds.CartChanged, false, "view_order")]
    [InlineData(ChannelOrderPendingKinds.SalesDiverged, false, "view_order")]
    [InlineData(ChannelOrderPendingKinds.MixedFulfillment, false, "new_sales_order,view_order")]
    [InlineData(ChannelOrderPendingKinds.GenericLine, false, "adjust_stock,view_order")]
    public void Toda_pendencia_tem_saida(string kind, bool genericOn, string actions) =>
        string.Join(",", ChannelOrderPendingService.Actions(kind, genericOn, true)).Should().Be(actions);

    [Fact]
    public void So_informativa_tem_marcar_como_visto_e_so_a_do_canal_tem_ja_fiz()
    {
        // Revisão M3: só o abaixo do mínimo (e o estorno no repasse, MKT-00m1) some com "Marcar como visto"; carrinho mudou e diferença do pedido de venda fecham com o pedido de venda cancelado.
        ChannelOrderPendingKinds.Informative.Should().BeEquivalentTo([ChannelOrderPendingKinds.SoldBelowMinimum, ChannelOrderPendingKinds.PayoutRefund, ChannelOrderPendingKinds.DuplicateInvoice]);
        ChannelOrderPendingKinds.ClosedBySalesCancel.Should().Contain([ChannelOrderPendingKinds.CartChanged, ChannelOrderPendingKinds.SalesDiverged, ChannelOrderPendingKinds.CancelledInChannel,
            ChannelOrderPendingKinds.PartialCancellation, ChannelOrderPendingKinds.CancelOrReturnInvoice]);
        ChannelOrderPendingKinds.ClosedBySalesCancel.Should().NotContain(ChannelOrderPendingKinds.CancelInChannel, "MKT-00k1 CA 12: cancelar no ERP abre a tarefa, não a fecha");
        ChannelOrderPendingKinds.MirrorOnly.Should().Contain(ChannelOrderPendingKinds.MixedFulfillment);
        ChannelOrderPendingKinds.ChannelExit.Should().BeEquivalentTo([ChannelOrderPendingKinds.SoldWithoutStock, ChannelOrderPendingKinds.CancelInChannel, ChannelOrderPendingKinds.InvoiceCancelled, ChannelOrderPendingKinds.InvoiceInChannel]);
        ChannelOrderPendingKinds.MirrorOnly.Should().NotContain([ChannelOrderPendingKinds.SoldWithoutStock, ChannelOrderPendingKinds.BuyerDataMissing]);
    }

    [Fact]
    public void Carrinho_junta_as_linhas_frete_uma_vez_e_o_comprador_do_primeiro_membro()
    {
        static ChannelOrderSnapshot Member(string id, ChannelOrderStatus status, decimal shipping, string? buyer) => new(
            id, status, ChannelOrderFulfillment.Seller, buyer, "APE", 100m, shipping, 100m + shipping, DateTimeOffset.UnixEpoch, null, null, "C1", ["1", "2", "3"], null, null,
            [new ChannelOrderLineSnapshot("L" + id, null, "t", 1m, 100m, 100m)]);
        var cart = ChannelOrderCart.Merge("C1", [Member("2", ChannelOrderStatus.Paid, 15m, "B2"), Member("1", ChannelOrderStatus.PendingPayment, 15m, null), Member("3", ChannelOrderStatus.Paid, 10m, "B3")]);
        cart.ExternalId.Should().Be("C1");
        cart.Lines.Should().HaveCount(3);
        cart.ShippingAmount.Should().Be(15m, "o frete uma vez");
        cart.CartMembers.Should().Equal("1", "2", "3");
        cart.Status.Should().Be(ChannelOrderStatus.PendingPayment, "o carrinho só é pago quando todos estão");
    }

    [Fact]
    public void Carrinho_tira_o_pedido_cancelado_das_linhas_e_dos_valores_e_o_hash_muda_com_a_situacao()
    {
        static ChannelOrderSnapshot Member(string id, ChannelOrderStatus status, ChannelOrderFulfillment fulfillment = ChannelOrderFulfillment.Seller) => new(
            id, status, fulfillment, "B", "APE", 100m, 15m, 115m, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, null, "C1", ["1", "2"], null, null,
            [new ChannelOrderLineSnapshot("L" + id, null, "t", 1m, 100m, 100m)]);
        var live = ChannelOrderCart.Merge("C1", [Member("1", ChannelOrderStatus.Paid), Member("2", ChannelOrderStatus.Paid)]);
        var oneCancelled = ChannelOrderCart.Merge("C1", [Member("1", ChannelOrderStatus.Paid), Member("2", ChannelOrderStatus.Cancelled)]);
        (oneCancelled.Lines.Count, oneCancelled.ItemsTotal, oneCancelled.Total, oneCancelled.Status).Should().Be((1, 100m, 115m, ChannelOrderStatus.Paid));
        oneCancelled.MemberStates.Should().ContainEquivalentOf(new ChannelCartMemberState("2", ChannelOrderStatus.Cancelled, 115m));
        oneCancelled.Hash().Should().NotBe(live.Hash());
        ChannelOrderCart.Merge("C1", [Member("1", ChannelOrderStatus.Cancelled), Member("2", ChannelOrderStatus.Cancelled)]).Status.Should().Be(ChannelOrderStatus.Cancelled);

        // Revisão M2: envio misto nunca escolhe um dos dois.
        ChannelOrderCart.Merge("C1", [Member("1", ChannelOrderStatus.Paid), Member("2", ChannelOrderStatus.Paid, ChannelOrderFulfillment.Channel)]).Fulfillment
            .Should().Be(ChannelOrderFulfillment.Mixed);
        // Revisão B2: a presença do documento entra no hash; o valor não.
        var withDoc = live with { Buyer = new ChannelBuyerSnapshot("Nome", "52998224725", null, null, null, null, null, null, null, null) };
        withDoc.Hash().Should().NotBe(live.Hash());
        (withDoc with { Buyer = withDoc.Buyer! with { Document = "11144477735" } }).Hash().Should().Be(withDoc.Hash());
        // Revisão B1: mais de 200 linhas recusa o carrinho.
        var big = Member("1", ChannelOrderStatus.Paid) with { Lines = [.. Enumerable.Range(0, 201).Select(i => new ChannelOrderLineSnapshot("L" + i, null, "t", 1m, 1m, 1m))] };
        ChannelOrderCart.Check([big]).Should().NotBeNull();
        ChannelOrderCart.Check([Member("1", ChannelOrderStatus.Paid)]).Should().BeNull();
    }

    [Fact]
    public void Tarifas_do_carrinho_somam_por_pedido_sem_virar_tarifa_repetida()
    {
        var one = new ChannelFeesData("BRL", 100m, [new ChannelFeeData(ChannelFeeKinds.Commission, 12m, ChannelFeeDirection.Charge, ChannelFeeSource.OrderResource)]);
        var two = new ChannelFeesData("BRL", 100m, [new ChannelFeeData(ChannelFeeKinds.Commission, 13m, ChannelFeeDirection.Charge, ChannelFeeSource.OrderResource)]);
        var merged = ChannelFeesCart.Combine([("1", one), ("2", two)], 200m);
        merged.Fees.Select(f => f.ExternalRef).Should().Equal("1:Commission", "2:Commission");
        merged.OrderTotal.Should().Be(200m);
        var (snapshot, rejection) = ChannelFeesInput.Sanitize(new ChannelFeesRaw(merged.Currency, merged.OrderTotal,
            [.. merged.Fees.Select(f => new ChannelFeeRaw(f.Kind, f.Amount, f.Direction, f.Source, f.ExternalRef))], null, null), 200m);
        rejection.Should().BeNull();
        snapshot!.Total.Should().Be(25m);
    }

    [Fact]
    public void Dado_fiscal_do_comprador_sem_documento_valido_nao_entra_e_nunca_aparece_no_texto()
    {
        ChannelOrderInput.Buyer(new ChannelBuyerSnapshot("Nome", "12345678900", null, null, null, null, null, null, null, null)).Should().BeNull();
        var ok = ChannelOrderInput.Buyer(new ChannelBuyerSnapshot("Nome <b>", "529.982.247-25", "01001-000", "Rua", "1", null, "Centro", "São Paulo", "SP", "3550308"));
        ok!.Document.Should().Be("52998224725");
        ok.Name.Should().NotContain("<");
        ok.ToString().Should().NotContainAny("Nome", "52998224725", "Rua");
        new BemAqui.Parties.Contracts.ChannelBuyerFiscal("Nome", "52998224725", null, "Rua", null, null, null, "São Paulo", "SP", null).ToString()
            .Should().NotContainAny("Nome", "52998224725", "Rua");
    }

    [Fact]
    public void Prazo_e_aviso_agrupado_em_texto_de_tela()
    {
        ChannelOrderFollowUp.ShipByText(new DateTimeOffset(2026, 12, 5, 17, 0, 0, TimeSpan.Zero)).Should().Be("Despachar até 05/12 às 14h");
        ChannelOrderFollowUp.ShipByText(new DateTimeOffset(2026, 12, 5, 17, 30, 0, TimeSpan.Zero)).Should().Be("Despachar até 05/12 às 14h30");
        ChannelOrderNeedsActionConsumer.Title(ChannelOrderPendingKinds.AwaitingLink, 5).Should().Be("5 pedidos aguardando vínculo");
        ChannelOrderNeedsActionConsumer.Title(ChannelOrderPendingKinds.AwaitingLink, 1).Should().Be("1 pedido aguardando vínculo");
    }
}
