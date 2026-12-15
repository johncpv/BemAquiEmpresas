using System.Security.Cryptography;
using System.Text;
using BemAqui.Marketplaces.Application.Authorization;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Platform.Application.Marketplaces;
using BemAqui.Platform.Domain;
using BemAqui.SharedKernel;
using FluentAssertions;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.WebUtilities;
using Secret = BemAqui.SharedKernel.Secret;

namespace BemAqui.Integration.Tests.Marketplaces;

/// <summary>MKT-00b1: as regras puras da autorização (state assinado, PKCE S256, desconfiança dos tokens e cadastro do aplicativo).</summary>
public class ChannelAuthorizationRulesTests
{
    private static readonly OAuthStateCodec Codec = new(new EphemeralDataProtectionProvider());

    [Fact]
    public void State_assinado_volta_com_tenant_usuario_e_canal_e_recusa_adulterado_vencido_e_de_outra_chave()
    {
        var tenant = Guid.CreateVersion7();
        var user = Guid.CreateVersion7();
        var state = Codec.Create(tenant, user, "test", DateTimeOffset.UtcNow.AddMinutes(10));

        var payload = Codec.Read(state)!;
        payload.TenantId.Should().Be(tenant);
        payload.UserId.Should().Be(user);
        payload.Channel.Should().Be("test");
        payload.Nonce.Should().HaveLength(43);
        Codec.Create(tenant, user, "test", DateTimeOffset.UtcNow.AddMinutes(10)).Should().NotBe(state, "cada início tem um nonce novo");

        Codec.Read(state[..^2] + (state[^2] == 'A' ? "B" : "A") + state[^1]).Should().BeNull();
        Codec.Read(Codec.Create(tenant, user, "test", DateTimeOffset.UtcNow.AddSeconds(-1))).Should().BeNull();
        new OAuthStateCodec(new EphemeralDataProtectionProvider()).Read(state).Should().BeNull("outra chave");
        Codec.Read(null).Should().BeNull();
        Codec.Read(new string('A', OAuthStateCodec.MaxLength + 1)).Should().BeNull();
        Codec.Read("nao-e-base64!").Should().BeNull();
    }

    [Fact]
    public void Hash_do_state_e_SHA256_e_a_comparacao_e_de_tempo_constante()
    {
        OAuthStateCodec.Hash("abc").Should().Be(Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes("abc"))));
        OAuthStateCodec.SameHash(OAuthStateCodec.Hash("a"), OAuthStateCodec.Hash("a")).Should().BeTrue();
        OAuthStateCodec.SameHash(OAuthStateCodec.Hash("a"), OAuthStateCodec.Hash("b")).Should().BeFalse();
    }

    [Fact]
    public void PKCE_S256_segue_a_RFC_7636()
    {
        // Vetor do apêndice B da RFC 7636.
        Pkce.Challenge("dBjftJeZ4CVP-mB92K27uhbUJU1p1r_wW1gFWFOEjXk").Should().Be("E9Melhoa2OwvFrEMTJguCHaoeK1t8URWbuGJSstw-cM");
        var verifier = Pkce.NewVerifier();
        Pkce.IsVerifier(verifier).Should().BeTrue();
        verifier.Should().HaveLength(43);
        Pkce.IsVerifier("curto").Should().BeFalse();
        Pkce.IsVerifier(new string('a', 129)).Should().BeFalse();
        Pkce.IsVerifier(new string('a', 42) + "!").Should().BeFalse();
    }

    private static ConnectorResult<ChannelTokens> Tokens(
        string? access = "a", string? refresh = "r", TimeSpan? accessLife = null, TimeSpan? refreshLife = null, string? scopes = "read", string? seller = "123",
        bool noAccessLife = false) =>
        ConnectorResult<ChannelTokens>.Ok(new ChannelTokens(new Secret(access!), refresh is null ? null : new Secret(refresh),
            noAccessLife ? null : accessLife ?? TimeSpan.FromHours(6), refreshLife, scopes, seller));

    private static bool Passes(ConnectorResult<ChannelTokens> result) =>
        ConnectorGuard.CheckTokens(result, TimeSpan.FromHours(12), TimeSpan.FromDays(200)).IsSuccess;

    [Fact]
    public void Tokens_do_canal_sao_entrada_nao_confiavel()
    {
        Passes(Tokens()).Should().BeTrue();
        Passes(Tokens(refreshLife: TimeSpan.FromDays(180))).Should().BeTrue();

        Passes(Tokens(refresh: null)).Should().BeFalse("sem refresh token não há como renovar");
        Passes(Tokens(noAccessLife: true)).Should().BeFalse("a validade da resposta é a que vale");
        Passes(Tokens(accessLife: TimeSpan.FromSeconds(-1))).Should().BeFalse();
        Passes(Tokens(accessLife: TimeSpan.FromDays(30))).Should().BeFalse("acima do teto do conector");
        Passes(Tokens(refreshLife: TimeSpan.FromDays(401))).Should().BeFalse();
        Passes(Tokens(access: new string('a', ConnectorGuard.TokenMax + 1))).Should().BeFalse();
        Passes(Tokens(seller: "id com espaço")).Should().BeFalse();
        Passes(Tokens(scopes: new string('s', ConnectorGuard.ScopesMax + 1))).Should().BeFalse();
        Passes(Tokens(scopes: "read\nwrite")).Should().BeFalse();

        var failed = ConnectorGuard.CheckTokens(ConnectorResult<ChannelTokens>.Fail(ConnectorError.AppUnauthorized()), TimeSpan.FromHours(1), TimeSpan.FromDays(1));
        failed.Error.Should().BeOfType<ConnectorError.AppUnauthorizedError>("erro do aplicativo não vira erro da conta (S-1)");
        Tokens().Value!.ToString().Should().NotContain("a,").And.Contain("123");
    }

    [Theory]
    [InlineData("https://integracoes.bemaquiapp.com.br/oauth/test/callback", true)]
    [InlineData("http://integracoes.bemaquiapp.com.br/oauth/test/callback", false)]
    [InlineData("https://integracoes.bemaquiapp.com.br:8443/oauth/test/callback", false)]
    [InlineData("https://outro.example/oauth/test/callback", false)]
    [InlineData("https://integracoes.bemaquiapp.com.br.outro.example/oauth/test/callback", false)]
    [InlineData("https://integracoes.bemaquiapp.com.br/oauth/outro/callback", false)]
    [InlineData("https://integracoes.bemaquiapp.com.br/oauth/test/callback?next=https://outro.example", false)]
    [InlineData("https://integracoes.bemaquiapp.com.br/oauth/test/callback#x", false)]
    [InlineData("https://user@integracoes.bemaquiapp.com.br/oauth/test/callback", false)]
    [InlineData("https://integracoes.bemaquiapp.com.br/oauth/test/../test/callback", false)]
    public void URL_de_retorno_so_no_host_de_integracoes_e_no_caminho_do_canal(string url, bool ok) =>
        MarketplaceAppRules.IsRedirectUri(url, "test", "integracoes.bemaquiapp.com.br").Should().Be(ok);

    [Fact]
    public void Aplicativo_so_ativa_com_credencial_conector_e_PKCE_ou_excecao_com_motivo()
    {
        MarketplaceAppRules.ActivationRefusal(MarketplaceAppStatus.Draft, false, false, null, false, false).Should().BeNull();
        MarketplaceAppRules.ActivationRefusal(MarketplaceAppStatus.Active, true, true, null, false, true).Should().Contain("segredo");
        MarketplaceAppRules.ActivationRefusal(MarketplaceAppStatus.Active, false, true, null, true, true).Should().Contain("conector");
        MarketplaceAppRules.ActivationRefusal(MarketplaceAppStatus.Active, true, false, null, true, true).Should().Contain("PKCE");
        MarketplaceAppRules.ActivationRefusal(MarketplaceAppStatus.Active, true, false, "curto", true, true).Should().Contain("PKCE");
        MarketplaceAppRules.ActivationRefusal(MarketplaceAppStatus.Active, true, false, "O canal não oferece PKCE nesta API.", true, true).Should().BeNull();
        MarketplaceAppRules.ActivationRefusal(MarketplaceAppStatus.Testing, true, false, null, true, true).Should().BeNull("em teste, sem conta real");
        MarketplaceAppRules.ActivationRefusal(MarketplaceAppStatus.Active, true, true, null, true, true).Should().BeNull();
        MarketplaceAppRules.IsSecret("curto").Should().BeFalse();
        MarketplaceAppRules.IsSecret("segredo com espaço").Should().BeFalse();
        MarketplaceAppRules.IsSecret("segredo-valido-123").Should().BeTrue();
    }

    [Fact]
    public void Base64url_do_desafio_nao_tem_preenchimento()
    {
        var challenge = Pkce.Challenge(Pkce.NewVerifier());
        challenge.Should().NotContain("=").And.NotContain("+").And.NotContain("/");
        WebEncoders.Base64UrlDecode(challenge).Should().HaveCount(32);
    }
}
