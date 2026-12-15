using BemAqui.BuildingBlocks.Integration;
using BemAqui.Finance.Application.Inter;
using BemAqui.Finance.Domain;
using BemAqui.Platform.Application.Releases;
using BemAqui.Platform.Domain;
using FluentAssertions;

namespace BemAqui.Integration.Tests.Platform;

/// <summary>LIB-01 (ADR 0063), regra pura: as pré-condições da cobrança real uma a uma, a situação mostrada a partir da marca e dos pedidos, e o motivo.</summary>
public sealed class ProductionReleaseUnitTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 14, 15, 0, 0, TimeSpan.Zero);

    private static BankReleaseFacts Facts(
        BankEnvironment environment = BankEnvironment.Production, DateTimeOffset? lastTest = null, BankTestOutcome? outcome = BankTestOutcome.Ok, string[]? missing = null,
        string[]? payment = null, DateTimeOffset? notAfter = null, string? subject = "CN=Empresa A Ltda:47225005000186", string? cnpj = "47.225.005/0001-86", string[]? billing = null,
        bool active = true) =>
        new(active, environment, lastTest ?? Now.AddHours(-1), outcome, missing ?? [], payment ?? [], notAfter ?? Now.AddDays(200), subject, cnpj, billing ?? []);

    private static IEnumerable<string> Failing(BankReleaseFacts facts) => BankReleaseChecks.Evaluate(facts, Now).Where(c => !c.Ok).Select(c => c.Code);

    [Fact]
    public void Tudo_atendido_nao_falta_nada_e_cada_falta_aponta_so_a_sua_condicao()
    {
        BankReleaseChecks.Evaluate(Facts(), Now).Should().HaveCount(8).And.OnlyContain(c => c.Ok);

        Failing(Facts(environment: BankEnvironment.Sandbox)).Should().Equal("production");
        Failing(Facts(outcome: BankTestOutcome.MissingScopes)).Should().Equal("last_test_ok", ProductionReleaseCheckCodes.TestRecent);
        Failing(Facts(lastTest: Now.AddHours(-25))).Should().Equal(ProductionReleaseCheckCodes.TestRecent);
        Failing(Facts(missing: ["webhook.write"])).Should().Equal("scopes");
        Failing(Facts(payment: ["pagamento-pix.write"])).Should().Equal("no_payment_scopes");
        Failing(Facts(notAfter: Now.AddDays(30))).Should().Equal("certificate_validity");
        Failing(Facts(notAfter: Now.AddDays(31).AddHours(1))).Should().BeEmpty();
        Failing(Facts(subject: "CN=Outra Ltda:11222333000181")).Should().Equal("certificate_cnpj");
        Failing(Facts(cnpj: null)).Should().Equal("certificate_cnpj");
        Failing(Facts(billing: ["Multa"])).Should().Equal("billing_reviewed");
    }

    [Fact]
    public void Titular_sem_CNPJ_passa_com_aviso_e_integracao_desligada_falha_tudo_da_credencial()
    {
        var noCnpj = BankReleaseChecks.Evaluate(Facts(subject: "CN=Inter API"), Now).Single(c => c.Code == "certificate_cnpj");
        noCnpj.Ok.Should().BeTrue();
        noCnpj.Detail.Should().Contain("não traz CNPJ");

        Failing(Facts(active: false)).Should().Contain(["production", "last_test_ok", "scopes", "no_payment_scopes"]);
    }

    [Fact]
    public void Na_aprovacao_o_teste_de_24_horas_nao_conta_e_o_resto_sim()
    {
        var checks = BankReleaseChecks.Evaluate(Facts(lastTest: Now.AddDays(-2)), Now);
        var evidence = new ProductionReleaseEvidence(ProductionReleaseKinds.Bank, Guid.NewGuid(), "Inter", checks, [], "x");
        evidence.Ready.Should().BeFalse();
        ProductionReleaseRules.MissingAtApproval(evidence).Should().BeEmpty();

        var expired = new ProductionReleaseEvidence(ProductionReleaseKinds.Bank, Guid.NewGuid(), "Inter", BankReleaseChecks.Evaluate(Facts(notAfter: Now.AddDays(5)), Now), [], "x");
        ProductionReleaseRules.MissingAtApproval(expired).Select(c => c.Code).Should().Equal("certificate_validity");
    }

    [Fact]
    public void Situacao_vem_da_marca_e_dos_pedidos()
    {
        var tenant = Guid.NewGuid();
        var admin = Guid.NewGuid();
        ProductionReleaseRequest Row(DateTimeOffset at) => new() { TenantId = tenant, Kind = ProductionReleaseKinds.Bank, RequestedAt = at };

        ProductionReleaseRules.StateOf(false, []).State.Should().Be(ProductionReleaseStates.NotReleased);
        ProductionReleaseRules.StateOf(true, []).State.Should().Be(ProductionReleaseStates.ReleasedWithoutRequest);

        var pending = Row(Now);
        ProductionReleaseRules.StateOf(false, [pending]).State.Should().Be(ProductionReleaseStates.Pending);

        var refused = Row(Now.AddHours(-2));
        refused.Refuse(Now.AddHours(-1), admin, "O certificado é de outro CNPJ.");
        var (state, row) = ProductionReleaseRules.StateOf(false, [refused]);
        state.Should().Be(ProductionReleaseStates.Refused);
        ProductionReleaseRules.ReasonOf(state, row).Should().Be("O certificado é de outro CNPJ.");

        var approved = Row(Now.AddHours(-3));
        approved.Approve(Now.AddHours(-2), admin);
        ProductionReleaseRules.StateOf(true, [approved]).State.Should().Be(ProductionReleaseStates.Released);
        approved.Suspend(Now, admin, "Suspensa pelo suporte.");
        ProductionReleaseRules.StateOf(false, [approved]).State.Should().Be(ProductionReleaseStates.Suspended);
        ProductionReleaseRules.StateOf(true, [approved]).State.Should().Be(ProductionReleaseStates.ReleasedWithoutRequest, "ligada de novo por SQL depois da suspensão");

        var dropped = Row(Now);
        dropped.Invalidate(Now, null, ProductionReleaseRequests.InvalidatedReason);
        ProductionReleaseRules.StateOf(false, [dropped]).State.Should().Be(ProductionReleaseStates.NotReleased);
    }

    [Fact]
    public void Motivo_tem_de_10_a_300_caracteres_e_a_evidencia_ida_e_volta()
    {
        ProductionReleaseRules.ReasonProblem(null).Should().NotBeNull();
        ProductionReleaseRules.ReasonProblem("   curto   ").Should().NotBeNull();
        ProductionReleaseRules.ReasonProblem(new string('a', 301)).Should().NotBeNull();
        ProductionReleaseRules.ReasonProblem("Certificado de outro CNPJ").Should().BeNull();

        var evidence = new ProductionReleaseEvidence(ProductionReleaseKinds.Bank, Guid.NewGuid(), "Inter", BankReleaseChecks.Evaluate(Facts(), Now), [new("Ambiente", "Produção")], "x");
        var (checks, facts) = ProductionReleaseRules.Deserialize(ProductionReleaseRules.Serialize(evidence));
        checks.Should().BeEquivalentTo(evidence.Checks);
        facts.Should().ContainSingle(f => f.Label == "Ambiente" && f.Value == "Produção");
        ProductionReleaseRules.Deserialize("não é json").Checks.Should().BeEmpty();
        ProductionReleaseEvidence.FingerprintOf("a", null, "b").Should().HaveLength(64).And.NotBe(ProductionReleaseEvidence.FingerprintOf("a", "b", null));
    }
}
