using System.Text.Json;
using BemAqui.Configurator.Domain.Engine;

namespace BemAqui.Configurator.Domain.RuleKinds;

/// <summary>Lugar onde uma regra pronta é usada (CFG-01c CA 29).</summary>
public enum RuleSite
{
    /// <summary>Cálculo nomeado: o resultado pode ser número, texto ou sim/não.</summary>
    Calculation,

    /// <summary>Quantidade de uma regra de material: o resultado precisa ser número.</summary>
    Quantity,

    /// <summary>Bloco "Qual item" da regra de material.</summary>
    Item,

    /// <summary>Regra do produto: o resultado é um item.</summary>
    Product,

    /// <summary>Bloco "Quando entra" da regra de material.</summary>
    Condition,

    /// <summary>Verificação do configurador.</summary>
    Check,
}

public static class RuleSites
{
    public static string Code(RuleSite site) => site switch
    {
        RuleSite.Calculation => "calculation",
        RuleSite.Quantity => "quantity",
        RuleSite.Item => "item",
        RuleSite.Product => "product",
        RuleSite.Condition => "condition",
        _ => "check",
    };

    /// <summary>Tipo que o lugar exige do resultado (<c>null</c> = o da própria fórmula).</summary>
    public static FormulaType? Expected(RuleSite site) => site switch
    {
        RuleSite.Quantity => FormulaType.Number,
        RuleSite.Item or RuleSite.Product => FormulaType.Item,
        RuleSite.Condition or RuleSite.Check => FormulaType.Logical,
        _ => null,
    };
}

/// <summary>Códigos estáveis dos erros de campo das regras prontas; o erro do motor reaproveita o código de <see cref="EngineErrorCodes"/>.</summary>
public static class RuleErrorCodes
{
    public const string InvalidParams = "invalid_params";
    public const string UnknownField = "unknown_field";
    public const string RequiredField = "required_field";
    public const string InvalidValue = "invalid_value";
    public const string UnknownReference = "unknown_reference";
    public const string QuestionRequired = "question_required";
    public const string UnknownRuleKind = "unknown_rule_kind";
    public const string UnknownRuleKindVersion = "unknown_rule_kind_version";
    public const string RuleKindNotAllowed = "rule_kind_not_allowed";
    public const string GeneratorDefect = "generator_defect";
}

/// <summary>Erro no campo de uma regra pronta: <see cref="Field"/> é o caminho (<c>ruleParams.terms[1]</c>), a mensagem é sempre em português.</summary>
public sealed record RuleFieldError(string Code, string Message, string Field);

/// <summary>Resultado de um gerador: a árvore, o texto impresso, a frase-resumo e o tipo do resultado, ou os erros por campo.</summary>
public sealed class RuleGeneration
{
    private RuleGeneration(string kind, int version, Node? tree, string? formula, string? phrase, FormulaType type, IReadOnlyList<RuleFieldError> errors)
    {
        Kind = kind;
        Version = version;
        Tree = tree;
        Formula = formula;
        Phrase = phrase;
        ResultType = type;
        Errors = errors;
    }

    public string Kind { get; }

    public int Version { get; }

    /// <summary>A árvore montada (<c>null</c> no "Sempre" e em caso de erro).</summary>
    public Node? Tree { get; }

    /// <summary>A fórmula da impressão canônica da árvore (<c>null</c> no "Sempre" e em caso de erro).</summary>
    public string? Formula { get; }

    public string? Phrase { get; }

    public FormulaType ResultType { get; }

    public IReadOnlyList<RuleFieldError> Errors { get; }

    public bool IsSuccess => Errors.Count == 0;

    internal static RuleGeneration Ok(string kind, int version, Node? tree, string? formula, string phrase, FormulaType type) =>
        new(kind, version, tree, formula, phrase, type, []);

    internal static RuleGeneration Fail(string kind, int version, IReadOnlyList<RuleFieldError> errors) =>
        new(kind, version, null, null, null, FormulaType.Any, errors);
}

/// <summary>Descrição de um campo do formulário de uma regra pronta (CA 30): é a fonte da validação e do que o front desenha.</summary>
public sealed record FieldSpec(
    string Name,
    string Label,
    string Type,
    bool Required = true,
    string? Default = null,
    decimal? Min = null,
    decimal? Max = null,
    bool MinExclusive = false,
    int? Decimals = null,
    int? MinItems = null,
    int? MaxItems = null,
    IReadOnlyList<ChoiceSpec>? Choices = null,
    IReadOnlyList<FieldSpec>? Fields = null,
    string? Hint = null);

public sealed record ChoiceSpec(string Value, string Label);

public sealed record RuleKindDescription(
    string Kind,
    int Version,
    string Name,
    string Explanation,
    string Example,
    bool IsReadyRule,
    IReadOnlyList<FieldSpec> Fields);

public sealed record RuleSiteDescription(string Site, IReadOnlyList<RuleKindDescription> Kinds);

public sealed record RuleKindsDescription(IReadOnlyList<RuleSiteDescription> Sites);

/// <summary>Contexto da geração: o que cada gerador recebe, sem relógio, cultura nem estado.</summary>
internal delegate RuleBuilt? RuleBuild(RuleContext context, FieldReader fields);

/// <summary>Um tipo de regra pronta numa versão (CA 6): o gerador antigo continua registrado quando a versão sobe.</summary>
public sealed record RuleKindDefinition
{
    public required string Kind { get; init; }

    public required int Version { get; init; }

    public required string Name { get; init; }

    public required string Explanation { get; init; }

    public required string Example { get; init; }

    public required IReadOnlyList<RuleSite> Sites { get; init; }

    public required IReadOnlyList<FieldSpec> Fields { get; init; }

    /// <summary>Falso para "Item fixo" e "Sempre", que não contam como tipo de regra pronta.</summary>
    public bool IsReadyRule { get; init; } = true;

    internal RuleBuild? Build { get; init; }
}

internal sealed record RuleBuilt(Node? Tree, string Phrase, FormulaType Type);

/// <summary>Atalho para o JSON dos campos de uma regra gravada.</summary>
public static class RuleParamsJson
{
    public static JsonElement Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }
}
