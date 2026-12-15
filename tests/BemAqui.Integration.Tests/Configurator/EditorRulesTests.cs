using System.Text.Json;
using BemAqui.Configurator.Domain.Engine;
using BemAqui.Configurator.Domain.Registry;
using FluentAssertions;

namespace BemAqui.Integration.Tests.Configurator;

/// <summary>
/// CFG-02d (unidade, sem banco): o grafo de dependências, o renomear em fórmula livre, o comparador de revisões e a referência das funções. Configurador
/// fictício "Portão sob medida".
/// </summary>
public class EditorRulesTests
{
    private static readonly Guid Width = Guid.Parse("00000000-0000-7000-8000-000000000001");
    private static readonly Guid Height = Guid.Parse("00000000-0000-7000-8000-000000000002");
    private static readonly Guid Margin = Guid.Parse("00000000-0000-7000-8000-000000000003");
    private static readonly Guid Area = Guid.Parse("00000000-0000-7000-8000-000000000011");
    private static readonly Guid Panel = Guid.Parse("00000000-0000-7000-8000-000000000012");
    private static readonly Guid Hinge = Guid.Parse("00000000-0000-7000-8000-000000000013");
    private static readonly Guid Line = Guid.Parse("00000000-0000-7000-8000-000000000021");
    private static readonly Guid Check = Guid.Parse("00000000-0000-7000-8000-000000000031");
    private static readonly Guid Table = Guid.Parse("00000000-0000-7000-8000-000000000041");

    private static QuestionDoc Question(Guid id, string key, string label, decimal? min = null) =>
        new(id, key, label, QuestionKind.Decimal, "mm", true, min, 6000m, null, "1000", null, AnsweredBy.Sales, false, true, false, null);

    private static JsonElement Params(string formula) => JsonSerializer.SerializeToElement(new { formula });

    private static VariableDoc Free(Guid id, string key, string label, string formula) =>
        new() { Id = id, Key = key, Label = label, RuleKind = "Free", RuleKindVersion = 1, RuleParams = Params(formula), Formula = formula, Phrase = formula };

    private static VariableDoc Ready(Guid id, string key, string label, string phrase, int version = 1, string size = "2") => new()
    {
        Id = id, Key = key, Label = label, RuleKind = "SimpleMath", RuleKindVersion = version, RuleParams = JsonSerializer.SerializeToElement(new { terms = new[] { "a", size } }), Formula = "gerado " + version, Phrase = phrase,
    };

    private static DefinitionDoc Definition(params VariableDoc[] variables) => DefinitionDoc.Empty with
    {
        Questions = [Question(Width, "largura", "Largura", 500m), Question(Height, "altura", "Altura")],
        Constants = [new ConstantDoc(Margin, "folga_cabo", "Folga do cabo", 8m, "m", null)],
        Variables = variables,
    };

    // ---- grafo ----

    [Fact]
    public void Ordem_de_calculo_poe_cada_calculo_depois_dos_que_ele_usa()
    {
        var doc = Definition(
            Free(Hinge, "dobradicas", "Dobradiças", "painel + 1"),
            Free(Panel, "painel", "Painel", "area * 2"),
            Free(Area, "area", "Área", "largura * altura"));
        var insights = RuleInsightsBuilder.Build(doc, []);

        var order = insights.Order!.ToDictionary(o => o.Id, o => o.Level);

        order[Area].Should().Be(0);
        order[Panel].Should().Be(1);
        order[Hinge].Should().Be(2, "usa o painel, que usa a área (dependência indireta)");
        insights.Order!.Select(o => o.Id).Should().Equal(Area, Panel, Hinge);
    }

    [Fact]
    public void Ordem_de_calculo_nao_trava_com_ciclo()
    {
        var doc = Definition(Free(Area, "area", "Área", "painel + 1"), Free(Panel, "painel", "Painel", "area + 1"));

        var order = RuleInsightsBuilder.Build(doc, []).Order!;

        order.Should().HaveCount(2);
    }

    [Fact]
    public void Quem_usa_um_valor_traz_o_calculo_que_usa_o_calculo()
    {
        var doc = Definition(Free(Area, "area", "Área", "largura * altura"), Free(Panel, "painel", "Painel", "area * 2")) with
        {
            Checks = [new CheckDoc { Id = Check, Message = "Painel de {painel} grande", RuleKind = "Free", RuleKindVersion = 1, RuleParams = Params("painel < 10"), Formula = "painel < 10" }],
        };

        var usage = RuleInsightsBuilder.Build(doc, []).Usage.ToDictionary(u => u.Id);

        usage[Width].UsedBy.Select(u => u.Id).Should().Equal(Area);
        usage[Area].UsedBy.Select(u => u.Id).Should().Equal(Panel);
        usage[Panel].UsedBy.Select(u => u.Id).Should().Equal(Check);
        usage[Panel].Uses.Select(u => u.Id).Should().Equal(Area);
    }

    // ---- renomear ----

    [Fact]
    public void Renomear_troca_so_o_nome_inteiro_e_nao_mexe_em_nome_parecido()
    {
        var rewritten = FormulaRenamer.Rewrite("area * 2 + area_util - larg", new Dictionary<string, string> { ["area"] = "area_total" });

        rewritten.Should().Be("area_total * 2 + area_util - larg");
    }

    [Fact]
    public void Renomear_nao_mexe_em_tabela_nem_coluna_do_buscar_mas_troca_as_chaves()
    {
        var map = new Dictionary<string, string> { ["largura"] = "vao", ["dobradicas"] = "pecas" };

        var rewritten = FormulaRenamer.Rewrite("BUSCAR(dobradicas; largura; tipo; largura) + BUSCAR_FAIXA(dobradicas; largura; largura)", map);

        rewritten.Should().Be("BUSCAR(dobradicas; largura; tipo; vao) + BUSCAR_FAIXA(dobradicas; largura; vao)");
    }

    [Fact]
    public void Renomear_sem_o_nome_na_formula_ou_com_formula_invalida_nao_muda_nada()
    {
        var map = new Dictionary<string, string> { ["area"] = "area_total" };

        FormulaRenamer.Rewrite("largura * altura", map).Should().BeNull();
        FormulaRenamer.Rewrite("area * (", map).Should().BeNull();
        FormulaRenamer.Rewrite(null, map).Should().BeNull();
    }

    [Fact]
    public void Plano_de_renomear_casa_pelo_id_e_recusa_troca_cruzada_ou_em_cadeia()
    {
        var before = Definition(Free(Area, "area", "Área", "largura"));
        var renamed = before with { Variables = [Free(Area, "area_total", "Área", "largura")], Questions = [Question(Width, "vao", "Largura"), Question(Height, "altura", "Altura")] };

        var plan = FormulaRenamer.Plan(before, renamed);
        plan.Should().BeEquivalentTo(new Dictionary<string, string> { ["area"] = "area_total", ["largura"] = "vao" });
        FormulaRenamer.Conflict(plan).Should().BeNull();

        var swapped = before with { Questions = [Question(Width, "altura", "Largura"), Question(Height, "largura", "Altura")] };
        FormulaRenamer.Conflict(FormulaRenamer.Plan(before, swapped)).Should().StartWith("Troque uma chave por vez: altura → largura, largura → altura", "trocar duas chaves entre si é ambíguo");

        var chained = before with { Questions = [Question(Width, "altura", "Largura"), Question(Height, "alt", "Altura")] };
        FormulaRenamer.Conflict(FormulaRenamer.Plan(before, chained)).Should().StartWith("Troque uma chave por vez:", "a chave nova de uma troca é a antiga de outra");
    }

    [Fact]
    public void Renomear_pergunta_reescreve_as_respostas_dos_casos_de_teste()
    {
        var doc = Definition(Free(Area, "area", "Área", "largura * altura")) with
        {
            Scenarios =
            [
                new ScenarioDoc(Guid.Parse("00000000-0000-7000-8000-000000000051"), "Portão largo", null, [new ScenarioAnswerDoc("largura", "3000"), new ScenarioAnswerDoc("altura", "2000")], []),
                new ScenarioDoc(Guid.Parse("00000000-0000-7000-8000-000000000052"), "Sem largura", null, [new ScenarioAnswerDoc("altura", "1800")], []),
            ],
        };
        var renames = new Dictionary<string, string> { ["largura"] = "vao" };

        var applied = FormulaRenamer.Apply(doc, renames).Definition;
        applied.Scenarios[0].Answers!.Select(a => a.Key).Should().Equal("vao", "altura");
        applied.Scenarios[1].Should().BeSameAs(doc.Scenarios[1]);
        applied.Variables[0].Formula.Should().Be("vao * altura");

        var onlyCases = FormulaRenamer.RewriteScenarios(doc, renames);
        onlyCases.Scenarios[0].Answers!.Select(a => a.Key).Should().Equal("vao", "altura");
        onlyCases.Variables[0].Formula.Should().Be("largura * altura", "sem o Renomear confirmado a fórmula livre fica como está");
    }

    [Fact]
    public void Aplicar_reescreve_so_formula_livre_com_antes_e_depois_e_a_mensagem_da_verificacao()
    {
        var doc = Definition(Free(Area, "area", "Área", "largura * altura"), Ready(Panel, "painel", "Painel", "a × 2")) with
        {
            Checks = [new CheckDoc { Id = Check, Message = "A largura {largura} é grande", RuleKind = "Free", RuleKindVersion = 1, RuleParams = Params("largura < 3000"), Formula = "largura < 3000" }],
        };

        var (next, rewritten) = FormulaRenamer.Apply(doc, new Dictionary<string, string> { ["largura"] = "vao" });

        rewritten.Select(r => (r.Before, r.After)).Should().BeEquivalentTo(
            [("largura * altura", "vao * altura"), ("largura < 3000", "vao < 3000"), ("A largura {largura} é grande", "A largura {vao} é grande")]);
        next.Variables[0].Formula.Should().Be("vao * altura");
        next.Variables[0].RuleParams!.Value.GetProperty("formula").GetString().Should().Be("vao * altura");
        next.Variables[1].Should().BeSameAs(doc.Variables[1], "regra pronta aponta pelo id e fica como está");
        next.Checks[0].Message.Should().Be("A largura {vao} é grande");
    }

    // ---- comparador ----

    private static TableDoc Hinges(params (string Type, string Weight)[] rows) => new(Table, null, "dobradicas", "Dobradiças", TableKind.Exact, null,
        [new ColumnDoc(Guid.Parse("00000000-0000-7000-8000-0000000000c1"), "tipo", "Tipo", ColumnKind.Text, ColumnRole.Lookup, null), new ColumnDoc(Guid.Parse("00000000-0000-7000-8000-0000000000c2"), "peso", "Peso", ColumnKind.Number, ColumnRole.Value, "kg")],
        rows.Select(r => (IReadOnlyList<string?>)[r.Type, r.Weight]).ToList());

    [Fact]
    public void Comparar_igual_nao_acha_mudanca()
    {
        var doc = Definition(Free(Area, "area", "Área", "largura * altura"));

        var comparison = RevisionComparer.Compare(doc, [Hinges(("leve", "1"))], doc, [Hinges(("leve", "1"))]);

        comparison.IsEmpty.Should().BeTrue();
        comparison.Sections.Should().OnlyContain(s => s.Changes.Count == 0);
    }

    [Fact]
    public void Comparar_casa_pelo_id_entao_renomear_nao_vira_saiu_e_entrou()
    {
        var before = Definition(Free(Area, "area", "Área", "largura * altura"));
        var after = before with { Questions = [Question(Width, "vao", "Vão"), Question(Height, "altura", "Altura")] };

        var comparison = RevisionComparer.Compare(before, [], after, []);

        var questions = comparison.Sections.Single(s => s.Key == "questions").Changes;
        questions.Should().ContainSingle().Which.Kind.Should().Be("changed");
        questions[0].Text.Should().Contain("rótulo Largura → Vão").And.Contain("chave largura → vao");
        (comparison.Added, comparison.Removed).Should().Be((0, 0));
    }

    [Fact]
    public void Comparar_mostra_a_constante_em_frase_com_a_unidade()
    {
        var before = Definition();
        var after = before with { Constants = [before.Constants[0] with { Value = 10m }] };

        var text = RevisionComparer.Compare(before, [], after, []).Sections.Single(s => s.Key == "constants").Changes.Single().Text;

        text.Should().Be("A constante técnica \"Folga do cabo\": 8 m → 10 m.");
    }

    [Fact]
    public void Comparar_entrou_e_saiu_por_secao_e_conta_cada_um()
    {
        var before = Definition(Free(Area, "area", "Área", "largura"));
        var after = before with { Variables = [Free(Panel, "painel", "Painel", "altura")], Questions = [before.Questions[0]] };

        var comparison = RevisionComparer.Compare(before, [], after, []);

        comparison.Sections.Single(s => s.Key == "variables").Changes.Select(c => c.Kind).Should().BeEquivalentTo("added", "removed");
        comparison.Sections.Single(s => s.Key == "questions").Changes.Single().Kind.Should().Be("removed");
        (comparison.Added, comparison.Removed, comparison.Changed).Should().Be((1, 2, 0));
    }

    [Fact]
    public void Comparar_regra_pronta_e_pelos_campos_e_pela_versao_nao_pelo_texto_gerado()
    {
        var before = Definition(Ready(Area, "area", "Área", "a × 2"));

        // Só o texto gerado muda (gerador novo, mesmos campos e mesma versão): não é mudança.
        var regenerated = before with { Variables = [before.Variables[0] with { Formula = "gerado 99" }] };
        RevisionComparer.Compare(before, [], regenerated, []).IsEmpty.Should().BeTrue();

        // Campo do formulário mudou: a frase de cada lado aparece.
        var edited = before with { Variables = [Ready(Area, "area", "Área", "a × 3", size: "3")] };
        RevisionComparer.Compare(before, [], edited, []).Sections.Single(s => s.Key == "variables").Changes.Single().Text.Should().Contain("de \"a × 2\" para \"a × 3\"");

        // Versão do tipo mudou com os mesmos campos: mostra a versão.
        var versioned = before with { Variables = [Ready(Area, "area", "Área", "a × 2", version: 2)] };
        RevisionComparer.Compare(before, [], versioned, []).Sections.Single(s => s.Key == "variables").Changes.Single().Text.Should().Contain("versão do tipo de regra 1 → 2");
    }

    [Fact]
    public void Comparar_formula_livre_e_pelo_texto()
    {
        var before = Definition(Free(Area, "area", "Área", "largura * altura"));
        var after = before with { Variables = [Free(Area, "area", "Área", "largura * altura * 2")] };

        RevisionComparer.Compare(before, [], after, []).Sections.Single(s => s.Key == "variables").Changes.Single().Text
            .Should().Contain("de \"largura * altura\" para \"largura * altura * 2\"");
    }

    [Fact]
    public void Comparar_regra_de_material_cita_a_parte_que_mudou()
    {
        LineDoc Make(string phrase) => new()
        {
            Id = Line,
            Item = new RulePartDoc { RuleKind = "FixedItem", RuleKindVersion = 1, RuleParams = Params("x"), Phrase = "Trilho superior" },
            Quantity = new RulePartDoc { RuleKind = "Fixed", RuleKindVersion = 1, RuleParams = JsonSerializer.SerializeToElement(new { quantity = phrase }), Phrase = phrase },
        };
        var before = Definition() with { Lines = [Make("barras de 6 m")] };
        var after = Definition() with { Lines = [Make("barras de 5 m")] };

        RevisionComparer.Compare(before, [], after, []).Sections.Single(s => s.Key == "lines").Changes.Single().Text
            .Should().Be("A regra de material \"Trilho superior\": quanto de \"barras de 6 m\" para \"barras de 5 m\".");
    }

    [Fact]
    public void Comparar_tabela_acha_linha_nova_retirada_e_celula_mudada_pela_chave_da_linha()
    {
        var before = Hinges(("leve", "1"), ("medio", "2"), ("pesado", "3"));
        var after = Hinges(("leve", "1"), ("medio", "2,5"), ("extra", "4"));

        var text = RevisionComparer.Compare(Definition(), [before], Definition(), [after]).Sections.Single(s => s.Key == "tables").Changes.Single().Text;

        text.Should().Contain("linha \"medio\": Peso 2 → 2,5").And.Contain("linha nova \"extra\"").And.Contain("linha retirada \"pesado\"");
        text.Should().NotContain("\"leve\"");
    }

    [Fact]
    public void Comparar_limita_as_frases_de_linha_por_tabela()
    {
        var before = Hinges(Enumerable.Range(0, 60).Select(i => ($"t{i}", "1")).ToArray());
        var after = Hinges(Enumerable.Range(0, 60).Select(i => ($"t{i}", "2")).ToArray());

        var text = RevisionComparer.Compare(Definition(), [before], Definition(), [after]).Sections.Single(s => s.Key == "tables").Changes.Single().Text;

        text.Should().Contain("e mais 30 alterações de linha");
    }

    [Fact]
    public void Comparar_cenario_mostra_resposta_mudada_e_caso_de_teste()
    {
        ScenarioDoc Scenario(string width, bool isCase) => new(Guid.Parse("00000000-0000-7000-8000-000000000051"), "Obra de referência", null, [new ScenarioAnswerDoc("largura", width)], []) { IsTestCase = isCase };
        var before = Definition() with { Scenarios = [Scenario("1000", false)] };
        var after = Definition() with { Scenarios = [Scenario("1200", true)] };

        var text = RevisionComparer.Compare(before, [], after, []).Sections.Single(s => s.Key == "scenarios").Changes.Single().Text;

        text.Should().Contain("resposta largura 1000 → 1200").And.Contain("virou caso de teste");
    }

    // ---- referência das funções ----

    [Fact]
    public void Referencia_tem_as_dezesseis_funcoes_da_linguagem_e_cada_uma_existe_no_motor()
    {
        FormulaCatalog.All.Should().HaveCount(16);
        FormulaCatalog.All.Select(f => f.Name).Should().OnlyHaveUniqueItems();
        foreach (var function in FormulaCatalog.All)
        {
            FormulaParser.Parse(function.Example).IsSuccess.Should().BeTrue($"o exemplo de {function.Name} precisa ser analisável");
            function.Signature.Should().StartWith(function.Name + "(");

            var definition = new ConfiguratorDefinition { Calculations = [new CalculationDef("teste", function.Name + "()")] };
            var check = DefinitionChecker.Check(definition, new NoItems());
            check.Errors.Should().NotContain(e => e.Code == EngineErrorCodes.UnknownName && e.Message.Contains("não existe na linguagem"), $"{function.Name} é função do motor");
        }

        var unknown = DefinitionChecker.Check(new ConfiguratorDefinition { Calculations = [new CalculationDef("teste", "INVENTADA(1)")] }, new NoItems());
        unknown.Errors.Should().Contain(e => e.Code == EngineErrorCodes.UnknownName, "o teste enxerga função que o motor não conhece");
    }

    [Fact]
    public void Ajuda_da_formula_livre_cita_todas_as_funcoes_da_referencia()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null && !Directory.Exists(Path.Combine(folder.FullName, "Ajuda")))
        {
            folder = folder.Parent;
        }

        folder.Should().NotBeNull();
        var help = File.ReadAllText(Path.Combine(folder!.FullName, "Ajuda", "configurador-formula-livre.md"));

        foreach (var function in FormulaCatalog.All)
        {
            help.Should().Contain("`" + function.Name + "(", $"a ajuda da fórmula livre precisa citar {function.Name}");
        }
    }

    private sealed class NoItems : IItemLookup
    {
        public ItemInfo? Find(string code) => null;
    }
}
