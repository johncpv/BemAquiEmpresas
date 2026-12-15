using System.Net;
using System.Text.Json.Nodes;
using BemAqui.BuildingBlocks.Modules;
using BemAqui.Marketplaces.Application.Authorization;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Infrastructure.Connectors;
using BemAqui.Marketplaces.Infrastructure.Connectors.MercadoLivre;
using BemAqui.SharedKernel;
using FluentAssertions;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BemAqui.Integration.Tests.Marketplaces;

/// <summary>
/// MKT-01a, unidade e contrato do conector do Mercado Livre sobre as respostas saneadas da MKT-000 (sem banco): URL com PKCE (CA 3), leitura das respostas
/// (CA 4), resposta fora do esperado (CA 5), mapa de erros aplicativo × conta (CA 6), o cliente HTTP (CA 7) e os números com fonte (CA 8).
/// </summary>
public class MercadoLivreConnectorTests
{
    private const string Secret = "SEGREDO-APP-CANARIO-ml01";
    private static readonly ChannelApp App = new("1234567890", new Uri("https://integracoes.bemaquiapp.com.br/oauth/mercadolivre/callback"), new FormAppCredential("1234567890", Secret));

    private static MercadoLivreConnector Connector(HttpMessageHandler handler) => new(new HandlerHttpClientFactory(handler));

    private static MercadoLivreConnector Answering(HttpStatusCode status, string json, out ScriptedHandler handler)
    {
        handler = new ScriptedHandler(_ => FakeMercadoLivre.Json(status, json));
        return Connector(handler);
    }

    private static ChannelCall Call(IChannelAuthenticator authenticator, string seller = "123456789") =>
        new(new ChannelAccountRef(Guid.NewGuid(), seller), authenticator, MercadoLivreLimits.Defaults);

    // ---- CA 3: URL de autorização

    [Fact]
    public void URL_de_autorizacao_tem_o_cadastro_o_state_o_desafio_S256_e_os_escopos_da_tabela()
    {
        var connector = Connector(new ScriptedHandler(_ => throw new InvalidOperationException("a URL não chama o canal")));
        var url = connector.BuildAuthorizationUrl(App, "estado-assinado", "desafio-s256");

        url.Scheme.Should().Be("https");
        url.Host.Should().Be(MercadoLivreConnector.AuthorizationHost);
        ChannelAuthorizationService.IsAllowedAuthorizationUrl(url, connector).Should().BeTrue();
        var query = QueryHelpers.ParseQuery(url.Query);
        query["response_type"].ToString().Should().Be("code");
        query["client_id"].ToString().Should().Be(App.ClientId);
        query["redirect_uri"].ToString().Should().Be(App.RedirectUri.AbsoluteUri);
        query["state"].ToString().Should().Be("estado-assinado");
        query["code_challenge"].ToString().Should().Be("desafio-s256");
        query["code_challenge_method"].ToString().Should().Be("S256");
        query["scope"].ToString().Should().Be(MercadoLivreLimits.Scopes);
        url.Query.Should().NotContain(Secret);

        connector.Capabilities.Should().HaveFlag(ConnectorCapabilities.Pkce).And.HaveFlag(ConnectorCapabilities.RefreshRotates);
        connector.Capabilities.HasFlag(ConnectorCapabilities.RevokesByToken).Should().BeFalse("revogar o token descartado derrubaria a conexão legítima (I-2)");
        FluentActions.Invoking(() => connector.BuildAuthorizationUrl(App, "estado", null)).Should().Throw<InvalidOperationException>("PKCE é obrigatório (S-5)");
    }

    // ---- CA 4: leitura das respostas saneadas

    [Fact]
    public async Task Troca_envia_o_verificador_e_o_retorno_do_cadastro_e_le_a_resposta_saneada_nos_tipos_neutros()
    {
        var connector = Answering(HttpStatusCode.OK, MercadoLivreSamples.Read("token-troca.json"), out var handler);
        var result = await connector.ExchangeCodeAsync(App, new Secret("codigo-canario"), new Secret("verificador-canario"));

        result.IsSuccess.Should().BeTrue();
        var tokens = result.Value;
        tokens.AccessToken.Reveal().Should().Be("APP_USR-EXEMPLO-ACESSO-TROCA-123456789");
        tokens.RefreshToken!.Reveal().Should().Be("TG-EXEMPLO-RENOVACAO-TROCA-123456789");
        tokens.AccessLifetime.Should().Be(TimeSpan.FromSeconds(21600));
        tokens.RefreshLifetime.Should().Be(MercadoLivreLimits.RefreshLifetime);
        tokens.Scopes.Should().Be("offline_access read write");
        tokens.SellerId.Should().Be("123456789");
        tokens.ToString().Should().NotContain("APP_USR").And.NotContain("TG-");
        ConnectorGuard.CheckTokens(result, MercadoLivreLimits.MaxAccessLifetime, MercadoLivreLimits.MaxRefreshLifetime).IsSuccess.Should().BeTrue();

        handler.Last!.RequestUri.Should().Be(new Uri("https://api.mercadolibre.com/oauth/token"));
        var form = QueryHelpers.ParseQuery(handler.LastBody);
        form["grant_type"].ToString().Should().Be("authorization_code");
        form["code"].ToString().Should().Be("codigo-canario");
        form["code_verifier"].ToString().Should().Be("verificador-canario");
        form["redirect_uri"].ToString().Should().Be(App.RedirectUri.AbsoluteUri);
        form["client_secret"].ToString().Should().Be(Secret, "a credencial do aplicativo é aplicada pelo autenticador, nunca pelo conector");
    }

    [Fact]
    public async Task Troca_sem_verificador_e_recusada_sem_chamar_o_canal()
    {
        var connector = Answering(HttpStatusCode.OK, MercadoLivreSamples.Read("token-troca.json"), out var handler);
        var result = await connector.ExchangeCodeAsync(App, new Secret("codigo"), null);
        result.IsSuccess.Should().BeFalse();
        handler.Calls.Should().Be(0);
    }

    [Fact]
    public async Task Renovacao_le_o_par_novo_e_o_vendedor_le_com_o_autenticador()
    {
        var connector = Answering(HttpStatusCode.OK, MercadoLivreSamples.Read("token-renovacao.json"), out var handler);
        var renewed = await connector.RefreshAsync(App, new Secret("TG-EXEMPLO-RENOVACAO-TROCA-123456789"));
        renewed.IsSuccess.Should().BeTrue();
        renewed.Value.RefreshToken!.Reveal().Should().Be("TG-EXEMPLO-RENOVACAO-NOVA-123456789", "a renovação é de uso único: vem um token de renovação novo");
        QueryHelpers.ParseQuery(handler.LastBody)["grant_type"].ToString().Should().Be("refresh_token");

        var seller = Answering(HttpStatusCode.OK, MercadoLivreSamples.Read("vendedor.json"), out var sellerHandler);
        var authenticator = new BearerCanary("ACESSO-CANARIO");
        var info = await seller.GetSellerAsync(Call(authenticator));
        info.IsSuccess.Should().BeTrue();
        info.Value.Should().Be(new SellerInfo("123456789", "LOJAEXEMPLO", "company"));
        authenticator.Applied.Should().Be(1);
        sellerHandler.Last!.RequestUri.Should().Be(new Uri("https://api.mercadolibre.com/users/me"));
        sellerHandler.Last.Headers.Authorization!.ToString().Should().Be("Bearer ACESSO-CANARIO");
        ConnectorGuard.Check(info).IsSuccess.Should().BeTrue();
    }

    [Fact]
    public async Task Conta_de_outro_pais_e_recusada_com_a_mensagem_de_so_Brasil()
    {
        var connector = Answering(HttpStatusCode.OK, MercadoLivreSamples.Read("vendedor-outro-pais.json"), out _);
        var result = ConnectorGuard.Check(await connector.GetSellerAsync(Call(new BearerCanary("x"))));
        result.Error.Should().Be(ConnectorError.Rejected(ChannelAuthorizationService.SellerNotSupportedCode, "Por enquanto o BemAqui conecta só contas do Mercado Livre Brasil."));
    }

    [Fact]
    public void Conta_de_pessoa_fisica_vem_marcada_pelo_tipo_do_documento_sem_o_numero()
    {
        var sample = JsonNode.Parse(MercadoLivreSamples.Read("vendedor.json"))!;
        sample["identification"]!["type"] = "CPF";
        MercadoLivreConnector.ReadSeller(System.Text.Encoding.UTF8.GetBytes(sample.ToJsonString())).Value.AccountType.Should().Be("person");
    }

    // ---- CA 5: resposta fora do esperado

    public static TheoryData<string, string> InvalidTokenResponses => new()
    {
        { "sem access_token", "remove:access_token" },
        { "sem refresh_token", "remove:refresh_token" },
        { "sem validade", "remove:expires_in" },
        { "validade nula", "expires_in=null" },
        { "validade negativa", "expires_in=-1" },
        { "validade zero", "expires_in=0" },
        { "validade como texto", "expires_in=\"21600\"" },
        { "vendedor não numérico", "user_id=\"abc\"" },
        { "vendedor como texto numérico", "user_id=\"123456789\"" },
        { "vendedor negativo", "user_id=-5" },
        { "token vazio", "access_token=\"\"" },
        { "token de outro tipo", "token_type=\"mac\"" },
        { "escopo de tipo errado", "scope=7" },
    };

    [Theory]
    [MemberData(nameof(InvalidTokenResponses))]
    public void Resposta_de_token_fora_do_esperado_e_recusada_com_codigo_neutro_e_sem_o_corpo(string caso, string mutation)
    {
        var sample = JsonNode.Parse(MercadoLivreSamples.Read("token-troca.json"))!.AsObject();
        if (mutation.StartsWith("remove:", StringComparison.Ordinal))
        {
            sample.Remove(mutation["remove:".Length..]);
        }
        else
        {
            var parts = mutation.Split('=', 2);
            sample[parts[0]] = JsonNode.Parse(parts[1]);
        }

        var result = MercadoLivreConnector.ReadTokens(System.Text.Encoding.UTF8.GetBytes(sample.ToJsonString()));
        result.IsSuccess.Should().BeFalse(caso);
        var rejected = result.Error.Should().BeOfType<ConnectorError.RejectedError>().Subject;
        rejected.Code.Should().Be(ConnectorGuard.InvalidValueCode);
        rejected.SafeMessage.Should().Be(ConnectorGuard.InvalidValueMessage).And.NotContain("APP_USR").And.NotContain("TG-");
    }

    [Theory]
    [InlineData("isto não é JSON")]
    [InlineData("[]")]
    [InlineData("null")]
    [InlineData("")]
    public void Corpo_que_nao_e_objeto_JSON_e_recusado(string body)
    {
        MercadoLivreConnector.ReadTokens(System.Text.Encoding.UTF8.GetBytes(body)).Error.Should().Be(ConnectorError.Rejected(ConnectorGuard.InvalidValueCode, ConnectorGuard.InvalidValueMessage));
        MercadoLivreConnector.ReadSeller(System.Text.Encoding.UTF8.GetBytes(body)).IsSuccess.Should().BeFalse();
    }

    [Fact]
    public void Vendedor_sem_apelido_ou_com_id_de_texto_e_recusado()
    {
        var noNick = JsonNode.Parse(MercadoLivreSamples.Read("vendedor.json"))!.AsObject();
        noNick.Remove("nickname");
        MercadoLivreConnector.ReadSeller(System.Text.Encoding.UTF8.GetBytes(noNick.ToJsonString())).IsSuccess.Should().BeFalse();
        var textId = JsonNode.Parse(MercadoLivreSamples.Read("vendedor.json"))!;
        textId["id"] = "../admin";
        MercadoLivreConnector.ReadSeller(System.Text.Encoding.UTF8.GetBytes(textId.ToJsonString())).IsSuccess.Should().BeFalse();
    }

    // ---- CA 6: erros do aplicativo × erros da conta, pela tabela da MKT-000

    // "app" = comprovado do aplicativo; "ambiguous" = pode ser do aplicativo ou da conta (a base o trata como recusa corroborável, nunca como conta vencida);
    // "failed" = troca do código que não concluiu (não conta como recusa do aplicativo).
    public static TheoryData<string, int, string> CredentialCases => new()
    {
        { "erro-invalid-client.json", 400, "app" },
        { "erro-unauthorized-application.json", 401, "app" },
        { "erro-unauthorized-client.json", 401, "ambiguous" },
        { "erro-forbidden.json", 403, "ambiguous" },
        { "erro-invalid-grant.json", 400, "grant" },
        { "erro-invalid-operator.json", 400, "owner" },
        { "erro-local-rate-limited.json", 429, "rate" },
    };

    [Theory]
    [MemberData(nameof(CredentialCases))]
    public async Task Erro_de_credencial_vira_o_erro_neutro_da_tabela(string sample, int status, string expected)
    {
        var connector = Answering((HttpStatusCode)status, MercadoLivreSamples.Read(sample), out _);
        var exchange = true;
        foreach (var result in new[] { await connector.ExchangeCodeAsync(App, new Secret("c"), new Secret("v")), await connector.RefreshAsync(App, new Secret("r")) })
        {
            var error = ConnectorGuard.CheckTokens(result, MercadoLivreLimits.MaxAccessLifetime, MercadoLivreLimits.MaxRefreshLifetime).Error;
            switch (expected)
            {
                case "app":
                    error.Should().BeOfType<ConnectorError.AppUnauthorizedError>("erro do aplicativo: pausa corroborada, nenhuma conta muda");
                    break;
                case "ambiguous":
                    error.Should().BeOfType<ConnectorError.AppUnauthorizedError>("ambíguo: recusa corroborada por empresas distintas; nunca leva a conta a \"Acesso vencido\"");
                    error.Should().NotBeOfType<ConnectorError.UnauthorizedError>();
                    break;
                case "grant":
                    // invalid_grant: ambíguo (M1). Na troca do código é a autorização que não concluiu; na renovação, ambíguo como acima.
                    if (exchange)
                    {
                        error.Should().BeOfType<ConnectorError.RejectedError>().Which.Code.Should().Be("authorization_failed");
                    }
                    else
                    {
                        error.Should().BeOfType<ConnectorError.AppUnauthorizedError>().And.NotBeOfType<ConnectorError.UnauthorizedError>();
                    }

                    break;
                case "owner":
                    error.Should().BeOfType<ConnectorError.RejectedError>().Which.Code.Should().Be(ChannelAuthorizationService.NotAccountOwnerCode);
                    break;
                default:
                    error.Should().Be(ConnectorError.RateLimited(ConnectorScope.App));
                    break;
            }

            exchange = false;
        }
    }

    [Fact]
    public void Tabela_do_ponto_de_token_so_marca_como_do_aplicativo_o_que_esta_comprovado()
    {
        MercadoLivreErrors.Table.Where(p => p.Value == CredentialErrorClass.App).Select(p => p.Key).Should().BeEquivalentTo("invalid_client", "unauthorized_application");
        MercadoLivreErrors.Table["invalid_grant"].Should().Be(CredentialErrorClass.Ambiguous);
        MercadoLivreErrors.Table["unauthorized_client"].Should().Be(CredentialErrorClass.Ambiguous);
        MercadoLivreErrors.Table["forbidden"].Should().Be(CredentialErrorClass.Ambiguous);
    }

    [Theory]
    [InlineData(401, """{"error":"invalid_client"}""")]
    [InlineData(401, """{"error":"unauthorized_application"}""")]
    [InlineData(401, """{"error":"invalid_token"}""")]
    [InlineData(401, "")]
    public async Task API_de_recurso_401_e_da_conta_mesmo_com_codigo_do_aplicativo(int status, string body)
    {
        var connector = Answering((HttpStatusCode)status, body, out _);
        (await connector.GetSellerAsync(Call(new BearerCanary("x")))).Error.Should().BeOfType<ConnectorError.UnauthorizedError>("a renovação resolve; nunca pausa o aplicativo");
    }

    [Theory]
    [InlineData("""{"error":"forbidden"}""")]
    [InlineData("""{"error":"invalid_client"}""")]
    [InlineData("")]
    public async Task API_de_recurso_403_e_recusa_do_recurso_nunca_do_aplicativo(string body)
    {
        var connector = Answering(HttpStatusCode.Forbidden, body, out _);
        var error = (await connector.GetSellerAsync(Call(new BearerCanary("x")))).Error;
        error.Should().BeOfType<ConnectorError.RejectedError>().And.NotBeOfType<ConnectorError.AppUnauthorizedError>();
    }

    [Fact]
    public async Task Conexao_que_cai_no_meio_do_corpo_e_erro_passageiro()
    {
        var handler = new ScriptedHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new BrokenBodyContent() });
        (await Connector(handler).RefreshAsync(App, new Secret("r"))).Error.Should().BeOfType<ConnectorError.TransientError>();
        (await Connector(handler).GetSellerAsync(Call(new BearerCanary("x")))).Error.Should().BeOfType<ConnectorError.TransientError>();
    }

    /// <summary>Corpo que a conexão derruba na leitura (HttpIOException no cliente real).</summary>
    private sealed class BrokenBodyContent : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) => throw new IOException("conexão caiu");

        protected override Task<Stream> CreateContentReadStreamAsync() => throw new IOException("conexão caiu");

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }

    [Theory]
    [InlineData(401, """{"error":"codigo_inventado","status":401}""")]
    [InlineData(403, """{"error":"codigo_inventado","status":403}""")]
    [InlineData(401, "<html>sem JSON</html>")]
    [InlineData(401, "")]
    public async Task Codigo_desconhecido_ou_ambiguo_no_ponto_de_token_segue_o_caminho_ambiguo_sem_vencer_a_conta(int status, string body)
    {
        var connector = Answering((HttpStatusCode)status, body, out _);
        (await connector.RefreshAsync(App, new Secret("r"))).Error.Should().BeOfType<ConnectorError.AppUnauthorizedError>();
    }

    [Fact]
    public async Task Limite_traz_a_espera_e_erro_do_servidor_ou_tempo_esgotado_e_passageiro()
    {
        var limited = Connector(new ScriptedHandler(_ =>
        {
            var response = FakeMercadoLivre.Json(HttpStatusCode.TooManyRequests, MercadoLivreSamples.Read("erro-local-rate-limited.json"));
            response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(7));
            return response;
        }));
        (await limited.RefreshAsync(App, new Secret("r"))).Error.Should().Be(ConnectorError.RateLimited(ConnectorScope.App, TimeSpan.FromSeconds(7)));

        (await Answering(HttpStatusCode.BadGateway, "{}", out _).RefreshAsync(App, new Secret("r"))).Error.Should().BeOfType<ConnectorError.TransientError>();
        var down = Connector(new ScriptedHandler(_ => throw new HttpRequestException("rede caiu")));
        (await down.RefreshAsync(App, new Secret("r"))).Error.Should().BeOfType<ConnectorError.TransientError>();
        var slow = Connector(new ScriptedHandler(_ => throw new TaskCanceledException("tempo esgotado", new TimeoutException())));
        (await slow.GetSellerAsync(Call(new BearerCanary("x")))).Error.Should().BeOfType<ConnectorError.TransientError>();

        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        await FluentActions.Awaiting(() => Connector(new ScriptedHandler(_ => FakeMercadoLivre.Json(HttpStatusCode.OK, "{}"))).RefreshAsync(App, new Secret("r"), cancelled.Token))
            .Should().ThrowAsync<OperationCanceledException>("cancelamento de quem chamou não é erro do canal");
    }

    // ---- CA 7: cliente HTTP

    [Theory]
    [InlineData("https://api.mercadolibre.com/users/me", true)]
    [InlineData("http://api.mercadolibre.com/users/me", false)]
    [InlineData("https://api.mercadolibre.com:8443/users/me", false)]
    [InlineData("https://user:pw@api.mercadolibre.com/users/me", false)]
    [InlineData("https://api.mercadolibre.com.evil.example/users/me", false)]
    [InlineData("https://evil.example/users/me", false)]
    public void So_https_nos_hosts_fixos_do_canal(string url, bool allowed) =>
        MercadoLivreConnector.IsAllowedApiUri(new Uri(url)).Should().Be(allowed);

    [Fact]
    public async Task Redirecionamento_nao_e_seguido_e_vira_erro_passageiro()
    {
        var handler = new ScriptedHandler(_ =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.Found);
            response.Headers.Location = new Uri("https://evil.example/roubar");
            return response;
        });
        (await Connector(handler).GetSellerAsync(Call(new BearerCanary("ACESSO-CANARIO")))).Error.Should().BeOfType<ConnectorError.TransientError>();
        handler.Calls.Should().Be(1, "o conector não segue o Location");
    }

    [Fact]
    public void Cliente_registrado_nao_segue_redirecionamento_nao_loga_e_tem_tempo_limite_menor_que_a_trava()
    {
        var options = new ChannelTokenOptions();
        MercadoLivreLimits.CallTimeout.Should().BeLessThan(options.RefreshTimeout).And.BeLessThan(options.Lock);

        var services = new ServiceCollection().AddLogging();
        services.AddChannelConnectors();
        using var provider = services.BuildServiceProvider();
        var builderOptions = provider.GetRequiredService<IOptionsMonitor<HttpClientFactoryOptions>>().Get(ChannelConnectors.HttpClientName);
        var builder = new FakeHandlerBuilder(provider);
        foreach (var action in builderOptions.HttpMessageHandlerBuilderActions)
        {
            action(builder);
        }

        builder.PrimaryHandler.Should().BeOfType<SocketsHttpHandler>().Which.AllowAutoRedirect.Should().BeFalse();
        builder.AdditionalHandlers.Should().BeEmpty("nenhum handler extra entre o conector e o canal");
        builder.PrimaryHandler.Dispose();
        provider.GetServices<IMarketplaceConnector>().Should().ContainSingle(c => c.Channel == MercadoLivreConnector.ChannelCode);
    }

    [Fact]
    public async Task Canario_token_codigo_verificador_e_segredo_nao_vao_ao_log_da_aplicacao()
    {
        var logs = new CapturingLoggerProvider();
        var fake = new FakeMercadoLivre();
        var services = new ServiceCollection().AddLogging(b => b.AddProvider(logs).SetMinimumLevel(LogLevel.Trace));
        services.AddChannelConnectors();
        services.AddHttpClient(ChannelConnectors.HttpClientName).ConfigurePrimaryHttpMessageHandler(fake.Handler);
        await using var provider = services.BuildServiceProvider();
        var connector = provider.GetServices<IMarketplaceConnector>().Single(c => c.Channel == MercadoLivreConnector.ChannelCode);

        var seller = FakeMercadoLivre.NewSeller();
        var tokens = await connector.ExchangeCodeAsync(App, new Secret("ok-" + seller), new Secret("VERIFICADOR-CANARIO-ml01"));
        tokens.IsSuccess.Should().BeTrue();
        (await connector.GetSellerAsync(Call(new BearerCanary(tokens.Value.AccessToken.Reveal()), seller))).IsSuccess.Should().BeTrue();
        await connector.RevokeAsync(App, Call(new BearerCanary(tokens.Value.AccessToken.Reveal()), seller));
        fake.Calls.Should().Contain(c => c.Method == HttpMethod.Delete && c.Uri.AbsolutePath == "/users/" + seller + "/applications/" + App.ClientId);

        var text = string.Join('\n', logs.Messages);
        foreach (var canary in new[] { tokens.Value.AccessToken.Reveal(), tokens.Value.RefreshToken!.Reveal(), "ok-" + seller, "VERIFICADOR-CANARIO-ml01", Secret })
        {
            text.Should().NotContain(canary);
        }
    }

    // ---- CA 8: números com fonte e o registro

    [Fact]
    public void Todo_numero_dos_limites_tem_fonte_e_data_e_o_nao_documentado_leva_a_marca()
    {
        var numeric = typeof(ConnectorLimits).GetProperties().Where(p => p.Name != nameof(ConnectorLimits.Source) && p.Name != "EqualityContract").Select(p => p.Name).ToList();
        MercadoLivreLimits.Table.Select(l => l.Name).Should().Contain(numeric, "todo campo de Limits está na tabela de configuração");
        MercadoLivreLimits.Table.Should().OnlyContain(l => l.Source.Length > 0 && (l.ReadOn == "04/12/2026" || l.ReadOn == MercadoLivreLimits.PublishReadOn) && l.Value.Length > 0);
        MercadoLivreLimits.Table.Where(l => !l.Documented).Select(l => l.Name).Should().BeEquivalentTo(
            [nameof(ConnectorLimits.CallsPerMinutePerAccount), nameof(ConnectorLimits.CallsPerMinutePerApp), nameof(MercadoLivreLimits.DescriptionMax),
                nameof(MercadoLivreLimits.PublicationsPerDay)],
            "o que a MKT-000 e a leitura de publicação (08) marcaram como não documentado");

        var limits = MercadoLivreLimits.Defaults;
        limits.AccessLifetime.Should().Be(TimeSpan.FromHours(6));
        limits.NoticeAnswerDeadline.Should().Be(TimeSpan.FromMilliseconds(500));
        limits.MissedNoticeWindow.Should().Be(TimeSpan.FromDays(2));
        limits.Source.Should().Contain("07-achados-mercado-livre.md");
    }

    [Fact]
    public void Conector_passa_no_registro_com_o_modulo_do_canal()
    {
        var connector = Connector(new ScriptedHandler(_ => throw new InvalidOperationException()));
        connector.RequiredModule.Should().Be(ModuleCatalog.MercadoLivreCode);
        connector.DisplayName.Should().Be("Mercado Livre");
        ConnectorRegistry.Validate([connector]).Should().BeEmpty();
    }

    /// <summary>Construtor de handler para aplicar as ações registradas do cliente e ver o handler primário e os adicionais.</summary>
    private sealed class FakeHandlerBuilder(IServiceProvider services) : HttpMessageHandlerBuilder
    {
        public override string? Name { get; set; }

        public override HttpMessageHandler PrimaryHandler { get; set; } = new HttpClientHandler();

        public override IList<DelegatingHandler> AdditionalHandlers { get; } = [];

        public override IServiceProvider Services => services;

        public override HttpMessageHandler Build() => PrimaryHandler;
    }

    private sealed class CapturingLoggerProvider : ILoggerProvider
    {
        public System.Collections.Concurrent.ConcurrentQueue<string> Messages { get; } = new();

        public ILogger CreateLogger(string categoryName) => new Logger(this, categoryName);

        public void Dispose()
        {
        }

        private sealed class Logger(CapturingLoggerProvider owner, string category) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state)
                where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
                owner.Messages.Enqueue(category + " " + formatter(state, exception) + " " + state + " " + exception);
        }
    }
}
