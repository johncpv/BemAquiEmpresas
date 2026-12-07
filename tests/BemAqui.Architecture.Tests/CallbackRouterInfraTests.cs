using FluentAssertions;

namespace BemAqui.Architecture.Tests;

/// <summary>
/// MKT-00c1 CA 9 e 12: o bloco do nginx do host de integrações só leva a volta à API, grava o log no formato que só tem o caminho, e o formato não tem a query
/// string; o compose de cada ambiente tem a chave do roteador desligada por padrão. MKT-00c2: a rota de avisos (só POST) e a chave da recepção, desligada.
/// </summary>
public class CallbackRouterInfraTests
{
    private static string Read(params string[] parts) => File.ReadAllText(Path.Combine(new[] { Solution.RootDirectory }.Concat(parts).ToArray()));

    [Fact]
    public void Bloco_do_host_de_integracoes_so_tem_a_volta_e_log_sem_consulta()
    {
        var conf = Read("deploy", "saas", "nginx", "bemaqui-integracoes.conf");
        conf.Split('\n').Where(l => l.TrimStart().StartsWith("access_log", StringComparison.Ordinal))
            .Should().NotBeEmpty().And.OnlyContain(l => l.TrimEnd().EndsWith("bqe_masked;", StringComparison.Ordinal));
        conf.Should().Contain("location ~ \"^/oauth/[a-z][a-z0-9]{1,31}/callback$\"").And.Contain("limit_except GET");
        conf.Split('\n').Count(l => l.Contains("proxy_pass", StringComparison.Ordinal)).Should().Be(2, "só a volta da autorização e a caixa de entrada dos avisos (MKT-00c2) chegam à API");
        conf.Should().Contain("location ~ \"^/webhooks/[a-z][a-z0-9]{1,31}$\"").And.Contain("limit_except POST");
        conf.Should().NotContain("$request_uri").And.NotContain("$args").And.NotContain("$query_string");

        var common = Read("deploy", "nginx", "00-bemaqui-empresas-common.conf");
        var format = common[common.IndexOf("log_format bqe_masked", StringComparison.Ordinal)..];
        format = format[..format.IndexOf(';', StringComparison.Ordinal)];
        format.Should().Contain("$bqe_uri").And.NotContain("$request_uri").And.NotContain("$args").And.NotContain("$query_string").And.NotContain("$request ");
    }

    [Theory]
    [InlineData("saas")]
    [InlineData("homolog")]
    [InlineData("prod")]
    public void Compose_tem_o_roteador_desligado_por_padrao(string environment) =>
        Read("deploy", environment, "docker-compose.yml").Should().Contain("Marketplaces__CallbackRouterEnabled: ${MARKETPLACES_CALLBACK_ROUTER_ENABLED:-false}")
            .And.Contain("Marketplaces__Notices__Enabled: ${MARKETPLACES_NOTICES_ENABLED:-false}", "a recepção de avisos (MKT-00c2) também nasce desligada");
}
