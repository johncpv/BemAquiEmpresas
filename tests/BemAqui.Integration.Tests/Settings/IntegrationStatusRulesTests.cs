using BemAqui.BuildingBlocks.Integration.Overview;
using BemAqui.Finance.Application.Inter;
using BemAqui.Finance.Domain;
using BemAqui.Fiscal.Application;
using BemAqui.Fiscal.Domain;
using BemAqui.Platform.Contracts;
using FluentAssertions;

namespace BemAqui.Integration.Tests.Settings;

/// <summary>ITG-02 CA 2 (unidade, sem banco): situação e próximo passo do Inter e do fiscal calculados do dado, com as decisões 2, 3 e 6 do PO.</summary>
public class IntegrationStatusRulesTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 16, 15, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Window = Now.AddDays(-5);
    private static readonly ProductionReleaseSnapshot Released = new("bank", ProductionReleaseStateCodes.Released, null, Now.AddDays(-30));

    private static InterAccountFacts Account(string name = "Inter", int certDays = 200, BankEnvironment env = BankEnvironment.Production, bool notice = true,
        DateTimeOffset? lastNotice = null, bool issued = false, BankTestOutcome? test = BankTestOutcome.Ok) =>
        new(Guid.NewGuid(), name, true, env, Now.AddDays(certDays).AddHours(1), test, notice, Now.AddDays(-60), lastNotice, issued);

    [Fact]
    public void Inter_funcionando_sem_acao()
    {
        var status = InterIntegrationStatusSource.Status([Account(lastNotice: Now.AddDays(-1), issued: true)], Released, Now, false, Window);
        status.Tone.Should().Be(IntegrationTone.Ok);
        status.Action.Should().BeNull();
        status.Stalls.Should().BeEmpty();
        status.Steps.Where(s => s.Origin == IntegrationStepOrigin.Data).Should().OnlyContain(s => s.Done == true);
    }

    [Fact]
    public void Duas_contas_um_cartao_com_a_mais_grave_e_o_resumo()
    {
        var status = InterIntegrationStatusSource.Status([Account("Matriz"), Account("Filial", certDays: 12)], Released, Now, false, Window);
        status.Tone.Should().Be(IntegrationTone.Warning);
        status.Summary.Should().Be("2 contas · 1 vencendo");
        status.NextStep.Should().StartWith("Filial: ");
        status.Items.Should().HaveCount(2);
        status.Action!.Label.Should().Be("Trocar credenciais");
        status.Stalls.Should().ContainSingle(s => s.Code == "inter_certificate");
    }

    [Theory]
    [InlineData(30, IntegrationTone.Warning)] // decisão 3: 30 dias já é "vencendo"
    [InlineData(31, IntegrationTone.Ok)]
    [InlineData(-1, IntegrationTone.Critical)]
    public void Certificado_vencendo_em_30_dias(int days, IntegrationTone tone) =>
        InterIntegrationStatusSource.Status([Account(certDays: days)], Released, Now, false, Window).Tone.Should().Be(tone);

    [Fact]
    public void Aviso_sem_chegar_so_com_boleto_emitido_na_janela()
    {
        var silent = InterIntegrationStatusSource.Status([Account(lastNotice: Now.AddDays(-10), issued: true)], Released, Now, false, Window);
        silent.Label.Should().Be("Aviso sem chegar");
        silent.Stalls.Should().ContainSingle(s => s.Code == "bank_notice_silent");

        InterIntegrationStatusSource.Status([Account(lastNotice: Now.AddDays(-10), issued: false)], Released, Now, false, Window).Tone.Should().Be(IntegrationTone.Ok,
            "sem boleto emitido no período, silêncio não é problema");
    }

    [Fact]
    public void Liberacao_recusada_e_critica_com_o_motivo_e_pedido_so_do_proprietario()
    {
        var refused = new ProductionReleaseSnapshot("bank", ProductionReleaseStateCodes.Refused, "Credencial de outro CNPJ.", Now);
        var status = InterIntegrationStatusSource.Status([Account()], refused, Now, false, Window);
        status.Tone.Should().Be(IntegrationTone.Critical);
        status.NextStep.Should().Contain("Credencial de outro CNPJ.");
        status.Action!.OwnerOnly.Should().BeTrue();
        status.Action.RequestsRelease.Should().BeTrue();
        status.Stalls.Should().ContainSingle(s => s.Code == "bank_release_refused");
    }

    [Fact]
    public void Sem_conta_do_inter_nao_comecou_e_leva_ao_cadastro()
    {
        var status = InterIntegrationStatusSource.Status([], null, Now, false);
        status.Tone.Should().Be(IntegrationTone.NotStarted);
        status.Action!.Link.Should().Be("/app/financeiro/contas");
    }

    private static FiscalIntegrationFacts Fiscal(bool configured = true, bool active = true, int? certDays = 200, FiscalEnvironmentAllowance allowance = FiscalEnvironmentAllowance.Production,
        FiscalEnvironment? env = FiscalEnvironment.Production, string? test = "ok") =>
        new(configured, active, test, env, certDays is { } d ? Now.AddDays(d).AddHours(1) : null, allowance);

    [Fact]
    public void Fiscal_do_nao_configurado_ao_emitindo()
    {
        FiscalIntegrationStatusSource.Status(Fiscal(configured: false, active: false), null, Now, false).Tone.Should().Be(IntegrationTone.NotStarted);
        FiscalIntegrationStatusSource.Status(Fiscal(active: false, test: "refused"), null, Now, false).Tone.Should().Be(IntegrationTone.Critical);
        FiscalIntegrationStatusSource.Status(Fiscal(certDays: null), null, Now, false).Label.Should().Be("Falta o certificado A1");
        FiscalIntegrationStatusSource.Status(Fiscal(certDays: 20), null, Now, false).Label.Should().Be("Certificado A1 vence em 20 dias");
        FiscalIntegrationStatusSource.Status(Fiscal(allowance: FiscalEnvironmentAllowance.Homologation, env: FiscalEnvironment.Homologation), null, Now, false).Action!.RequestsRelease
            .Should().BeTrue();
        FiscalIntegrationStatusSource.Status(Fiscal(env: FiscalEnvironment.Homologation), null, Now, false).Label.Should().Be("Liberada");
        FiscalIntegrationStatusSource.Status(Fiscal(), null, Now, false).Tone.Should().Be(IntegrationTone.Ok);
        FiscalIntegrationStatusSource.Status(Fiscal(), null, Now, simulated: true).Label.Should().Be("Simulado");
    }
}
