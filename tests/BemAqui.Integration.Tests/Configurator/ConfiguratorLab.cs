using FluentAssertions;
using System.Security.Cryptography;
using System.Text;
using BemAqui.Configurator.Domain.Engine;

namespace BemAqui.Integration.Tests.Configurator;

/// <summary>Itens fictícios do Estoque para a suíte do motor (nenhum dado de cliente).</summary>
internal sealed class FakeItems : IItemLookup
{
    private readonly Dictionary<string, ItemInfo> _items = new(StringComparer.Ordinal);

    public static readonly Guid StockUnit = Guid.Parse("00000000-0000-7000-8000-000000000001");

    public static readonly Guid OtherUnit = Guid.Parse("00000000-0000-7000-8000-000000000002");

    public FakeItems(params string[] codes)
    {
        foreach (var code in codes)
        {
            Add(code);
        }
    }

    public int Calls { get; private set; }

    public FakeItems Add(string code, bool active = true)
    {
        _items[code] = new ItemInfo(IdOf(code), code, active, StockUnit);
        return this;
    }

    public static Guid IdOf(string code) => new(SHA256.HashData(Encoding.UTF8.GetBytes(code)).AsSpan(0, 16));

    public ItemInfo? Find(string code)
    {
        Calls++;
        return _items.GetValueOrDefault(code);
    }
}

internal sealed class FakeConverter(decimal factor) : IUnitConverter
{
    public decimal? Convert(Guid itemId, decimal quantity, Guid fromUnitId, Guid toUnitId) =>
        fromUnitId == toUnitId ? quantity : factor == 0m ? null : quantity * factor;
}

/// <summary>Definição de laboratório para provar uma função ou um operador de cada vez.</summary>
internal static class Lab
{
    public static readonly FakeItems Items = new FakeItems("ITEM-A", "ITEM-B", "ITEM-C", "PROD-1", "PROD-2").Add("ITEM-INATIVO", active: false);

    public static IReadOnlyList<QuestionDef> Questions { get; } =
    [
        new("a", QuestionKind.Decimal),
        new("b", QuestionKind.Decimal),
        new("n", QuestionKind.Integer, Min: 0, Max: 100),
        new("t", QuestionKind.Option, Options: ["x", "Y", "Ação"]),
        new("f", QuestionKind.Boolean),
        new("o", QuestionKind.Decimal, IsRequired: false),
        new("ot", QuestionKind.Option, IsRequired: false, Options: ["x", "Y"]),
    ];

    public static IReadOnlyList<TableDef> Tables { get; } =
    [
        new("faixas", TableKind.Range,
            [new("ate", ColumnRole.Upto, FormulaType.Number), new("valor", ColumnRole.Value, FormulaType.Number), new("cod", ColumnRole.Value, FormulaType.Item)],
            [
                [TableCell.Of(10m), TableCell.Of(1m), TableCell.Of("ITEM-A")],
                [TableCell.Of(20m), TableCell.Of(2m), TableCell.Of("ITEM-B")],
                [TableCell.Of(50m), TableCell.Empty, TableCell.Of("ITEM-C")],
            ]),
        new("combo", TableKind.Exact,
            [new("tipo", ColumnRole.Lookup, FormulaType.Text), new("medida", ColumnRole.Lookup, FormulaType.Number), new("res", ColumnRole.Value, FormulaType.Number)],
            [
                [TableCell.Of("x"), TableCell.Of(1m), TableCell.Of(100m)],
                [TableCell.Of("x"), TableCell.Of(2m), TableCell.Of(200m)],
                [TableCell.Of("Y"), TableCell.Of(1m), TableCell.Of(300m)],
            ]),
    ];

    public static ConfiguratorDefinition Base(params CalculationDef[] calculations) => new()
    {
        Questions = Questions,
        Constants = [new("c2", 2m), new("c_vazia", null)],
        Tables = Tables,
        Calculations = calculations,
    };

    public static Dictionary<string, InputValue> Inputs(Action<Dictionary<string, InputValue>>? tweak = null)
    {
        var inputs = new Dictionary<string, InputValue>
        {
            ["a"] = InputValue.Of(5m),
            ["b"] = InputValue.Of(2m),
            ["n"] = InputValue.Of(3m),
            ["t"] = InputValue.Of("x"),
            ["f"] = InputValue.Of(true),
        };
        tweak?.Invoke(inputs);
        return inputs;
    }

    public static CompiledDefinition Compile(ConfiguratorDefinition definition, IItemLookup? items = null, CheckOptions? options = null)
    {
        var check = ConfiguratorEngine.Check(definition, items ?? Items, options);
        if (!check.IsValid)
        {
            throw new InvalidOperationException(string.Join(" | ", check.Errors.Select(e => $"{e.Code}: {e.Message} @{e.Location}")));
        }

        return check.Compiled!;
    }

    /// <summary>Calcula uma fórmula avulsa (cálculo <c>r</c>) com as respostas padrão do laboratório.</summary>
    public static Value Eval(string formula, Action<Dictionary<string, InputValue>>? tweak = null, CalculationOptions? options = null)
    {
        var compiled = Compile(Base(new CalculationDef("r", formula)));
        var output = ConfiguratorEngine.Calculate(compiled, Inputs(tweak), options: options);
        output.Result.Status.Should().Be(CalculationStatus.Completed, string.Join(";", output.Result.InputIssues.Select(i => i.Message)));
        return output.Result.Values.Single(v => v.Key == "r").Value;
    }

    public static DefinitionCheck CheckOnly(string formula, CheckOptions? options = null) =>
        ConfiguratorEngine.Check(Base(new CalculationDef("r", formula)), Items, options);

    public static string Text(string formula, Action<Dictionary<string, InputValue>>? tweak = null) => Eval(formula, tweak).Describe();
}
