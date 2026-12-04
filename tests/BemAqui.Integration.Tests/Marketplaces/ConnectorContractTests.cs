using BemAqui.Marketplaces.Application.Connectors;
using FluentAssertions;

namespace BemAqui.Integration.Tests.Marketplaces;

/// <summary>MKT-00a CA 6, 10 e 12: o registro de conectores e a desconfiança do que o conector devolve.</summary>
public class ConnectorContractTests
{
    // "partner_apps" existe no catálogo com view e edit e fica fora de todos os perfis.
    private const string GoodModule = "partner_apps";

    private static IReadOnlyList<string> Problems(params IMarketplaceConnector[] connectors) => ConnectorRegistry.Validate(connectors);

    [Fact]
    public void Registro_valido_resolve_pelo_canal_e_nao_registra_nada_por_padrao()
    {
        var registry = new ConnectorRegistry([new TestConnector("test", GoodModule)]);
        registry.Find("test").Should().NotBeNull();
        registry.Find("other").Should().BeNull();
        new ConnectorRegistry([]).Connectors.Should().BeEmpty("o build desta história não registra conector de canal");
    }

    [Fact]
    public void Dois_conectores_do_mesmo_canal_derrubam_a_subida_com_o_motivo()
    {
        Problems(new TestConnector("test", GoodModule), new TestConnector("test", GoodModule)).Should().ContainSingle().Which.Should().Contain("mais de um conector");
        var act = () => new ConnectorRegistry([new TestConnector("test", GoodModule), new TestConnector("test", GoodModule)]);
        act.Should().Throw<InvalidOperationException>().WithMessage("*mais de um conector*");
    }

    [Theory]
    [InlineData("Test")]
    [InlineData("t")]
    [InlineData("1test")]
    [InlineData("te st")]
    [InlineData("test_x")]
    [InlineData("abcdefghijklmnopqrstuvwxyz0123456")]
    public void Codigo_de_canal_fora_do_padrao_e_recusado(string channel) =>
        Problems(new TestConnector(channel, GoodModule)).Should().Contain(p => p.Contains("não segue", StringComparison.Ordinal));

    [Fact]
    public void Modulo_do_canal_inexistente_sem_edit_ou_dentro_de_perfil_e_recusado()
    {
        Problems(new TestConnector("test", "nao_existe")).Should().Contain(p => p.Contains("não existe no catálogo", StringComparison.Ordinal));
        // "dashboard" só tem view: o dono de um provedor de avisos exige view e edit (A-11).
        Problems(new TestConnector("test", "dashboard")).Should().Contain(p => p.Contains("view e edit", StringComparison.Ordinal));
        // "finance" tem view e edit, mas está em perfil de negócio.
        Problems(new TestConnector("test", "finance")).Should().Contain(p => p.Contains("perfil de negócio", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Conector_de_teste_recebe_o_autenticador_e_nunca_o_token()
    {
        var auth = new FakeAuthenticator();
        var connector = new TestConnector("test", GoodModule);
        var call = new ChannelCall(new ChannelAccountRef(Guid.CreateVersion7(), "S-1"), auth, connector.Limits);
        var seller = ConnectorGuard.Check(await connector.GetSellerAsync(call));
        seller.IsSuccess.Should().BeTrue();
        seller.Value.SellerId.Should().Be("S-1");
        auth.Applied.Should().Be(1);
    }

    [Theory]
    [InlineData("html", "connector_value_invalid")]
    [InlineData("huge", "connector_value_invalid")]
    [InlineData("slash", "connector_value_invalid")]
    [InlineData("msg", "connector_value_invalid")]
    public async Task Valor_sujo_do_conector_e_recusado_com_erro_neutro_e_nada_passa(string seller, string code)
    {
        var connector = new TestConnector("test", GoodModule);
        var result = ConnectorGuard.Check(await connector.GetSellerAsync(new ChannelCall(new ChannelAccountRef(Guid.CreateVersion7(), seller), new FakeAuthenticator(), connector.Limits)));
        result.IsSuccess.Should().BeFalse();
        result.Error.Should().BeOfType<ConnectorError.RejectedError>().Which.Should().Match<ConnectorError.RejectedError>(e =>
            e.Code == code && e.SafeMessage == ConnectorGuard.InvalidValueMessage);
    }

    [Fact]
    public async Task Erro_neutro_legitimo_passa_sem_mudar()
    {
        var connector = new TestConnector("test", GoodModule);
        var limited = ConnectorGuard.Check(await connector.GetSellerAsync(new ChannelCall(new ChannelAccountRef(Guid.CreateVersion7(), "limited"), new FakeAuthenticator(), connector.Limits)));
        limited.Error.Should().BeOfType<ConnectorError.RateLimitedError>().Which.Scope.Should().Be(ConnectorScope.App);

        ConnectorGuard.CheckError(ConnectorError.Rejected("not_allowed", "Sem permissão para este recurso.")).Should().BeOfType<ConnectorError.RejectedError>()
            .Which.Code.Should().Be("not_allowed");
        ConnectorGuard.CheckError(ConnectorError.Conflict("bad code")).Should().BeOfType<ConnectorError.RejectedError>().Which.Code.Should().Be(ConnectorGuard.InvalidValueCode);
        ConnectorGuard.CheckError(ConnectorError.Rejected("ok_code", new string('m', 301))).Should().BeOfType<ConnectorError.RejectedError>()
            .Which.SafeMessage.Should().Be(ConnectorGuard.InvalidValueMessage);
        ConnectorGuard.CheckError(ConnectorError.AppUnauthorized()).Should().BeOfType<ConnectorError.AppUnauthorizedError>();
    }

    [Theory]
    [InlineData("abc-DEF_09", true)]
    [InlineData("", false)]
    [InlineData("a/b", false)]
    [InlineData("a b", false)]
    [InlineData("a.b", false)]
    public void Id_externo_so_com_letras_digitos_hifen_e_sublinhado(string value, bool ok) => BemAqui.Marketplaces.Domain.ChannelValues.IsExternalId(value).Should().Be(ok);

    [Fact]
    public void Espera_pedida_pelo_canal_tem_teto()
    {
        var huge = ConnectorGuard.CheckError(ConnectorError.RateLimited(ConnectorScope.Account, TimeSpan.FromDays(30)));
        huge.Should().BeOfType<ConnectorError.RateLimitedError>().Which.RetryAfter.Should().Be(ConnectorGuard.MaxRetryAfter);
        var small = ConnectorGuard.CheckError(ConnectorError.RateLimited(ConnectorScope.Account, TimeSpan.FromSeconds(30)));
        small.Should().BeOfType<ConnectorError.RateLimitedError>().Which.RetryAfter.Should().Be(TimeSpan.FromSeconds(30));
    }

    [Fact]
    public void Limites_de_id_apelido_e_mensagem()
    {
        BemAqui.Marketplaces.Domain.ChannelValues.IsExternalId(new string('a', 40)).Should().BeTrue();
        BemAqui.Marketplaces.Domain.ChannelValues.IsExternalId(new string('a', 41)).Should().BeFalse();
        BemAqui.Marketplaces.Domain.ChannelValues.IsNickname(new string('a', 80)).Should().BeTrue();
        BemAqui.Marketplaces.Domain.ChannelValues.IsNickname(new string('a', 81)).Should().BeFalse();
        BemAqui.Marketplaces.Domain.ChannelValues.IsNickname("a\u0007b").Should().BeFalse();
        BemAqui.Marketplaces.Domain.ChannelValues.IsNickname("Loja\u202Eoculta").Should().BeFalse("U+202E inverte o texto");
        BemAqui.Marketplaces.Domain.ChannelValues.IsNickname("Loja\u200BTeste").Should().BeFalse("U+200B é invisível");
        BemAqui.Marketplaces.Domain.ChannelValues.IsSafeMessage(new string('a', 300)).Should().BeTrue();
        BemAqui.Marketplaces.Domain.ChannelValues.IsSafeMessage("duas\nlinhas").Should().BeFalse();
    }
}
