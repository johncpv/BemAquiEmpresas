using BemAqui.Fiscal.Application;
using BemAqui.Fiscal.Domain;
using BemAqui.Platform.Application.Releases;
using FluentAssertions;

namespace BemAqui.Integration.Tests.Platform;

/// <summary>LIB-02 (ADR 0064), regra pura: as pré-condições da emissão com valor fiscal uma a uma e o próximo passo do aviso.</summary>
public sealed class FiscalReleaseUnitTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 15, 15, 0, 0, TimeSpan.Zero);

    private static FiscalReleaseFacts Facts(
        bool active = true, FiscalEnvironment? environment = FiscalEnvironment.Production, string? issuer = "47225005000186", string? cnpj = "47.225.005/0001-86",
        DateTimeOffset? notAfter = null, string[]? pendingCritical = null, int activeRules = 3, string[]? pendingRules = null) =>
        new(active, environment, issuer, cnpj, notAfter ?? Now.AddDays(200), pendingCritical ?? [], activeRules, pendingRules ?? []);

    private static IEnumerable<string> Failing(FiscalReleaseFacts facts) => FiscalReleaseChecks.Evaluate(facts, Now).Where(c => !c.Ok).Select(c => c.Code);

    [Fact]
    public void Tudo_atendido_nao_falta_nada_e_cada_falta_aponta_so_a_sua_condicao()
    {
        FiscalReleaseChecks.Evaluate(Facts(), Now).Should().HaveCount(6).And.OnlyContain(c => c.Ok && c.Detail == null);

        Failing(Facts(active: false)).Should().Equal("active", "emitter_production", "issuer_cnpj");
        Failing(Facts(environment: FiscalEnvironment.Homologation)).Should().Equal("emitter_production");
        Failing(Facts(issuer: "11222333000181")).Should().Equal("issuer_cnpj");
        Failing(Facts(cnpj: null)).Should().Equal("issuer_cnpj");
        Failing(Facts(notAfter: Now.AddDays(30))).Should().Equal("certificate_validity");
        Failing(Facts(notAfter: Now.AddDays(31).AddHours(1))).Should().BeEmpty();
        Failing(new FiscalReleaseFacts(true, FiscalEnvironment.Production, "47225005000186", "47225005000186", null, [], 3, [])).Should().Equal("certificate_validity");
        Failing(Facts(pendingCritical: ["CFOP padrão"])).Should().Equal("settings_confirmed");
        Failing(Facts(activeRules: 0)).Should().Equal("tax_rules");
        Failing(Facts(pendingRules: ["Venda no estado"])).Should().Equal("tax_rules");
    }

    [Fact]
    public void O_que_falta_diz_o_que_fazer()
    {
        var checks = FiscalReleaseChecks.Evaluate(Facts(cnpj: null, pendingCritical: ["CFOP padrão", "Série"], pendingRules: ["Venda no estado"]), Now);
        checks.Single(c => c.Code == "issuer_cnpj").Detail.Should().Contain("Configurações → Empresa");
        checks.Single(c => c.Code == "settings_confirmed").Detail.Should().Contain("CFOP padrão, Série");
        checks.Single(c => c.Code == "tax_rules").Detail.Should().Contain("Venda no estado");
    }

    [Fact]
    public void Aprovada_a_emissao_fiscal_o_aviso_leva_a_Configuracoes_Fiscal()
    {
        ProductionReleaseNotices.LinkFor("fiscal", null).Should().Be("/app/configuracoes/fiscal");
        ProductionReleaseNotices.NextStep("fiscal", ProductionReleaseDecision.Approved).Should().Contain("Configurações → Fiscal");
        ProductionReleaseNotices.LinkFor("bank", Guid.Empty).Should().StartWith("/app/configuracoes/integracoes/inter/");
    }
}
