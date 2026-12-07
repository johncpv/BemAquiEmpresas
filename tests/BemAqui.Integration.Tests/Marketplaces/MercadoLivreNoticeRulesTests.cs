using System.Net;
using System.Text;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Application.Notices;
using BemAqui.Marketplaces.Application.Queue;
using BemAqui.Marketplaces.Domain;
using BemAqui.Marketplaces.Infrastructure.Connectors.MercadoLivre;
using FluentAssertions;
using Microsoft.Extensions.Options;

namespace BemAqui.Integration.Tests.Marketplaces;

/// <summary>
/// MKT-01b, unidade (sem banco): leitura do aviso do Mercado Livre por tópico (CA 2), corpos inválidos e maliciosos (CA 3), o mapa tópico → reconsulta (CA 6),
/// a lista de perdidos (CA 9) e os nomes do canal só no conector, marcados "a confirmar" (CA 11). Avisos montados, com ids fictícios (CA 12).
/// </summary>
public class MercadoLivreNoticeRulesTests
{
    private const string Seller = "123456789";

    private static ReadOnlyMemory<byte> Body(string json) => Encoding.UTF8.GetBytes(json);

    private static ChannelNotice? Parse(string json) => MercadoLivreNotices.Parse(Body(json));

    private static MercadoLivreConnector Connector(HttpMessageHandler handler) => new(new HandlerHttpClientFactory(handler));

    private static ChannelCall Call() => new(new ChannelAccountRef(Guid.NewGuid(), Seller), new BearerCanary("ACESSO-CANARIO-01b"), MercadoLivreLimits.Defaults);

    // ---- CA 2: um aviso montado por tópico

    [Theory]
    [InlineData("orders_v2", "/orders/2000012345", ChannelNoticeTopics.Order, "2000012345")]
    [InlineData("items", "/items/MLB1234567", ChannelNoticeTopics.Listing, "MLB1234567")]
    [InlineData("shipments", "/shipments/4000012345", ChannelNoticeTopics.Shipment, "4000012345")]
    [InlineData("payments", "/collections/3000012345", ChannelNoticeTopics.Payment, "3000012345")]
    [InlineData("questions", "/questions/5000012345", ChannelNoticeTopics.Question, "5000012345")]
    [InlineData("messages", "0a1b2c3d4e5f60718293a4b5c6d7e8f9", ChannelNoticeTopics.Other, "0a1b2c3d4e5f60718293a4b5c6d7e8f9")]
    [InlineData("items_prices", "/items/MLB1234567/prices", ChannelNoticeTopics.Other, "prices")]
    [InlineData("topico_novo_do_canal", "/coisa/123", ChannelNoticeTopics.Other, "123")]
    public void Le_o_vendedor_o_aplicativo_o_topico_neutro_o_id_e_o_envio(string topic, string resource, string neutral, string id)
    {
        var notice = Parse(FakeMercadoLivre.Notice(topic, resource, Seller));

        notice.Should().Be(new ChannelNotice(Seller, "1234567890", neutral, id, new DateTimeOffset(2026, 12, 6, 12, 0, 0, TimeSpan.Zero)));
        new System.Text.RegularExpressions.Regex(MercadoLivreNotices.ResourceFormats[neutral]).IsMatch(id).Should().BeTrue("o id extraído cabe no formato que o conector declara");
    }

    [Fact]
    public void Campos_a_mais_sao_ignorados_e_vendedor_em_texto_e_aceito()
    {
        var notice = Parse("""{"resource":"/questions/5000012345","user_id":"123456789","topic":"questions","application_id":"1234567890","attempts":3,"actions":["x"],"extra":{"a":[1,2]}}""");
        notice.Should().Be(new ChannelNotice(Seller, "1234567890", ChannelNoticeTopics.Question, "5000012345"));
        Parse("""{"resource":"/orders/1","user_id":123456789,"topic":"orders_v2"}""")!.AppId.Should().BeNull("sem aplicativo no corpo, o núcleo não compara");
    }

    // ---- CA 3: corpos inválidos e maliciosos; o recurso nunca é endereço

    [Theory]
    [InlineData("{")]
    [InlineData("[]")]
    [InlineData("null")]
    [InlineData("""{"user_id":123456789,"topic":"orders_v2"}""")]
    [InlineData("""{"resource":"/orders/1","topic":"orders_v2"}""")]
    [InlineData("""{"resource":"/orders/1","user_id":123456789}""")]
    [InlineData("""{"resource":1,"user_id":123456789,"topic":"orders_v2"}""")]
    [InlineData("""{"resource":"/orders/1","user_id":-5,"topic":"orders_v2"}""")]
    [InlineData("""{"resource":"/orders/1","user_id":"12a","topic":"orders_v2"}""")]
    [InlineData("""{"resource":"/orders/1","user_id":1.5,"topic":"orders_v2"}""")]
    [InlineData("""{"resource":"/orders/1","user_id":123456789,"topic":7}""")]
    [InlineData("""{"resource":"/orders/1","user_id":123456789,"topic":"orders_v2","application_id":"outro-app"}""")]
    [InlineData("""{"resource":"https://evil.example/orders/1","user_id":123456789,"topic":"orders_v2"}""")]
    [InlineData("""{"resource":"/orders/../users/1","user_id":123456789,"topic":"orders_v2"}""")]
    [InlineData("""{"resource":"/orders/1/../../2","user_id":123456789,"topic":"orders_v2"}""")]
    [InlineData("""{"resource":"/orders/1?x=y","user_id":123456789,"topic":"orders_v2"}""")]
    [InlineData("""{"resource":"/items/MLA123","user_id":123456789,"topic":"items"}""")]
    [InlineData("""{"resource":"/items/MLB1 ","user_id":123456789,"topic":"items"}""")]
    [InlineData("""{"resource":"/orders/123456789012345678901234","user_id":123456789,"topic":"orders_v2"}""")]
    [InlineData("""{"resource":"https://evil.example/x","user_id":123456789,"topic":"messages"}""")]
    [InlineData("""{"resource":"../../etc/passwd","user_id":123456789,"topic":"messages"}""")]
    public void Corpo_quebrado_tipo_errado_ou_recurso_fora_do_formato_e_ilegivel(string json) =>
        Parse(json).Should().BeNull();

    [Fact]
    public void Texto_longo_no_recurso_ou_no_topico_e_ilegivel()
    {
        Parse("{\"resource\":\"/orders/" + new string('1', 300) + "\",\"user_id\":123456789,\"topic\":\"orders_v2\"}").Should().BeNull();
        Parse("{\"resource\":\"/orders/1\",\"user_id\":123456789,\"topic\":\"" + new string('t', 100) + "\"}").Should().BeNull();
        Parse("{\"resource\":\"" + string.Concat(Enumerable.Repeat("a/", 20)) + "b\",\"user_id\":123456789,\"topic\":\"messages\"}").Should().BeNull();
    }

    [Fact]
    public void O_conector_passa_no_registro_com_os_formatos_e_a_capacidade_de_perdidos()
    {
        var connector = Connector(new ScriptedHandler(_ => throw new InvalidOperationException("a leitura não chama o canal")));
        ConnectorRegistry.Validate([connector]).Should().BeEmpty();
        connector.Capabilities.Should().HaveFlag(ConnectorCapabilities.MissedNotifications);
        connector.NoticeResourceFormats.Keys.Should().BeEquivalentTo(ChannelNoticeTopics.All.Except([ChannelNoticeTopics.Claim]),
            "reclamação fica para a MKT-01i: o tópico do canal entra como 'outro'");
        connector.ParseNotification(Body(FakeMercadoLivre.Notice("items", "/items/MLB1", Seller)))!.Topic.Should().Be(ChannelNoticeTopics.Listing);
    }

    // ---- CA 6: do tópico neutro ao pedido de reconsulta

    [Fact]
    public void Anuncio_pedido_e_envio_pedem_reconsulta_e_o_resto_nao()
    {
        QueueNoticeSink.TopicKinds.Should().BeEquivalentTo(new Dictionary<string, string>
        {
            [ChannelNoticeTopics.Listing] = ListingSyncKinds.Fetch,
            [ChannelNoticeTopics.Order] = NoticeSyncKinds.FetchOrder,
            [ChannelNoticeTopics.Shipment] = NoticeSyncKinds.FetchShipment,
        });
        foreach (var topic in new[] { ChannelNoticeTopics.Payment, ChannelNoticeTopics.Question, ChannelNoticeTopics.Claim, ChannelNoticeTopics.Other })
        {
            QueueNoticeSink.TopicKinds.ContainsKey(topic).Should().BeFalse(topic + " não pede reconsulta");
        }

        foreach (var kind in QueueNoticeSink.TopicKinds.Values.Append(NoticeSyncKinds.Missed))
        {
            SyncKinds.IsKind(kind).Should().BeTrue();
        }
    }

    // ---- CA 9 e 10: a lista de perdidos

    [Fact]
    public async Task Perdidos_um_topico_por_chamada_com_o_site_em_items_e_o_cursor_do_conector()
    {
        var page = Enumerable.Range(1, 10).Select(i => FakeMercadoLivre.Notice("items", "/items/MLB" + i, Seller)).ToList();
        var handler = new ScriptedHandler(r => FakeMercadoLivre.Json(HttpStatusCode.OK, "{\"messages\":[" + string.Join(',', page) + "]}"));
        var connector = Connector(handler);

        var first = await connector.ListMissedNoticesAsync(Call(), "1234567890", "1:0");
        first.IsSuccess.Should().BeTrue();
        first.Value.Notices.Should().HaveCount(10).And.OnlyContain(n => n.Topic == ChannelNoticeTopics.Listing && n.SellerId == Seller);
        first.Value.NextCursor.Should().Be("1:10", "página cheia: a próxima do mesmo tópico");
        handler.Last!.RequestUri!.Host.Should().Be(MercadoLivreConnector.ApiHost);
        handler.Last.RequestUri.AbsolutePath.Should().Be("/missed_feeds");
        handler.Last.RequestUri.Query.Should().Contain("app_id=1234567890").And.Contain("topic=items").And.Contain("site_id=MLB").And.Contain("offset=0").And.Contain("limit=10");
        handler.Last.Headers.Authorization!.ToString().Should().Be("Bearer ACESSO-CANARIO-01b");

        MercadoLivreNotices.NextCursor(0, 0, 3, 10).Should().Be("1:0", "página incompleta: o próximo tópico");
        MercadoLivreNotices.NextCursor(MercadoLivreNotices.MissedTopics.Count - 1, 0, 0, 10).Should().BeNull("depois do último tópico, acabou");
        MercadoLivreNotices.NextCursor(0, MercadoLivreLimits.MissedNoticeMaxOffset, 10, 10).Should().Be("1:0", "o deslocamento tem teto");
    }

    [Fact]
    public async Task Perdidos_cursor_ou_aplicativo_fora_da_forma_nem_saem_e_resposta_sem_lista_e_recusada()
    {
        var handler = new ScriptedHandler(_ => FakeMercadoLivre.Json(HttpStatusCode.OK, """{"results":[]}"""));
        var connector = Connector(handler);
        foreach (var (app, cursor) in new[] { ("1234567890", "9:0"), ("1234567890", "0:-1"), ("1234567890", "x"), ("1234567890", "0:999999"), ("abc", (string?)null), ("", null) })
        {
            (await connector.ListMissedNoticesAsync(Call(), app, cursor)).Error.Should().BeOfType<ConnectorError.RejectedError>();
        }

        handler.Calls.Should().Be(0);
        (await connector.ListMissedNoticesAsync(Call(), "1234567890", null)).Error.Should().BeOfType<ConnectorError.RejectedError>("sem a lista, a resposta inteira é recusada");
        handler.Last!.RequestUri!.Query.Should().Contain("topic=orders_v2").And.NotContain("site_id");
    }

    [Fact]
    public void Item_ilegivel_da_lista_fica_de_fora_sem_derrubar_a_pagina()
    {
        var body = Encoding.UTF8.GetBytes("{\"messages\":[" + FakeMercadoLivre.Notice("orders_v2", "/orders/1", Seller) + ",{\"resource\":\"https://x\",\"user_id\":1,\"topic\":\"orders_v2\"},7]}");
        var notices = MercadoLivreNotices.ReadMissed(body, out var read);
        read.Should().Be(3);
        notices.Should().ContainSingle().Which.ResourceId.Should().Be("1");
    }

    [Fact]
    public void Impressao_digital_e_estavel_e_muda_com_o_envio()
    {
        var a = new ChannelNotice(Seller, null, ChannelNoticeTopics.Order, "1", new DateTimeOffset(2026, 12, 6, 12, 0, 0, TimeSpan.Zero));
        MissedNoticesExecutor.Fingerprint("canal", a, Day).Should().Be(MissedNoticesExecutor.Fingerprint("canal", a with { AppId = "1234567890" }, Day), "o aplicativo não muda o aviso");
        MissedNoticesExecutor.Fingerprint("canal", a, Day).Should().NotBe(MissedNoticesExecutor.Fingerprint("canal", a with { SentAt = a.SentAt!.Value.AddSeconds(1) }, Day));
        MissedNoticesExecutor.Fingerprint("canal", a, Day).Should().Be(MissedNoticesExecutor.Fingerprint("canal", a, Day.AddDays(1)), "com o envio, o dia em que foi achado não muda o aviso");
        MissedNoticesExecutor.Fingerprint("canal", a, Day).Should().HaveLength(32);
        System.Text.Json.JsonDocument.Parse(MissedNoticesExecutor.Payload("id", "canal", a)).RootElement.EnumerateObject().Select(p => p.Name)
            .Should().BeEquivalentTo("noticeId", "channel", "sellerId", "topic", "resourceId");
        ChannelNoticeHandler.Read(MissedNoticesExecutor.Payload("id", "canal", a)).Should().Be(new NoticeContent("canal", Seller, ChannelNoticeTopics.Order, "1"));
    }

    private static readonly DateOnly Day = new(2026, 12, 6);

    // ---- revisão de segurança: B1, B2, B4, M2 e a conferência desligada por padrão (M1)

    [Fact]
    public void B1_impressao_digital_separa_avisos_do_mesmo_recurso_pelo_id_do_canal_ou_pelo_dia_achado()
    {
        var bare = new ChannelNotice(Seller, null, ChannelNoticeTopics.Order, "1");
        MissedNoticesExecutor.Fingerprint("canal", bare with { NoticeId = "aviso-a" }, Day)
            .Should().NotBe(MissedNoticesExecutor.Fingerprint("canal", bare with { NoticeId = "aviso-b" }, Day), "o id do aviso no canal separa um aviso do outro");
        MissedNoticesExecutor.Fingerprint("canal", bare with { NoticeId = "aviso-a" }, Day)
            .Should().Be(MissedNoticesExecutor.Fingerprint("canal", bare with { NoticeId = "aviso-a", SentAt = DateTimeOffset.UnixEpoch }, Day.AddDays(1)), "com o id, nada mais conta");
        MissedNoticesExecutor.Fingerprint("canal", bare, Day).Should().Be(MissedNoticesExecutor.Fingerprint("canal", bare, Day), "achado no mesmo dia: o mesmo aviso");
        MissedNoticesExecutor.Fingerprint("canal", bare, Day).Should().NotBe(MissedNoticesExecutor.Fingerprint("canal", bare, Day.AddDays(1)), "sem id e sem envio, o dia em que foi achado separa");
        MissedNoticesExecutor.Fingerprint("canal", bare with { NoticeId = "../x" }, Day)
            .Should().Be(MissedNoticesExecutor.Fingerprint("canal", bare, Day), "id fora da forma é ignorado");

        var body = Encoding.UTF8.GetBytes("{\"messages\":[" + FakeMercadoLivre.Notice("orders_v2", "/orders/1", Seller).Replace("\"_id\":\"", "\"_id\":\"x", StringComparison.Ordinal) + "]}");
        MercadoLivreNotices.ReadMissed(body, out _)!.Should().ContainSingle().Which.NoticeId.Should().StartWith("x", "o _id da lista vira o id do aviso");
    }

    [Fact]
    public async Task B2_lista_com_itens_e_nenhum_legivel_e_erro_e_lista_vazia_e_ok()
    {
        var illegible = Encoding.UTF8.GetBytes("""{"messages":[{"recurso":"/orders/1","vendedor":1},{"resource":"https://x","user_id":1,"topic":"orders_v2"}]}""");
        MercadoLivreNotices.ReadMissed(illegible, out var read).Should().BeNull("o formato mudou: não é \"ok com zero\"");
        read.Should().Be(2);
        MercadoLivreNotices.ReadMissed(Encoding.UTF8.GetBytes("""{"messages":[]}"""), out _).Should().BeEmpty();

        var connector = Connector(new ScriptedHandler(_ => FakeMercadoLivre.Json(HttpStatusCode.OK, Encoding.UTF8.GetString(illegible))));
        var result = await connector.ListMissedNoticesAsync(Call(), "1234567890", null);
        result.Error.Should().BeOfType<ConnectorError.RejectedError>().Which.Code.Should().Be(ConnectorGuard.InvalidValueCode);
        MissedNoticesExecutor.Classify(result.Error!, hadCursor: false).Should().Be(MissedFailureAction.Retry, "a falha fica visível e o evento WebhookGap não fecha");
    }

    [Fact]
    public async Task B4_cursor_gravado_fora_da_forma_recomeca_do_zero()
    {
        var handler = new ScriptedHandler(_ => FakeMercadoLivre.Json(HttpStatusCode.OK, """{"messages":[]}"""));
        var result = await Connector(handler).ListMissedNoticesAsync(Call(), "1234567890", "9:0");
        handler.Calls.Should().Be(0);
        MissedNoticesExecutor.Classify(result.Error!, hadCursor: true).Should().Be(MissedFailureAction.ResetCursor);
        MissedNoticesExecutor.Classify(result.Error!, hadCursor: false).Should().Be(MissedFailureAction.Retry);
    }

    [Fact]
    public async Task M2_recusa_permanente_do_canal_conta_como_tentativa_e_respeita_o_intervalo()
    {
        var handler = new ScriptedHandler(_ => FakeMercadoLivre.Json(HttpStatusCode.Forbidden, """{"message":"forbidden","error":"forbidden","status":403,"cause":[]}"""));
        var refused = await Connector(handler).ListMissedNoticesAsync(Call(), "1234567890", null);
        MissedNoticesExecutor.Classify(refused.Error!, hadCursor: false).Should().Be(MissedFailureAction.Refused);
        MissedNoticesExecutor.Classify(ConnectorError.NotFound(), hadCursor: true).Should().Be(MissedFailureAction.Refused);
        MissedNoticesExecutor.Classify(ConnectorError.Transient(), hadCursor: true).Should().Be(MissedFailureAction.Retry);
        MissedNoticesExecutor.Classify(ConnectorError.Unauthorized(), hadCursor: false).Should().Be(MissedFailureAction.Retry, "401 é da conta: a renovação resolve");
        MissedNoticesExecutor.Classify(ConnectorError.RateLimited(ConnectorScope.App), hadCursor: false).Should().Be(MissedFailureAction.Retry);

        var now = new DateTimeOffset(2026, 12, 7, 12, 0, 0, TimeSpan.Zero);
        var interval = MercadoLivreLimits.Defaults.MissedNoticeInterval;
        MissedNoticesJob.IsDue(null, null, now, interval).Should().BeTrue();
        MissedNoticesJob.IsDue(null, now.AddMinutes(-10), now, interval).Should().BeFalse("a recusa de 10 minutos atrás conta como tentativa");
        MissedNoticesJob.IsDue(now.AddHours(-5), now.AddMinutes(-10), now, interval).Should().BeFalse();
        MissedNoticesJob.IsDue(now.AddHours(-5), now.AddMinutes(-31), now, interval).Should().BeTrue();
        MercadoLivreLimits.Table.Should().ContainSingle(l => l.Name == "MissedFeedsAccess").Which.Source.Should().Contain(MercadoLivreLimits.MissedFeedsAccessToConfirm);
    }

    [Fact]
    public async Task M1_conferencia_desligada_por_padrao_nao_chama_o_canal()
    {
        new ChannelQueueOptions().MissedNoticesEnabled.Should().BeFalse("a conferência por conta fica desligada até a MKT-01b2");
        var handler = new ScriptedHandler(_ => FakeMercadoLivre.Json(HttpStatusCode.OK, """{"messages":[]}"""));
        var connector = Connector(handler);
        var executor = new MissedNoticesExecutor(null!, null!, null!, null!, null!, null!, null!, null!, Options.Create(new ChannelQueueOptions()), TimeProvider.System);
        var context = new SyncContext(Guid.NewGuid(), NoticeSyncKinds.Missed, NoticeSyncKinds.MissedKey, new Dictionary<string, string>(), SyncRequestOrigin.System, Call(), connector);

        (await executor.ExecuteAsync(context, CancellationToken.None)).Error.Should().BeNull();
        handler.Calls.Should().Be(0);
    }

    // ---- CA 11: nomes e números do aviso só no conector, marcados "a confirmar"

    [Fact]
    public void Nomes_dos_topicos_e_formatos_estao_na_tabela_marcados_a_confirmar()
    {
        foreach (var name in new[] { "NoticeTopics", "NoticeResources", "NoticeRetries", "MissedTopics" })
        {
            MercadoLivreLimits.Table.Should().ContainSingle(l => l.Name == name).Which.Source.Should().Contain(MercadoLivreLimits.ToConfirm);
        }

        MercadoLivreLimits.Defaults.NoticeAnswerDeadline.Should().Be(TimeSpan.FromMilliseconds(500), "o prazo declarado é o que a rota mede (MKT-00c2)");
        MercadoLivreLimits.Defaults.MissedNoticePageSize.Should().Be(10);
        MercadoLivreLimits.Defaults.MissedNoticeInterval.Should().BeLessThan(MercadoLivreLimits.Defaults.MissedNoticeWindow);
    }
}
