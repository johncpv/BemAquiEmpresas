using System.Net;
using System.Text;
using BemAqui.BuildingBlocks.Observability;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Host.Marketplaces;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Application.Notices;
using BemAqui.Marketplaces.Application.Queue;
using BemAqui.Marketplaces.Domain;
using BemAqui.Platform.Application.Marketplaces;
using BemAqui.Platform.Domain;
using FluentAssertions;
using Microsoft.Extensions.Options;

namespace BemAqui.Integration.Tests.Marketplaces;

/// <summary>MKT-00c2: regras puras da recepção de avisos (leitura do corpo, formatos, limites, origem, alerta, memória de recurso negado). Sem banco.</summary>
public class ChannelNoticeRulesTests
{
    private const string Module = "partner_apps";

    private sealed class ManualClock(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset _now = now;

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now += by;
    }

    private sealed class FixedTenant(Guid? id) : ITenantContext
    {
        public TenantInfo? Tenant => id is { } value ? new TenantInfo(value, "t" + value.ToString("N")[..6], TenantStatus.Active) : null;
    }

    private static ChannelNoticeReader Reader(params IMarketplaceConnector[] connectors) =>
        new(new ConnectorRegistry(connectors.Length == 0 ? [new TestConnector("test", Module)] : connectors));

    private static byte[] Body(string json) => Encoding.UTF8.GetBytes(json);

    private static string Notice(string topic, string resource, string seller = "\"S1\"", string app = "\"cliente-test\"") =>
        $$"""{"user_id":{{seller}},"application_id":{{app}},"topic":"{{topic}}","resource":"{{resource}}"}""";

    private static IOptions<MarketplacePlatformOptions> Options(Action<MarketplaceNoticeOptions> configure)
    {
        var options = new MarketplacePlatformOptions();
        configure(options.Notices);
        return Microsoft.Extensions.Options.Options.Create(options);
    }

    // ---- CA 4 e 8: os quatro campos, tópico neutro e formato do recurso por tópico.

    [Fact]
    public void Aviso_valido_vira_os_quatro_campos_com_o_topico_neutro()
    {
        var read = Reader().Read("test", Body(Notice("orders", "/orders/123")));
        read.Status.Should().Be(NoticeReadStatus.Read);
        read.Notice.Should().Be(new ChannelNotice("S1", "cliente-test", ChannelNoticeTopics.Order, "123"));

        Reader().Read("test", Body(Notice("items", "/items/ITM42"))).Notice!.Topic.Should().Be(ChannelNoticeTopics.Listing);
        Reader().Read("test", Body(Notice("orders", "/orders/1", seller: "123456"))).Notice!.SellerId.Should().Be("123456", "id numérico do vendedor vira texto");
    }

    [Theory]
    [InlineData("/orders/../../etc/passwd")]
    [InlineData("/orders/123?access_token=x")]
    [InlineData("/orders/https:%2F%2Fevil.example")]
    [InlineData("/orders/123%00")]
    [InlineData("/orders/12 3")]
    [InlineData("/orders/")]
    [InlineData("/orders/123456789012345678901")]
    [InlineData("/orders/ITM123")]
    public void Recurso_fora_do_formato_do_topico_e_ilegivel_e_nunca_vira_endereco(string resource)
    {
        Reader().Read("test", Body(Notice("orders", resource))).Status.Should().Be(NoticeReadStatus.Illegible);
    }

    [Fact]
    public void Formato_e_por_topico_o_id_de_um_nao_passa_no_outro()
    {
        Reader().Read("test", Body(Notice("items", "/items/123"))).Status.Should().Be(NoticeReadStatus.Illegible, "anúncio exige ITM");
        Reader().Read("test", Body(Notice("items", "/items/ITM123"))).Status.Should().Be(NoticeReadStatus.Read);
    }

    [Theory]
    [InlineData("nada de json")]
    [InlineData("{}")]
    [InlineData("[]")]
    [InlineData("""{"boom":1}""")]
    [InlineData("""{"user_id":"S1","topic":"desconhecido","resource":"/x/1"}""")]
    [InlineData("""{"user_id":"S1","topic":"orders","resource":123}""")]
    [InlineData("""{"user_id":"","topic":"orders","resource":"/orders/1"}""")]
    [InlineData("""{"user_id":"S 1","topic":"orders","resource":"/orders/1"}""")]
    public void Corpo_malformado_ou_excecao_do_conector_e_ilegivel(string json)
    {
        Reader().Read("test", Body(json)).Status.Should().Be(NoticeReadStatus.Illegible);
    }

    [Fact]
    public void Aplicativo_com_caractere_de_controle_ou_longo_demais_e_ilegivel()
    {
        Reader().Read("test", Body(Notice("orders", "/orders/1", app: "\"app\\u0000\""))).Status.Should().Be(NoticeReadStatus.Illegible);
        Reader().Read("test", Body(Notice("orders", "/orders/1", app: "\"" + new string('a', 81) + "\""))).Status.Should().Be(NoticeReadStatus.Illegible);
        Reader().Read("test", Body("""{"user_id":"S1","topic":"orders","resource":"/orders/1"}""")).Status.Should().Be(NoticeReadStatus.Read, "sem aplicativo no corpo, não há o que conferir");
    }

    [Fact]
    public void Canal_sem_conector_e_desconhecido()
    {
        var reader = Reader();
        reader.Read("outro", Body(Notice("orders", "/orders/1"))).Status.Should().Be(NoticeReadStatus.UnknownChannel);
        reader.IsKnownChannel("outro").Should().BeFalse();
        reader.IsKnownChannel(null).Should().BeFalse();
        reader.IsKnownChannel("test").Should().BeTrue();
    }

    [Theory]
    [InlineData("^[0-9]+$", true)]
    [InlineData("[0-9]+", false)]
    [InlineData("^[0-9]+", false)]
    [InlineData("^([0-9]+$", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Formato_do_conector_precisa_ser_ancorado_e_compilar(string? format, bool valid)
    {
        ChannelNoticeReader.IsValidFormat(format).Should().Be(valid);
        ChannelNoticeReader.IsValidFormat("^" + new string('a', 200) + "$").Should().BeFalse("expressão longa demais");
    }

    [Fact]
    public void Conector_com_topico_desconhecido_ou_formato_solto_derruba_a_subida()
    {
        var badTopic = new TestConnector("test", Module) { NoticeResourceFormats = new Dictionary<string, string> { ["pedidos"] = "^[0-9]+$" } };
        ConnectorRegistry.Validate([badTopic]).Should().Contain(p => p.Contains("tópico neutro", StringComparison.Ordinal));

        var loose = new TestConnector("test", Module) { NoticeResourceFormats = new Dictionary<string, string> { [ChannelNoticeTopics.Order] = ".*" } };
        ConnectorRegistry.Validate([loose]).Should().Contain(p => p.Contains("ancorada", StringComparison.Ordinal));
    }

    [Fact]
    public void Topico_sem_formato_declarado_e_ilegivel()
    {
        var connector = new TestConnector("test", Module) { NoticeResourceFormats = new Dictionary<string, string> { [ChannelNoticeTopics.Order] = "^[0-9]{1,20}$" } };
        Reader(connector).Read("test", Body(Notice("shipments", "/shipments/1"))).Status.Should().Be(NoticeReadStatus.Illegible);
    }

    // ---- CA 7: tempo mínimo igual para todos, nunca acima da metade do menor prazo.

    [Fact]
    public void Tempo_minimo_e_o_configurado_limitado_a_metade_do_menor_prazo()
    {
        var options = new MarketplaceNoticeOptions { MinResponseMilliseconds = 300 };
        ChannelNoticeRoute.MinimumResponse(options, null).Should().Be(TimeSpan.FromMilliseconds(300));
        ChannelNoticeRoute.MinimumResponse(options, TimeSpan.FromSeconds(5)).Should().Be(TimeSpan.FromMilliseconds(300));
        ChannelNoticeRoute.MinimumResponse(options, TimeSpan.FromMilliseconds(400)).Should().Be(TimeSpan.FromMilliseconds(200));
        ChannelNoticeRoute.MinimumResponse(new MarketplaceNoticeOptions { MinResponseMilliseconds = -5 }, null).Should().Be(TimeSpan.Zero);
        Reader().ShortestAnswerDeadline().Should().Be(TimeSpan.FromSeconds(5));
    }

    // ---- CA 11: o app id é comparado em tempo constante; ausência não confere.

    [Fact]
    public void Aplicativo_do_corpo_tem_que_ser_o_nosso()
    {
        ChannelNoticeRoute.SameApp("cliente-test", "cliente-test").Should().BeTrue();
        ChannelNoticeRoute.SameApp("cliente-outro", "cliente-test").Should().BeFalse();
        ChannelNoticeRoute.SameApp("cliente-test", null).Should().BeFalse();
    }

    // ---- CA 9: limite por vendedor.

    [Fact]
    public void Limite_por_vendedor_conta_por_canal_e_vendedor_e_zera_no_minuto_seguinte()
    {
        var clock = new ManualClock(new DateTimeOffset(2026, 12, 6, 12, 0, 0, TimeSpan.Zero));
        var limiter = new NoticeSellerLimiter(Options(o => o.PerSellerPerMinute = 2), clock);

        limiter.TryAcquire("test", "203.0.113.7", "S1").Should().BeTrue();
        limiter.TryAcquire("test", "203.0.113.7", "S1").Should().BeTrue();
        limiter.TryAcquire("test", "203.0.113.7", "S1").Should().BeFalse();
        limiter.TryAcquire("test", "203.0.113.7", "S2").Should().BeTrue("outro vendedor tem a própria janela");
        limiter.TryAcquire("other", "203.0.113.7", "S1").Should().BeTrue("outro canal tem a própria janela");

        clock.Advance(TimeSpan.FromMinutes(1));
        limiter.TryAcquire("test", "203.0.113.7", "S1").Should().BeTrue();
    }

    [Fact]
    public void Limite_e_por_origem_e_vendedor_e_quem_forja_de_outro_endereco_nao_esgota_o_do_vendedor_legitimo()
    {
        var clock = new ManualClock(new DateTimeOffset(2026, 12, 6, 12, 0, 0, TimeSpan.Zero));
        var limiter = new NoticeSellerLimiter(Options(o => o.PerSellerPerMinute = 2), clock);

        for (var i = 0; i < 500; i++)
        {
            limiter.TryAcquire("test", "198.51.100.66", "S1");
        }

        limiter.TryAcquire("test", "198.51.100.66", "S1").Should().BeFalse("o atacante esgotou a própria janela");
        limiter.TryAcquire("test", "203.0.113.7", "S1").Should().BeTrue("o canal legítimo, de outra origem, segue com a janela intacta");
    }

    [Fact]
    public void Origem_ipv6_conta_pelo_prefixo_64_e_ipv4_mapeado_e_o_mesmo_ipv4()
    {
        ChannelNoticeRoute.SourceKey(IPAddress.Parse("2001:db8:1:2:aaaa:bbbb:cccc:dddd")).Should().Be(ChannelNoticeRoute.SourceKey(IPAddress.Parse("2001:db8:1:2::1")));
        ChannelNoticeRoute.SourceKey(IPAddress.Parse("2001:db8:1:3::1")).Should().NotBe(ChannelNoticeRoute.SourceKey(IPAddress.Parse("2001:db8:1:2::1")));
        ChannelNoticeRoute.SourceKey(IPAddress.Parse("203.0.113.9").MapToIPv6()).Should().Be("203.0.113.9");
        ChannelNoticeRoute.SourceKey(null).Should().Be("-");
    }

    private sealed class FakeEnvironment(string name) : Microsoft.Extensions.Hosting.IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;

        public string ApplicationName { get; set; } = "teste";

        public string ContentRootPath { get; set; } = ".";

        public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } = new Microsoft.Extensions.FileProviders.NullFileProvider();
    }

    [Theory]
    [InlineData("Production", false, false)]
    [InlineData("Production", true, true)]
    [InlineData("Development", false, true)]
    [InlineData("Testing", false, true)]
    public void Em_producao_a_recepcao_so_liga_com_origem_permitida_em_todo_canal_com_conector(string environment, bool withSources, bool valid)
    {
        var platform = Microsoft.Extensions.Options.Options.Create(new BemAqui.Host.Tenancy.PlatformHostOptions { Host = "plataforma.example.com.br" });
        var validator = new NoticeOptionsValidator(platform, new FakeEnvironment(environment), new ChannelNoticeReader(new ConnectorRegistry([new TestConnector("test", Module)])));
        var options = new MarketplacePlatformOptions { IntegrationsHost = "integracoes.example.com.br" };
        options.Notices.Enabled = true;
        if (withSources)
        {
            options.Notices.AllowedSources["test"] = ["203.0.113.0/24"];
        }

        validator.Validate(null, options).Succeeded.Should().Be(valid);

        options.Notices.Enabled = false;
        validator.Validate(null, options).Succeeded.Should().BeTrue("desligada, nada é exigido");
    }

    // ---- CA 10: lista de origem por canal.

    [Fact]
    public void Lista_de_origem_filtra_so_o_canal_configurado()
    {
        var filter = new NoticeSourceFilter(Options(o => o.AllowedSources["test"] = ["203.0.113.0/24", "2001:db8::1"]));

        filter.IsAllowed("test", IPAddress.Parse("203.0.113.9")).Should().BeTrue();
        filter.IsAllowed("test", IPAddress.Parse("203.0.113.9").MapToIPv6()).Should().BeTrue("IPv4 mapeado em IPv6 é o mesmo endereço");
        filter.IsAllowed("test", IPAddress.Parse("198.51.100.1")).Should().BeFalse();
        filter.IsAllowed("test", IPAddress.Parse("2001:db8::1")).Should().BeTrue();
        filter.IsAllowed("test", null).Should().BeFalse();
        filter.IsAllowed("other", IPAddress.Parse("198.51.100.1")).Should().BeTrue("canal sem lista não tem filtro");

        NoticeSourceFilter.TryParse("não é ip", out _).Should().BeFalse();
        NoticeSourceFilter.TryParse("203.0.113.0/99", out _).Should().BeFalse();
    }

    // ---- CA 13: alerta de descarte, uma vez por janela, sem vendedor nem corpo.

    [Fact]
    public async Task Descartes_acima_do_limiar_alertam_uma_vez_por_janela()
    {
        var clock = new ManualClock(new DateTimeOffset(2026, 12, 6, 12, 0, 0, TimeSpan.Zero));
        var sink = new BemAqui.Integration.Tests.Observability.CapturingAlertSink();
        using var monitor = new MarketplaceNoticeMonitor(sink, Options(o => { o.DiscardAlertThreshold = 3; o.DiscardAlertWindowMinutes = 5; }), clock);

        (await monitor.RecordAsync("test", NoticeDiscardReasons.UnknownSeller)).Should().BeFalse();
        (await monitor.RecordAsync("test", NoticeDiscardReasons.UnknownSeller)).Should().BeFalse();
        (await monitor.RecordAsync("test", NoticeDiscardReasons.UnknownSeller)).Should().BeTrue();
        (await monitor.RecordAsync("test", NoticeDiscardReasons.UnknownSeller)).Should().BeFalse("um alerta por janela");
        (await monitor.RecordAsync(null, "motivo-inventado")).Should().BeFalse();

        sink.Raised.Should().ContainSingle().Which.Kind.Should().Be(NoticeAlerts.Discards);
        sink.Raised[0].Summary.Should().Contain("test").And.Contain(NoticeDiscardReasons.UnknownSeller).And.NotContain("S1");

        clock.Advance(TimeSpan.FromMinutes(5));
        await monitor.RecordAsync("test", NoticeDiscardReasons.UnknownSeller);
        await monitor.RecordAsync("test", NoticeDiscardReasons.UnknownSeller);
        (await monitor.RecordAsync("test", NoticeDiscardReasons.UnknownSeller)).Should().BeTrue("janela nova, alerta novo");
    }

    // ---- CA 14: espera crescente da entrega; conteúdo gravado na empresa.

    [Fact]
    public void Espera_da_entrega_cresce_e_para_em_uma_hora()
    {
        MarketplaceNoticeDelivery.Backoff(1).Should().Be(TimeSpan.FromSeconds(30));
        MarketplaceNoticeDelivery.Backoff(2).Should().Be(TimeSpan.FromMinutes(1));
        MarketplaceNoticeDelivery.Backoff(3).Should().Be(TimeSpan.FromMinutes(2));
        MarketplaceNoticeDelivery.Backoff(50).Should().Be(MarketplaceNoticeDelivery.MaxBackoff);
    }

    [Fact]
    public void O_evento_da_empresa_leva_so_os_quatro_campos_e_e_relido_com_desconfianca()
    {
        var entry = new MarketplaceNoticeInboxEntry { Channel = "test", SellerId = "S1", Topic = ChannelNoticeTopics.Order, ResourceId = "123" };
        var payload = MarketplaceNoticeDelivery.Payload(entry);
        ChannelNoticeHandler.Read(payload).Should().Be(new NoticeContent("test", "S1", ChannelNoticeTopics.Order, "123"));
        Encoding.UTF8.GetString(payload).Should().Contain(entry.Id.ToString());

        ChannelNoticeHandler.Read(Body("""{"channel":"test","sellerId":"S1","topic":"order","resourceId":"../x"}""")).Should().BeNull();
        ChannelNoticeHandler.Read(Body("""{"channel":"test","sellerId":"S1","topic":"inventado","resourceId":"1"}""")).Should().BeNull();
        ChannelNoticeHandler.Read(Body("lixo")).Should().BeNull();
    }

    // ---- CA 16: memória curta de recurso negado, por empresa.

    [Fact]
    public async Task Recurso_negado_fica_lembrado_por_empresa_e_esquece_no_prazo()
    {
        var clock = new ManualClock(new DateTimeOffset(2026, 12, 6, 12, 0, 0, TimeSpan.Zero));
        var store = new DeniedResourceStore(clock);
        var queue = Microsoft.Extensions.Options.Options.Create(new ChannelQueueOptions { DeniedResourceMinutes = 10 });
        var account = Guid.NewGuid();
        var mine = new DeniedResourceMemory(store, new FixedTenant(Guid.NewGuid()), queue);
        var other = new DeniedResourceMemory(store, new FixedTenant(Guid.NewGuid()), queue);
        var none = new DeniedResourceMemory(store, new FixedTenant(null), queue);

        await mine.RememberAsync(account, "order", "123");
        (await mine.IsDeniedAsync(account, "order", "123")).Should().BeTrue();
        (await mine.IsDeniedAsync(account, "order", "124")).Should().BeFalse();
        (await other.IsDeniedAsync(account, "order", "123")).Should().BeFalse("outra empresa nunca vê a memória desta");
        (await none.IsDeniedAsync(account, "order", "123")).Should().BeFalse("sem empresa no escopo, nada é lembrado");

        clock.Advance(TimeSpan.FromMinutes(10));
        (await mine.IsDeniedAsync(account, "order", "123")).Should().BeFalse();
    }
}
