using System.Security.Cryptography;
using System.Text;
using BemAqui.Host.Marketplaces;
using BemAqui.Host.Tenancy;
using BemAqui.Marketplaces.Application.Authorization;
using BemAqui.Platform.Application.Marketplaces;
using FluentAssertions;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;

namespace BemAqui.Integration.Tests.Marketplaces;

/// <summary>MKT-00c1: as regras puras do roteador da volta (caminho, destino sob o domínio da plataforma, código neutro, URL de destino, página e configuração).</summary>
public class ChannelCallbackRouterRulesTests
{
    private const string Domain = "bemaquiapp.com.br";
    private const string Integrations = "integracoes.bemaquiapp.com.br";
    private const string Platform = "plataforma.bemaquiapp.com.br";

    [Theory]
    [InlineData("/oauth/test/callback", true)]
    [InlineData("/OAuth/test/Callback/", true)]
    [InlineData("/oauth/test", false)]
    [InlineData("/oauth/test/callback/x", false)]
    [InlineData("/oauth//callback", false)]
    [InlineData("/api/v1/oauth/token", false)]
    [InlineData("/webhooks/test/x", false)]
    public void Caminho_do_roteador_e_exatamente_oauth_canal_callback(string path, bool expected) =>
        ChannelCallbackRouter.IsRouterPath(new PathString(path)).Should().Be(expected);

    [Theory]
    [InlineData("empresa.bemaquiapp.com.br", true)]
    [InlineData("loja-1.bemaquiapp.com.br", true)]
    [InlineData("bemaquiapp.com.br", false)]
    [InlineData("xbemaquiapp.com.br", false)]
    [InlineData("empresa.bemaquiapp.com.br.outro.com", false)]
    [InlineData("loja.cliente.com.br", false)]
    [InlineData("Empresa.bemaquiapp.com.br", false)]
    [InlineData("empresa.bemaquiapp.com.br:8443", false)]
    [InlineData("user@empresa.bemaquiapp.com.br", false)]
    [InlineData("empresa.bemaquiapp.com.br/caminho", false)]
    [InlineData("-empresa.bemaquiapp.com.br", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Host_sob_o_dominio_da_plataforma(string? host, bool expected) =>
        MarketplaceAppRules.IsUnderPlatformDomain(host, Domain).Should().Be(expected);

    [Fact]
    public void Destino_nunca_e_o_host_de_integracoes_nem_o_da_plataforma_e_some_sem_dominio()
    {
        ChannelCallbackRouter.IsSafeDestination("empresa.bemaquiapp.com.br", Domain, Integrations, Platform).Should().BeTrue();
        ChannelCallbackRouter.IsSafeDestination(Integrations, Domain, Integrations, Platform).Should().BeFalse();
        ChannelCallbackRouter.IsSafeDestination(Platform, Domain, Integrations, Platform).Should().BeFalse();
        ChannelCallbackRouter.IsSafeDestination("empresa.bemaquiapp.com.br", "outro-dominio.com.br", Integrations, Platform).Should().BeFalse("sufixo trocado");
        ChannelCallbackRouter.IsSafeDestination("empresa.bemaquiapp.com.br", "", Integrations, Platform).Should().BeFalse();
    }

    [Theory]
    [InlineData("access_denied", "access_denied")]
    [InlineData("server_error", "channel_error")]
    [InlineData("<script>", "channel_error")]
    [InlineData("ACCESS_DENIED", "channel_error")]
    [InlineData(null, "channel_error")]
    public void Erro_do_canal_vira_codigo_neutro_da_lista_fixa(string? error, string expected) =>
        ChannelCallbackRouter.NeutralError(error).Should().Be(expected);

    [Fact]
    public void Url_de_destino_e_a_rota_de_tela_com_o_codigo_e_o_state_escapados()
    {
        var url = new Uri(ChannelCallbackRouter.ReturnUrl("empresa.bemaquiapp.com.br", "test", "ok:A&b=c#d", "x/y+z=="));
        url.Scheme.Should().Be("https");
        url.Host.Should().Be("empresa.bemaquiapp.com.br");
        url.AbsolutePath.Should().Be("/app/canais/contas/retorno");
        url.Fragment.Should().BeEmpty();
        var query = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(url.Query);
        query.Keys.Should().BeEquivalentTo("channel", "code", "state");
        query["code"].ToString().Should().Be("ok:A&b=c#d");
        query["state"].ToString().Should().Be("x/y+z==");

        ChannelCallbackRouter.ErrorUrl("empresa.bemaquiapp.com.br", "test", "access_denied")
            .Should().Be("https://empresa.bemaquiapp.com.br/app/canais/contas/retorno?channel=test&error=access_denied");
    }

    [Fact]
    public void State_do_roteador_le_so_o_formato_do_codec_e_recusa_host_embutido()
    {
        var provider = new EphemeralDataProtectionProvider();
        var codec = new OAuthStateCodec(provider);
        var tenant = Guid.CreateVersion7();
        codec.Read(codec.Create(tenant, Guid.CreateVersion7(), "test", DateTimeOffset.UtcNow.AddMinutes(10)))!.TenantId.Should().Be(tenant);
        var protector = provider.CreateProtector(OAuthStateCodec.Purpose).ToTimeLimitedDataProtector();
        var withHost = protector.Protect(string.Join('|', tenant.ToString("N"), Guid.CreateVersion7().ToString("N"), "test", new string('a', 43), "outro.example"),
            DateTimeOffset.UtcNow.AddMinutes(10));
        codec.Read(withHost).Should().BeNull();
        codec.Read(codec.Create(tenant, Guid.CreateVersion7(), "test", DateTimeOffset.UtcNow.AddMinutes(-1))).Should().BeNull("vencido");
    }

    [Fact]
    public void Pagina_de_erro_e_estatica_em_portugues_com_o_caminho_e_a_CSP_do_proprio_estilo()
    {
        var html = ChannelCallbackErrorPage.Html;
        html.Should().Contain("lang=\"pt-BR\"").And.Contain("O link expirou. Por segurança ele vale por poucos minutos.")
            .And.Contain("Volte ao sistema e comece de novo em Canais de venda → Contas.").And.Contain("width=device-width");
        html.Should().NotContainAny("OAuth", "state", "token", "<script", "http://", "https://");
        ChannelCallbackErrorPage.Style.Should().MatchRegex("#[0-9a-f]{6}").And.Contain("var(--background)");
        var hash = Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(ChannelCallbackErrorPage.Style)));
        ChannelCallbackErrorPage.ContentSecurityPolicy.Should().Contain("default-src 'none'").And.Contain("'sha256-" + hash + "'").And.NotContain("script-src");
    }

    [Fact]
    public void Configuracao_do_roteador_desligado_por_padrao_e_conferida_quando_ligado()
    {
        var validator = new CallbackRouterOptionsValidator(Options.Create(new PlatformHostOptions { Host = Platform }));
        var defaults = new MarketplacePlatformOptions();
        defaults.CallbackRouterEnabled.Should().BeFalse();
        defaults.RouterHost.Should().BeNull();
        validator.Validate(null, defaults).Succeeded.Should().BeTrue("desligado, a API sobe como antes");

        validator.Validate(null, new MarketplacePlatformOptions { CallbackRouterEnabled = true }).Succeeded.Should().BeTrue();
        new MarketplacePlatformOptions { CallbackRouterEnabled = true, IntegrationsHost = " Integracoes.BemAquiApp.com.br. " }.RouterHost.Should().Be(Integrations);
        validator.Validate(null, new MarketplacePlatformOptions { CallbackRouterEnabled = true, IntegrationsHost = "" }).Failed.Should().BeTrue();
        validator.Validate(null, new MarketplacePlatformOptions { CallbackRouterEnabled = true, IntegrationsHost = Platform }).Failed.Should().BeTrue();
        validator.Validate(null, new MarketplacePlatformOptions { CallbackRouterEnabled = true, IntegrationsHost = "https://x.com/y" }).Failed.Should().BeTrue();
        validator.Validate(null, new MarketplacePlatformOptions { CallbackRouterEnabled = true, PlatformDomain = " " }).Failed.Should().BeTrue();
        validator.Validate(null, new MarketplacePlatformOptions { CallbackRouterEnabled = true, CallbackRouterPerMinute = 0 }).Failed.Should().BeTrue();
    }
}
