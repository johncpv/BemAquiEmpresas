using System.Text.Json;
using BemAqui.Configurator.Application;
using BemAqui.Configurator.Domain.Engine;
using BemAqui.Configurator.Domain.Registry;
using BemAqui.Configurator.Domain.RuleKinds;
using FluentAssertions;

namespace BemAqui.Integration.Tests.Configurator;

/// <summary>CFG-02a, revisão de segurança: forma antes da ordem dos cálculos, itens alcançados por cálculo, mensagem de verificação com nome excluído e leitura de itens só dos campos declarados.</summary>
public class RuleReviewFixesTests
{
    private static readonly Guid QuestionId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid VarA = Guid.Parse("aaaaaaaa-0000-7000-8000-000000000001");
    private static readonly Guid VarB = Guid.Parse("aaaaaaaa-0000-7000-8000-000000000002");
    private static readonly Guid CheckId = Guid.Parse("cccccccc-0000-7000-8000-000000000001");

    private static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement.Clone();

    private static VariableDoc Free(Guid id, string key, string formula) =>
        new() { Id = id, Key = key, Label = key, RuleKind = "Free", RuleKindVersion = 1, RuleParams = Json("{\"formula\":\"" + formula.Replace("\"", "\\\"", StringComparison.Ordinal) + "\"}") };

    private static AssemblyResult Run(DefinitionDoc doc, DefinitionDoc previous, ValidationBag bag) =>
        RuleAssembler.Assemble(new AssemblyInput(doc, [], previous, RuleLab.Items, new FakeConverter(1m), _ => true), bag);

    [Fact]
    public void Calculo_no_ciclo_com_campo_desconhecido_ou_tipo_inexistente_recusa_a_gravacao()
    {
        // A cita B por um campo que o tipo não declara; B cita A pelo nome: antes, isso virava ciclo e era gravado sem conferir a forma.
        var a = new VariableDoc { Id = VarA, Key = "area", Label = "area", RuleKind = "Fixed", RuleKindVersion = 1, RuleParams = Json("{\"quantity\":2,\"escondido\":\"" + VarB + "\"}") };
        var b = new VariableDoc { Id = VarB, Key = "folga", Label = "folga", RuleKind = "TipoQueNaoExiste", RuleParams = Json("{\"formula\":\"area + 1\"}") };
        var doc = new DefinitionDoc(DefinitionDoc.CurrentSchemaVersion, [RegistryLab.Number("largura", "Largura", id: QuestionId)], []) { Variables = [a, b] };
        var bag = new ValidationBag();

        Run(doc, DefinitionDoc.Empty, bag);

        bag.Fields.Keys.Should().Contain(k => k.StartsWith("variables[0].ruleParams", StringComparison.Ordinal), "campo desconhecido");
        bag.Fields.Keys.Should().Contain("variables[1].ruleKind", "tipo desconhecido");
    }

    [Fact]
    public void Item_que_vem_de_calculo_tambem_passa_pelas_checagens_de_Servico()
    {
        var variables = new List<VariableDoc>
        {
            new() { Id = VarA, Key = "escolhido", Label = "escolhido", Formula = "SE(largura > 1; ITEM(\"SERV-01\"); ITEM(\"ITEM-A\"))" },
            new() { Id = VarB, Key = "ciclo_a", Label = "ciclo_a", Formula = "ciclo_b" },
            new() { Id = Guid.NewGuid(), Key = "ciclo_b", Label = "ciclo_b", Formula = "ciclo_a" },
        };

        ReleaseRules.PossibleCodes("escolhido", [], RuleLab.Items, variables).Should().BeEquivalentTo("SERV-01", "ITEM-A");
        ReleaseRules.PossibleCodes("ciclo_a", [], RuleLab.Items, variables).Should().BeEmpty("o ciclo termina");

        var catalog = new ServiceCatalog();
        var line = new LineDoc { Id = Guid.NewGuid(), Item = new RulePartDoc { RuleKind = "Free", Formula = "escolhido" } };
        var doc = new DefinitionDoc(DefinitionDoc.CurrentSchemaVersion, [], []) { Variables = variables, Lines = [line] };

        ReleaseRules.Evaluate(doc, [], [], catalog, new FakeConverter(1m)).Findings.Should().Contain(f => f.Code == "item_service");
    }

    [Fact]
    public void Excluir_o_calculo_citado_na_mensagem_deixa_a_verificacao_Com_erro_e_so_recusa_se_a_mensagem_mudou()
    {
        var question = RegistryLab.Number("largura", "Largura", id: QuestionId);
        var check = new CheckDoc { Id = CheckId, RuleKind = "Free", RuleKindVersion = 1, RuleParams = Json("{\"formula\":\"largura > 0\"}"), Message = "Área {area} inválida" };
        var before = new DefinitionDoc(DefinitionDoc.CurrentSchemaVersion, [question], []) { Variables = [Free(VarA, "area", "largura * 2")], Checks = [check] };
        var after = new DefinitionDoc(DefinitionDoc.CurrentSchemaVersion, [question], []) { Checks = [check] };

        var (content, bag) = RegistryLab.Validate(after, context: RegistryLab.Context(existing: before));
        bag.IsEmpty.Should().BeTrue(bag.First, "a mensagem é a mesma que o servidor já tinha");

        var assemblyBag = new ValidationBag();
        var result = Run(content.Definition, before, assemblyBag);
        assemblyBag.IsEmpty.Should().BeTrue(assemblyBag.First);
        result.Definition.Checks.Single().Issues.Should().Contain(i => i.Code == RuleErrorCodes.UnknownReference);

        var edited = after with { Checks = [check with { Message = "Área {area} muito pequena" }] };
        RegistryLab.Validate(edited, context: RegistryLab.Context(existing: before)).Bag.Fields.Keys.Should().Contain("checks[0].message");
    }

    [Fact]
    public void Ids_de_item_so_saem_dos_campos_declarados_de_regra_com_forma_valida()
    {
        var stray = Guid.NewGuid();
        var chosen = Guid.NewGuid();
        var good = new ProductRuleDoc { RuleKind = "FixedItem", RuleKindVersion = 1, RuleParams = Json("{\"item\":{\"item\":\"" + chosen + "\"}}") };
        var bad = new ProductRuleDoc { RuleKind = "FixedItem", RuleKindVersion = 1, RuleParams = Json("{\"item\":{\"item\":\"" + chosen + "\"},\"escondido\":\"" + stray + "\"}") };

        ConfiguratorRevisionService.RuleItemIds(new DefinitionDoc(DefinitionDoc.CurrentSchemaVersion, [], []) { ProductRule = good }).Should().BeEquivalentTo([chosen]);
        ConfiguratorRevisionService.RuleItemIds(new DefinitionDoc(DefinitionDoc.CurrentSchemaVersion, [], []) { ProductRule = bad }).Should().BeEmpty("forma inválida não consulta o Estoque");
    }

    private sealed class ServiceCatalog : IRuleItemCatalog
    {
        public RuleItem? Find(Guid itemId) => null;

        public RuleItem? FindByCode(string code) =>
            new(new ItemInfo(FakeItems.IdOf(code), code, true, FakeItems.StockUnit), code, code.StartsWith("SERV", StringComparison.Ordinal) ? RuleItemKind.Service : RuleItemKind.Other);
    }
}
