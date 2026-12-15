using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Application.Orders;
using BemAqui.Marketplaces.Domain;
using BemAqui.Marketplaces.Infrastructure.Connectors.MercadoLivre;
using FluentAssertions;

namespace BemAqui.Integration.Tests.Marketplaces;

/// <summary>
/// MKT-01h, tarifas do pedido do Mercado Livre sobre respostas montadas (sem banco; ids, vendedor e valores fictícios): tarifa de venda por linha (CA 2), frete do
/// vendedor com o desconto como crédito (CA 3), tipo desconhecido (CA 4), carrinho com o envio uma vez (CA 5), data do repasse presente e ausente (CA 6), chave de
/// carrinho e ids validados antes da URL, 403 só no pedido vira "não existe", valor fora da faixa sem exceção.
/// </summary>
public class MercadoLivreFeesRulesTests
{
    private const string Seller = "123456789";
    private const string Shipment = "44000000001";

    private readonly Dictionary<string, (HttpStatusCode Status, string Body)> _responses = new(StringComparer.Ordinal);
    private readonly List<string> _paths = [];

    private MercadoLivreConnector Connector() => new(new HandlerHttpClientFactory(new ScriptedHandler(request =>
    {
        _paths.Add(request.RequestUri!.AbsolutePath);
        return _responses.TryGetValue(request.RequestUri.AbsolutePath, out var r)
            ? new HttpResponseMessage(r.Status) { Content = new StringContent(r.Body, Encoding.UTF8, "application/json") }
            : new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent("""{"message":"not found"}""") };
    })));

    private static ChannelCall Call() => new(new ChannelAccountRef(Guid.NewGuid(), Seller), new BearerCanary("APP_USR-EXEMPLO-ACESSO-ml01h"), MercadoLivreLimits.Defaults);

    private static JsonObject Item(string listing, int quantity, decimal unit, decimal? fee, long? variation = null)
    {
        var item = FakeMercadoLivre.OrderItem(listing, quantity, unit, variation);
        item["sale_fee"] = fee;
        return item;
    }

    private long Order(JsonObject[] items, decimal shipping = 20m, string? release = "2026-12-20T00:00:00.000-03:00", long? id = null, bool withShipment = true)
    {
        var orderId = id ?? FakeMercadoLivre.NewOrderId();
        var json = FakeMercadoLivre.OrderJson(orderId, Seller, items, shipping: shipping, shipment: withShipment ? long.Parse(Shipment, System.Globalization.CultureInfo.InvariantCulture) : null);
        foreach (var payment in json["payments"]!.AsArray())
        {
            payment!["money_release_date"] = release;
        }

        _responses["/orders/" + orderId] = (HttpStatusCode.OK, json.ToJsonString());
        return orderId;
    }

    private void Costs(decimal cost, params (string Type, decimal Amount)[] discounts) =>
        _responses["/shipments/" + Shipment + "/costs"] = (HttpStatusCode.OK, new JsonObject
        {
            ["gross_amount"] = cost + discounts.Sum(d => d.Amount),
            ["receiver"] = new JsonObject { ["cost"] = 0 },
            ["senders"] = new JsonArray(new JsonObject
            {
                ["user_id"] = long.Parse(Seller, System.Globalization.CultureInfo.InvariantCulture),
                ["cost"] = cost,
                ["discounts"] = new JsonArray(discounts.Select(d => (JsonNode)new JsonObject { ["type"] = d.Type, ["rate"] = 0.5m, ["promoted_amount"] = d.Amount }).ToArray()),
            }),
        }.ToJsonString());

    private static string Key(long id) => id.ToString(System.Globalization.CultureInfo.InvariantCulture);

    [Fact]
    public async Task Tarifa_de_venda_por_linha_frete_com_credito_e_data_do_repasse()
    {
        var id = Order([Item("MLB1000000101", 2, 59.9m, 7.19m, 17000000001), Item("MLB1000000102", 1, 100m, 12m)]);
        Costs(15m, ("loyal", 5m));

        var result = await Connector().GetOrderFeesAsync(Call(), Key(id));

        result.IsSuccess.Should().BeTrue(result.Error?.ToString());
        var data = result.Value;
        (data.Currency, data.OrderTotal, data.ExpectedPayoutDate).Should().Be(("BRL", (decimal?)239.8m, (DateOnly?)new DateOnly(2026, 12, 20)));
        data.Fees.Should().BeEquivalentTo(
        [
            // CA 2: por unidade × quantidade, ligada à linha (anúncio e variação), origem o pedido.
            new ChannelFeeData(ChannelFeeKinds.Commission, 14.38m, ChannelFeeDirection.Charge, ChannelFeeSource.OrderResource, "item:MLB1000000101:17000000001"),
            new ChannelFeeData(ChannelFeeKinds.Commission, 12m, ChannelFeeDirection.Charge, ChannelFeeSource.OrderResource, "item:MLB1000000102"),
            // CA 3: o custo informado é depois do desconto; o desconto aparece como crédito, sem abater calado.
            new ChannelFeeData(ChannelFeeKinds.SellerShipping, 20m, ChannelFeeDirection.Charge, ChannelFeeSource.ShipmentResource, "shp-" + Shipment),
            new ChannelFeeData(ChannelFeeKinds.SellerShipping, 5m, ChannelFeeDirection.Credit, ChannelFeeSource.ShipmentResource, "shp-" + Shipment + ":loyal"),
        ], o => o.WithStrictOrdering());
        _paths.Should().Equal("/orders/" + id, "/shipments/" + Shipment + "/costs");
        _paths.Count.Should().BeLessThanOrEqualTo(Connector().GetOrderFeesCalls, "o custo declarado à fila cobre as chamadas reais");

        // A base aceita a leitura inteira (o total bate com o pedido de venda) e o total das tarifas é cobranças menos créditos.
        var (snapshot, rejection) = ChannelFeesInput.Sanitize(Raw(data), 239.8m);
        rejection.Should().BeNull();
        snapshot!.Total.Should().Be(14.38m + 12m + 20m - 5m);
    }

    [Fact]
    public async Task Sem_data_de_liberacao_a_data_fica_vazia_e_sem_envio_so_le_o_pedido()
    {
        var id = Order([Item("MLB1000000101", 1, 100m, 11m)], release: null, withShipment: false);

        var result = await Connector().GetOrderFeesAsync(Call(), Key(id));

        result.IsSuccess.Should().BeTrue();
        result.Value.ExpectedPayoutDate.Should().BeNull("o conector não calcula data por regra fixa (CA 6)");
        result.Value.Fees.Should().ContainSingle().Which.Kind.Should().Be(ChannelFeeKinds.Commission);
        _paths.Should().Equal("/orders/" + id);
    }

    [Fact]
    public async Task Tipo_de_desconto_desconhecido_vira_outras_tarifas_com_alerta_e_nunca_soma_na_comissao()
    {
        var id = Order([Item("MLB1000000101", 1, 100m, 11m)]);
        Costs(10m, ("<b>bonus_novo</b>", 2m));

        var result = await Connector().GetOrderFeesAsync(Call(), Key(id));

        result.IsSuccess.Should().BeTrue();
        var (snapshot, rejection) = ChannelFeesInput.Sanitize(Raw(result.Value), 120m);
        rejection.Should().BeNull();
        snapshot!.UnknownKinds.Should().Equal("bbonus_novob");
        snapshot.Lines.Single(l => l.Kind == ChannelFeeKinds.Commission).Amount.Should().Be(11m);
        snapshot.Lines.Should().ContainSingle(l => l.Kind == ChannelFeeKinds.Other && l.Direction == ChannelFeeDirection.Credit && l.Amount == 2m);
        string.Join('|', snapshot.Lines.Select(l => l.ExternalRef)).Should().NotContain("<", "o texto do canal não sai como veio");
    }

    [Fact]
    public async Task Carrinho_soma_as_tarifas_de_cada_pedido_e_o_frete_do_envio_unico_entra_uma_vez()
    {
        var first = Order([Item("MLB1000000101", 1, 100m, 12m)], shipping: 20m);
        var second = Order([Item("MLB1000000102", 1, 50m, 6m)], shipping: 20m);
        Costs(20m);
        var connector = Connector();
        var parts = new List<(string, ChannelFeesData)>();
        foreach (var id in new[] { first, second })
        {
            var read = await connector.GetOrderFeesAsync(Call(), Key(id));
            read.IsSuccess.Should().BeTrue();
            parts.Add((Key(id), read.Value));
        }

        var cart = ChannelFeesCart.Combine(parts, 170m);

        cart.Fees.Where(f => f.Kind == ChannelFeeKinds.SellerShipping).Should().ContainSingle().Which.Amount.Should().Be(20m);
        cart.Fees.Where(f => f.Kind == ChannelFeeKinds.Commission).Select(f => f.ExternalRef).Should()
            .BeEquivalentTo([Key(first) + ":item:MLB1000000101", Key(second) + ":item:MLB1000000102"], "cada comissão fica ligada à linha certa do pedido certo");
        var (snapshot, rejection) = ChannelFeesInput.Sanitize(Raw(cart), 170m);
        rejection.Should().BeNull();
        snapshot!.Total.Should().Be(38m);
    }

    [Theory]
    [InlineData("pack-2000000000000001")]
    [InlineData("1/../../users/me")]
    [InlineData("")]
    public async Task Chave_que_nao_e_pedido_e_recusada_sem_chamar(string key)
    {
        var result = await Connector().GetOrderFeesAsync(Call(), key);

        result.IsSuccess.Should().BeFalse();
        result.Error.Should().BeOfType<ConnectorError.RejectedError>();
        _paths.Should().BeEmpty("o id é validado antes de montar a URL");
    }

    [Fact]
    public async Task Proibido_no_pedido_e_nao_existe_e_no_envio_e_recusa_neutra()
    {
        var id = Order([Item("MLB1000000101", 1, 100m, 11m)]);
        _responses["/orders/" + id] = (HttpStatusCode.Forbidden, """{"message":"forbidden"}""");
        (await Connector().GetOrderFeesAsync(Call(), Key(id))).Error.Should().BeOfType<ConnectorError.NotFoundError>();

        var other = Order([Item("MLB1000000101", 1, 100m, 11m)]);
        _responses["/shipments/" + Shipment + "/costs"] = (HttpStatusCode.Forbidden, """{"message":"forbidden"}""");
        var refused = await Connector().GetOrderFeesAsync(Call(), Key(other));
        refused.Error.Should().BeOfType<ConnectorError.RejectedError>("o 403 de um recurso secundário não some com o pedido");
    }

    [Theory]
    [InlineData("79228162514264337593543950335")]
    [InlineData("-1")]
    [InlineData("\"12\"")]
    public async Task Tarifa_fora_da_faixa_ou_do_tipo_recusa_sem_excecao(string fee)
    {
        var id = Order([Item("MLB1000000101", 2, 100m, null)]);
        _responses["/orders/" + id] = (HttpStatusCode.OK, _responses["/orders/" + id].Body.Replace("\"sale_fee\":null", "\"sale_fee\":" + fee, StringComparison.Ordinal));
        Costs(10m);

        var result = await Connector().GetOrderFeesAsync(Call(), Key(id));

        result.IsSuccess.Should().BeFalse();
        result.Error.Should().BeOfType<ConnectorError.RejectedError>();
    }

    [Fact]
    public async Task Pedido_de_outro_vendedor_nao_existe_e_os_custos_nao_sao_lidos()
    {
        var id = FakeMercadoLivre.NewOrderId();
        _responses["/orders/" + id] = (HttpStatusCode.OK, FakeMercadoLivre.OrderJson(id, "987654321", [Item("MLB1000000101", 1, 100m, 11m)], shipment: 44000000001).ToJsonString());

        var result = await Connector().GetOrderFeesAsync(Call(), Key(id));

        result.Error.Should().BeOfType<ConnectorError.NotFoundError>();
        _paths.Should().Equal("/orders/" + id);
    }

    private static ChannelFeesRaw Raw(ChannelFeesData data) =>
        new(data.Currency, data.OrderTotal, data.Fees.Select(f => new ChannelFeeRaw(f.Kind, f.Amount, f.Direction, f.Source, f.ExternalRef)).ToList(), data.ExpectedPayoutDate,
            data.ExpectedDeliveryDate);
}
