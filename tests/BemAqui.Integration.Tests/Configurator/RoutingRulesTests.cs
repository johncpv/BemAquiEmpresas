using BemAqui.Configurator.Domain.Engine;
using BemAqui.Configurator.Domain.Registry;
using FluentAssertions;
using static BemAqui.Integration.Tests.Configurator.RegistryLab;

namespace BemAqui.Integration.Tests.Configurator;

/// <summary>CFG-06: regras de roteiro no motor (entra ou não, horas), as proteções do planejador e o hash da definição.</summary>
public class RoutingRulesTests
{
    private static RoutingOutcome[] Run(params RoutingRuleDef[] rules)
    {
        var compiled = Lab.Compile(Lab.Base() with { Routing = rules });
        return [.. ConfiguratorEngine.Calculate(compiled, Lab.Inputs()).Result.Routing];
    }

    private static RoutingOutcome Outcome(string code, bool? included, decimal? hours, PendingKind conditionPending = PendingKind.None, PendingKind hoursPending = PendingKind.None) =>
        new(Guid.NewGuid(), code, included, conditionPending, hours, hoursPending, null);

    private static PlannerStep Step(string code, decimal hours = 2m, bool quality = false, bool approval = false) => new(code, hours, quality, approval);

    [Fact]
    public void Motor_decide_se_a_etapa_entra_e_calcula_as_horas()
    {
        var outcomes = Run(new RoutingRuleDef(Guid.NewGuid(), "A", "a > 99"), new RoutingRuleDef(Guid.NewGuid(), "B", "a > 1", "a / 3"), new RoutingRuleDef(Guid.NewGuid(), "C", Hours: "b"));

        outcomes.Single(o => o.Code == "A").Included.Should().BeFalse();
        var b = outcomes.Single(o => o.Code == "B");
        b.Included.Should().BeTrue();
        b.Hours.Should().Be(1.6667m, "as horas são arredondadas em 4 casas");
        var c = outcomes.Single(o => o.Code == "C");
        c.Included.Should().BeTrue();
        c.Hours.Should().Be(2m);
    }

    [Fact]
    public void Formula_de_roteiro_com_erro_e_apontada_na_regra_de_roteiro()
    {
        var check = ConfiguratorEngine.Check(Lab.Base() with { Routing = [new RoutingRuleDef(Guid.NewGuid(), "A", "a + 1")] }, Lab.Items);
        check.IsValid.Should().BeFalse("\"Quando entra\" precisa ser lógico");
        check.Errors.Should().Contain(e => e.Location.Kind == LocationKind.RoutingRule);
    }

    [Fact]
    public void Planejador_tira_a_etapa_e_troca_as_horas()
    {
        var plan = RoutingPlanner.Plan([Outcome("A", false, null), Outcome("B", true, 3.5m)], [Step("A"), Step("B"), Step("C")]);

        plan.Steps.Should().Equal(new PlannedStep("A", false, 2m), new PlannedStep("B", true, 3.5m), new PlannedStep("C", true, 2m));
        plan.Warnings.Should().BeEmpty();
        plan.MissingCodes.Should().BeEmpty();
    }

    [Fact]
    public void Etapa_de_qualidade_ou_com_aprovacao_nunca_sai()
    {
        var plan = RoutingPlanner.Plan([Outcome("Q", false, null), Outcome("P", false, null)], [Step("A"), Step("Q", quality: true), Step("P", approval: true)]);

        plan.Steps.Should().OnlyContain(s => s.Included);
        plan.Warnings.Should().HaveCount(2);
    }

    [Fact]
    public void Quando_entra_sem_valor_mantem_a_etapa_com_aviso()
    {
        var plan = RoutingPlanner.Plan([Outcome("A", null, null, conditionPending: PendingKind.Consult)], [Step("A"), Step("B")]);

        plan.Steps[0].Included.Should().BeTrue();
        plan.Warnings.Should().ContainSingle().Which.Should().Contain("Fora das regras");
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(10000)]
    public void Horas_fora_da_faixa_ficam_com_as_do_roteiro(int hours)
    {
        var plan = RoutingPlanner.Plan([Outcome("A", true, hours)], [Step("A", 4m)]);

        plan.Steps.Single().Hours.Should().Be(4m);
        plan.Warnings.Should().ContainSingle();
    }

    [Fact]
    public void Horas_pendentes_ficam_com_as_do_roteiro()
    {
        var plan = RoutingPlanner.Plan([Outcome("A", true, null, hoursPending: PendingKind.ToDefine)], [Step("A", 4m)]);

        plan.Steps.Single().Hours.Should().Be(4m);
        plan.Warnings.Should().ContainSingle().Which.Should().Contain("Valor não cadastrado");
    }

    [Fact]
    public void Se_nenhuma_etapa_entrar_a_OS_segue_o_roteiro_inteiro()
    {
        var plan = RoutingPlanner.Plan([Outcome("A", false, null), Outcome("B", false, null)], [Step("A"), Step("B", 3m)]);

        plan.Steps.Should().Equal(new PlannedStep("A", true, 2m), new PlannedStep("B", true, 3m));
        plan.Warnings.Should().ContainSingle();
    }

    [Fact]
    public void Letra_que_o_roteiro_nao_tem_e_ignorada_e_listada()
    {
        var plan = RoutingPlanner.Plan([Outcome("Z", false, null), Outcome("A", true, 1m)], [Step("A")]);

        plan.MissingCodes.Should().Equal("Z");
        plan.Steps.Should().Equal(new PlannedStep("A", true, 1m));
    }

    [Fact]
    public void Definicao_sem_regras_de_roteiro_mantem_a_versao_e_o_hash()
    {
        var doc = Doc([Number("largura_mm", "Largura")]);
        DefinitionDoc.SchemaVersionFor(doc).Should().Be(DefinitionDoc.BaseSchemaVersion);
        var reference = DefinitionHasher.Compute(doc, []);
        DefinitionHasher.Compute(doc with { RoutingReference = new RoutingReferenceDoc(Guid.NewGuid(), "Roteiro padrão") }, []).Should().Be(reference, "o roteiro de referência é só da tela");

        var withRule = doc with { RoutingRules = [new RoutingRuleDoc { Id = Guid.NewGuid(), Code = "A", When = new RulePartDoc { Formula = "largura_mm > 1" } }] };
        DefinitionDoc.SchemaVersionFor(withRule).Should().Be(DefinitionDoc.CurrentSchemaVersion);
        DefinitionHasher.Compute(withRule, []).Should().NotBe(reference);
    }
}
