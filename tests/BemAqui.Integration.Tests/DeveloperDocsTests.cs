using System.Net;
using System.Text.Json.Nodes;
using BemAqui.Host.Tenancy;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace BemAqui.Integration.Tests;

/// <summary>
/// INT-16 CA 1 (adendo de 07/12/2026 à ADR 0009): <c>/developers</c> é público, só leitura, só no host da plataforma e sem dado de tenant. A lista de rotas anônimas
/// fica no <c>EndpointAuthorizationTests</c>; aqui, o comportamento.
/// </summary>
[Collection(PostgresTestGroup.Name)]
public class DeveloperDocsTests(PostgresFixture postgres)
{
    [Fact]
    public async Task Guia_e_OpenAPI_sem_login_no_host_da_plataforma_e_404_fora_dele()
    {
        await using var factory = HostSmokeTests.Factory(postgres.ConnectionString);
        var platformHost = factory.Services.GetRequiredService<IOptions<PlatformHostOptions>>().Value.Host;
        using var platform = factory.CreateClient();
        platform.DefaultRequestHeaders.Host = platformHost;
        var ct = TestContext.Current.CancellationToken;

        var page = await platform.GetAsync(new Uri("/developers", UriKind.Relative), ct);
        page.StatusCode.Should().Be(HttpStatusCode.OK);
        page.Content.Headers.ContentType!.MediaType.Should().Be("text/html");
        var html = await page.Content.ReadAsStringAsync(ct);
        html.Should().Contain("Guia do integrador").And.Contain("/developers/partner-finance-v1.json").And.NotContain("<script");
        page.Headers.CacheControl!.Public.Should().BeTrue();

        var spec = await platform.GetAsync(new Uri("/developers/partner-finance-v1.json", UriKind.Relative), ct);
        spec.StatusCode.Should().Be(HttpStatusCode.OK);
        var document = JsonNode.Parse(await spec.Content.ReadAsStringAsync(ct))!;
        document["info"]!["version"]!.GetValue<string>().Should().Be("partner-finance-v1");
        (await platform.GetAsync(new Uri("/developers/changelog", UriKind.Relative), ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await platform.GetAsync(new Uri("/developers/estilo.css", UriKind.Relative), ct)).StatusCode.Should().Be(HttpStatusCode.OK);

        // Nome fora da lista fixa e tentativa de sair da pasta: 404, nada do disco.
        (await platform.GetAsync(new Uri("/developers/appsettings.json", UriKind.Relative), ct)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await platform.GetAsync(new Uri("/developers/..%2Fappsettings.json", UriKind.Relative), ct)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await platform.PostAsync(new Uri("/developers", UriKind.Relative), new StringContent("{}"), ct)).StatusCode.Should().NotBe(HttpStatusCode.OK);

        // Em outro host (de tenant ou desconhecido) a rota não existe.
        using var tenant = factory.CreateClient();
        tenant.DefaultRequestHeaders.Host = "empresa-qualquer.localhost";
        (await tenant.GetAsync(new Uri("/developers", UriKind.Relative), ct)).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }
}
