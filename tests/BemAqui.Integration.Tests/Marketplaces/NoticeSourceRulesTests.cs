using System.Net;
using BemAqui.Host.Marketplaces;
using BemAqui.Platform.Application.Marketplaces;
using BemAqui.Platform.Domain;
using FluentAssertions;

namespace BemAqui.Integration.Tests.Marketplaces;

/// <summary>MKT-00c3: regras puras das origens confiáveis (IPv4, IPv6, CIDR, teto, prévia, leitura da página oficial, contagem do dia). Sem banco.</summary>
public class NoticeSourceRulesTests
{
    private sealed class ManualClock(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset _now = now;

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now += by;
    }

    [Fact]
    public void Lista_colada_aceita_ipv4_ipv6_e_cidr_normaliza_ordena_e_junta_repetidos()
    {
        var parsed = NoticeSourceRules.ParsePasted("Endereço IP\n203.0.113.7\n198.51.100.0/24, 2804:14c::1 ; 203.0.113.7\r\n2804:14C:AB::/48 | ::ffff:203.0.113.9");

        parsed.IsValid.Should().BeTrue();
        parsed.Entries.Should().Equal("198.51.100.0/24", "203.0.113.7", "203.0.113.9", "2804:14c::1", "2804:14c:ab::/48");
    }

    [Theory]
    [InlineData("ip-9", "Não é um IP")]
    [InlineData("203.0.113.300", "Não é um IP")]
    [InlineData("010.0.0.1", "Não é um IP")]
    [InlineData("203.0.113", "Não é um IP")]
    [InlineData("203.0.113.0/33", "Prefixo inválido")]
    [InlineData("2804:14c::/129", "Prefixo inválido")]
    [InlineData("203.0.113.5/24", "use 203.0.113.0/24")]
    [InlineData("203.0.0.0/8", "larga demais")]
    [InlineData("2804:14c::/16", "larga demais")]
    [InlineData("10.1.2.3", "interno")]
    [InlineData("192.168.0.0/16", "interno")]
    [InlineData("172.16.0.0/16", "interno")]
    [InlineData("127.0.0.1", "interno")]
    [InlineData("::1", "interno")]
    [InlineData("fe80::1", "interno")]
    [InlineData("fd00::1", "interno")]
    [InlineData("224.0.0.1", "interno")]
    [InlineData("192.0.0.8", "interno")]
    [InlineData("198.18.0.0/16", "interno")]
    [InlineData("64:ff9b::cb00:7107", "interno")]
    [InlineData("2002:cb00:7107::/48", "interno")]
    [InlineData("2001:db8::1", "interno")]
    [InlineData("::203.0.113.7", "interno")]
    public void Entrada_invalida_e_recusada_com_o_motivo(string value, string reason)
    {
        var parsed = NoticeSourceRules.ParsePasted("203.0.113.7\n" + value);

        parsed.IsValid.Should().BeFalse();
        parsed.Problems.Should().ContainSingle().Which.Message.Should().Contain(reason);
        parsed.Problems[0].Value.Should().Be(value);
    }

    [Fact]
    public void Lista_acima_do_teto_e_recusada_e_lista_vazia_e_valida()
    {
        var many = string.Join('\n', Enumerable.Range(0, MarketplaceNoticeSourceList.MaxEntries + 1).Select(i => $"203.0.{i / 256}.{i % 256}"));
        NoticeSourceRules.ParsePasted(many).TooMany.Should().BeTrue();
        NoticeSourceRules.ParsePasted(string.Join('\n', many.Split('\n').Take(MarketplaceNoticeSourceList.MaxEntries))).IsValid.Should().BeTrue();

        var empty = NoticeSourceRules.ParsePasted("  \n ");
        empty.IsValid.Should().BeTrue();
        empty.Entries.Should().BeEmpty("lista vazia é aceita: a recepção do canal fica desligada");
        NoticeSourceRules.ParsePasted(new string('1', NoticeSourceRules.MaxTextLength + 1)).IsValid.Should().BeFalse();
    }

    [Fact]
    public void Muitas_entradas_invalidas_mostram_as_primeiras_e_contam_o_resto()
    {
        var parsed = NoticeSourceRules.ParsePasted(string.Join(' ', Enumerable.Range(0, 30).Select(i => "x" + i)));

        parsed.Problems.Should().HaveCount(NoticeSourceRules.MaxProblemsShown + 1);
        parsed.Problems[^1].Message.Should().Contain("mais 10");
    }

    [Fact]
    public void Previa_mostra_o_que_entra_o_que_sai_e_quantas_ficam()
    {
        var (added, removed, kept) = NoticeSourceRules.Diff(["203.0.113.7", "203.0.113.8"], ["203.0.113.8", "198.51.100.0/24"]);

        added.Should().Equal("198.51.100.0/24");
        removed.Should().Equal("203.0.113.7");
        kept.Should().Be(1);
    }

    [Fact]
    public void Pagina_oficial_rende_so_os_enderecos_publicos_validos()
    {
        const string page = """
            <html><body><p>Atualizado às 10:30:00. Exemplo local: 127.0.0.1 e 10.0.0.1.</p>
            <table><tr><th>IP</th></tr><tr><td>203.0.113.7</td></tr><tr><td>198.51.100.0/24</td></tr><tr><td>203.0.113.7</td></tr>
            <tr><td>2804:14c::10</td></tr><tr><td>v1.2.3.4.5</td></tr></table></body></html>
            """;

        var parsed = NoticeSourceRules.ExtractFromPage(page)!;

        parsed.Entries.Should().Equal("198.51.100.0/24", "203.0.113.7", "2804:14c::10");
        parsed.Problems.Should().BeEmpty("na página, o que não passa nas regras é ignorado; o operador confere a prévia");
        NoticeSourceRules.ExtractFromPage("<p>Acesso negado</p>")!.Entries.Should().BeEmpty();
    }

    [Fact]
    public void Endereco_dentro_da_lista_inclusive_ipv4_mapeado_em_ipv6()
    {
        var networks = NoticeSourceRules.Networks(["203.0.113.0/24", "2804:14c::1", "lixo gravado por fora"]);

        networks.Should().HaveCount(2);
        NoticeSourceRules.Contains(networks, IPAddress.Parse("203.0.113.9")).Should().BeTrue();
        NoticeSourceRules.Contains(networks, IPAddress.Parse("203.0.113.9").MapToIPv6()).Should().BeTrue();
        NoticeSourceRules.Contains(networks, IPAddress.Parse("2804:14c::1")).Should().BeTrue();
        NoticeSourceRules.Contains(networks, IPAddress.Parse("198.51.100.1")).Should().BeFalse();
        NoticeSourceRules.Contains(networks, null).Should().BeFalse("sem endereço de origem, fora da lista");
    }

    [Fact]
    public async Task Saude_conta_os_recusados_do_dia_por_canal_e_motivo_e_zera_na_virada()
    {
        var clock = new ManualClock(new DateTimeOffset(2026, 12, 8, 12, 0, 0, TimeSpan.Zero));
        var options = Microsoft.Extensions.Options.Options.Create(new MarketplacePlatformOptions());
        using var monitor = new MarketplaceNoticeMonitor(new BemAqui.Integration.Tests.Observability.CapturingAlertSink(), options, clock);

        await monitor.RecordAsync("test", NoticeDiscardReasons.SourceNotAllowed);
        await monitor.RecordAsync("test", NoticeDiscardReasons.SourceNotAllowed);
        await monitor.RecordAsync("test", NoticeDiscardReasons.SourcesMissing);

        var refused = monitor.Today("test", NoticeDiscardReasons.SourceNotAllowed);
        refused.Count.Should().Be(2);
        refused.LastAt.Should().Be(clock.GetUtcNow());
        monitor.Today("test", NoticeDiscardReasons.SourcesMissing).Count.Should().Be(1);
        monitor.Today("outro", NoticeDiscardReasons.SourceNotAllowed).Count.Should().Be(0);

        clock.Advance(TimeSpan.FromDays(1));
        monitor.Today("test", NoticeDiscardReasons.SourceNotAllowed).Count.Should().Be(0, "a contagem é do dia de Brasília");
    }

    [Fact]
    public async Task Primeiro_aviso_do_dia_sem_lista_dispara_o_alerta_de_plataforma_uma_vez_por_dia()
    {
        var clock = new ManualClock(new DateTimeOffset(2026, 12, 8, 12, 0, 0, TimeSpan.Zero));
        var sink = new BemAqui.Integration.Tests.Observability.CapturingAlertSink();
        var options = Microsoft.Extensions.Options.Options.Create(new MarketplacePlatformOptions());
        options.Value.Notices.DiscardAlertThreshold = 1000;
        using var monitor = new MarketplaceNoticeMonitor(sink, options, clock);

        await monitor.RecordAsync("test", NoticeDiscardReasons.SourcesMissing);
        await monitor.RecordAsync("test", NoticeDiscardReasons.SourcesMissing);
        await monitor.RecordAsync("test", NoticeDiscardReasons.SourceNotAllowed);

        sink.Raised.Should().ContainSingle().Which.Kind.Should().Be(NoticeAlerts.SourcesMissing);
        sink.Raised[0].Summary.Should().Contain("test").And.NotContain("203.");

        clock.Advance(TimeSpan.FromDays(1));
        await monitor.RecordAsync("test", NoticeDiscardReasons.SourcesMissing);
        sink.Raised.Should().HaveCount(2, "no dia seguinte, o primeiro aviso recusado avisa de novo");
    }

    [Theory]
    [InlineData("Production", false, false)]
    [InlineData("Production", null, true)]
    [InlineData("Production", true, true)]
    [InlineData("Development", false, true)]
    public void Em_producao_a_lista_de_origens_nao_pode_ser_dispensada(string environment, bool? require, bool valid)
    {
        var platform = Microsoft.Extensions.Options.Options.Create(new BemAqui.Host.Tenancy.PlatformHostOptions { Host = "plataforma.example.com.br" });
        var options = new MarketplacePlatformOptions { IntegrationsHost = "integracoes.example.com.br" };
        options.Notices.RequireAllowedSources = require;

        new NoticeOptionsValidator(platform, new TestEnvironment(environment)).Validate(null, options).Succeeded.Should().Be(valid);
    }

    private sealed class TestEnvironment(string name) : Microsoft.Extensions.Hosting.IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;

        public string ApplicationName { get; set; } = "BemAqui";

        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;

        public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } = new Microsoft.Extensions.FileProviders.NullFileProvider();
    }

    [Theory]
    [InlineData(60, true)]
    [InlineData(0, false)]
    [InlineData(3601, false)]
    public void Prazo_da_leitura_das_origens_e_conferido_na_subida(int seconds, bool valid)
    {
        var platform = Microsoft.Extensions.Options.Options.Create(new BemAqui.Host.Tenancy.PlatformHostOptions { Host = "plataforma.example.com.br" });
        var options = new MarketplacePlatformOptions { IntegrationsHost = "integracoes.example.com.br" };
        options.Notices.Enabled = true;
        options.Notices.SourcesCacheSeconds = seconds;

        new NoticeOptionsValidator(platform, new TestEnvironment("Production")).Validate(null, options).Succeeded.Should().Be(valid);
    }
}
