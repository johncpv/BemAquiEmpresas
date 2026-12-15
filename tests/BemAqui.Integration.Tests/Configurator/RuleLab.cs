using System.Globalization;
using System.Text.Json;
using BemAqui.Configurator.Domain.Engine;
using BemAqui.Configurator.Domain.RuleKinds;

namespace BemAqui.Integration.Tests.Configurator;

/// <summary>Itens fictícios do Estoque para os geradores: id estável pelo código, nome "Item &lt;código&gt;".</summary>
internal sealed class RuleItems(params string[] codes) : IRuleItemCatalog
{
    public RuleItem? Find(Guid itemId) =>
        codes.Where(c => FakeItems.IdOf(c) == itemId).Select(Make).FirstOrDefault();

    public RuleItem? FindByCode(string code) => codes.Contains(code) ? Make(code) : null;

    private static RuleItem Make(string code) =>
        new(new ItemInfo(FakeItems.IdOf(code), code, true, FakeItems.StockUnit), "Item " + code);
}

/// <summary>Definição de laboratório das regras prontas: perguntas, constante, cálculos e tabelas com id estável e rótulo.</summary>
internal static class RuleLab
{
    public static Guid IdOf(int n) => Guid.Parse($"00000000-0000-7000-8000-0000000004{n:00}");

    public static readonly Guid A = IdOf(1);
    public static readonly Guid B = IdOf(2);
    public static readonly Guid Folhas = IdOf(3);
    public static readonly Guid T = IdOf(4);
    public static readonly Guid F = IdOf(5);
    public static readonly Guid O = IdOf(6);
    public static readonly Guid Ot = IdOf(7);
    public static readonly Guid C2 = IdOf(8);
    public static readonly Guid CalcNum = IdOf(9);
    public static readonly Guid CalcText = IdOf(10);
    public static readonly Guid CalcLogic = IdOf(11);
    public static readonly Guid TableRange = IdOf(20);
    public static readonly Guid TableExact = IdOf(21);

    private static readonly string[] Labels = ["largura", "altura", "folhas", "acabamento", "motorizado", "folga informada", "opcional"];

    public static RuleItems Items { get; } = new("ITEM-A", "ITEM-B", "ITEM-C");

    public static RuleScope Scope(string aKey = "a", IRuleItemCatalog? items = null)
    {
        var questions = Lab.Questions.Select((q, i) => ScopeValue.ForQuestion(IdOf(i + 1), Labels[i], i == 0 ? q with { Key = aKey } : q));
        return new RuleScope(
            [
                .. questions,
                ScopeValue.ForConstant(C2, "dobro", new ConstantDef("c2", 2m)),
                ScopeValue.ForCalculation(CalcNum, "calc_num", "área", FormulaType.Number),
                ScopeValue.ForCalculation(CalcText, "calc_text", "tipo", FormulaType.Text),
                ScopeValue.ForCalculation(CalcLogic, "calc_logic", "pesado", FormulaType.Logical),
            ],
            [new ScopeTable(TableRange, "Faixas", Lab.Tables[0]), new ScopeTable(TableExact, "Combinações", Lab.Tables[1])],
            items ?? Items);
    }

    public static string Num(decimal value) => "{\"number\":" + value.ToString(CultureInfo.InvariantCulture) + "}";

    public static string Ref(Guid id) => "{\"ref\":\"" + id + "\"}";

    public static string Txt(string text) => "{\"text\":" + JsonSerializer.Serialize(text) + "}";

    public static string Flag(bool value) => "{\"bool\":" + (value ? "true" : "false") + "}";

    public static string ItemRef(string code) => "{\"item\":\"" + FakeItems.IdOf(code) + "\"}";

    public static string Id(Guid id) => "\"" + id + "\"";

    /// <summary>Uma condição: esquerda (referência), comparação e direita (valor já em JSON).</summary>
    public static string Cond(Guid left, string op, string right) => "{\"left\":" + Ref(left) + ",\"op\":\"" + op + "\",\"right\":" + right + "}";

    public static RuleGeneration Generate(RuleSite site, string kind, string json, RuleScope? scope = null, int? version = null) =>
        RuleGeneratorRegistry.Default.Generate(site, kind, version, RuleParamsJson.Parse(json), scope ?? Scope());
}
