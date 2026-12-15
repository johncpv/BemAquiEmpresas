using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Domain;
using BemAqui.Marketplaces.Infrastructure.Connectors.MercadoLivre;
using FluentAssertions;
using Microsoft.Extensions.Options;

namespace BemAqui.Integration.Tests.Marketplaces;

/// <summary>
/// MKT-01f, contrato do conector do Mercado Livre na entrega da nota, sobre respostas <b>montadas</b> (a MKT-000b ainda não gravou respostas reais; sem banco, sem
/// chamada real): aceita e aguardando (CA 2), situação da nota na releitura (CA 3), envio ainda não pronto e "já existe" (CA 4), não é mais necessária (CA 5),
/// recusas com mensagem segura (CA 6), 401, 429 e 5xx (CA 7), carrinho, mais de um envio e Full (CA 8), XML de fora pelo mesmo caminho (CA 9), canário no XML e
/// na resposta (CA 10), pedido de outra conta, resposta malformada ou gigante (CA 11) e a configuração desligada.
/// </summary>
public class MercadoLivreInvoiceTests
{
    private const string Seller = "123456789";

    /// <summary>Canário do destinatário no XML e na resposta do canal: nunca sai do conector (dado pessoal, ADR 0037 S-7).</summary>
    private const string Canary = "DESTINATARIO-CANARIO-ml01f";

    private const string Token = "APP_USR-EXEMPLO-ACESSO-ml01f";

    private readonly FakeMercadoLivre _fake = new();

    private MercadoLivreConnector Connector(bool enabled = true) =>
        new(new HandlerHttpClientFactory(_fake.Handler()), Options.Create(new MercadoLivreOptions { InvoiceUploadEnabled = enabled }));

    private static ChannelCall Call() => new(new ChannelAccountRef(Guid.NewGuid(), Seller), new BearerCanary(Token), MercadoLivreLimits.Defaults);

    private static string Key(long id) => id.ToString(CultureInfo.InvariantCulture);

    private static string AccessKey() => string.Concat(Enumerable.Range(0, 44).Select(_ => Random.Shared.Next(10).ToString(CultureInfo.InvariantCulture)));

    private static byte[] Xml(string key) =>
        Encoding.UTF8.GetBytes($"<nfeProc><NFe><infNFe><chNFe>{key}</chNFe><dest><xNome>{Canary}</xNome><enderDest><xLgr>{Canary}</xLgr></enderDest></dest></infNFe></NFe></nfeProc>");

    /// <summary>Pedido avulso pago com o envio dado; devolve o id do pedido e o do envio.</summary>
    private (long Order, long Shipment) Order(string logistic = "drop_off", string status = "ready_to_ship", string? substatus = "invoice_pending", string seller = Seller)
    {
        var order = FakeMercadoLivre.NewOrderId();
        var shipment = FakeMercadoLivre.NewOrderId();
        _fake.Orders[Key(order)] = FakeMercadoLivre.OrderJson(order, seller, [FakeMercadoLivre.OrderItem("MLB1234567890", 1, 100m)], shipment: shipment);
        _fake.Shipments[Key(shipment)] = FakeMercadoLivre.InvoiceShipmentJson(shipment, seller, logistic, status, substatus);
        return (order, shipment);
    }

    private async Task<(ConnectorResult<ChannelInvoiceReceipt> Result, int Calls)> SendAsync(string orderKey, string accessKey, byte[]? xml = null)
    {
        var meter = new ChannelCallMeter();
        var result = await Connector().SendInvoiceAsync(Call(), orderKey, xml ?? Xml(accessKey), accessKey, meter);
        return (result, meter.Made);
    }

    private IEnumerable<FakeChannelCall> Posts => _fake.Calls.Where(c => c.Method == HttpMethod.Post);

    [Fact]
    public async Task Envio_aguardando_a_nota_recebe_o_xml_no_recurso_fiscal_do_envio_do_pedido_e_volta_aceita()
    {
        var (order, shipment) = Order();
        var key = AccessKey();
        var xml = Xml(key);

        var (result, calls) = await SendAsync(Key(order), key, xml);

        result.IsSuccess.Should().BeTrue(result.Error?.ToString());
        result.Value.Accepted.Should().BeTrue();
        calls.Should().Be(3, "o pedido, o envio e o envio do XML, contados no medidor");
        var post = Posts.Should().ContainSingle().Subject;
        post.Uri.AbsoluteUri.Should().Be("https://api.mercadolibre.com/shipments/" + shipment + "/invoice_data/?siteId=MLB");
        post.Body.Should().Be(Encoding.UTF8.GetString(xml), "o XML vai como está, sem alteração");
        _fake.Calls.Should().OnlyContain(c => c.Authorization == "Bearer " + Token, "sempre com o autenticador da conta dona");
    }

    [Fact]
    public async Task Resposta_em_processamento_fica_aguardando_e_chave_diferente_na_resposta_e_recusa()
    {
        var (order, shipment) = Order();
        var key = AccessKey();
        _fake.InvoiceUpload[Key(shipment)] = (HttpStatusCode.OK, """{"status":"processing"}""");
        var (waiting, _) = await SendAsync(Key(order), key);
        waiting.Value.Accepted.Should().BeFalse("a base mostra \"Aguardando o canal aceitar a nota\"");

        _fake.InvoiceUpload[Key(shipment)] = (HttpStatusCode.OK, "{\"fiscal_key\":\"" + AccessKey() + "\"}");
        var (other, _) = await SendAsync(Key(order), key);
        other.Error.Should().Be(ConnectorError.Rejected(MercadoLivreInvoices.OtherInvoiceCode, MercadoLivreInvoices.Messages[MercadoLivreInvoices.OtherInvoiceCode]));
    }

    [Theory]
    [InlineData("ready_to_ship", "invoice_pending", ChannelInvoiceState.Awaiting)]
    [InlineData("ready_to_ship", "ready_to_print", ChannelInvoiceState.Accepted)]
    [InlineData("shipped", null, ChannelInvoiceState.Accepted)]
    [InlineData("ready_to_ship", "invoice_rejected", ChannelInvoiceState.Refused)]
    public async Task Releitura_do_pedido_traduz_a_situacao_da_nota_no_envio(string status, string? substatus, ChannelInvoiceState expected)
    {
        var (order, _) = Order(status: status, substatus: substatus);

        var read = await Connector().GetOrderAsync(Call(), Key(order));

        read.IsSuccess.Should().BeTrue(read.Error?.ToString());
        read.Value.InvoiceState.Should().Be(expected);
        Posts.Should().BeEmpty("a releitura só lê");
        MercadoLivreInvoices.StateOf(new MercadoLivreOrders.ShipmentBody(status, "fulfillment", null, Substatus: substatus)).Should().BeNull("Full não recebe a nota");
    }

    [Fact]
    public async Task Envio_em_preparacao_espera_e_nao_pronto_no_envio_do_xml_tambem()
    {
        var (preparing, _) = Order(status: "handling", substatus: null);
        var (notReady, _) = await SendAsync(Key(preparing), AccessKey());
        notReady.Error.Should().Be(ConnectorError.Conflict(ChannelInvoiceCodes.NotReady));
        Posts.Should().BeEmpty();

        var (order, shipment) = Order();
        _fake.InvoiceUpload[Key(shipment)] = (HttpStatusCode.BadRequest, """{"error":"bad_request","cause":[{"code":"shipment_not_ready"}]}""");
        (await SendAsync(Key(order), AccessKey())).Result.Error.Should().Be(ConnectorError.Conflict(ChannelInvoiceCodes.NotReady));
    }

    /// <summary>
    /// Revisão de segurança M1: "já existe" (409 ou código) nunca vira "aceita" sem conferir a chave da nota do envio. A mesma chave: aceita; outra: "o envio já tem
    /// outra nota"; sem nota ou sem chave: passageira (a próxima tentativa relê o envio). A tabela de recusas vem antes do 409. O custo cabe no declarado.
    /// </summary>
    [Fact]
    public async Task Ja_existe_so_vira_aceita_com_a_mesma_chave_conferida_no_canal()
    {
        var key = AccessKey();
        var (order, shipment) = Order();
        _fake.InvoiceUpload[Key(shipment)] = (HttpStatusCode.Conflict, """{"error":"invoice_already_exists","message":"x","cause":[]}""");

        _fake.InvoiceData[Key(shipment)] = new JsonObject { ["fiscal_key"] = key };
        var (same, calls) = await SendAsync(Key(order), key);
        same.IsSuccess.Should().BeTrue(same.Error?.ToString());
        same.Value.Accepted.Should().BeTrue();
        calls.Should().Be(4, "o pedido, o envio, o envio do XML e a conferência da nota").And.BeLessThanOrEqualTo(MercadoLivreLimits.SendInvoiceCalls);
        _fake.Calls.Last().Method.Should().Be(HttpMethod.Get, "a conferência vem depois do 409");

        _fake.InvoiceData[Key(shipment)] = new JsonObject { ["fiscal_key"] = AccessKey() };
        (await SendAsync(Key(order), key)).Result.Error.Should().BeOfType<ConnectorError.RejectedError>().Which.Code.Should().Be(MercadoLivreInvoices.OtherInvoiceCode);

        _fake.InvoiceData[Key(shipment)] = new JsonObject { ["status"] = "ok" };
        (await SendAsync(Key(order), key)).Result.Error.Should().BeOfType<ConnectorError.TransientError>("sem chave, o \"já existe\" é ambíguo");
        _fake.InvoiceData.TryRemove(Key(shipment), out _);
        (await SendAsync(Key(order), key)).Result.Error.Should().BeOfType<ConnectorError.TransientError>("sem nota no envio, também");

        // Um 409 com a causa da tabela é recusa, sem conferência.
        _fake.InvoiceData[Key(shipment)] = new JsonObject { ["fiscal_key"] = key };
        _fake.InvoiceUpload[Key(shipment)] = (HttpStatusCode.Conflict, """{"error":"conflict","cause":[{"code":"issuer_mismatch"}]}""");
        var before = _fake.Calls.Count;
        (await SendAsync(Key(order), key)).Result.Error.Should().Be(ConnectorError.Rejected(MercadoLivreInvoices.IssuerMismatchCode,
            MercadoLivreInvoices.Messages[MercadoLivreInvoices.IssuerMismatchCode]));
        _fake.Calls.Skip(before).Should().NotContain(c => c.Method == HttpMethod.Get && c.Uri.AbsolutePath.Contains("invoice_data", StringComparison.Ordinal));
        MercadoLivreLimits.SendInvoiceCalls.Should().Be(4 + MercadoLivreLimits.InvoicePackOrderReads, "carrinho, pedidos, envio, XML e conferência");
    }

    /// <summary>
    /// Revisão de segurança M2: o envio com a nota recusada recebe a nota de novo (nunca "aceita" pela conferência, que ainda mostra a chave recusada). A mesma nota
    /// com "já existe": recusada no canal. A nota corrigida (chave nova) é enviada e fica aguardando: não cai em "o envio já tem outra nota".
    /// </summary>
    [Fact]
    public async Task Envio_com_a_nota_recusada_recebe_a_nota_corrigida_e_nunca_volta_aceita_pela_conferencia()
    {
        var refusedKey = AccessKey();
        var (order, shipment) = Order(substatus: "invoice_rejected");
        _fake.InvoiceData[Key(shipment)] = new JsonObject { ["fiscal_key"] = refusedKey };

        var (resent, _) = await SendAsync(Key(order), refusedKey);
        resent.IsSuccess.Should().BeTrue(resent.Error?.ToString());
        resent.Value.Accepted.Should().BeFalse("no envio recusado, o recebido não é aceitação: a releitura decide");
        Posts.Should().ContainSingle("o envio recusado não passa pela conferência: a nota vai");

        _fake.InvoiceUpload[Key(shipment)] = (HttpStatusCode.Conflict, """{"error":"invoice_already_exists"}""");
        (await SendAsync(Key(order), refusedKey)).Result.Error.Should().Be(ConnectorError.Rejected(MercadoLivreInvoices.RefusedInChannelCode,
            MercadoLivreInvoices.Messages[MercadoLivreInvoices.RefusedInChannelCode]));

        _fake.InvoiceUpload.TryRemove(Key(shipment), out _);
        var fixedKey = AccessKey();
        var (corrected, _) = await SendAsync(Key(order), fixedKey);
        corrected.IsSuccess.Should().BeTrue(corrected.Error?.ToString());
        corrected.Value.Accepted.Should().BeFalse();
        Posts.Last().Body.Should().Contain(fixedKey, "a nota corrigida é a que vai");
    }

    /// <summary>
    /// Revisão de segurança B3: logística ou situação fora das conhecidas (ou não informada) nunca libera a nota em silêncio; a conferência sem nota também não.
    /// Logística conhecida sem nota pelo sistema: não precisa.
    /// </summary>
    [Theory]
    [InlineData("me9_novo", "ready_to_ship", "invoice_pending", ChannelInvoiceCodes.StateUnknown)]
    [InlineData("drop_off", "situacao_nova", null, ChannelInvoiceCodes.StateUnknown)]
    [InlineData("self_service", "ready_to_ship", "invoice_pending", ChannelInvoiceCodes.NotRequired)]
    public async Task Logistica_ou_situacao_desconhecida_avisa_e_nao_libera(string logistic, string status, string? substatus, string code)
    {
        var (order, _) = Order(logistic: logistic, status: status, substatus: substatus);

        (await SendAsync(Key(order), AccessKey())).Result.Error.Should().Be(ConnectorError.Conflict(code));
        Posts.Should().BeEmpty();
        MercadoLivreInvoices.StepOf(new MercadoLivreOrders.ShipmentBody("ready_to_ship", null, null, Substatus: "invoice_pending"))
            .Should().Be(MercadoLivreInvoices.ShipmentStep.Unknown, "sem logística informada");
    }

    [Fact]
    public async Task Envio_que_ja_passou_de_aguardando_confere_a_nota_antes_de_enviar_outra()
    {
        var key = AccessKey();
        var (order, shipment) = Order(substatus: "ready_to_print");
        _fake.InvoiceData[Key(shipment)] = new JsonObject { ["fiscal_key"] = key };
        var (same, calls) = await SendAsync(Key(order), key);
        same.Value.Accepted.Should().BeTrue("a nota do envio é a nossa: repetir não é erro");
        calls.Should().Be(3, "o pedido, o envio e a conferência");

        _fake.InvoiceData[Key(shipment)] = new JsonObject { ["fiscal_key"] = AccessKey() };
        (await SendAsync(Key(order), key)).Result.Error.Should().BeOfType<ConnectorError.RejectedError>()
            .Which.Code.Should().Be(MercadoLivreInvoices.OtherInvoiceCode);

        _fake.InvoiceData.TryRemove(Key(shipment), out _);
        (await SendAsync(Key(order), key)).Result.Error.Should().Be(ConnectorError.Conflict(ChannelInvoiceCodes.StateUnknown), "sem nota no envio: desconhecido, nunca liberado em silêncio");
        Posts.Should().BeEmpty("a resposta ambígua de antes não vira nota em dobro: nada é reenviado sem conferir");
    }

    [Theory]
    [InlineData("shipped")]
    [InlineData("delivered")]
    [InlineData("cancelled")]
    public async Task Envio_despachado_entregue_ou_cancelado_nao_precisa_mais_da_nota(string status)
    {
        var (order, _) = Order(status: status, substatus: null);

        var (result, _) = await SendAsync(Key(order), AccessKey());

        result.Error.Should().Be(ConnectorError.Conflict(ChannelInvoiceCodes.NotRequired));
        Posts.Should().BeEmpty();
    }

    [Theory]
    [InlineData("""{"error":"invalid_xml"}""", MercadoLivreInvoices.InvalidFileCode)]
    [InlineData("""{"error":"bad_request","cause":[{"code":"invalid_issuer"}]}""", MercadoLivreInvoices.IssuerMismatchCode)]
    [InlineData("""{"error":"bad_request","cause":[{"code":"amount_mismatch"}]}""", MercadoLivreInvoices.AmountMismatchCode)]
    [InlineData("""{"error":"bad_request","cause":[{"code":"invalid_receiver"}]}""", MercadoLivreInvoices.ReceiverMismatchCode)]
    public async Task Recusa_do_canal_vira_codigo_neutro_e_mensagem_segura_da_tabela(string body, string code)
    {
        var (order, shipment) = Order();
        _fake.InvoiceUpload[Key(shipment)] = (HttpStatusCode.BadRequest, body);

        var (result, _) = await SendAsync(Key(order), AccessKey());

        result.Error.Should().Be(ConnectorError.Rejected(code, MercadoLivreInvoices.Messages[code]));
    }

    [Fact]
    public async Task Codigo_desconhecido_vira_o_canal_recusou_a_nota_com_o_codigo_e_sem_o_texto_do_canal()
    {
        var (order, shipment) = Order();
        // CA 10: o canal repete o destinatário na mensagem; nada disso pode sair do conector.
        _fake.InvoiceUpload[Key(shipment)] = (HttpStatusCode.UnprocessableEntity,
            "{\"error\":\"codigo_novo_do_canal\",\"message\":\"Comprador " + Canary + " não confere\",\"cause\":[{\"code\":\"" + Canary + "\",\"message\":\"" + Canary + "\"}]}");

        var (result, _) = await SendAsync(Key(order), AccessKey());

        result.Error.Should().Be(ConnectorError.Rejected(MercadoLivreInvoices.UnknownPrefix + "codigo_novo_do_canal", "O canal recusou a nota."));
        JsonSerializer.Serialize(result.Error).Should().NotContain(Canary);
        result.Error!.ToString().Should().NotContain(Canary);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task Credencial_limite_e_canal_fora_viram_os_erros_neutros_da_fila(HttpStatusCode status)
    {
        var (order, shipment) = Order();
        _fake.InvoiceUpload[Key(shipment)] = (status, """{"error":"x"}""");

        var (result, _) = await SendAsync(Key(order), AccessKey());

        result.Error.Should().BeOfType(status switch
        {
            HttpStatusCode.Unauthorized => typeof(ConnectorError.UnauthorizedError),
            HttpStatusCode.TooManyRequests => typeof(ConnectorError.RateLimitedError),
            _ => typeof(ConnectorError.TransientError),
        });
    }

    [Fact]
    public async Task Carrinho_com_um_envio_recebe_uma_nota_e_com_mais_de_um_envio_vai_para_o_canal()
    {
        var pack = FakeMercadoLivre.NewOrderId();
        var shipment = FakeMercadoLivre.NewOrderId();
        var (first, second) = (FakeMercadoLivre.NewOrderId(), FakeMercadoLivre.NewOrderId());
        _fake.Packs[Key(pack)] = FakeMercadoLivre.PackJson(pack, first, second);
        foreach (var member in new[] { first, second })
        {
            _fake.Orders[Key(member)] = FakeMercadoLivre.OrderJson(member, Seller, [FakeMercadoLivre.OrderItem("MLB1234567890", 1, 50m)], pack: pack, shipment: shipment);
        }

        _fake.Shipments[Key(shipment)] = FakeMercadoLivre.InvoiceShipmentJson(shipment, Seller);
        var (one, calls) = await SendAsync(MercadoLivreOrders.CartKey(Key(pack)), AccessKey());
        one.Value.Accepted.Should().BeTrue();
        Posts.Should().ContainSingle().Which.Uri.AbsolutePath.Should().Be("/shipments/" + shipment + "/invoice_data/");
        calls.Should().Be(5, "o carrinho, os dois pedidos, o envio e o XML");

        _fake.Orders[Key(second)]!["shipping"] = new JsonObject { ["id"] = FakeMercadoLivre.NewOrderId() };
        var (split, _) = await SendAsync(MercadoLivreOrders.CartKey(Key(pack)), AccessKey());
        split.Error.Should().Be(ConnectorError.Rejected(ChannelInvoiceCodes.SendInChannel, MercadoLivreInvoices.Messages[ChannelInvoiceCodes.SendInChannel]));
        Posts.Should().ContainSingle("o pedido com mais de um envio não é enviado");
    }

    [Fact]
    public async Task Full_nao_recebe_a_nota_e_nada_sai()
    {
        var (order, _) = Order(logistic: "fulfillment", substatus: null);

        (await SendAsync(Key(order), AccessKey())).Result.Error.Should().Be(ConnectorError.Conflict(ChannelInvoiceCodes.NotRequired));
        Posts.Should().BeEmpty();
    }

    [Fact]
    public async Task Xml_de_fora_vai_pelo_mesmo_caminho_sem_alteracao()
    {
        var (order, shipment) = Order();
        var key = AccessKey();
        var external = Encoding.UTF8.GetBytes($"<?xml version=\"1.0\"?><nfeProc versao=\"4.00\"><NFe><infNFe><chNFe>{key}</chNFe><emit>emissor de fora</emit></infNFe></NFe></nfeProc>");

        var (result, _) = await SendAsync(Key(order), key, external);

        result.Value.Accepted.Should().BeTrue();
        Posts.Single().Body.Should().Be(Encoding.UTF8.GetString(external));
        Posts.Single().Uri.AbsolutePath.Should().Be("/shipments/" + shipment + "/invoice_data/");
    }

    [Fact]
    public async Task Pedido_de_outra_conta_ou_negado_e_nao_encontrado_e_nada_e_enviado()
    {
        var (other, _) = Order(seller: "987654321");
        (await SendAsync(Key(other), AccessKey())).Result.Error.Should().Be(ConnectorError.NotFound());

        var (forbidden, _) = Order();
        _fake.Forced["/orders/" + forbidden] = (HttpStatusCode.Forbidden, """{"error":"forbidden"}""");
        (await SendAsync(Key(forbidden), AccessKey())).Result.Error.Should().Be(ConnectorError.NotFound(), "403 no recurso principal é \"não é desta conta\"");

        var (stolen, shipment) = Order();
        _fake.Shipments[Key(shipment)]!["sender_id"] = 987654321;
        (await SendAsync(Key(stolen), AccessKey())).Result.Error.Should().Be(ConnectorError.NotFound(), "envio de outro vendedor");
        Posts.Should().BeEmpty();
    }

    [Fact]
    public async Task Resposta_malformada_ou_gigante_e_recusada_sem_repassar_nada()
    {
        var (order, shipment) = Order();
        _fake.Forced["/shipments/" + shipment] = (HttpStatusCode.OK, "{\"id\":\"nao-numero\",\"status\":\"" + Canary + "\"}");
        var (malformed, _) = await SendAsync(Key(order), AccessKey());
        malformed.Error.Should().Be(ConnectorError.Rejected(ConnectorGuard.InvalidValueCode, ConnectorGuard.InvalidValueMessage));

        _fake.Forced.TryRemove("/shipments/" + shipment, out _);
        _fake.InvoiceUpload[Key(shipment)] = (HttpStatusCode.BadRequest, "{\"error\":\"" + new string('a', MercadoLivreLimits.MaxInvoiceResponseBytes) + "\"}");
        var (giant, _) = await SendAsync(Key(order), AccessKey());
        giant.Error.Should().BeOfType<ConnectorError.TransientError>("o XML já saiu: resposta gigante é ambígua, nunca recusa (revisão B4)");

        _fake.InvoiceUpload[Key(shipment)] = (HttpStatusCode.OK, "{\"status\":\"" + new string('a', MercadoLivreLimits.MaxInvoiceResponseBytes) + "\"}");
        var (giantOk, _) = await SendAsync(Key(order), AccessKey());
        giantOk.IsSuccess.Should().BeTrue(giantOk.Error?.ToString());
        giantOk.Value.Accepted.Should().BeFalse("2xx gigante: entregue e aguardando, a releitura confirma");
    }

    [Fact]
    public async Task Entrada_fora_da_forma_e_configuracao_desligada_nao_chamam_o_canal()
    {
        var (order, _) = Order();
        var key = AccessKey();
        (await Connector().SendInvoiceAsync(Call(), "../" + order, Xml(key), key)).Error.Should().BeOfType<ConnectorError.RejectedError>();
        (await Connector().SendInvoiceAsync(Call(), Key(order), Xml(key), "123")).Error.Should().BeOfType<ConnectorError.RejectedError>();
        (await Connector().SendInvoiceAsync(Call(), Key(order), new byte[MercadoLivreLimits.MaxInvoiceXmlBytes + 1], key)).Error.Should().BeOfType<ConnectorError.RejectedError>();

        Connector(enabled: false).Capabilities.HasFlag(ConnectorCapabilities.InvoiceUpload).Should().BeFalse("desligada por padrão até a MKT-000b");
        Connector().Capabilities.HasFlag(ConnectorCapabilities.InvoiceUpload).Should().BeTrue();
        (await Connector(enabled: false).SendInvoiceAsync(Call(), Key(order), Xml(key), key)).Error.Should().BeOfType<ConnectorError.RejectedError>()
            .Which.Code.Should().Be("invoice_not_supported");
        _fake.Calls.Should().BeEmpty();
    }
}
