using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Application.Links;
using BemAqui.Marketplaces.Domain;
using BemAqui.Marketplaces.Infrastructure.Connectors;
using BemAqui.Marketplaces.Infrastructure.Connectors.MercadoLivre;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace BemAqui.Integration.Tests.Marketplaces;

/// <summary>
/// MKT-01e, contrato do conector do Mercado Livre sobre respostas montadas (sem banco): pedido simples e com variação (CA 2 e 7), situações (CA 3), pagamentos (CA 4),
/// descontos (CA 5), envio por tipo (CA 6), carrinho e chave (CA 8 e 10), faturamento (CA 13 a 15), varredura (CA 16), erros (CA 17), vendedor trocado (CA 18),
/// respostas malformadas (CA 19), link e hosts (CA 20), dado pessoal fora do log e do texto (CA 21) e só leitura (CA 22).
/// </summary>
public class MercadoLivreOrderRulesTests
{
    private const string Seller = "123456789";

    private readonly FakeMercadoLivre _fake = new();

    private MercadoLivreConnector Connector() => new(new HandlerHttpClientFactory(_fake.Handler()));

    private static ChannelCall Call(string seller = Seller) =>
        new(new ChannelAccountRef(Guid.NewGuid(), seller), new BearerCanary("APP_USR-EXEMPLO-ACESSO-ml01e"), MercadoLivreLimits.Defaults);

    /// <summary>Pedido montado no canal falso, com envio e faturamento de pessoa; devolve o id.</summary>
    private long Order(JsonObject[] items, string status = "paid", decimal shipping = 0m, JsonObject[]? payments = null, string logistic = "drop_off",
        string shipStatus = "handling", long? pack = null, bool billing = true)
    {
        var id = FakeMercadoLivre.NewOrderId();
        var shipment = FakeMercadoLivre.NewOrderId();
        _fake.Orders[Key(id)] = FakeMercadoLivre.OrderJson(id, Seller, items, status, shipping, pack, shipment, payments);
        _fake.Shipments[Key(shipment)] = FakeMercadoLivre.ShipmentJson(shipment, logistic, shipStatus);
        if (billing)
        {
            _fake.Billings[Key(id)] = FakeMercadoLivre.BillingJson(BuyerDocs.Cpf());
        }

        return id;
    }

    private static string Key(long id) => id.ToString(System.Globalization.CultureInfo.InvariantCulture);

    private async Task<ChannelOrderData> GetAsync(long id)
    {
        var result = await Connector().GetOrderAsync(Call(), Key(id));
        result.IsSuccess.Should().BeTrue(result.Error?.ToString());
        return result.Value;
    }

    // ---- CA 2 e 7: pedido simples, com variação, no tipo neutro

    [Fact]
    public async Task Pedido_simples_com_variacao_vira_o_tipo_neutro_com_os_ids_do_anuncio()
    {
        var id = Order([FakeMercadoLivre.OrderItem("MLB1000000101", 2, 59.9m, variation: 17000000001), FakeMercadoLivre.OrderItem("MLB1000000102", 1, 100m)], shipping: 20m);
        var data = await GetAsync(id);

        (data.ExternalId, data.SellerId, data.Status, data.Fulfillment, data.Currency).Should().Be((Key(id), Seller, ChannelOrderStatus.Paid, ChannelOrderFulfillment.Seller, "BRL"));
        data.Lines.Should().BeEquivalentTo(
            [new ChannelOrderLineData("MLB1000000101", "17000000001", "Mesa de exemplo", 2, 59.9m, 119.8m), new ChannelOrderLineData("MLB1000000102", null, "Mesa de exemplo", 1, 100m, 100m)],
            o => o.WithStrictOrdering());
        (data.ShippingAmount, data.Total, data.PaidAmount).Should().Be((20m, 239.8m, 239.8m));
        (data.Buyer.ExternalId, data.Buyer.Nickname).Should().Be(("900000001", "COMPRADOR0001"));
        data.PaidAt.Should().Be(DateTimeOffset.Parse("2026-12-10T13:05:00Z", System.Globalization.CultureInfo.InvariantCulture));
        (data.ShipmentMode, data.ShipmentStatus, data.CartId, data.CartMembers, data.Notes).Should().Be(("drop_off", "handling", (string?)null, (IReadOnlyList<string>?)null, (IReadOnlyList<ChannelOrderNote>?)null));
        data.ShipBy.Should().Be(DateTimeOffset.Parse("2026-12-12T21:00:00Z", System.Globalization.CultureInfo.InvariantCulture));

        // CA 22: só leitura (pedido, envio e faturamento), sempre com o autenticador da conta.
        _fake.Calls.Should().OnlyContain(c => c.Method == HttpMethod.Get && c.Authorization == "Bearer APP_USR-EXEMPLO-ACESSO-ml01e");
        _fake.Calls.Select(c => c.Uri.AbsolutePath).Should().BeEquivalentTo(["/orders/" + id, "/shipments/" + _fake.Orders[Key(id)]["shipping"]!["id"]!.ToString(), "/orders/" + id + "/billing_info"]);
    }

    // ---- CA 3: situações, com uma inventada

    [Theory]
    [InlineData("paid", ChannelOrderStatus.Paid)]
    [InlineData("partially_refunded", ChannelOrderStatus.Paid)]
    [InlineData("confirmed", ChannelOrderStatus.PendingPayment)]
    [InlineData("payment_required", ChannelOrderStatus.PendingPayment)]
    [InlineData("payment_in_process", ChannelOrderStatus.PendingPayment)]
    [InlineData("partially_paid", ChannelOrderStatus.PendingPayment)]
    [InlineData("cancelled", ChannelOrderStatus.Cancelled)]
    [InlineData("invalid", ChannelOrderStatus.Cancelled)]
    [InlineData("situacao_inventada", ChannelOrderStatus.PendingPayment)]
    public async Task Situacao_do_canal_vira_a_neutra_e_a_desconhecida_nunca_e_paga(string code, ChannelOrderStatus expected)
    {
        var data = await GetAsync(Order([FakeMercadoLivre.OrderItem("MLB1000000103", 1, 50m)], status: code));
        data.Status.Should().Be(expected);
        if (code == "situacao_inventada")
        {
            data.Notes.Should().ContainSingle().Which.Should().Be(new ChannelOrderNote(ChannelOrderNoteKinds.UnknownStatus, code));
            data.PaidAt.Should().BeNull("situação desconhecida nunca vira pago");
        }
    }

    [Fact]
    public async Task Cancelado_traz_quem_cancelou_e_quando()
    {
        var id = Order([FakeMercadoLivre.OrderItem("MLB1000000104", 1, 50m)], status: "cancelled");
        _fake.Orders[Key(id)]["cancel_detail"] = new JsonObject { ["group"] = "buyer", ["requested_by"] = "buyer", ["date"] = "2026-12-11T09:00:00.000-03:00" };
        var data = await GetAsync(id);
        (data.Status, data.CancelOrigin).Should().Be((ChannelOrderStatus.Cancelled, ChannelCancelOrigin.Buyer));
        data.CancelledAt.Should().Be(DateTimeOffset.Parse("2026-12-11T12:00:00Z", System.Globalization.CultureInfo.InvariantCulture));
    }

    // ---- CA 4: mais de um pagamento e pagamento aprovado em parte

    [Fact]
    public async Task So_e_pago_quando_os_aprovados_cobrem_o_total_e_o_pago_e_a_soma_dos_aprovados()
    {
        var two = await GetAsync(Order([FakeMercadoLivre.OrderItem("MLB1000000105", 1, 100m)], shipping: 10m,
            payments: [FakeMercadoLivre.Payment(60m, 10m), FakeMercadoLivre.Payment(40m)]));
        (two.Status, two.PaidAmount, two.Total).Should().Be((ChannelOrderStatus.Paid, 110m, 110m));

        var part = await GetAsync(Order([FakeMercadoLivre.OrderItem("MLB1000000106", 1, 100m)],
            payments: [FakeMercadoLivre.Payment(60m), FakeMercadoLivre.Payment(40m, status: "pending")]));
        (part.Status, part.PaidAmount, part.PaidAt).Should().Be((ChannelOrderStatus.PendingPayment, 60m, (DateTimeOffset?)null), "o aprovado não cobre o total");
    }

    // ---- CA 5: desconto do vendedor e cupom do canal

    [Fact]
    public async Task Desconto_do_vendedor_vira_desconto_do_pedido_e_o_cupom_sem_financiador_reduz_a_receita_com_aviso()
    {
        // Desconto do vendedor: preço cheio 120, vendido por 100. A linha leva o cheio e o total o de venda (a base lê 20 de desconto).
        var seller = await GetAsync(Order([FakeMercadoLivre.OrderItem("MLB1000000107", 1, 100m, fullPrice: 120m)], shipping: 15m));
        seller.Lines.Single().Should().Be(new ChannelOrderLineData("MLB1000000107", null, "Mesa de exemplo", 1, 120m, 120m));
        (seller.Total, seller.ShippingAmount).Should().Be((115m, 15m));
        (seller.Lines.Sum(l => l.LineTotal) + seller.ShippingAmount - seller.Total).Should().Be(20m, "o desconto do pedido é o do vendedor");
        seller.Notes.Should().BeNull();

        // Revisão M2: cupom de 10 sem saber quem financia. O comprador paga 90; o total fica 90 (o cupom é desconto do pedido, receita menor) e o pedido é pago,
        // com a observação para a saúde. Se for do canal, o repasse corrige.
        var coupon = await GetAsync(Order([FakeMercadoLivre.OrderItem("MLB1000000108", 1, 100m)], payments: [FakeMercadoLivre.Payment(100m, coupon: 10m)]));
        (coupon.Status, coupon.Total, coupon.PaidAmount).Should().Be((ChannelOrderStatus.Paid, 90m, 90m));
        coupon.Lines.Single().UnitPrice.Should().Be(100m);
        coupon.Notes.Should().ContainSingle(n => n.Kind == ChannelOrderNoteKinds.CouponUnconfirmed);
    }

    // ---- Revisão M1: frete de mais de um pagamento

    [Fact]
    public async Task Frete_e_o_maior_dos_pagamentos_aprovados_nunca_a_soma_e_pagamento_pendente_nao_conta()
    {
        // Pix pendente com o frete e cartão aprovado com o mesmo frete: o frete é 15, não 30.
        var pending = await GetAsync(Order([FakeMercadoLivre.OrderItem("MLB1000000130", 1, 100m)],
            payments: [FakeMercadoLivre.Payment(100m, 15m, status: "pending"), FakeMercadoLivre.Payment(100m, 15m)]));
        (pending.Status, pending.ShippingAmount, pending.Total).Should().Be((ChannelOrderStatus.Paid, 15m, 115m));

        // Dois aprovados dividindo o pedido, os dois com o frete: o frete é o maior, uma vez.
        var split = await GetAsync(Order([FakeMercadoLivre.OrderItem("MLB1000000131", 1, 100m)],
            payments: [FakeMercadoLivre.Payment(60m, 15m), FakeMercadoLivre.Payment(40m, 15m)]));
        (split.ShippingAmount, split.Total, split.Status).Should().Be((15m, 115m, ChannelOrderStatus.Paid));
    }

    // ---- Revisão M3: devolução parcial, estorno e cancelamento pedido

    [Fact]
    public async Task Devolucao_parcial_e_estorno_viram_ocorrencias_e_cancelamento_pedido_vira_aviso()
    {
        var refund = FakeMercadoLivre.Payment(100m);
        refund["transaction_amount_refunded"] = 30m;
        var partial = Order([FakeMercadoLivre.OrderItem("MLB1000000132", 2, 50m)], status: "partially_refunded", payments: [refund]);
        var data = await GetAsync(partial);
        data.Status.Should().Be(ChannelOrderStatus.Paid);
        data.Incidents.Should().ContainSingle().Which.Should().Match<ChannelIncidentData>(i =>
            i.Kind == ChannelIncidentKinds.PartialCancellation && i.ExternalId == "refund-" + Key(partial) && i.Amount == 30m && i.Status == "Closed");

        var chargedBack = FakeMercadoLivre.Payment(100m, status: "charged_back");
        var withChargeback = await GetAsync(Order([FakeMercadoLivre.OrderItem("MLB1000000133", 1, 100m)], payments: [FakeMercadoLivre.Payment(100m), chargedBack]));
        withChargeback.Incidents.Should().ContainSingle().Which.Should().Match<ChannelIncidentData>(i =>
            i.Kind == ChannelIncidentKinds.Chargeback && i.ExternalId == chargedBack["id"]!.ToString() && i.Amount == 100m && i.Status == "Open");

        var cancel = await GetAsync(Order([FakeMercadoLivre.OrderItem("MLB1000000134", 1, 100m)], status: "pending_cancel"));
        cancel.Status.Should().Be(ChannelOrderStatus.Paid);
        cancel.Notes.Should().Contain(n => n.Kind == ChannelOrderNoteKinds.PendingCancel);
    }

    // ---- Revisão B1 e B2: valores fora da faixa e pagamento em outra moeda

    [Fact]
    public async Task Valor_fora_da_faixa_e_recusado_e_pagamento_em_outra_moeda_nao_paga()
    {
        foreach (var (field, value) in new (string, JsonNode)[] { ("quantity", 1.5m), ("quantity", 10_000_000), ("unit_price", 79_000_000_000_000_000_000_000_000m) })
        {
            var id = Order([FakeMercadoLivre.OrderItem("MLB1000000135", 1, 10m)]);
            var bad = _fake.Orders[Key(id)].DeepClone().AsObject();
            bad["order_items"]![0]![field] = value.DeepClone();
            _fake.Forced["/orders/" + id] = (HttpStatusCode.OK, bad.ToJsonString());
            (await Connector().GetOrderAsync(Call(), Key(id))).Error.Should().BeOfType<ConnectorError.RejectedError>(field + " fora da faixa");
        }

        var usd = FakeMercadoLivre.Payment(100m);
        usd["currency_id"] = "USD";
        var other = await GetAsync(Order([FakeMercadoLivre.OrderItem("MLB1000000136", 1, 100m)], payments: [usd]));
        (other.Status, other.PaidAmount).Should().Be((ChannelOrderStatus.PendingPayment, 0m));
        other.Notes.Should().Contain(new ChannelOrderNote(ChannelOrderNoteKinds.PaymentOtherCurrency, "USD"));
    }

    // ---- Revisão M4 e M7: leitura leve do membro e 403 fora do pedido

    [Fact]
    public async Task Membro_do_carrinho_e_lido_so_pelo_pedido_e_403_fora_do_pedido_nao_some_com_ele()
    {
        var pack = FakeMercadoLivre.NewOrderId();
        var member = Order([FakeMercadoLivre.OrderItem("MLB1000000137", 1, 10m)], pack: pack);
        var before = _fake.Calls.Count;
        var light = await Connector().GetCartMemberAsync(Call(), Key(member));
        light.IsSuccess.Should().BeTrue(light.Error?.ToString());
        (light.Value.CartId, light.Value.Buyer.Document, light.Value.Notes).Should().Be(("pack-" + pack, (string?)null, (IReadOnlyList<ChannelOrderNote>?)null),
            "o membro leva só a chave do carrinho; o faturamento não é lido");
        _fake.Calls.Skip(before).Select(c => c.Uri.AbsolutePath).Should().Equal("/orders/" + member);
        Connector().CartMemberCalls.Should().Be(1);

        var other = FakeMercadoLivre.NewOrderId();
        _fake.Orders[Key(other)] = FakeMercadoLivre.OrderJson(other, "987654321", [FakeMercadoLivre.OrderItem("MLB1000000137", 1, 10m)]);
        (await Connector().GetCartMemberAsync(Call(), Key(other))).Error.Should().BeOfType<ConnectorError.NotFoundError>("membro de outro vendedor fica de fora");

        var shipped = Order([FakeMercadoLivre.OrderItem("MLB1000000138", 1, 10m)]);
        var shipmentId = _fake.Orders[Key(shipped)]["shipping"]!["id"]!.ToString();
        _fake.Forced["/shipments/" + shipmentId] = (HttpStatusCode.Forbidden, """{"message":"forbidden"}""");
        (await Connector().GetOrderAsync(Call(), Key(shipped))).Error.Should().BeOfType<ConnectorError.RejectedError>()
            .Which.Code.Should().Be(MercadoLivreConnector.ForbiddenCode, "403 no envio não vira pedido inexistente");
    }

    // ---- Revisão M5: teto de deslocamento da varredura

    [Fact]
    public async Task No_teto_de_deslocamento_a_varredura_estreita_pela_criacao_em_vez_de_parar()
    {
        var created = new DateTimeOffset(2026, 12, 10, 13, 0, 0, TimeSpan.Zero);
        var page = new JsonObject
        {
            ["results"] = new JsonArray(Enumerable.Range(0, 50).Select(i => (JsonNode)new JsonObject
            {
                ["id"] = 2_000_000_000_000L + i, ["date_created"] = created.AddSeconds(i).ToString("yyyy-MM-dd'T'HH:mm:ss.fffzzz", System.Globalization.CultureInfo.InvariantCulture),
            }).ToArray()),
            ["paging"] = new JsonObject { ["total"] = 25_000 },
        };
        _fake.Forced["/orders/search"] = (HttpStatusCode.OK, page.ToJsonString());
        var connector = Connector();
        var since = created.AddDays(-1);
        var last = await connector.ListOrdersAsync(Call(), since, MercadoLivreOrders.Cursor(MercadoLivreLimits.OrderSearchMaxOffset - 50));
        var next = last.Value.NextCursor;
        next.Should().Be(MercadoLivreOrders.Cursor(created.AddSeconds(49), 0), "no teto, recomeça com o piso de criação no último lido");

        var narrowed = await connector.ListOrdersAsync(Call(), since, next);
        narrowed.IsSuccess.Should().BeTrue();
        _fake.Calls.Last().Uri.Query.Should().Contain("order.date_created.from=").And.Contain("offset=0");
        narrowed.Value.NextCursor.Should().Be(MercadoLivreOrders.Cursor(created.AddSeconds(49), 50));

        MercadoLivreOrders.NextCursor(new MercadoLivreOrders.SearchPosition(created.AddSeconds(49), MercadoLivreLimits.OrderSearchMaxOffset - 50), 50, 25_000, created.AddSeconds(49))
            .Should().BeNull("sem avanço do piso, não gira em falso");
        MercadoLivreOrders.ParseCursor("c:abc:o:0").Should().BeNull();
    }

    // ---- CA 6: envio por tipo

    [Theory]
    [InlineData("drop_off", "ready_to_ship", ChannelOrderFulfillment.Seller, ChannelOrderStatus.ReadyToShip, "Mercado Envios (agência)")]
    [InlineData("cross_docking", "shipped", ChannelOrderFulfillment.Seller, ChannelOrderStatus.Shipped, "Mercado Envios Coleta")]
    [InlineData("self_service", "delivered", ChannelOrderFulfillment.Seller, ChannelOrderStatus.Delivered, "Mercado Envios Flex")]
    [InlineData("fulfillment", "handling", ChannelOrderFulfillment.Channel, ChannelOrderStatus.Paid, "Mercado Envios Full")]
    public async Task Envio_traz_o_tipo_a_situacao_e_o_nome_em_portugues(string logistic, string status, ChannelOrderFulfillment fulfillment, ChannelOrderStatus order, string name)
    {
        var data = await GetAsync(Order([FakeMercadoLivre.OrderItem("MLB1000000109", 1, 80m)], logistic: logistic, shipStatus: status));
        (data.Fulfillment, data.Status, data.ShipmentMode).Should().Be((fulfillment, order, logistic));
        Connector().ShipmentModeName(data.ShipmentMode).Should().Be(name);
        MercadoLivreOrders.ShipmentModes[logistic].Kind.Should().Be(logistic == "fulfillment" ? MercadoLivreOrders.ShipmentKinds.ChannelCenter : MercadoLivreOrders.ShipmentKinds.ChannelLabel);
    }

    [Fact]
    public async Task Envio_que_falha_faz_a_releitura_tentar_de_novo_em_vez_de_adivinhar_o_centro_do_canal()
    {
        var id = Order([FakeMercadoLivre.OrderItem("MLB1000000110", 1, 80m)]);
        _fake.Forced["/shipments/" + _fake.Orders[Key(id)]["shipping"]!["id"]] = (HttpStatusCode.ServiceUnavailable, "{}");
        (await Connector().GetOrderAsync(Call(), Key(id))).Error.Should().BeOfType<ConnectorError.TransientError>();
    }

    // ---- CA 8 e 10: carrinho e chave

    [Fact]
    public async Task Pedido_de_carrinho_traz_a_chave_do_tipo_e_os_membros_e_o_pacote_de_um_so_pedido_e_avulso()
    {
        var pack = FakeMercadoLivre.NewOrderId();
        var a = Order([FakeMercadoLivre.OrderItem("MLB1000000111", 1, 30m)], pack: pack);
        var b = FakeMercadoLivre.NewOrderId();
        var c = FakeMercadoLivre.NewOrderId();
        _fake.Packs[Key(pack)] = FakeMercadoLivre.PackJson(pack, a, b, c);
        var data = await GetAsync(a);
        data.CartId.Should().Be("pack-" + pack);
        data.CartMembers.Should().BeEquivalentTo([Key(a), Key(b), Key(c)]);

        var single = FakeMercadoLivre.NewOrderId();
        var alone = Order([FakeMercadoLivre.OrderItem("MLB1000000112", 1, 30m)], pack: single);
        _fake.Packs[Key(single)] = FakeMercadoLivre.PackJson(single, alone);
        (await GetAsync(alone)).CartId.Should().BeNull("pacote com um pedido é o próprio pedido (F15)");

        var connector = Connector();
        connector.DisplayOrderNumber("pack-" + pack).Should().Be(Key(pack));
        connector.DisplayOrderNumber(Key(a)).Should().Be(Key(a));
        ChannelValues.IsExternalId(data.CartId).Should().BeTrue();
        // A chave do carrinho nunca colide com a do pedido de mesmo número e cabe nos 80 caracteres, com o maior vendedor e o maior id.
        ChannelOrderKey.Build(MercadoLivreConnector.ChannelCode, Seller, "pack-" + Key(pack)).Should().NotBe(ChannelOrderKey.Build(MercadoLivreConnector.ChannelCode, Seller, Key(pack)));
        ChannelOrderKey.Fits(ChannelOrderKey.Build(MercadoLivreConnector.ChannelCode, new string('9', 20), "pack-" + new string('9', 20))).Should().BeTrue();
    }

    [Fact]
    public async Task Carrinho_que_nao_contem_o_pedido_e_recusado()
    {
        var pack = FakeMercadoLivre.NewOrderId();
        var a = Order([FakeMercadoLivre.OrderItem("MLB1000000113", 1, 30m)], pack: pack);
        _fake.Packs[Key(pack)] = FakeMercadoLivre.PackJson(FakeMercadoLivre.NewOrderId(), FakeMercadoLivre.NewOrderId());
        (await Connector().GetOrderAsync(Call(), Key(a))).Error.Should().BeOfType<ConnectorError.RejectedError>()
            .Which.Code.Should().Be(ConnectorGuard.InvalidValueCode);
    }

    // ---- CA 13 a 15: faturamento do comprador

    [Fact]
    public async Task Faturamento_de_pessoa_e_de_empresa_chega_so_com_nome_documento_e_endereco_fiscal()
    {
        var cpf = BuyerDocs.Cpf();
        var person = Order([FakeMercadoLivre.OrderItem("MLB1000000114", 1, 30m)]);
        _fake.Billings[Key(person)] = FakeMercadoLivre.BillingJson(cpf);
        var p = (await GetAsync(person)).Buyer;
        (p.Name, p.Document, p.Phone, p.Email).Should().Be(("Fulano De Tal", cpf, (string?)null, (string?)null));
        p.Address.Should().Be(new ChannelBuyerAddressData("01310100", "Rua Fiscal de Exemplo", "100", "Sala 1", "Centro", "São Paulo", "SP", null));

        var cnpj = BuyerDocs.Cnpj();
        var company = Order([FakeMercadoLivre.OrderItem("MLB1000000115", 1, 30m)]);
        _fake.Billings[Key(company)] = FakeMercadoLivre.BillingJson(cnpj, company: true, stateCode: null, stateName: "Minas Gerais");
        var c = (await GetAsync(company)).Buyer;
        (c.Name, c.Document, c.Address!.State).Should().Be(("Empresa Exemplo Ltda", cnpj, "MG"));
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, "{}")]
    [InlineData(HttpStatusCode.Forbidden, "{}")]
    [InlineData(HttpStatusCode.InternalServerError, "{}")]
    [InlineData(HttpStatusCode.OK, "{\"billing_info\":{}}")]
    [InlineData(HttpStatusCode.OK, "nao e json")]
    public async Task Faturamento_indisponivel_nao_barra_o_pedido_e_marca_o_que_falta(HttpStatusCode status, string body)
    {
        var id = Order([FakeMercadoLivre.OrderItem("MLB1000000116", 1, 30m)], billing: false);
        _fake.Forced["/orders/" + id + "/billing_info"] = (status, body);
        var data = await GetAsync(id);
        (data.Status, data.Buyer.ExternalId, data.Buyer.Document, data.Buyer.Address).Should().Be((ChannelOrderStatus.Paid, "900000001", (string?)null, (ChannelBuyerAddressData?)null));
        data.Notes.Should().ContainSingle().Which.Kind.Should().Be(ChannelOrderNoteKinds.BuyerBillingMissing);
    }

    [Fact]
    public async Task Credencial_vencida_no_faturamento_para_a_releitura()
    {
        var id = Order([FakeMercadoLivre.OrderItem("MLB1000000117", 1, 30m)], billing: false);
        _fake.Forced["/orders/" + id + "/billing_info"] = (HttpStatusCode.Unauthorized, "{}");
        (await Connector().GetOrderAsync(Call(), Key(id))).Error.Should().BeOfType<ConnectorError.UnauthorizedError>();
    }

    [Fact]
    public async Task Telefone_e_email_do_comprador_nao_saem_do_conector_nem_no_objeto_nem_no_texto_nem_no_log()
    {
        var logs = new CapturingLogs();
        var services = new ServiceCollection().AddLogging(b => b.AddProvider(logs).SetMinimumLevel(LogLevel.Trace));
        services.AddChannelConnectors();
        services.AddHttpClient(ChannelConnectors.HttpClientName).ConfigurePrimaryHttpMessageHandler(_fake.Handler);
        await using var provider = services.BuildServiceProvider();
        var connector = provider.GetServices<IMarketplaceConnector>().Single(c => c.Channel == MercadoLivreConnector.ChannelCode);

        var cpf = BuyerDocs.Cpf();
        var id = Order([FakeMercadoLivre.OrderItem("MLB1000000118", 1, 30m)]);
        _fake.Billings[Key(id)] = FakeMercadoLivre.BillingJson(cpf);
        var result = await connector.GetOrderAsync(Call(), Key(id));
        result.IsSuccess.Should().BeTrue();

        var serialized = JsonSerializer.Serialize(result.Value);
        string[] contact = [FakeMercadoLivre.EmailCanary, FakeMercadoLivre.PhoneCanary, "Rua da Entrega Canario"];
        serialized.Should().NotContainAny(contact);
        // CA 21: o texto de depuração não mostra nome, documento nem endereço; o log não tem nada do comprador.
        string[] personal = [.. contact, cpf, "Fulano", "Rua Fiscal de Exemplo", "01310100"];
        result.Value.ToString().Should().NotContainAny(personal);
        result.Value.Buyer.ToString().Should().NotContainAny(personal);
        string.Join('\n', logs.Messages).Should().NotContainAny(personal);
        typeof(ChannelBuyerData).GetProperty(nameof(ChannelBuyerData.Document))!.GetCustomAttributes(typeof(BemAqui.SharedKernel.PersonalDataAttribute), false).Should().NotBeEmpty();
        typeof(ChannelBuyerAddressData).GetProperty(nameof(ChannelBuyerAddressData.Street))!.GetCustomAttributes(typeof(BemAqui.SharedKernel.PersonalDataAttribute), false).Should().NotBeEmpty();
    }

    // ---- CA 16: varredura

    [Fact]
    public async Task Varredura_pagina_pelo_tamanho_do_conector_so_com_ids_e_retoma_do_cursor_depois_da_falha()
    {
        var since = DateTimeOffset.UtcNow.AddDays(-1);
        for (var i = 0; i < 120; i++)
        {
            var id = FakeMercadoLivre.NewOrderId();
            _fake.Orders[Key(id)] = FakeMercadoLivre.OrderJson(id, Seller, [FakeMercadoLivre.OrderItem("MLB1000000119", 1, 10m)]);
        }

        _fake.SearchFailOnce[MercadoLivreLimits.OrderSearchPageSize] = true;
        var connector = Connector();
        var first = await connector.ListOrdersAsync(Call(), since, null);
        (first.Value.OrderIds.Count, first.Value.NextCursor).Should().Be((50, "o:50"));

        var failed = await connector.ListOrdersAsync(Call(), since, first.Value.NextCursor);
        failed.Error.Should().BeOfType<ConnectorError.TransientError>();
        var second = await connector.ListOrdersAsync(Call(), since, first.Value.NextCursor);
        (second.Value.OrderIds.Count, second.Value.NextCursor).Should().Be((50, "o:100"));
        var third = await connector.ListOrdersAsync(Call(), since, second.Value.NextCursor);
        (third.Value.OrderIds.Count, third.Value.NextCursor).Should().Be((20, (string?)null));

        first.Value.OrderIds.Concat(second.Value.OrderIds).Concat(third.Value.OrderIds).Should().OnlyHaveUniqueItems().And.HaveCount(120);
        var search = _fake.Calls.Last().Uri;
        search.AbsolutePath.Should().Be("/orders/search");
        search.Query.Should().Contain("seller=" + Seller).And.Contain("order.date_last_updated.from=").And.Contain("limit=50");
        (await connector.ListOrdersAsync(Call(), since, "o:abc")).Error.Should().BeOfType<ConnectorError.RejectedError>("cursor fora da forma nem sai");
    }

    // ---- CA 17 e 18: erros e vendedor trocado

    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests, typeof(ConnectorError.RateLimitedError))]
    [InlineData(HttpStatusCode.Unauthorized, typeof(ConnectorError.UnauthorizedError))]
    [InlineData(HttpStatusCode.NotFound, typeof(ConnectorError.NotFoundError))]
    [InlineData(HttpStatusCode.Forbidden, typeof(ConnectorError.NotFoundError))]
    [InlineData(HttpStatusCode.InternalServerError, typeof(ConnectorError.TransientError))]
    [InlineData(HttpStatusCode.GatewayTimeout, typeof(ConnectorError.TransientError))]
    [InlineData(HttpStatusCode.Found, typeof(ConnectorError.TransientError))]
    public async Task Resposta_do_canal_vira_o_erro_neutro_sem_dado_do_comprador(HttpStatusCode status, Type expected)
    {
        var id = FakeMercadoLivre.NewOrderId();
        _fake.Forced["/orders/" + id] = (status, "{\"message\":\"" + FakeMercadoLivre.EmailCanary + "\",\"error\":\"x\"}");
        var error = (await Connector().GetOrderAsync(Call(), Key(id))).Error!;
        error.Should().BeOfType(expected);
        error.ToString().Should().NotContain(FakeMercadoLivre.EmailCanary);
        if (error is ConnectorError.RateLimitedError limited)
        {
            limited.Scope.Should().Be(ConnectorScope.App);
        }
    }

    [Fact]
    public async Task Pedido_de_outro_vendedor_e_nao_encontrado_sem_mais_nenhuma_chamada()
    {
        var id = FakeMercadoLivre.NewOrderId();
        _fake.Orders[Key(id)] = FakeMercadoLivre.OrderJson(id, "987654321", [FakeMercadoLivre.OrderItem("MLB1000000120", 1, 10m)], shipment: FakeMercadoLivre.NewOrderId());
        (await Connector().GetOrderAsync(Call(), Key(id))).Error.Should().BeOfType<ConnectorError.NotFoundError>();
        _fake.Calls.Should().ContainSingle("nem o envio nem o faturamento são lidos");
    }

    // ---- CA 19: respostas malformadas

    public static TheoryData<string> Malformed => new()
    {
        "nao e json",
        "[]",
        "{\"id\":1}",
        "{\"id\":\"abc\",\"status\":\"paid\"}",
    };

    [Theory]
    [MemberData(nameof(Malformed))]
    public async Task Corpo_malformado_e_recusado_com_o_erro_neutro(string body)
    {
        var id = FakeMercadoLivre.NewOrderId();
        _fake.Forced["/orders/" + id] = (HttpStatusCode.OK, body);
        (await Connector().GetOrderAsync(Call(), Key(id))).Error.Should().BeOfType<ConnectorError.RejectedError>().Which.Code.Should().Be(ConnectorGuard.InvalidValueCode);
    }

    [Fact]
    public async Task Corpo_grande_tipo_errado_e_total_que_nao_fecha_sao_recusados()
    {
        var id = Order([FakeMercadoLivre.OrderItem("MLB1000000121", 1, 10m)]);
        var big = _fake.Orders[Key(id)].DeepClone().AsObject();
        big["lixo"] = new string('x', MercadoLivreLimits.MaxOrderResponseBytes);
        _fake.Forced["/orders/" + id] = (HttpStatusCode.OK, big.ToJsonString());
        (await Connector().GetOrderAsync(Call(), Key(id))).Error.Should().BeOfType<ConnectorError.RejectedError>();

        var wrongType = _fake.Orders[Key(id)].DeepClone().AsObject();
        wrongType["order_items"]![0]!["quantity"] = "1";
        _fake.Forced["/orders/" + id] = (HttpStatusCode.OK, wrongType.ToJsonString());
        (await Connector().GetOrderAsync(Call(), Key(id))).Error.Should().BeOfType<ConnectorError.RejectedError>();

        var mismatch = _fake.Orders[Key(id)].DeepClone().AsObject();
        mismatch["total_amount"] = 9m;
        _fake.Forced["/orders/" + id] = (HttpStatusCode.OK, mismatch.ToJsonString());
        (await Connector().GetOrderAsync(Call(), Key(id))).Error.Should().BeOfType<ConnectorError.RejectedError>().Which.Code.Should().Be(MercadoLivreOrders.TotalMismatchCode);

        (await Connector().GetOrderAsync(Call(), "../users/me")).Error.Should().BeOfType<ConnectorError.RejectedError>("id fora da forma nem sai");
    }

    [Fact]
    public async Task Valores_negativos_moeda_e_casas_demais_seguem_crus_para_a_base_recusar_com_o_espelho()
    {
        var id = Order([FakeMercadoLivre.OrderItem("MLB1000000122", 1, 10.123m)]);
        _fake.Orders[Key(id)]["currency_id"] = "USD";
        var data = await GetAsync(id);
        var raw = new ChannelOrderRaw(data.ExternalId, data.Status, data.Fulfillment, data.Currency, data.Buyer.ExternalId, data.Buyer.Nickname,
            [.. data.Lines.Select(l => new ChannelOrderRawLine(l.ListingId, l.VariationId, l.Title, l.Quantity, l.UnitPrice, l.LineTotal))], data.ShippingAmount, data.Total,
            data.OrderedAt, data.PaidAt, data.ShipBy, data.CartId, data.CartMembers, data.ShipmentMode, data.ShipmentStatus);
        ChannelOrderInput.Sanitize(raw, data.ExternalId).Rejection!.Code.Should().Be("order_currency");
        ChannelOrderInput.Sanitize(raw with { Currency = "BRL" }, data.ExternalId).Rejection!.Code.Should().Be("order_amount");
    }

    // ---- CA 20: link do painel e hosts

    [Fact]
    public void Link_do_pedido_sai_do_modelo_do_conector_e_o_cliente_so_fala_com_o_host_do_canal()
    {
        var connector = Connector();
        connector.OrderPanelUrlTemplate.Should().StartWith("https://www.mercadolivre.com.br/");
        ListingText.SafeLink(connector.OrderPanelUrlTemplate!.Replace("{order}", "2000000000000001", StringComparison.Ordinal), connector.ChannelHosts).Should()
            .Be("https://www.mercadolivre.com.br/vendas/2000000000000001/detalhe");
        ChannelValues.IsExternalId("https://evil.example/x").Should().BeFalse("a base só troca o id que tem forma de id");
        MercadoLivreConnector.IsAllowedApiUri(new Uri("https://api.mercadolibre.com/orders/1")).Should().BeTrue();
        MercadoLivreConnector.IsAllowedApiUri(new Uri("https://evil.example/orders/1")).Should().BeFalse();
        connector.Capabilities.Should().HaveFlag(ConnectorCapabilities.Cart).And.HaveFlag(ConnectorCapabilities.ChannelFulfillment);
        (connector.ShortName, connector.GetOrderCalls).Should().Be(("ML", MercadoLivreLimits.GetOrderCalls));
    }

    private sealed class CapturingLogs : ILoggerProvider
    {
        public System.Collections.Concurrent.ConcurrentQueue<string> Messages { get; } = new();

        public ILogger CreateLogger(string categoryName) => new Logger(this, categoryName);

        public void Dispose()
        {
        }

        private sealed class Logger(CapturingLogs owner, string category) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state)
                where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
                owner.Messages.Enqueue(category + " " + formatter(state, exception) + " " + state + " " + exception);
        }
    }
}
