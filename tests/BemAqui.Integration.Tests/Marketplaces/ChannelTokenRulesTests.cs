using BemAqui.Marketplaces.Application.Authorization;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Domain;
using FluentAssertions;

namespace BemAqui.Integration.Tests.Marketplaces;

/// <summary>MKT-00b2: regras puras da renovação (configuração na subida, espera, margem, classificação 401/403 aplicativo × conta, ambiente de origem).</summary>
public class ChannelTokenRulesTests
{
    [Fact]
    public void Configuracao_padrao_vale_e_tempo_limite_mais_folga_acima_da_trava_e_recusado()
    {
        ChannelTokenOptions.Validate(new ChannelTokenOptions()).Should().BeEmpty();
        ChannelTokenOptions.Validate(new ChannelTokenOptions { LockSeconds = 60, RefreshTimeoutSeconds = 40, MinLockSlackSeconds = 30 })
            .Should().ContainSingle().Which.Should().Contain("passa da trava");
        ChannelTokenOptions.Validate(new ChannelTokenOptions { LockSeconds = 0 }).Should().NotBeEmpty();
        ChannelTokenOptions.Validate(new ChannelTokenOptions { BackoffBaseSeconds = 100, BackoffMaxSeconds = 50 }).Should().NotBeEmpty();
        // Duas chamadas (segredo atual e anterior) mais a folga precisam caber na trava.
        ChannelTokenOptions.Validate(new ChannelTokenOptions { LockSeconds = 120, RefreshTimeoutSeconds = 50, MinLockSlackSeconds = 30 }).Should().ContainSingle();
        ChannelTokenOptions.Validate(new ChannelTokenOptions { LockSeconds = 120, RefreshTimeoutSeconds = 45, MinLockSlackSeconds = 30 }).Should().BeEmpty();
        ChannelTokenOptions.Validate(new ChannelTokenOptions { BreakerMinTenants = 1 }).Should().NotBeEmpty("uma empresa sozinha nunca abre o disjuntor");
        var queue = Microsoft.Extensions.Options.Options.Create(new BemAqui.Marketplaces.Application.Queue.ChannelQueueOptions());
        new ChannelTokenOptionsValidator(queue).Validate(null, new ChannelTokenOptions { RefreshTimeoutSeconds = 200 }).Failed.Should().BeTrue();
        new ChannelTokenOptionsValidator(queue).Validate(null, new ChannelTokenOptions()).Succeeded.Should().BeTrue();
    }

    [Fact]
    public void A_renovacao_pela_fila_cabe_na_reserva_do_pedido()
    {
        var queue = new BemAqui.Marketplaces.Application.Queue.ChannelQueueOptions();
        ChannelTokenOptions.ValidateWithQueue(new ChannelTokenOptions(), queue).Should().BeEmpty();
        ChannelTokenOptions.ValidateWithQueue(new ChannelTokenOptions { LockSeconds = 600, RefreshTimeoutSeconds = 30, MinLockSlackSeconds = 30 }, queue)
            .Should().ContainSingle().Which.Should().Contain("reserva");
    }

    [Fact]
    public void Disjuntor_exige_ao_menos_duas_empresas_e_usa_a_pausa_escalonada()
    {
        var pauses = new BemAqui.Platform.Contracts.AppRefusalPolicy(3, TimeSpan.FromMinutes(15), TimeSpan.FromMinutes(15), TimeSpan.FromHours(24));
        var policy = new ChannelTokenOptions { BreakerAccounts = 5, BreakerMinTenants = 1 }.Breaker(pauses);
        policy.MinTenants.Should().Be(2);
        policy.MaxSellers.Should().Be(5);
        (policy.FirstPause, policy.MaxPause).Should().Be((TimeSpan.FromMinutes(15), TimeSpan.FromHours(24)));
    }

    [Fact]
    public void Ambiente_e_obrigatorio_fora_de_Development()
    {
        static MarketplacesOptionsValidator Of(string name) => new(new TestEnvironment(name));
        Of("Production").Validate(null, new MarketplacesOptions()).Failed.Should().BeTrue();
        Of("Production").Validate(null, new MarketplacesOptions { EnvironmentId = "  " }).Failed.Should().BeTrue();
        Of("Production").Validate(null, new MarketplacesOptions { EnvironmentId = "saas" }).Succeeded.Should().BeTrue();
        Of("Testing").Validate(null, new MarketplacesOptions()).Failed.Should().BeTrue();
        Of("Development").Validate(null, new MarketplacesOptions()).Succeeded.Should().BeTrue();
    }

    private sealed class TestEnvironment(string name) : Microsoft.Extensions.Hosting.IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;

        public string ApplicationName { get; set; } = "teste";

        public string ContentRootPath { get; set; } = ".";

        public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } = new Microsoft.Extensions.FileProviders.NullFileProvider();
    }

    [Fact]
    public void Espera_dobra_a_cada_falha_ate_o_teto_e_a_margem_decide_quando_renovar()
    {
        var options = new ChannelTokenOptions { BackoffBaseSeconds = 60, BackoffMaxSeconds = 300, RenewalMarginMinutes = 30 };
        options.Backoff(1).Should().Be(TimeSpan.FromSeconds(60));
        options.Backoff(2).Should().Be(TimeSpan.FromSeconds(120));
        options.Backoff(3).Should().Be(TimeSpan.FromSeconds(240));
        options.Backoff(4).Should().Be(TimeSpan.FromSeconds(300));
        options.Backoff(50).Should().Be(TimeSpan.FromSeconds(300));

        var now = DateTimeOffset.UtcNow;
        options.NeedsRenewal(now.AddMinutes(29), now).Should().BeTrue();
        options.NeedsRenewal(now.AddMinutes(31), now).Should().BeFalse();
    }

    [Theory]
    [InlineData("invalid_client", CredentialErrorClass.App)]
    [InlineData("unauthorized_client", CredentialErrorClass.App)]
    [InlineData("unauthorized_application", CredentialErrorClass.App)]
    [InlineData("unsupported_grant_type", CredentialErrorClass.App)]
    [InlineData("invalid_request", CredentialErrorClass.App)]
    [InlineData("invalid_scope", CredentialErrorClass.App)]
    [InlineData("invalid_grant", CredentialErrorClass.Ambiguous)]
    [InlineData("invalid_token", CredentialErrorClass.Account)]
    [InlineData("codigo_desconhecido", CredentialErrorClass.Ambiguous)]
    [InlineData(null, CredentialErrorClass.Ambiguous)]
    public void Cada_codigo_de_401_e_403_tem_classe_e_o_ambiguo_vai_ao_aplicativo(string? code, CredentialErrorClass expected)
    {
        CredentialErrors.ClassOf(code).Should().Be(expected);
        CredentialErrors.Classify(code).Should().BeOfType(expected == CredentialErrorClass.Account ? typeof(ConnectorError.UnauthorizedError) : typeof(ConnectorError.AppUnauthorizedError),
            "na dúvida, erro do aplicativo: nunca leva uma conta a Acesso vencido (S-1)");
    }

    [Fact]
    public void Dias_que_faltam_arredondam_para_cima_e_o_aviso_fala_em_dias()
    {
        var now = DateTimeOffset.UtcNow;
        ChannelTokenRenewal.DaysLeft(now.AddDays(6.2), now).Should().Be(7);
        ChannelTokenRenewal.DaysLeft(now.AddDays(-1), now).Should().Be(0);
        ChannelTokenRenewal.EndingMessage("Loja", 1).Should().Be("O acesso à conta Loja vence em 1 dia. Reautorize para não parar.");
        ChannelTokenRenewal.EndingMessage("Loja", 7).Should().Contain("vence em 7 dias").And.NotContain("token");
    }

    [Fact]
    public void Conta_de_outro_ambiente_e_pausada_so_reautorizar_tira_e_saida_leva_a_acesso_vencido()
    {
        var account = ChannelAccount.Connect("test", "S1", "Loja", null, DateTimeOffset.UtcNow, "producao").Value;
        account.PauseIfFromOtherEnvironment("producao", DateTimeOffset.UtcNow).Should().BeFalse();
        account.PauseIfFromOtherEnvironment("homologacao", DateTimeOffset.UtcNow).Should().BeTrue();
        account.IsPausedByEnvironment.Should().BeTrue();
        account.CanReauthorize.Should().BeTrue();
        account.Resume().IsFailure.Should().BeTrue("retomar não tira a pausa do ambiente");
        account.Reauthorize("homologacao").IsSuccess.Should().BeTrue();
        account.Status.Should().Be(ChannelAccountStatus.Connected);
        account.OriginEnvironment.Should().Be("homologacao");

        account.EndAccessOnExit().Should().BeTrue();
        account.Status.Should().Be(ChannelAccountStatus.AccessExpired);
        account.StatusReason.Should().Be(ChannelAccount.ExitReason);
    }
}
