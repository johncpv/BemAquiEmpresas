using System.Net;
using System.Text.Json;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Infrastructure.Connectors.MercadoLivre;
using BemAqui.SharedKernel;
using FluentAssertions;

namespace BemAqui.Integration.Tests.Marketplaces;

/// <summary>
/// MKT-000b1: o conector do Mercado Livre cria usuário de teste com a resposta gravada (formato da F6, valores fictícios): <c>POST /users/test_user</c> com o site
/// do Brasil e o acesso do dono pelo autenticador; lê id, apelido e senha (como <see cref="Secret"/>); resposta fora do esperado e erros do canal viram erros
/// neutros, sem repassar o corpo.
/// </summary>
public class MercadoLivreTestUserTests
{
    private static MercadoLivreConnector Answering(HttpStatusCode status, string json, out ScriptedHandler handler)
    {
        handler = new ScriptedHandler(_ => FakeMercadoLivre.Json(status, json));
        return new MercadoLivreConnector(new HandlerHttpClientFactory(handler));
    }

    private static ChannelCall Call(IChannelAuthenticator authenticator) => new(new ChannelAccountRef(Guid.Empty, string.Empty), authenticator, MercadoLivreLimits.Defaults);

    [Fact]
    public async Task Cria_com_o_site_do_Brasil_e_o_acesso_do_dono_e_le_a_resposta_gravada()
    {
        var connector = Answering(HttpStatusCode.Created, MercadoLivreSamples.Read("usuario-de-teste.json"), out var handler);
        connector.Capabilities.Should().HaveFlag(ConnectorCapabilities.TestUsers);
        connector.Limits.TestUserLimit.Should().Be(10);

        var authenticator = new BearerCanary("ACESSO-DONO-CANARIO");
        var created = await connector.CreateTestUserAsync(Call(authenticator));

        created.IsSuccess.Should().BeTrue();
        created.Value.UserId.Should().Be("120506781");
        created.Value.Nickname.Should().Be("TESTEXEMPLO0548");
        created.Value.Password.Reveal().Should().Be("SENHA-EXEMPLO-qatest328");
        created.Value.ToString().Should().NotContain("SENHA-EXEMPLO");
        handler.Last!.Method.Should().Be(HttpMethod.Post);
        handler.Last.RequestUri.Should().Be(new Uri("https://api.mercadolibre.com/users/test_user"));
        handler.Last.Headers.Authorization!.ToString().Should().Be("Bearer ACESSO-DONO-CANARIO");
        JsonDocument.Parse(handler.LastBody!).RootElement.GetProperty("site_id").GetString().Should().Be("MLB");
        authenticator.Applied.Should().Be(1);
    }

    [Theory]
    [InlineData("""{"id":120506781,"nickname":"TESTE"}""")]
    [InlineData("""{"id":"120506781","nickname":"TESTE","password":"x"}""")]
    [InlineData("""{"id":120506781,"nickname":"","password":"x"}""")]
    [InlineData("não é json")]
    public async Task Resposta_fora_do_esperado_e_recusada_sem_repassar_o_corpo(string body)
    {
        var result = await Answering(HttpStatusCode.OK, body, out _).CreateTestUserAsync(Call(new BearerCanary("x")));
        result.Error.Should().BeOfType<ConnectorError.RejectedError>().Which.Code.Should().Be(ConnectorGuard.InvalidValueCode);
    }

    [Fact]
    public async Task Erros_do_canal_viram_erros_neutros()
    {
        (await Answering(HttpStatusCode.Unauthorized, """{"message":"invalid_token"}""", out _).CreateTestUserAsync(Call(new BearerCanary("x"))))
            .Error.Should().BeOfType<ConnectorError.UnauthorizedError>();
        (await Answering(HttpStatusCode.TooManyRequests, "{}", out _).CreateTestUserAsync(Call(new BearerCanary("x"))))
            .Error.Should().BeOfType<ConnectorError.RateLimitedError>();
        var refused = await Answering(HttpStatusCode.BadRequest, """{"message":"limite de usuários de teste SENHA"}""", out _).CreateTestUserAsync(Call(new BearerCanary("x")));
        refused.Error.Should().BeOfType<ConnectorError.RejectedError>().Which.SafeMessage.Should().NotContain("SENHA", "o corpo do canal nunca vira mensagem");
    }
}
