using System.Globalization;
using System.Net;
using System.Text.Json;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Domain;
using BemAqui.Marketplaces.Infrastructure.Connectors.MercadoLivre;
using FluentAssertions;

namespace BemAqui.Integration.Tests.Marketplaces;

/// <summary>
/// MKT-01i, contrato do conector do Mercado Livre sobre respostas montadas (sem banco): reclamação aberta e fechada (CA 2), devolução a caminho e recebida pelo
/// canal, mediação (CA 3), tipo e situação desconhecidos (CA 6), texto, mensagem e anexo do comprador descartados (CA 8), reclamação de outro pedido ou vendedor
/// (CA 9), respostas malformadas e erros do canal (CA 10) e só leitura (CA 11).
/// </summary>
public class MercadoLivreIncidentConnectorTests
{
    private const string Seller = "123456789";

    private readonly FakeMercadoLivre _fake = new();

    private MercadoLivreConnector Connector() => new(new HandlerHttpClientFactory(_fake.Handler()));

    private static ChannelCall Call() => new(new ChannelAccountRef(Guid.NewGuid(), Seller), new BearerCanary("APP_USR-EXEMPLO-ACESSO-ml01i"), MercadoLivreLimits.Defaults);

    private static string Key(long id) => id.ToString(CultureInfo.InvariantCulture);

    private static readonly DateTimeOffset Opened = new(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);

    private long Claim(long order, Action<System.Text.Json.Nodes.JsonObject>? change = null, string type = "mediations", string status = "opened", string stage = "claim",
        string? resolution = null, bool withReturn = false, DateTimeOffset? due = null)
    {
        var id = FakeMercadoLivre.NewOrderId();
        var claim = FakeMercadoLivre.ClaimJson(id, order, Seller, type, status, stage, created: Opened, due: due, resolution: resolution, withReturn: withReturn);
        change?.Invoke(claim);
        _fake.Claims.GetOrAdd(Key(order), _ => []).Add(claim);
        return id;
    }

    private async Task<(ChannelIncidentPage Page, int Calls)> ReadAsync(long order)
    {
        var meter = new ChannelCallMeter();
        var result = await Connector().GetIncidentsAsync(Call(), Key(order), meter);
        result.IsSuccess.Should().BeTrue(result.Error?.ToString());
        return (result.Value, meter.Made);
    }

    [Fact]
    public async Task Reclamacao_aberta_vira_a_ocorrencia_neutra_com_prazo_e_motivo_sem_o_texto_do_comprador()
    {
        var order = FakeMercadoLivre.NewOrderId();
        var due = Opened.AddDays(2);
        var id = Claim(order, due: due);

        var (page, calls) = await ReadAsync(order);

        page.Incidents.Should().ContainSingle().Which.Should().Be(
            new ChannelIncidentData(ChannelIncidentKinds.Claim, Key(id), "Open", null, null, Opened, null, due, "PDD9939"));
        page.Notes.Should().BeEmpty();
        calls.Should().Be(1, "uma busca, nenhuma devolução");

        // CA 8: o texto, a mensagem e o anexo não estão no objeto neutro; CA 11: só GET, com o autenticador da conta.
        JsonSerializer.Serialize(page).Should().NotContain(FakeMercadoLivre.ClaimTextCanary).And.NotContain("script");
        _fake.Calls.Should().OnlyContain(c => c.Method == HttpMethod.Get && c.Authorization == "Bearer APP_USR-EXEMPLO-ACESSO-ml01i");
        _fake.Calls.Single().Uri.Query.Should().Contain("resource_id=" + order);
        Connector().IncidentReasonName("PDD9939").Should().Be("Produto diferente ou com defeito");
    }

    [Fact]
    public async Task Reclamacao_fechada_traz_o_resultado_e_a_disputa_vira_mediacao()
    {
        var order = FakeMercadoLivre.NewOrderId();
        var closed = Claim(order, status: "closed", resolution: "payment_refunded");
        var mediation = Claim(order, stage: "dispute", due: Opened.AddDays(1));

        var (page, _) = await ReadAsync(order);

        var c = page.Incidents.Single(i => i.ExternalId == Key(closed));
        (c.Kind, c.Status, c.Outcome, c.ClosedAt, c.RespondBy).Should().Be((ChannelIncidentKinds.Claim, "Closed", "payment_refunded", Opened.AddDays(1), (DateTimeOffset?)null));
        page.Incidents.Single(i => i.ExternalId == Key(mediation)).Kind.Should().Be(ChannelIncidentKinds.Mediation);
        Connector().IncidentOutcomeName("payment_refunded").Should().Be("Dinheiro devolvido ao comprador");
    }

    [Theory]
    [InlineData("shipped", "seller_address", "return_shipped", true)]
    [InlineData("delivered", "seller_address", "return_delivered", true)]
    [InlineData("delivered", "warehouse", "return_received_by_channel", true)]
    [InlineData("pending", "seller_address", "return_pending", false)]
    [InlineData("cancelled", "seller_address", "return_cancelled", false)]
    public async Task Devolucao_informa_se_a_mercadoria_esta_a_caminho_ou_foi_recebida(string status, string destination, string outcome, bool coming)
    {
        var order = FakeMercadoLivre.NewOrderId();
        var id = Claim(order, withReturn: true);
        _fake.Returns[Key(id)] = FakeMercadoLivre.ReturnJson(status, destination);

        var (page, calls) = await ReadAsync(order);

        var r = page.Incidents.Single();
        (r.Kind, r.Outcome, r.ReturnApproved).Should().Be((ChannelIncidentKinds.Return, outcome, coming));
        calls.Should().Be(2, "a busca e a devolução, contadas no medidor");
    }

    [Fact]
    public async Task Tipo_e_situacao_desconhecidos_entram_como_reclamacao_aberta_com_motivo_outro_e_a_observacao()
    {
        var order = FakeMercadoLivre.NewOrderId();
        Claim(order, type: "tipo_inventado");
        Claim(order, status: "situacao_inventada");

        var (page, _) = await ReadAsync(order);

        page.Incidents.Should().HaveCount(2).And.OnlyContain(i => i.Kind == ChannelIncidentKinds.Claim && i.Status == "Open" && i.ReasonCode == MercadoLivreIncidents.OtherReason);
        page.Notes.Select(n => (n.Kind, n.Code)).Should().BeEquivalentTo(
            [(ChannelOrderNoteKinds.UnknownIncident, "tipo_inventado"), (ChannelOrderNoteKinds.UnknownIncident, "situacao_inventada")]);
    }

    [Fact]
    public async Task Reclamacao_de_outro_pedido_ou_em_que_o_vendedor_nao_e_o_reclamado_fica_de_fora()
    {
        var order = FakeMercadoLivre.NewOrderId();
        Claim(order, c => c["resource_id"] = FakeMercadoLivre.NewOrderId());
        Claim(order, c => c["players"]![1]!["user_id"] = 987654321);
        Claim(order, c => c.Remove("resource_id"));
        var mine = Claim(order);

        var (page, _) = await ReadAsync(order);

        page.Incidents.Select(i => i.ExternalId).Should().Equal(Key(mine));
    }

    [Fact]
    public async Task Resposta_malformada_e_erros_do_canal_viram_erros_neutros_sem_repassar_nada()
    {
        var order = FakeMercadoLivre.NewOrderId();
        const string search = "/post-purchase/v1/claims/search";
        async Task<ConnectorError?> ErrorAsync(HttpStatusCode status, string body)
        {
            _fake.Forced[search] = (status, body);
            return (await Connector().GetIncidentsAsync(Call(), Key(order), new ChannelCallMeter())).Error;
        }

        (await ErrorAsync(HttpStatusCode.OK, "{nao e json")).Should().BeOfType<ConnectorError.RejectedError>();
        (await ErrorAsync(HttpStatusCode.OK, """{"data":"x"}""")).Should().BeOfType<ConnectorError.RejectedError>();
        var many = new System.Text.Json.Nodes.JsonObject
        {
            ["data"] = new System.Text.Json.Nodes.JsonArray(Enumerable.Range(0, MercadoLivreIncidents.SearchPageSize + 1)
                .Select(_ => (System.Text.Json.Nodes.JsonNode)FakeMercadoLivre.ClaimJson(FakeMercadoLivre.NewOrderId(), order, Seller)).ToArray()),
        };
        (await ErrorAsync(HttpStatusCode.OK, many.ToJsonString())).Should().BeOfType<ConnectorError.RejectedError>("mais reclamações que a página: recusa inteira");
        (await ErrorAsync(HttpStatusCode.OK, "{\"data\":[]," + new string(' ', MercadoLivreLimits.MaxOrderResponseBytes) + "}")).Should().BeOfType<ConnectorError.RejectedError>();
        (await ErrorAsync(HttpStatusCode.Forbidden, """{"message":"forbidden","error":"forbidden","status":403}""")).Should().BeOfType<ConnectorError.NotFoundError>(
            "403 na busca, o recurso principal, é pedido de outra conta");
        (await ErrorAsync(HttpStatusCode.TooManyRequests, """{"message":"too many","error":"local_rate_limited","status":429}""")).Should().BeOfType<ConnectorError.RateLimitedError>();

        // Id, data e motivo fora da forma seguem crus para a base recusar com registro; o motivo com HTML vira nulo no saneamento da base.
        _fake.Forced.TryRemove(search, out _);
        Claim(order, c => { c["id"] = "<b>1</b>"; c["date_created"] = "3026-99-99"; c["reason_id"] = "<img src=x>"; });
        var (page, _) = await ReadAsync(order);
        var raw = page.Incidents.Single();
        (raw.ExternalId, raw.OpenedAt).Should().Be(("<b>1</b>", (DateTimeOffset?)null));
        ChannelIncidentInput.Sanitize(new ChannelIncidentRaw(raw.Kind, raw.ExternalId, raw.Status, raw.Outcome, raw.Amount, raw.OpenedAt, raw.ClosedAt, raw.RespondBy,
            raw.ReasonCode)).Rejection.Should().NotBeNull();
    }

    [Fact]
    public async Task Devolucao_negada_entra_sem_andamento_e_id_invalido_nao_chama_o_canal()
    {
        var order = FakeMercadoLivre.NewOrderId();
        var id = Claim(order, withReturn: true);
        _fake.Forced["/post-purchase/v2/claims/" + id + "/returns"] = (HttpStatusCode.Forbidden, """{"message":"forbidden","status":403}""");

        var (page, _) = await ReadAsync(order);
        (page.Incidents.Single().Kind, page.Incidents.Single().ReturnApproved).Should().Be((ChannelIncidentKinds.Return, false), "403 no sub-recurso não some com a ocorrência");

        var before = _fake.Calls.Count;
        (await Connector().GetIncidentsAsync(Call(), "../orders/1", new ChannelCallMeter())).Error.Should().BeOfType<ConnectorError.RejectedError>();
        _fake.Calls.Count.Should().Be(before);
    }
}
