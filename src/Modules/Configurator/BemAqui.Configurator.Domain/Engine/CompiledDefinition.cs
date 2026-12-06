using System.Collections.Immutable;

namespace BemAqui.Configurator.Domain.Engine;

/// <summary>Fórmula analisada e conferida: a árvore, o tipo do resultado e os nomes que ela usa (base dos chips "usa:", CA 15).</summary>
public sealed class CompiledFormula
{
    internal CompiledFormula(FormulaLocation location, string source, Node tree, FormulaType type, IReadOnlyList<string> usedNames, string canonical)
    {
        Location = location;
        Source = source;
        Tree = tree;
        Type = type;
        UsedNames = usedNames;
        Canonical = canonical;
    }

    public FormulaLocation Location { get; }

    /// <summary>O texto como a pessoa (ou o gerador) o escreveu.</summary>
    public string Source { get; }

    public Node Tree { get; }

    public FormulaType Type { get; }

    /// <summary>Perguntas, constantes e cálculos que a fórmula usa, na ordem em que aparecem (sem repetir).</summary>
    public IReadOnlyList<string> UsedNames { get; }

    /// <summary>O texto impresso da árvore (forma canônica), usado na explicação.</summary>
    public string Canonical { get; }
}

public sealed class CompiledCalculation
{
    internal CompiledCalculation(CalculationDef definition, CompiledFormula formula)
    {
        Definition = definition;
        Formula = formula;
    }

    public CalculationDef Definition { get; }

    public string Key => Definition.Key;

    public CompiledFormula Formula { get; }
}

public sealed class CompiledRule
{
    internal CompiledRule(MaterialRuleDef definition, CompiledFormula item, CompiledFormula quantity, CompiledFormula? condition, CompiledFormula? scrap)
    {
        Definition = definition;
        Item = item;
        Quantity = quantity;
        Condition = condition;
        Scrap = scrap;
    }

    public MaterialRuleDef Definition { get; }

    public CompiledFormula Item { get; }

    public CompiledFormula Quantity { get; }

    public CompiledFormula? Condition { get; }

    public CompiledFormula? Scrap { get; }
}

public sealed class CompiledCheck
{
    internal CompiledCheck(CheckDef definition, CompiledFormula formula)
    {
        Definition = definition;
        Formula = formula;
    }

    public CheckDef Definition { get; }

    public CompiledFormula Formula { get; }
}

/// <summary>Regra de roteiro conferida (CFG-06): as fórmulas de "Quando entra" e de "Horas", quando existem.</summary>
public sealed class CompiledRouting
{
    internal CompiledRouting(RoutingRuleDef definition, CompiledFormula? condition, CompiledFormula? hours)
    {
        Definition = definition;
        Condition = condition;
        Hours = hours;
    }

    public RoutingRuleDef Definition { get; }

    public CompiledFormula? Condition { get; }

    public CompiledFormula? Hours { get; }
}

/// <summary>Tabela técnica com o índice montado uma vez para a definição (CA 32): dicionário pela chave composta, ou busca binária na faixa.</summary>
public sealed class CompiledTable
{
    internal CompiledTable(TableDef definition, IReadOnlyDictionary<string, int> columns, IReadOnlyList<int> lookupColumns, int uptoColumn,
        IReadOnlyDictionary<string, int>? exactIndex, decimal[]? uptoValues)
    {
        Definition = Snapshot.Of(definition);
        Columns = new Dictionary<string, int>(columns, StringComparer.Ordinal);
        LookupColumns = lookupColumns.ToImmutableArray();
        UptoColumn = uptoColumn;
        UptoValues = uptoValues is null ? null : (decimal[])uptoValues.Clone();
        ExactIndex = exactIndex is null ? null : new Dictionary<string, int>(exactIndex, StringComparer.Ordinal);
    }

    public TableDef Definition { get; }

    internal IReadOnlyDictionary<string, int> Columns { get; }

    internal IReadOnlyList<int> LookupColumns { get; }

    internal int UptoColumn { get; }

    internal IReadOnlyDictionary<string, int>? ExactIndex { get; }

    internal decimal[]? UptoValues { get; }
}

/// <summary>
/// Definição conferida e pronta para calcular: as árvores, a ordem de cálculo (ordenação topológica), os tipos, os índices das tabelas e os
/// itens resolvidos. É o que a aplicação guarda em cache por <c>definition_hash</c> (a árvore nunca é persistida, revisão A-1).
/// </summary>
public sealed class CompiledDefinition
{
    internal CompiledDefinition(
        ConfiguratorDefinition definition,
        IReadOnlyList<CompiledCalculation> calculations,
        CompiledFormula? product,
        IReadOnlyList<CompiledRule> rules,
        IReadOnlyList<CompiledCheck> checks,
        IReadOnlyDictionary<string, CompiledTable> tables,
        IReadOnlyDictionary<string, ItemInfo> items)
    {
        // Cópia própria (B4): quem montou a definição pode mudar as listas depois; o interpretador nunca vê isso.
        Definition = Snapshot.Of(definition);
        Calculations = calculations.ToImmutableArray();
        Product = product;
        Rules = rules.ToImmutableArray();
        Checks = checks.ToImmutableArray();
        Tables = new Dictionary<string, CompiledTable>(tables, StringComparer.Ordinal);
        Items = new Dictionary<string, ItemInfo>(items, StringComparer.Ordinal);
        ItemsById = items.Values.GroupBy(i => i.Id).ToDictionary(g => g.Key, g => g.First());
        Questions = Definition.Questions.ToDictionary(q => q.Key, StringComparer.Ordinal);
        Constants = Definition.Constants.ToDictionary(c => c.Key, StringComparer.Ordinal);
    }

    public ConfiguratorDefinition Definition { get; }

    /// <summary>Cálculos na ordem de cálculo (dependências primeiro).</summary>
    public IReadOnlyList<CompiledCalculation> Calculations { get; }

    public CompiledFormula? Product { get; }

    public IReadOnlyList<CompiledRule> Rules { get; }

    public IReadOnlyList<CompiledCheck> Checks { get; }

    /// <summary>Regras de roteiro (CFG-06), na ordem do documento.</summary>
    public IReadOnlyList<CompiledRouting> Routing { get; internal set; } = [];

    public IReadOnlyDictionary<string, CompiledTable> Tables { get; }

    /// <summary>Itens referenciados (<c>ITEM("…")</c> e células de coluna de item), pelo código.</summary>
    public IReadOnlyDictionary<string, ItemInfo> Items { get; }

    public IReadOnlyDictionary<Guid, ItemInfo> ItemsById { get; }

    internal IReadOnlyDictionary<string, QuestionDef> Questions { get; }

    internal IReadOnlyDictionary<string, ConstantDef> Constants { get; }

    /// <summary>Códigos de item que o motor pode devolver; a aplicação os usa para buscar as conversões de unidade antes de calcular.</summary>
    public IReadOnlyCollection<string> ReferencedItemCodes => Items.Keys.ToList();
}

/// <summary>Cópia imutável das listas da definição, para a definição compilada não depender de coleções que o chamador ainda controla.</summary>
internal static class Snapshot
{
    public static TableDef Of(TableDef table) => table with
    {
        Columns = table.Columns.ToImmutableArray(),
        Rows = table.Rows.Select(r => (IReadOnlyList<TableCell>)r.ToImmutableArray()).ToImmutableArray(),
    };

    public static ConfiguratorDefinition Of(ConfiguratorDefinition definition) => definition with
    {
        Questions = definition.Questions.Select(q => q with { Options = q.Options?.ToImmutableArray() }).ToImmutableArray(),
        Constants = definition.Constants.ToImmutableArray(),
        Tables = definition.Tables.Select(Of).ToImmutableArray(),
        Calculations = definition.Calculations.ToImmutableArray(),
        Rules = definition.Rules.ToImmutableArray(),
        Checks = definition.Checks.ToImmutableArray(),
        Routing = definition.Routing.ToImmutableArray(),
    };
}

/// <summary>Resultado da conferência (CA 14 e 15): a lista de erros e de avisos e, sem erro, a definição pronta para calcular.</summary>
public sealed class DefinitionCheck
{
    internal DefinitionCheck(IReadOnlyList<DefinitionIssue> errors, IReadOnlyList<DefinitionIssue> warnings, CompiledDefinition? compiled, IReadOnlyDictionary<string, FormulaType>? calculationTypes = null)
    {
        Errors = errors;
        Warnings = warnings;
        Compiled = compiled;
        CalculationTypes = calculationTypes ?? new Dictionary<string, FormulaType>();
    }

    /// <summary>Tipo de cada cálculo, também quando a definição tem erro (cálculo com erro fica <see cref="FormulaType.Any"/>). Base do "Resulta em…" do editor (CFG-02d).</summary>
    public IReadOnlyDictionary<string, FormulaType> CalculationTypes { get; }

    public IReadOnlyList<DefinitionIssue> Errors { get; }

    public IReadOnlyList<DefinitionIssue> Warnings { get; }

    /// <summary>Preenchido só quando não há erro.</summary>
    public CompiledDefinition? Compiled { get; }

    public bool IsValid => Errors.Count == 0;
}
