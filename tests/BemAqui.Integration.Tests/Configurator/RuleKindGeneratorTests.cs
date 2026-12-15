using System.Globalization;
using System.Text.Json;
using BemAqui.Configurator.Domain.Engine;
using BemAqui.Configurator.Domain.RuleKinds;
using FluentAssertions;
using static BemAqui.Integration.Tests.Configurator.RuleLab;

namespace BemAqui.Integration.Tests.Configurator;

/// <summary>CFG-01c CA 8 a 28: cada gerador monta a árvore, imprime a fórmula canônica e dita a frase-resumo.</summary>
public class RuleKindGeneratorTests
{
    private static RuleGeneration Ok(RuleSite site, string kind, string json, string formula, string phrase, RuleScope? scope = null)
    {
        var result = Generate(site, kind, json, scope);
        result.Errors.Should().BeEmpty(string.Join(" | ", result.Errors.Select(e => $"{e.Code}@{e.Field}: {e.Message}")));
        result.Formula.Should().Be(formula);
        result.Phrase.Should().Be(phrase);

        // A fórmula impressa se lê de volta na mesma árvore (CA 7).
        NodeEquality.Equal(result.Tree!, FormulaParser.Parse(result.Formula).Tree!).Should().BeTrue();
        return result;
    }

    private static void Refused(RuleSite site, string kind, string json, string code, string field)
    {
        var result = Generate(site, kind, json);
        result.IsSuccess.Should().BeFalse();
        result.Tree.Should().BeNull();
        result.Errors.Should().Contain(e => e.Code == code && e.Field == field, string.Join(" | ", result.Errors.Select(e => $"{e.Code}@{e.Field}")));
        result.Errors.Should().OnlyContain(e => e.Message.Length > 0 && e.Field.StartsWith("rule", StringComparison.Ordinal));
    }

    // ---- quantidade fixa e uma por ----

    [Fact]
    public void Quantidade_fixa()
    {
        Ok(RuleSite.Quantity, "Fixed", "{\"quantity\":4}", "4", "4").ResultType.Should().Be(FormulaType.Number);
        Ok(RuleSite.Calculation, "Fixed", "{\"quantity\":2.5}", "2.5", "2,5");
        Refused(RuleSite.Quantity, "Fixed", "{\"quantity\":0}", RuleErrorCodes.InvalidValue, "ruleParams.quantity");
        Refused(RuleSite.Quantity, "Fixed", "{\"quantity\":-1}", RuleErrorCodes.InvalidValue, "ruleParams.quantity");
        Refused(RuleSite.Quantity, "Fixed", "{\"quantity\":1.00001}", RuleErrorCodes.InvalidValue, "ruleParams.quantity");
        Refused(RuleSite.Quantity, "Fixed", "{\"quantity\":" + Ref(A) + "}", RuleErrorCodes.InvalidValue, "ruleParams.quantity");
        Refused(RuleSite.Quantity, "Fixed", "{}", RuleErrorCodes.RequiredField, "ruleParams.quantity");
    }

    [Fact]
    public void Uma_por()
    {
        Ok(RuleSite.Quantity, "PerUnit", "{\"base\":" + Ref(Folhas) + ",\"multiplier\":2}", "n * 2", "2 por folhas");
        Ok(RuleSite.Quantity, "PerUnit", "{\"base\":" + Ref(Folhas) + "}", "n", "1 por folhas");
        Ok(RuleSite.Quantity, "PerUnit", "{\"base\":" + Ref(Folhas) + ",\"multiplier\":1}", "n", "1 por folhas");
        Ok(RuleSite.Quantity, "PerUnit", "{\"base\":" + Ref(C2) + ",\"multiplier\":0.5}", "c2 * 0.5", "0,5 por dobro");
        Refused(RuleSite.Quantity, "PerUnit", "{\"base\":" + Num(3) + "}", RuleErrorCodes.InvalidValue, "ruleParams.base.number");
        Refused(RuleSite.Quantity, "PerUnit", "{\"base\":" + Ref(Folhas) + ",\"multiplier\":0}", RuleErrorCodes.InvalidValue, "ruleParams.multiplier");
        Refused(RuleSite.Quantity, "PerUnit", "{\"base\":" + Ref(T) + "}", EngineErrorCodes.TypeMismatch, "ruleParams.base.ref");
    }

    // ---- conta simples ----

    [Fact]
    public void Conta_simples_com_dois_e_tres_termos_e_parenteses()
    {
        Ok(RuleSite.Quantity, "SimpleMath", "{\"terms\":[" + Ref(Folhas) + "," + Num(1) + "],\"operators\":[\"subtract\"]}", "n - 1", "folhas − 1");
        Ok(RuleSite.Quantity, "SimpleMath", "{\"terms\":[" + Ref(A) + "," + Num(1) + "," + Ref(B) + "],\"operators\":[\"subtract\",\"multiply\"],\"group\":\"first_two\"}",
            "(a - 1) * b", "(largura − 1) × altura");
        Ok(RuleSite.Quantity, "SimpleMath", "{\"terms\":[" + Ref(A) + "," + Ref(B) + "," + Num(2) + "],\"operators\":[\"add\",\"multiply\"]}", "a + b * 2", "largura + altura × 2");
        Ok(RuleSite.Quantity, "SimpleMath", "{\"terms\":[" + Ref(A) + "," + Ref(B) + "," + Num(2) + "],\"operators\":[\"multiply\",\"add\"],\"group\":\"last_two\"}",
            "a * (b + 2)", "largura × (altura + 2)");
        Ok(RuleSite.Quantity, "SimpleMath", "{\"terms\":[" + Ref(A) + "," + Ref(B) + "," + Num(2) + "],\"operators\":[\"multiply\",\"add\"]}", "a * b + 2", "largura × altura + 2");
        Ok(RuleSite.Quantity, "SimpleMath", "{\"terms\":[" + Ref(A) + "," + Ref(B) + "," + Num(2) + "],\"operators\":[\"add\",\"add\"],\"group\":\"first_two\"}", "a + b + 2", "(largura + altura) + 2");
        Ok(RuleSite.Quantity, "SimpleMath", "{\"terms\":[" + Ref(A) + "," + Ref(B) + "," + Num(2) + "],\"operators\":[\"subtract\",\"add\"],\"group\":\"last_two\"}", "a - (b + 2)", "largura − (altura + 2)");
        Ok(RuleSite.Quantity, "SimpleMath", "{\"terms\":[" + Ref(A) + "," + Ref(B) + "," + Num(2) + "],\"operators\":[\"divide\",\"multiply\"]}", "a / b * 2", "largura ÷ altura × 2");
        Ok(RuleSite.Quantity, "SimpleMath", "{\"terms\":[" + Ref(A) + "," + Num(-1) + "],\"operators\":[\"multiply\"]}", "a * -1", "largura × -1");
    }

    [Fact]
    public void Conta_simples_recusa()
    {
        Refused(RuleSite.Quantity, "SimpleMath", "{\"terms\":[" + Ref(A) + "," + Num(0) + "],\"operators\":[\"divide\"]}", EngineErrorCodes.DivisionByZero, "ruleParams.terms[1].number");
        Refused(RuleSite.Quantity, "SimpleMath", "{\"terms\":[" + Ref(A) + "],\"operators\":[]}", RuleErrorCodes.InvalidValue, "ruleParams.terms");
        Refused(RuleSite.Quantity, "SimpleMath", "{\"terms\":[" + Ref(A) + "," + Ref(B) + "],\"operators\":[\"add\",\"add\"]}", RuleErrorCodes.InvalidValue, "ruleParams.operators");
        Refused(RuleSite.Quantity, "SimpleMath", "{\"terms\":[" + Ref(A) + "," + Ref(B) + "],\"operators\":[\"power\"]}", RuleErrorCodes.InvalidValue, "ruleParams.operators[0]");
        Refused(RuleSite.Quantity, "SimpleMath", "{\"terms\":[" + Ref(A) + "," + Ref(B) + "],\"operators\":[\"add\"],\"group\":\"first_two\"}", RuleErrorCodes.InvalidValue, "ruleParams.group");
        Refused(RuleSite.Quantity, "SimpleMath", "{\"terms\":[" + Ref(A) + "," + Ref(T) + "],\"operators\":[\"add\"]}", EngineErrorCodes.TypeMismatch, "ruleParams.terms[1].ref");
    }

    // ---- comprimento, peças, área, fixo mais proporcional ----

    [Fact]
    public void Comprimento_com_folga_omite_os_termos_no_padrao()
    {
        Ok(RuleSite.Quantity, "LengthWithAllowance", "{\"measure\":" + Ref(A) + "}", "a", "largura");
        Ok(RuleSite.Quantity, "LengthWithAllowance", "{\"measure\":" + Ref(A) + ",\"allowance\":" + Num(0.2m) + ",\"multiplier\":" + Num(2) + ",\"margin\":" + Num(10) + "}",
            "(a + 0.2) * 2 * (1 + 10 / 100)", "(largura + 0,2) × 2, com 10% de margem");
        Ok(RuleSite.Quantity, "LengthWithAllowance", "{\"measure\":" + Ref(A) + ",\"allowance\":" + Num(0) + ",\"multiplier\":" + Num(1) + ",\"margin\":" + Num(0) + "}", "a", "largura");
        Ok(RuleSite.Quantity, "LengthWithAllowance", "{\"measure\":" + Ref(A) + ",\"margin\":" + Ref(C2) + "}", "a * (1 + c2 / 100)", "largura, com dobro% de margem");
        Ok(RuleSite.Quantity, "LengthWithAllowance", "{\"measure\":" + Ref(A) + ",\"allowance\":" + Ref(CalcNum) + "}", "a + calc_num", "(largura + área)");
        Refused(RuleSite.Quantity, "LengthWithAllowance", "{\"measure\":" + Ref(A) + ",\"margin\":" + Num(-1) + "}", RuleErrorCodes.InvalidValue, "ruleParams.margin.number");
        Refused(RuleSite.Quantity, "LengthWithAllowance", "{\"measure\":" + Ref(A) + ",\"multiplier\":" + Num(0) + "}", RuleErrorCodes.InvalidValue, "ruleParams.multiplier.number");
    }

    [Fact]
    public void Pecas_por_comprimento()
    {
        Ok(RuleSite.Quantity, "PiecesPerLength", "{\"length\":" + Ref(A) + ",\"size\":" + Num(6) + ",\"lines\":" + Num(2) + ",\"extras\":" + Num(1) + "}",
            "ARREDONDAR_PARA_CIMA(a / 6; 0) * 2 + 1", "peças de 6 para cobrir largura, em 2 linhas, mais 1");
        Ok(RuleSite.Quantity, "PiecesPerLength", "{\"length\":" + Ref(A) + ",\"size\":" + Num(6) + "}", "ARREDONDAR_PARA_CIMA(a / 6; 0)", "peças de 6 para cobrir largura");
        Ok(RuleSite.Quantity, "PiecesPerLength", "{\"length\":" + Ref(A) + ",\"size\":" + Ref(B) + ",\"lines\":" + Ref(Folhas) + "}", "ARREDONDAR_PARA_CIMA(a / b; 0) * n", "peças de altura para cobrir largura, em folhas linhas");
        Refused(RuleSite.Quantity, "PiecesPerLength", "{\"length\":" + Ref(A) + ",\"size\":" + Num(0) + "}", EngineErrorCodes.DivisionByZero, "ruleParams.size.number");
        Refused(RuleSite.Quantity, "PiecesPerLength", "{\"length\":" + Ref(A) + ",\"size\":" + Num(-2) + "}", RuleErrorCodes.InvalidValue, "ruleParams.size.number");
    }

    [Fact]
    public void Area()
    {
        Ok(RuleSite.Quantity, "Area", "{\"width\":" + Ref(A) + ",\"height\":" + Ref(B) + ",\"loss\":" + Num(8) + "}", "a * b * (1 + 8 / 100)", "largura × altura, com 8% de perda");
        Ok(RuleSite.Quantity, "Area", "{\"width\":" + Ref(A) + ",\"height\":" + Ref(B) + "}", "a * b", "largura × altura");
        Ok(RuleSite.Quantity, "Area", "{\"width\":" + Ref(A) + ",\"height\":" + Num(2) + ",\"quantity\":" + Ref(Folhas) + "}", "a * 2 * n", "largura × 2 × folhas");
        Ok(RuleSite.Quantity, "Area", "{\"width\":" + Ref(A) + ",\"height\":" + Ref(B) + ",\"quantity\":" + Num(1) + ",\"loss\":" + Num(0) + "}", "a * b", "largura × altura");
        Refused(RuleSite.Quantity, "Area", "{\"width\":" + Ref(A) + "}", RuleErrorCodes.RequiredField, "ruleParams.height");
    }

    [Fact]
    public void Fixo_mais_proporcional()
    {
        Ok(RuleSite.Quantity, "BasePlusFactor", "{\"fixed\":" + Num(20) + ",\"factor\":" + Num(0.5m) + ",\"measure\":" + Ref(A) + "}", "20 + 0.5 * a", "20 + 0,5 × largura");
        Ok(RuleSite.Quantity, "BasePlusFactor", "{\"fixed\":" + Ref(C2) + ",\"factor\":" + Ref(B) + ",\"measure\":" + Ref(A) + "}", "c2 + b * a", "dobro + altura × largura");
    }

    [Fact]
    public void O_maior_e_o_menor()
    {
        Ok(RuleSite.Quantity, "MaxMin", "{\"mode\":\"max\",\"values\":[" + Ref(A) + "," + Num(508) + "]}", "MAXIMO(a; 508)", "o maior entre largura e 508");
        Ok(RuleSite.Quantity, "MaxMin", "{\"mode\":\"min\",\"values\":[" + Ref(A) + "," + Ref(B) + "," + Ref(Folhas) + "," + Num(1) + "]}", "MINIMO(a; b; n; 1)", "o menor entre largura, altura, folhas e 1");
        Refused(RuleSite.Quantity, "MaxMin", "{\"mode\":\"max\",\"values\":[" + Ref(A) + "]}", RuleErrorCodes.InvalidValue, "ruleParams.values");
        Refused(RuleSite.Quantity, "MaxMin", "{\"mode\":\"max\",\"values\":[" + Ref(A) + "," + Ref(B) + "," + Ref(Folhas) + "," + Ref(C2) + "," + Num(1) + "]}", RuleErrorCodes.InvalidValue, "ruleParams.values");
        Refused(RuleSite.Quantity, "MaxMin", "{\"mode\":\"medio\",\"values\":[" + Ref(A) + "," + Ref(B) + "]}", RuleErrorCodes.InvalidValue, "ruleParams.mode");
    }

    // ---- tabelas ----

    [Fact]
    public void Escolher_pela_faixa_e_o_tipo_vem_da_coluna()
    {
        var json = "{\"table\":" + Id(TableRange) + ",\"column\":\"valor\",\"value\":" + Ref(A) + "}";
        Ok(RuleSite.Quantity, "PickByRange", json, "BUSCAR_FAIXA(faixas; valor; a)", "da tabela Faixas, coluna valor, pelo largura").ResultType.Should().Be(FormulaType.Number);
        Ok(RuleSite.Calculation, "PickByRange", json, "BUSCAR_FAIXA(faixas; valor; a)", "da tabela Faixas, coluna valor, pelo largura");
        var item = "{\"table\":" + Id(TableRange) + ",\"column\":\"cod\",\"value\":" + Ref(A) + "}";
        Ok(RuleSite.Item, "PickByRange", item, "BUSCAR_FAIXA(faixas; cod; a)", "da tabela Faixas, coluna cod, pelo largura").ResultType.Should().Be(FormulaType.Item);
        Ok(RuleSite.Product, "PickByRange", item, "BUSCAR_FAIXA(faixas; cod; a)", "da tabela Faixas, coluna cod, pelo largura");
        Refused(RuleSite.Quantity, "PickByRange", item, EngineErrorCodes.TypeMismatch, "ruleParams.column");
        Refused(RuleSite.Item, "PickByRange", json, EngineErrorCodes.TypeMismatch, "ruleParams.column");
        Refused(RuleSite.Quantity, "PickByRange", "{\"table\":" + Id(TableRange) + ",\"column\":\"ate\",\"value\":" + Ref(A) + "}", RuleErrorCodes.InvalidValue, "ruleParams.column");
        Refused(RuleSite.Quantity, "PickByRange", "{\"table\":" + Id(TableRange) + ",\"column\":\"nao_existe\",\"value\":" + Ref(A) + "}", RuleErrorCodes.InvalidValue, "ruleParams.column");
        Refused(RuleSite.Quantity, "PickByRange", "{\"table\":" + Id(TableExact) + ",\"column\":\"res\",\"value\":" + Ref(A) + "}", RuleErrorCodes.InvalidValue, "ruleParams.table");
        Refused(RuleSite.Quantity, "PickByRange", "{\"table\":" + Id(Guid.NewGuid()) + ",\"column\":\"valor\",\"value\":" + Ref(A) + "}", RuleErrorCodes.UnknownReference, "ruleParams.table");
    }

    [Fact]
    public void Escolher_pela_combinacao()
    {
        var json = "{\"table\":" + Id(TableExact) + ",\"column\":\"res\",\"keys\":[" + Ref(T) + "," + Ref(A) + "]}";
        Ok(RuleSite.Quantity, "PickByCombination", json, "BUSCAR(combo; res; t; a)", "da tabela Combinações, por acabamento e largura");
        Refused(RuleSite.Quantity, "PickByCombination", "{\"table\":" + Id(TableExact) + ",\"column\":\"res\",\"keys\":[" + Ref(T) + "]}", RuleErrorCodes.InvalidValue, "ruleParams.keys");
        Refused(RuleSite.Quantity, "PickByCombination", "{\"table\":" + Id(TableExact) + ",\"column\":\"res\",\"keys\":[" + Ref(A) + "," + Ref(A) + "]}", EngineErrorCodes.TypeMismatch, "ruleParams.keys[0].ref");
        Refused(RuleSite.Quantity, "PickByCombination", "{\"table\":" + Id(TableExact) + ",\"column\":\"res\",\"keys\":[" + Ref(T) + "," + Num(1) + "]}", RuleErrorCodes.InvalidValue, "ruleParams.keys[1].number");
        Refused(RuleSite.Quantity, "PickByCombination", "{\"table\":" + Id(TableRange) + ",\"column\":\"valor\",\"keys\":[" + Ref(T) + "]}", RuleErrorCodes.InvalidValue, "ruleParams.table");
    }

    [Fact]
    public void Usar_o_informado_ou_o_sugerido()
    {
        Ok(RuleSite.Quantity, "InformedOrSuggested", "{\"question\":" + Ref(O) + ",\"suggestion\":" + Num(3) + "}", "PADRAO(o; 3)", "folga informada informado ou, se faltar, 3");
        Ok(RuleSite.Quantity, "InformedOrSuggested", "{\"question\":" + Ref(O) + ",\"suggestion\":" + Ref(CalcNum) + "}", "PADRAO(o; calc_num)", "folga informada informado ou, se faltar, área");
        Refused(RuleSite.Quantity, "InformedOrSuggested", "{\"question\":" + Ref(A) + ",\"suggestion\":" + Num(3) + "}", RuleErrorCodes.QuestionRequired, "ruleParams.question");
        Refused(RuleSite.Quantity, "InformedOrSuggested", "{\"question\":" + Ref(C2) + ",\"suggestion\":" + Num(3) + "}", RuleErrorCodes.QuestionRequired, "ruleParams.question");
        Refused(RuleSite.Quantity, "InformedOrSuggested", "{\"question\":" + Ref(Ot) + ",\"suggestion\":" + Num(3) + "}", EngineErrorCodes.TypeMismatch, "ruleParams.question.ref");
    }

    // ---- condições ----

    [Fact]
    public void Valor_conforme_a_condicao()
    {
        var one = "{\"cases\":[{\"conditions\":[" + Cond(A, "le", Num(8)) + "," + Cond(T, "eq", Txt("x")) + "],\"value\":" + Num(2) + "}],\"otherwise\":" + Num(1) + "}";
        Ok(RuleSite.Quantity, "ValueByCondition", one, "SE(E(a <= 8; t = \"x\"); 2; 1)", "2 quando largura ≤ 8 e acabamento é x; senão 1");
        var any = "{\"cases\":[{\"conditions\":[" + Cond(A, "gt", Num(4)) + "," + Cond(F, "eq", Flag(true)) + "],\"link\":\"any\",\"value\":" + Ref(CalcNum) + "}],\"otherwise\":" + Num(1) + "}";
        Ok(RuleSite.Quantity, "ValueByCondition", any, "SE(OU(a > 4; f); calc_num; 1)", "área quando largura > 4 ou motorizado é sim; senão 1");
        var three = "{\"cases\":[{\"conditions\":[" + Cond(A, "lt", Num(1)) + "],\"value\":" + Num(1) + "},{\"conditions\":[" + Cond(A, "lt", Num(2)) + "],\"value\":" + Num(2) + "},"
            + "{\"conditions\":[" + Cond(F, "ne", Flag(true)) + "],\"value\":" + Num(3) + "}],\"otherwise\":" + Num(4) + "}";
        Ok(RuleSite.Quantity, "ValueByCondition", three, "SE(a < 1; 1; SE(a < 2; 2; SE(NAO(f); 3; 4)))", "1 quando largura < 1; 2 quando largura < 2; 3 quando motorizado não é sim; senão 4");
        var text = "{\"cases\":[{\"conditions\":[" + Cond(A, "gt", Num(4)) + "],\"value\":" + Txt("Pesado") + "}],\"otherwise\":" + Txt("Leve") + "}";
        Ok(RuleSite.Calculation, "ValueByCondition", text, "SE(a > 4; \"Pesado\"; \"Leve\")", "Pesado quando largura > 4; senão Leve").ResultType.Should().Be(FormulaType.Text);
        var logic = "{\"cases\":[{\"conditions\":[" + Cond(A, "gt", Num(4)) + "],\"value\":" + Flag(true) + "}],\"otherwise\":" + Flag(false) + "}";
        Ok(RuleSite.Calculation, "ValueByCondition", logic, "SE(a > 4; VERDADEIRO; FALSO)", "sim quando largura > 4; senão não").ResultType.Should().Be(FormulaType.Logical);
        Refused(RuleSite.Quantity, "ValueByCondition", text, EngineErrorCodes.ResultType, "ruleParams");
    }

    [Fact]
    public void Valor_conforme_a_condicao_recusa()
    {
        Refused(RuleSite.Quantity, "ValueByCondition",
            "{\"cases\":[{\"conditions\":[" + Cond(A, "gt", Num(4)) + "],\"value\":" + Num(2) + "}],\"otherwise\":" + Txt("x") + "}", EngineErrorCodes.TypeMismatch, "ruleParams.otherwise");
        Refused(RuleSite.Quantity, "ValueByCondition",
            "{\"cases\":[{\"conditions\":[" + Cond(A, "gt", Num(4)) + "],\"value\":" + Num(2) + "},{\"conditions\":[" + Cond(A, "gt", Num(5)) + "],\"value\":" + Txt("x") + "}],\"otherwise\":" + Num(1) + "}",
            EngineErrorCodes.TypeMismatch, "ruleParams.cases[1].value");
        Refused(RuleSite.Quantity, "ValueByCondition", "{\"cases\":[{\"conditions\":[" + Cond(A, "gt", Num(4)) + "],\"value\":" + Num(2) + "}]}", RuleErrorCodes.RequiredField, "ruleParams.otherwise");
        Refused(RuleSite.Quantity, "ValueByCondition", "{\"cases\":[],\"otherwise\":" + Num(1) + "}", RuleErrorCodes.InvalidValue, "ruleParams.cases");
        Refused(RuleSite.Quantity, "ValueByCondition",
            "{\"cases\":[{\"conditions\":[" + Cond(A, "gt", Num(4)) + "," + Cond(A, "gt", Num(5)) + "," + Cond(A, "gt", Num(6)) + "," + Cond(A, "gt", Num(7)) + "],\"value\":" + Num(2) + "}],\"otherwise\":" + Num(1) + "}",
            RuleErrorCodes.InvalidValue, "ruleParams.cases[0].conditions");

        // Comparar tipos diferentes e opção que não existe na pergunta (CA 24).
        Refused(RuleSite.Quantity, "ValueByCondition", "{\"cases\":[{\"conditions\":[" + Cond(A, "eq", Txt("x")) + "],\"value\":" + Num(2) + "}],\"otherwise\":" + Num(1) + "}",
            EngineErrorCodes.TypeMismatch, "ruleParams.cases[0].conditions[0].right");
        Refused(RuleSite.Quantity, "ValueByCondition", "{\"cases\":[{\"conditions\":[" + Cond(T, "eq", Txt("Inox")) + "],\"value\":" + Num(2) + "}],\"otherwise\":" + Num(1) + "}",
            RuleErrorCodes.InvalidValue, "ruleParams.cases[0].conditions[0].right");
        Refused(RuleSite.Quantity, "ValueByCondition", "{\"cases\":[{\"conditions\":[" + Cond(T, "lt", Txt("x")) + "],\"value\":" + Num(2) + "}],\"otherwise\":" + Num(1) + "}",
            RuleErrorCodes.InvalidValue, "ruleParams.cases[0].conditions[0].right");
        Refused(RuleSite.Quantity, "ValueByCondition", "{\"cases\":[{\"conditions\":[" + Cond(F, "eq", Num(1)) + "],\"value\":" + Num(2) + "}],\"otherwise\":" + Num(1) + "}",
            EngineErrorCodes.TypeMismatch, "ruleParams.cases[0].conditions[0].right");
        Refused(RuleSite.Quantity, "ValueByCondition", "{\"cases\":[{\"conditions\":[" + Cond(A, "eq", Ref(Guid.NewGuid())) + "],\"value\":" + Num(2) + "}],\"otherwise\":" + Num(1) + "}",
            RuleErrorCodes.UnknownReference, "ruleParams.cases[0].conditions[0].right.ref");
    }

    [Fact]
    public void Opcao_da_pergunta_aceita_qualquer_caixa_e_sai_com_a_grafia_cadastrada()
    {
        Ok(RuleSite.Condition, "OnlyWhen", "{\"conditions\":[" + Cond(T, "eq", Txt("ação")) + "]}", "t = \"Ação\"", "só quando acabamento é Ação");
    }

    [Fact]
    public void Item_conforme_a_condicao()
    {
        var json = "{\"cases\":[{\"conditions\":[" + Cond(A, "gt", Num(1)) + "],\"value\":" + ItemRef("ITEM-A") + "}],\"otherwise\":" + ItemRef("ITEM-B") + "}";
        Ok(RuleSite.Item, "ItemByCondition", json, "SE(a > 1; ITEM(\"ITEM-A\"); ITEM(\"ITEM-B\"))", "Item ITEM-A quando largura > 1; senão Item ITEM-B").ResultType.Should().Be(FormulaType.Item);
        Ok(RuleSite.Product, "ItemByCondition", json, "SE(a > 1; ITEM(\"ITEM-A\"); ITEM(\"ITEM-B\"))", "Item ITEM-A quando largura > 1; senão Item ITEM-B");
        Refused(RuleSite.Item, "ItemByCondition", "{\"cases\":[{\"conditions\":[" + Cond(A, "gt", Num(1)) + "],\"value\":" + ItemRef("ITEM-A") + "}],\"otherwise\":" + Num(1) + "}", RuleErrorCodes.InvalidValue, "ruleParams.otherwise.number");
        Refused(RuleSite.Item, "ItemByCondition", "{\"cases\":[{\"conditions\":[" + Cond(A, "gt", Num(1)) + "],\"value\":" + ItemRef("ITEM-A") + "}],\"otherwise\":" + ItemRef("ITEM-Z") + "}", RuleErrorCodes.UnknownReference, "ruleParams.otherwise.item");
    }

    [Fact]
    public void Item_fixo_e_sempre()
    {
        var item = Ok(RuleSite.Item, "FixedItem", "{\"item\":" + ItemRef("ITEM-C") + "}", "ITEM(\"ITEM-C\")", "ITEM-C - Item ITEM-C");
        item.ResultType.Should().Be(FormulaType.Item);
        Ok(RuleSite.Product, "FixedItem", "{\"item\":" + ItemRef("ITEM-C") + "}", "ITEM(\"ITEM-C\")", "ITEM-C - Item ITEM-C");
        Refused(RuleSite.Item, "FixedItem", "{\"item\":" + ItemRef("ITEM-Z") + "}", RuleErrorCodes.UnknownReference, "ruleParams.item.item");
        var always = Generate(RuleSite.Condition, "Always", "{}");
        always.IsSuccess.Should().BeTrue();
        always.Tree.Should().BeNull();
        always.Formula.Should().BeNull();
        always.Phrase.Should().Be("sempre");
    }

    [Fact]
    public void Quando_entra()
    {
        Ok(RuleSite.Condition, "OnlyWhen", "{\"conditions\":[" + Cond(T, "eq", Txt("x")) + "]}", "t = \"x\"", "só quando acabamento é x");
        Ok(RuleSite.Condition, "OnlyWhen", "{\"conditions\":[" + Cond(F, "eq", Flag(true)) + "," + Cond(A, "ge", Num(2)) + "]}", "E(f; a >= 2)", "só quando motorizado é sim e largura ≥ 2");
        Ok(RuleSite.Condition, "OnlyWhen", "{\"conditions\":[" + Cond(F, "eq", Flag(false)) + "," + Cond(T, "ne", Txt("Y")) + "],\"link\":\"any\"}", "OU(NAO(f); t <> \"Y\")", "só quando motorizado é não ou acabamento não é Y");
        Ok(RuleSite.Condition, "OnlyWhen", "{\"conditions\":[" + Cond(T, "eq", Ref(CalcText)) + "]}", "t = calc_text", "só quando acabamento é tipo");
        Refused(RuleSite.Condition, "OnlyWhen", "{\"conditions\":[]}", RuleErrorCodes.InvalidValue, "ruleParams.conditions");
        Refused(RuleSite.Condition, "OnlyWhen", "{\"conditions\":[" + Cond(T, "eq", Txt("x")) + "],\"link\":\"xor\"}", RuleErrorCodes.InvalidValue, "ruleParams.link");
    }

    // ---- verificações ----

    [Fact]
    public void Verificacoes()
    {
        Ok(RuleSite.Check, "AtLeastTimes", "{\"a\":" + Ref(A) + ",\"times\":" + Num(40) + ",\"b\":" + Ref(B) + "}", "a >= 40 * b", "largura é pelo menos 40 vezes altura").ResultType.Should().Be(FormulaType.Logical);
        Ok(RuleSite.Check, "WithinRange", "{\"value\":" + Ref(A) + ",\"min\":" + Num(1) + ",\"max\":" + Num(6) + "}", "E(a >= 1; a <= 6)", "largura fica entre 1 e 6");
        Ok(RuleSite.Check, "WithinRange", "{\"value\":" + Ref(A) + ",\"min\":" + Num(1) + "}", "a >= 1", "largura é pelo menos 1");
        Ok(RuleSite.Check, "WithinRange", "{\"value\":" + Ref(A) + ",\"max\":" + Ref(B) + "}", "a <= b", "largura é no máximo altura");
        Refused(RuleSite.Check, "WithinRange", "{\"value\":" + Ref(A) + "}", RuleErrorCodes.RequiredField, "ruleParams.min");
        Refused(RuleSite.Check, "WithinRange", "{\"value\":" + Ref(A) + ",\"min\":" + Num(7) + ",\"max\":" + Num(6) + "}", RuleErrorCodes.InvalidValue, "ruleParams.min");
        Ok(RuleSite.Check, "ForbiddenCombination", "{\"pairs\":[{\"question\":" + Ref(T) + ",\"value\":" + Txt("x") + "},{\"question\":" + Ref(F) + ",\"value\":" + Flag(true) + "}]}",
            "NAO(E(t = \"x\"; f))", "não pode acabamento = x com motorizado = sim");
        Ok(RuleSite.Check, "ForbiddenCombination", "{\"pairs\":[{\"question\":" + Ref(T) + ",\"value\":" + Txt("x") + "},{\"question\":" + Ref(A) + ",\"value\":" + Num(2) + "},{\"question\":" + Ref(F) + ",\"value\":" + Flag(false) + "}]}",
            "NAO(E(t = \"x\"; a = 2; NAO(f)))", "não pode acabamento = x com largura = 2 com motorizado = não");
        Refused(RuleSite.Check, "ForbiddenCombination", "{\"pairs\":[{\"question\":" + Ref(T) + ",\"value\":" + Txt("x") + "}]}", RuleErrorCodes.InvalidValue, "ruleParams.pairs");
        Refused(RuleSite.Check, "ForbiddenCombination", "{\"pairs\":[{\"question\":" + Ref(CalcNum) + ",\"value\":" + Num(1) + "},{\"question\":" + Ref(T) + ",\"value\":" + Txt("x") + "}]}", RuleErrorCodes.InvalidValue, "ruleParams.pairs[0].question");
    }

    // ---- fórmula livre ----

    [Fact]
    public void Formula_livre_e_a_do_texto_com_a_mesma_checagem()
    {
        var free = Ok(RuleSite.Quantity, "Free", "{\"formula\":\"a*2 +  1\"}", "a * 2 + 1", "a*2 +  1");
        free.ResultType.Should().Be(FormulaType.Number);
        Ok(RuleSite.Item, "Free", "{\"formula\":\"ITEM(\\\"ITEM-A\\\")\"}", "ITEM(\"ITEM-A\")", "ITEM(\"ITEM-A\")");
        Refused(RuleSite.Quantity, "Free", "{\"formula\":\"a * \"}", EngineErrorCodes.FormulaSyntax, "ruleParams.formula");
        Refused(RuleSite.Quantity, "Free", "{\"formula\":\"nao_existe + 1\"}", EngineErrorCodes.UnknownName, "ruleParams.formula");
        Refused(RuleSite.Quantity, "Free", "{\"formula\":\"t\"}", EngineErrorCodes.ResultType, "ruleParams.formula");
        Refused(RuleSite.Quantity, "Free", "{\"formula\":\"ITEM(\\\"ITEM-Z\\\")\"}", EngineErrorCodes.UnknownItem, "ruleParams.formula");
    }

    // ---- como todo gerador se comporta ----

    [Fact]
    public void Campos_desconhecidos_obrigatorios_e_forma_do_json()
    {
        Refused(RuleSite.Quantity, "Fixed", "{\"quantity\":1,\"extra\":2}", RuleErrorCodes.UnknownField, "ruleParams.extra");
        Refused(RuleSite.Quantity, "Fixed", "{\"quantity\":1,\"quantity\":2}", RuleErrorCodes.InvalidParams, "ruleParams.quantity");
        Refused(RuleSite.Quantity, "Fixed", "[]", RuleErrorCodes.InvalidParams, "ruleParams");
        Refused(RuleSite.Quantity, "Fixed", "{\"quantity\":null}", RuleErrorCodes.RequiredField, "ruleParams.quantity");
        Refused(RuleSite.Quantity, "Fixed", "{\"quantity\":\"4\"}", RuleErrorCodes.InvalidValue, "ruleParams.quantity");
        Refused(RuleSite.Quantity, "PerUnit", "{\"base\":{\"number\":1,\"ref\":\"x\"}}", RuleErrorCodes.InvalidValue, "ruleParams.base");
        Refused(RuleSite.Quantity, "PerUnit", "{\"base\":{\"formula\":\"1\"}}", RuleErrorCodes.UnknownField, "ruleParams.base.formula");
        Refused(RuleSite.Quantity, "PerUnit", "{\"base\":{\"ref\":\"nao-e-guid\"}}", RuleErrorCodes.InvalidValue, "ruleParams.base.ref");
        Refused(RuleSite.Quantity, "PerUnit", "{\"base\":{\"ref\":\"" + Guid.NewGuid() + "\"}}", RuleErrorCodes.UnknownReference, "ruleParams.base.ref");
        Refused(RuleSite.Quantity, "PerUnit", "{\"base\":" + Ref(A) + ",\"multiplier\":1e40}", RuleErrorCodes.InvalidValue, "ruleParams.multiplier");
        RuleGeneratorRegistry.Default.Generate(RuleSite.Quantity, "Fixed", null, default(JsonElement), Scope()).Errors.Should().ContainSingle(e => e.Code == RuleErrorCodes.InvalidParams);
    }

    [Fact]
    public void Tipo_ou_versao_desconhecidos_e_tipo_fora_do_lugar()
    {
        Generate(RuleSite.Quantity, "Nope", "{}").Errors.Should().ContainSingle(e => e.Code == RuleErrorCodes.UnknownRuleKind && e.Field == "ruleKind");
        Generate(RuleSite.Quantity, "Fixed", "{\"quantity\":1}", version: 9).Errors.Should().ContainSingle(e => e.Code == RuleErrorCodes.UnknownRuleKindVersion);
        Generate(RuleSite.Quantity, "Fixed", "{\"quantity\":1}", version: 1).IsSuccess.Should().BeTrue();
        Generate(RuleSite.Check, "Fixed", "{\"quantity\":1}").Errors.Should().ContainSingle(e => e.Code == RuleErrorCodes.RuleKindNotAllowed);
    }

    [Fact]
    public void Operando_guarda_o_id_e_renomear_a_chave_nao_quebra()
    {
        var json = "{\"measure\":" + Ref(A) + ",\"margin\":" + Num(10) + "}";
        Generate(RuleSite.Quantity, "LengthWithAllowance", json, Scope()).Formula.Should().Be("a * (1 + 10 / 100)");
        var renamed = Generate(RuleSite.Quantity, "LengthWithAllowance", json, Scope("largura_total"));
        renamed.Formula.Should().Be("largura_total * (1 + 10 / 100)");
        renamed.Phrase.Should().Be("largura, com 10% de margem");
    }

    [Fact]
    public void Numero_em_formato_invariavel_e_frase_com_virgula()
    {
        var before = CultureInfo.CurrentCulture;
        try
        {
            foreach (var culture in new[] { "pt-BR", "en-US", "de-DE", "ar-SA" })
            {
                CultureInfo.CurrentCulture = new CultureInfo(culture);
                var result = Generate(RuleSite.Quantity, "BasePlusFactor", "{\"fixed\":" + Num(1234.50m) + ",\"factor\":" + Num(0.25m) + ",\"measure\":" + Ref(A) + "}");
                result.Formula.Should().Be("1234.5 + 0.25 * a", culture);
                result.Phrase.Should().Be("1234,5 + 0,25 × largura", culture);
            }
        }
        finally
        {
            CultureInfo.CurrentCulture = before;
        }
    }

    [Fact]
    public void Mesma_entrada_mesma_saida()
    {
        var json = "{\"terms\":[" + Ref(A) + "," + Num(1) + "," + Ref(B) + "],\"operators\":[\"subtract\",\"multiply\"],\"group\":\"first_two\"}";
        var first = Generate(RuleSite.Quantity, "SimpleMath", json);
        var second = Generate(RuleSite.Quantity, "SimpleMath", json);
        second.Formula.Should().Be(first.Formula);
        second.Phrase.Should().Be(first.Phrase);
        NodeEquality.Equal(first.Tree!, second.Tree!).Should().BeTrue();

        // O número digitado com zeros à direita gera a mesma árvore.
        Generate(RuleSite.Quantity, "Fixed", "{\"quantity\":2.00}").Formula.Should().Be("2");
    }

    [Fact]
    public void Calculo_sem_tipo_conhecido_nao_serve_de_numero_na_checagem_da_formula_livre()
    {
        // Um cálculo sem tipo conhecido não é aceito como número: a checagem estática recusa, e nada é gravado.
        var scope = new RuleScope(
            [ScopeValue.ForQuestion(A, "largura", new QuestionDef("a", QuestionKind.Decimal)), ScopeValue.ForCalculation(CalcNum, "calc_num", "área", FormulaType.Any)],
            [],
            Items);
        var result = Generate(RuleSite.Quantity, "PerUnit", "{\"base\":" + Ref(CalcNum) + "}", scope);
        result.IsSuccess.Should().BeFalse();
        result.Errors.Should().Contain(e => e.Code == EngineErrorCodes.TypeMismatch);
    }

    // ---- injeção (CA 1, M-1) ----

    public static TheoryData<string> HostileTexts => new()
    {
        "Inox\"; CONSULTAR(\"x",
        "x\"",
        "a\nb",
        "a\rb",
        "a\tb",
        "a\u0000b",
        "a\u202Eb",
        "a\u2028b",
        "\U000E0041",
    };

    [Theory]
    [MemberData(nameof(HostileTexts))]
    public void Texto_com_aspas_quebra_ou_controle_e_recusado_no_campo(string hostile)
    {
        var inCondition = Generate(RuleSite.Condition, "OnlyWhen", "{\"conditions\":[" + Cond(CalcText, "eq", Txt(hostile)) + "]}");
        inCondition.Errors.Should().Contain(e => e.Code == EngineErrorCodes.InvalidText && e.Field == "ruleParams.conditions[0].right.text");
        inCondition.Tree.Should().BeNull();

        var inValue = Generate(RuleSite.Calculation, "ValueByCondition",
            "{\"cases\":[{\"conditions\":[" + Cond(A, "gt", Num(1)) + "],\"value\":" + Txt(hostile) + "}],\"otherwise\":" + Txt("ok") + "}");
        inValue.Errors.Should().Contain(e => e.Code == EngineErrorCodes.InvalidText && e.Field == "ruleParams.cases[0].value.text");

        var inPair = Generate(RuleSite.Check, "ForbiddenCombination",
            "{\"pairs\":[{\"question\":" + Ref(T) + ",\"value\":" + Txt(hostile) + "},{\"question\":" + Ref(A) + ",\"value\":" + Num(1) + "}]}");
        inPair.Errors.Should().Contain(e => e.Code == EngineErrorCodes.InvalidText);

        var inItem = Generate(RuleSite.Item, "FixedItem", "{\"item\":" + ItemRef(hostile) + "}", Scope(items: new RuleItems(hostile)));
        inItem.Errors.Should().Contain(e => e.Code == EngineErrorCodes.InvalidText && e.Field == "ruleParams.item.item");
    }

    [Theory]
    [InlineData("Aço (inox); 2,5 m")]
    [InlineData("a;b)")]
    [InlineData("SE(1; 2; 3)")]
    [InlineData("-- ' ' \\ // /* */")]
    public void Ponto_e_virgula_e_parentese_ficam_dentro_do_texto_e_nao_mudam_a_forma_da_arvore(string text)
    {
        var benign = Generate(RuleSite.Calculation, "ValueByCondition", "{\"cases\":[{\"conditions\":[" + Cond(CalcText, "eq", Txt("ok")) + "],\"value\":" + Num(1) + "}],\"otherwise\":" + Num(2) + "}");
        var result = Generate(RuleSite.Calculation, "ValueByCondition", "{\"cases\":[{\"conditions\":[" + Cond(CalcText, "eq", Txt(text)) + "],\"value\":" + Num(1) + "}],\"otherwise\":" + Num(2) + "}");
        result.Errors.Should().BeEmpty();
        TreeMetrics.Measure(result.Tree!).Nodes.Should().Be(TreeMetrics.Measure(benign.Tree!).Nodes);
        var call = result.Tree.Should().BeOfType<CallNode>().Subject;
        call.Function.Should().Be("SE");
        call.Arguments.Should().HaveCount(3);
        call.Arguments[0].Should().BeOfType<CompareNode>().Which.Right.Should().BeOfType<TextNode>().Which.Value.Should().Be(text);
        NodeEquality.Equal(FormulaParser.Parse(result.Formula).Tree!, result.Tree!).Should().BeTrue();
    }

    [Fact]
    public void Texto_acima_do_limite_e_vazio_sao_recusados()
    {
        Generate(RuleSite.Condition, "OnlyWhen", "{\"conditions\":[" + Cond(CalcText, "eq", Txt(new string('x', 201))) + "]}").Errors
            .Should().Contain(e => e.Code == EngineErrorCodes.LimitExceeded);
        Generate(RuleSite.Condition, "OnlyWhen", "{\"conditions\":[" + Cond(CalcText, "eq", Txt(string.Empty)) + "]}").Errors
            .Should().Contain(e => e.Code == RuleErrorCodes.InvalidValue);
    }

    // ---- revisão de segurança ----

    [Fact]
    public void Objeto_com_milhoes_de_campos_desconhecidos_gera_um_erro_so()
    {
        var json = "{" + string.Join(",", Enumerable.Range(0, 200_000).Select(i => "\"x" + i + "\":1")) + "}";
        var result = Generate(RuleSite.Quantity, "Fixed", json);
        result.IsSuccess.Should().BeFalse();
        result.Errors.Should().HaveCount(1);

        // Campo desconhecido sozinho: um erro, no campo.
        Generate(RuleSite.Quantity, "Fixed", "{\"quantity\":1,\"zzz\":2}").Errors.Should().ContainSingle(e => e.Code == RuleErrorCodes.UnknownField);
    }

    [Fact]
    public void Erros_por_geracao_tem_teto()
    {
        var cases = string.Join(",", Enumerable.Range(0, 200).Select(_ => "{\"conditions\":[],\"value\":" + Num(-1) + "}"));
        var result = Generate(RuleSite.Calculation, "ValueByCondition", "{\"cases\":[" + cases + "],\"otherwise\":" + Num(1) + "}");
        result.IsSuccess.Should().BeFalse();
        result.Errors.Count.Should().BeLessThanOrEqualTo(20);
    }

    [Fact]
    public void Quantidade_fixa_e_multiplicador_tem_teto()
    {
        Refused(RuleSite.Quantity, "Fixed", "{\"quantity\":1000000000000}", RuleErrorCodes.InvalidValue, "ruleParams.quantity");
        Refused(RuleSite.Quantity, "PerUnit", "{\"base\":" + Ref(A) + ",\"multiplier\":1000000000000}", RuleErrorCodes.InvalidValue, "ruleParams.multiplier");
        Generate(RuleSite.Quantity, "Fixed", "{\"quantity\":999999999999}").IsSuccess.Should().BeTrue();
        RuleKindDefinitions.All.Single(d => d.Kind == "Fixed").Fields.Single().Max.Should().Be(999_999_999_999m);
    }

    [Fact]
    public void Calculo_do_tipo_item_nao_serve_de_numero_na_formula_livre()
    {
        var scope = new RuleScope(
            [ScopeValue.ForQuestion(A, "largura", new QuestionDef("a", QuestionKind.Decimal)), ScopeValue.ForCalculation(CalcNum, "calc_item", "peça", FormulaType.Item)],
            [],
            Items);
        var result = Generate(RuleSite.Quantity, "Free", "{\"formula\":\"calc_item * 2\"}", scope);
        result.IsSuccess.Should().BeFalse();
        result.Errors.Should().Contain(e => e.Code == EngineErrorCodes.TypeMismatch);
        Generate(RuleSite.Item, "Free", "{\"formula\":\"calc_item\"}", scope).IsSuccess.Should().BeTrue();
    }

    [Fact]
    public void Opcao_maliciosa_da_propria_pergunta_e_recusada()
    {
        var question = new QuestionDef("t", QuestionKind.Option, Options: ["ok", "a\"b"]);
        var scope = new RuleScope([ScopeValue.ForQuestion(A, "tipo", question)], [], Items);
        var result = Generate(RuleSite.Condition, "OnlyWhen", "{\"conditions\":[" + Cond(A, "eq", Txt("a\"b")) + "]}", scope);
        result.IsSuccess.Should().BeFalse();
        result.Tree.Should().BeNull();
        result.Errors.Should().Contain(e => e.Code == EngineErrorCodes.InvalidText && e.Field.StartsWith("ruleParams.conditions[0].right", StringComparison.Ordinal));
    }
}
