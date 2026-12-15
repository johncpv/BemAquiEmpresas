using BemAqui.Configurator.Domain.Engine;

namespace BemAqui.Configurator.Domain.RuleKinds;

public enum ScopeValueKind
{
    Question,
    Constant,
    Calculation,
}

/// <summary>
/// Pergunta, constante técnica ou cálculo da definição, pelo <c>id</c> estável (revisão A-2). A regra pronta guarda o id; a árvore usa a
/// <see cref="Key"/> de agora, e a frase usa o <see cref="Label"/>.
/// </summary>
public sealed record ScopeValue
{
    private ScopeValue(Guid id, string key, string label, ScopeValueKind kind, FormulaType type, QuestionDef? question, decimal? constant)
    {
        Id = id;
        Key = key;
        Label = string.IsNullOrWhiteSpace(label) ? key : label;
        Kind = kind;
        Type = type;
        Question = question;
        ConstantValue = constant;
    }

    public Guid Id { get; }

    public string Key { get; }

    public string Label { get; }

    public ScopeValueKind Kind { get; }

    public FormulaType Type { get; }

    public QuestionDef? Question { get; }

    public decimal? ConstantValue { get; }

    public static ScopeValue ForQuestion(Guid id, string label, QuestionDef question) =>
        new(id, (question ?? throw new ArgumentNullException(nameof(question))).Key, label, ScopeValueKind.Question, question.Type, question, null);

    public static ScopeValue ForConstant(Guid id, string label, ConstantDef constant) =>
        new(id, (constant ?? throw new ArgumentNullException(nameof(constant))).Key, label, ScopeValueKind.Constant, FormulaType.Number, null, constant.Value);

    /// <summary>Cálculo nomeado; o tipo é o que a checagem da definição inferiu.</summary>
    public static ScopeValue ForCalculation(Guid id, string key, string label, FormulaType type) =>
        new(id, key, label, ScopeValueKind.Calculation, type, null, null);
}

/// <summary>Tabela técnica da definição, pelo id estável.</summary>
public sealed record ScopeTable(Guid Id, string Label, TableDef Table);

/// <summary>Item do Estoque como a regra pronta o vê: o código vai para a árvore, o nome para a frase.</summary>
/// <summary>Tipo do item que importa às regras: Produto acabado (regra do Produto) e Serviço (a BOM recusa).</summary>
public enum RuleItemKind
{
    Other,
    Finished,
    Service,
}

public sealed record RuleItem(ItemInfo Info, string Name, RuleItemKind Kind = RuleItemKind.Other);

/// <summary>Porta de itens da regra pronta: por id (o que o formulário guarda) e por código (fórmula livre e tabelas).</summary>
public interface IRuleItemCatalog
{
    RuleItem? Find(Guid itemId);

    RuleItem? FindByCode(string code);
}

/// <summary>O que um gerador enxerga da definição: perguntas, constantes e cálculos por id, tabelas por id e itens.</summary>
public sealed class RuleScope
{
    private readonly Dictionary<Guid, ScopeValue> _values = [];
    private readonly Dictionary<string, ScopeValue> _valuesByKey = new(StringComparer.Ordinal);
    private readonly Dictionary<Guid, ScopeTable> _tables = [];
    private readonly Dictionary<string, ScopeTable> _tablesByKey = new(StringComparer.Ordinal);

    public RuleScope(IEnumerable<ScopeValue> values, IEnumerable<ScopeTable> tables, IRuleItemCatalog items)
    {
        ArgumentNullException.ThrowIfNull(values);
        ArgumentNullException.ThrowIfNull(tables);
        Items = items ?? throw new ArgumentNullException(nameof(items));
        foreach (var value in values)
        {
            if (!_values.TryAdd(value.Id, value) || !_valuesByKey.TryAdd(value.Key, value))
            {
                HasDuplicates = true;
            }
        }

        foreach (var table in tables)
        {
            if (!_tables.TryAdd(table.Id, table) || !_tablesByKey.TryAdd(table.Table.Key, table))
            {
                HasDuplicates = true;
            }
        }
    }

    public IRuleItemCatalog Items { get; }

    /// <summary>Id ou chave repetidos (definição inconsistente): não lança, e a geração recusa com defeito de escopo.</summary>
    public bool HasDuplicates { get; }

    public ScopeValue? Value(Guid id) => _values.GetValueOrDefault(id);

    public ScopeValue? ValueByKey(string key) => _valuesByKey.GetValueOrDefault(key);

    public ScopeTable? Table(Guid id) => _tables.GetValueOrDefault(id);

    public ScopeTable? TableByKey(string key) => _tablesByKey.GetValueOrDefault(key);
}
