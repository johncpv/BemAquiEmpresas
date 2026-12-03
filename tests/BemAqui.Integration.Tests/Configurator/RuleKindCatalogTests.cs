using System.Text.Json;
using BemAqui.Configurator.Domain.Engine;
using BemAqui.Configurator.Domain.RuleKinds;
using FluentAssertions;
using static BemAqui.Integration.Tests.Configurator.RuleLab;

namespace BemAqui.Integration.Tests.Configurator;

/// <summary>CFG-01c CA 6, 29, 30 e 31: lugares, descrição estática dos tipos e versão do tipo.</summary>
public class RuleKindCatalogTests
{
    private static readonly string[] CalcAndQuantity =
        ["Fixed", "PerUnit", "SimpleMath", "LengthWithAllowance", "PiecesPerLength", "Area", "BasePlusFactor", "MaxMin", "PickByRange", "PickByCombination", "InformedOrSuggested", "ValueByCondition", "Free"];

    [Fact]
    public void Tabela_de_lugares_do_CA_29()
    {
        var description = RuleGeneratorRegistry.Default.Describe();
        description.Sites.Select(s => s.Site).Should().Equal("calculation", "quantity", "item", "product", "condition", "check");
        KindsOf(description, "calculation").Should().BeEquivalentTo(CalcAndQuantity);
        KindsOf(description, "quantity").Should().BeEquivalentTo(CalcAndQuantity);
        KindsOf(description, "item").Should().BeEquivalentTo("FixedItem", "ItemByCondition", "PickByRange", "PickByCombination", "Free");
        KindsOf(description, "product").Should().BeEquivalentTo("FixedItem", "ItemByCondition", "PickByRange", "PickByCombination", "Free");
        KindsOf(description, "condition").Should().BeEquivalentTo("Always", "OnlyWhen", "Free");
        KindsOf(description, "check").Should().BeEquivalentTo("AtLeastTimes", "WithinRange", "ForbiddenCombination", "Free");
    }

    private static IEnumerable<string> KindsOf(RuleKindsDescription description, string site) =>
        description.Sites.Single(s => s.Site == site).Kinds.Select(k => k.Kind);

    [Fact]
    public void Tipo_usado_fora_do_lugar_e_recusado_sem_olhar_os_campos()
    {
        var all = Enum.GetValues<RuleSite>();
        foreach (var kind in RuleKindDefinitions.All)
        {
            foreach (var site in all.Except(kind.Sites))
            {
                var result = RuleGeneratorRegistry.Default.Generate(site, kind.Kind, null, RuleParamsJson.Parse("{}"), Scope());
                result.Errors.Should().ContainSingle(e => e.Code == RuleErrorCodes.RuleKindNotAllowed && e.Field == "ruleKind", $"{kind.Kind} em {site}");
            }
        }
    }

    [Fact]
    public void Descricao_traz_o_que_o_front_precisa_e_os_nomes_do_plano()
    {
        var description = RuleGeneratorRegistry.Default.Describe();
        var kinds = description.Sites.SelectMany(s => s.Kinds).DistinctBy(k => k.Kind).ToDictionary(k => k.Kind);
        kinds.Should().HaveCount(20);
        kinds.Values.Should().OnlyContain(k => k.Version == 1 && k.Name.Length > 0 && k.Explanation.Length > 0 && k.Example.Length > 0);

        // Nomes do plano §4.1 com os ajustes da revisão §3.1.
        kinds["PerUnit"].Name.Should().Be("Uma por…");
        kinds["PerUnit"].Explanation.Should().Contain("multiplicar por");
        kinds["BasePlusFactor"].Name.Should().Be("Fixo mais proporcional");
        kinds["SimpleMath"].Name.Should().Be("Conta simples");
        kinds["ValueByCondition"].Name.Should().Be("Valor conforme a condição");
        kinds["ItemByCondition"].Name.Should().Be("Item conforme a condição");
        kinds["MaxMin"].Name.Should().Be("O maior / o menor entre");
        kinds["OnlyWhen"].Name.Should().Be("Quando entra");
        kinds["Free"].Name.Should().Be("Fórmula livre");

        // Item fixo e Sempre não contam como tipo de regra pronta (revisão §3.1).
        kinds.Values.Where(k => !k.IsReadyRule).Select(k => k.Kind).Should().BeEquivalentTo("FixedItem", "Always");

        // Cada campo é descrito por nome, rótulo, tipo, obrigatório, padrão e limites.
        var fixedKind = kinds["Fixed"].Fields.Single();
        fixedKind.Should().Match<FieldSpec>(f => f.Name == "quantity" && f.Required && f.Min == 0 && f.MinExclusive && f.Decimals == 4 && f.Type == "number");
        kinds["LengthWithAllowance"].Fields.Single(f => f.Name == "margin").Should().Match<FieldSpec>(f => !f.Required && f.Default == "0" && f.Type == "operand");
        kinds["SimpleMath"].Fields.Single(f => f.Name == "terms").Should().Match<FieldSpec>(f => f.MinItems == 2 && f.MaxItems == 3);
        kinds["ValueByCondition"].Fields.Single(f => f.Name == "cases").Fields!.Select(f => f.Name).Should().Equal("conditions", "link", "value");

        // Jargão fora dos textos para a pessoa: nada de "árvore", "AST" ou "nó".
        var texts = kinds.Values.SelectMany(k => new[] { k.Name, k.Explanation, k.Example }.Concat(Labels(k.Fields)));
        texts.Should().NotContain(t => t.Contains("árvore", StringComparison.OrdinalIgnoreCase) || t.Contains("AST", StringComparison.Ordinal));
    }

    private static IEnumerable<string> Labels(IEnumerable<FieldSpec> fields) =>
        fields.SelectMany(f => new[] { f.Label }.Concat(f.Hint is null ? [] : [f.Hint]).Concat(f.Choices?.Select(c => c.Label) ?? []).Concat(Labels(f.Fields ?? [])));

    [Fact]
    public void Descricao_e_a_mesma_a_cada_chamada_e_serializa_em_json()
    {
        var first = JsonSerializer.Serialize(RuleGeneratorRegistry.Default.Describe());
        var second = JsonSerializer.Serialize(RuleGeneratorRegistry.Default.Describe());
        second.Should().Be(first);
        first.Should().Contain("\"Kind\":\"PickByRange\"");
    }

    [Fact]
    public void Todo_campo_descrito_tem_tipo_conhecido_e_nomes_unicos()
    {
        var known = new[] { "number", "operand", "reference", "value", "id", "column", "choice", "choice_list", "operand_list", "list", "formula" };
        foreach (var kind in RuleKindDefinitions.All)
        {
            Walk(kind.Fields, kind.Kind);
        }

        void Walk(IReadOnlyList<FieldSpec> fields, string where)
        {
            fields.Select(f => f.Name).Should().OnlyHaveUniqueItems(where);
            foreach (var field in fields)
            {
                known.Should().Contain(field.Type, $"{where}.{field.Name}");
                if (field.Type is "choice" or "choice_list")
                {
                    field.Choices.Should().NotBeNullOrEmpty($"{where}.{field.Name}");
                }

                if (field.Type == "list")
                {
                    field.Fields.Should().NotBeNullOrEmpty($"{where}.{field.Name}");
                    Walk(field.Fields!, $"{where}.{field.Name}");
                }
            }
        }
    }

    // ---- versão do tipo (CA 6, M-4) ----

    private static RuleKindDefinition Demo(int version, Func<Op> build) => new()
    {
        Kind = "Demo", Version = version, Name = "Demo", Explanation = "x", Example = "x", Sites = [RuleSite.Quantity], Fields = [],
        Build = (c, f) => new RuleBuilt(build().Node, build().Phrase, FormulaType.Number),
    };

    private static Op Name(string name, string phrase) => new(Formula.Name(name), phrase, FormulaType.Number);

    [Fact]
    public void Duas_versoes_do_mesmo_tipo_convivem_e_a_gravada_e_regerada_pelo_gerador_dela()
    {
        var registry = RuleGeneratorRegistry.Of(
        [
            Demo(1, () => new Op(Formula.Name("a"), "v1", FormulaType.Number)),
            Demo(2, () => new Op(Formula.Multiply(Formula.Name("a"), Formula.Number(2)), "v2", FormulaType.Number)),
        ]);
        var empty = RuleParamsJson.Parse("{}");
        registry.LatestVersion("Demo").Should().Be(2);

        // Regra gravada com a versão 1 continua gerando o que gerava; sem versão, vale a mais nova.
        var old = registry.Generate(RuleSite.Quantity, "Demo", 1, empty, Scope());
        old.Formula.Should().Be("a");
        old.Phrase.Should().Be("v1");
        old.Version.Should().Be(1);
        var current = registry.Generate(RuleSite.Quantity, "Demo", null, empty, Scope());
        current.Formula.Should().Be("a * 2");
        current.Version.Should().Be(2);
        registry.Generate(RuleSite.Quantity, "Demo", 3, empty, Scope()).Errors.Should().ContainSingle(e => e.Code == RuleErrorCodes.UnknownRuleKindVersion);

        // A descrição lista só a versão mais nova.
        registry.Describe().Sites.Single(s => s.Site == "quantity").Kinds.Should().ContainSingle().Which.Version.Should().Be(2);
    }

    [Fact]
    public void Versao_repetida_e_defeito_de_registro()
    {
        var act = () => RuleGeneratorRegistry.Of([Demo(1, () => Name("a", "x")), Demo(1, () => Name("a", "x"))]);
        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void Gerador_que_produz_arvore_invalida_e_defeito_e_nao_chega_a_quem_chamou()
    {
        // Nome que não existe na definição: a árvore passa pela checagem estática e é recusada.
        var registry = RuleGeneratorRegistry.Of([Demo(1, () => Name("nao_existe", "x"))]);
        var result = registry.Generate(RuleSite.Quantity, "Demo", null, RuleParamsJson.Parse("{}"), Scope());
        result.IsSuccess.Should().BeFalse();
        result.Tree.Should().BeNull();
        result.Errors.Should().Contain(e => e.Code == EngineErrorCodes.UnknownName);

        // Árvore que o impressor recusa (texto com aspas) e árvore que não se lê de volta igual também.
        var quote = RuleGeneratorRegistry.Of([Demo(1, () => new Op(Formula.Text("a\"b"), "x", FormulaType.Text))]);
        quote.Generate(RuleSite.Quantity, "Demo", null, RuleParamsJson.Parse("{}"), Scope()).Errors.Should().Contain(e => e.Code == EngineErrorCodes.InvalidText);
        // Duas multiplicações aninhadas se leem de volta iguais: o impressor põe os parênteses.
        var nested = RuleGeneratorRegistry.Of([Demo(1, () => new Op(Formula.Multiply(Formula.Name("a"), Formula.Multiply(Formula.Name("b"), Formula.Name("n"))), "x", FormulaType.Number))]);
        nested.Generate(RuleSite.Quantity, "Demo", null, RuleParamsJson.Parse("{}"), Scope()).IsSuccess.Should().BeTrue();
    }

    [Fact]
    public void Arvore_que_nao_se_le_de_volta_igual_e_defeito_do_gerador_CA_7()
    {
        // O impressor e o analisador concordam em tudo que o motor monta; o ramo é defesa contra divergência futura entre os dois.
        // A releitura devolve outra árvore: a regra é recusada com defeito do gerador, no campo da regra.
        var context = new RuleContext(RuleSite.Quantity, Scope());
        var tree = Formula.Name("a");
        var result = RuleChecker.Run(context, tree, FormulaType.Number, "ruleParams", _ => new ParseResult(Formula.Name("b"), null));
        result.Should().BeNull();
        context.Errors.Should().ContainSingle(e => e.Code == RuleErrorCodes.GeneratorDefect && e.Field == "ruleParams");

        // E releitura que falha também.
        var failing = new RuleContext(RuleSite.Quantity, Scope());
        RuleChecker.Run(failing, tree, FormulaType.Number, "ruleParams", _ => new ParseResult(null, new FormulaError(EngineErrorCodes.FormulaSyntax, "x", 0, 0))).Should().BeNull();
        failing.Errors.Should().ContainSingle(e => e.Code == RuleErrorCodes.GeneratorDefect);

        // Releitura fiel passa.
        RuleChecker.Run(new RuleContext(RuleSite.Quantity, Scope()), tree, FormulaType.Number, "ruleParams").Should().NotBeNull();
    }

    private static RuleGeneration Throwing(Func<Op> build, RuleScope? scope = null) =>
        RuleGeneratorRegistry.Of([new RuleKindDefinition
        {
            Kind = "Demo", Version = 1, Name = "Demo", Explanation = "x", Example = "x", Sites = [RuleSite.Quantity], Fields = [],
            Build = (_, _) => { var op = build(); return new RuleBuilt(op.Node, op.Phrase, FormulaType.Number); },
        }]).Generate(RuleSite.Quantity, "Demo", null, RuleParamsJson.Parse("{}"), scope ?? Scope());

    [Fact]
    public void Gerador_que_lanca_qualquer_excecao_vira_erro_de_resultado()
    {
        foreach (Func<Op> build in new Func<Op>[]
                 {
                     () => Boom.Null(),
                     () => new Op(Formula.Name("a"), Boom.Index()!.Name, FormulaType.Number),
                     () => throw new InvalidCastException(),
                     () => throw new NotSupportedException(),
                 })
        {
            var result = Throwing(build);
            result.IsSuccess.Should().BeFalse();
            result.Errors.Should().ContainSingle(e => e.Code == RuleErrorCodes.GeneratorDefect);
        }
    }

    [Fact]
    public void Escopo_que_lanca_na_checagem_tambem_vira_erro_de_resultado()
    {
        // O catálogo de itens defeituoso explode dentro da checagem, fora do gerador.
        var result = Throwing(() => new Op(Formula.Call("ITEM", Formula.Text("ITEM-A")), "x", FormulaType.Item), Scope(items: new ExplodingItems()));
        result.IsSuccess.Should().BeFalse();
        result.Errors.Should().Contain(e => e.Code == RuleErrorCodes.GeneratorDefect);
    }

    /// <summary>Defeitos de verdade (referência nula, índice fora), não exceções lançadas à mão.</summary>
    private static class Boom
    {
        public static Op Null() => new(Formula.Name(((string?)Environment.GetEnvironmentVariable("BQ_NEVER_SET_X"))!.Trim()), "x", FormulaType.Number);

        public static RuleItem? Index() => Array.Empty<RuleItem>()[Environment.ProcessorCount];
    }

    private sealed class ExplodingItems : IRuleItemCatalog
    {
        public RuleItem? Find(Guid itemId) => Boom.Index();

        public RuleItem? FindByCode(string code) => Boom.Index();
    }

    [Fact]
    public void Escopo_com_chave_ou_id_repetido_nao_lanca_e_a_geracao_recusa()
    {
        var duplicated = new RuleScope(
            [
                ScopeValue.ForQuestion(A, "largura", new QuestionDef("a", QuestionKind.Decimal)),
                ScopeValue.ForQuestion(B, "altura", new QuestionDef("a", QuestionKind.Decimal)),
            ],
            [],
            Items);
        var result = RuleGeneratorRegistry.Default.Generate(RuleSite.Quantity, "Fixed", null, RuleParamsJson.Parse("{\"quantity\":1}"), duplicated);
        result.IsSuccess.Should().BeFalse();
        result.Errors.Should().ContainSingle(e => e.Code == RuleErrorCodes.GeneratorDefect && e.Field == "scope");
    }
}
