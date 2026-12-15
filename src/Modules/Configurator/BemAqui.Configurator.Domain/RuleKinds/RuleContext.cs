using System.Text.Json;
using BemAqui.Configurator.Domain.Engine;

namespace BemAqui.Configurator.Domain.RuleKinds;

/// <summary>Estado de uma geração: o lugar, a definição visível e os erros por campo. Nada vive depois da chamada (função pura).</summary>
internal sealed class RuleContext(RuleSite site, RuleScope scope)
{
    private readonly List<RuleFieldError> _errors = [];

    public RuleSite Site { get; } = site;

    public RuleScope Scope { get; } = scope;

    public IReadOnlyList<RuleFieldError> Errors => _errors;

    public bool Failed => _errors.Count > 0;

    /// <summary>Teto de erros por geração: uma entrada hostil não vira milhões de erros.</summary>
    public const int MaxErrors = 20;

    public void Error(string code, string message, string field)
    {
        if (_errors.Count < MaxErrors)
        {
            _errors.Add(new RuleFieldError(code, message, field));
        }
    }
}

[Flags]
internal enum Allow
{
    None = 0,
    Number = 1,
    Text = 2,
    Bool = 4,
    Ref = 8,
    Item = 16,
}

/// <summary>Regra do número digitado (a referência a pergunta, constante ou cálculo não é conferida aqui: só se sabe ao calcular).</summary>
internal enum NumRule
{
    Any,
    NonNegative,
    Positive,

    /// <summary>Divisor que também precisa ser maior que zero (tamanho da peça).</summary>
    PositiveDivisor,

    /// <summary>Divisor de conta simples: só o zero é recusado.</summary>
    NonZeroDivisor,
}

/// <summary>Um valor já resolvido de um campo: o nó da árvore, a frase e o que se sabe dele.</summary>
internal sealed record Op(
    Node Node,
    string Phrase,
    FormulaType Type,
    decimal? Number = null,
    string? Text = null,
    bool? Flag = null,
    ScopeValue? Source = null,
    RuleItem? Item = null,
    bool IsDefault = false)
{
    public bool IsLiteral => Source is null && Item is null;
}

internal static class Phrases
{
    /// <summary>Vírgula decimal e sem zeros à direita (CA 4).</summary>
    public static string Number(decimal value) => Numbers.Format(value).Replace('.', ',');

    public static string TypeName(FormulaType type) => type switch
    {
        FormulaType.Number => "número",
        FormulaType.Text => "texto",
        FormulaType.Logical => "sim ou não",
        FormulaType.Item => "item",
        _ => "valor",
    };

    /// <summary>"a, b e c".</summary>
    public static string Join(IReadOnlyList<string> parts) => parts.Count switch
    {
        0 => string.Empty,
        1 => parts[0],
        _ => string.Join(", ", parts.Take(parts.Count - 1)) + " e " + parts[^1],
    };
}

internal static class Values
{
    private const decimal MaxLiteral = 999_999_999_999m;

    private const string ChooseMessage = "Digite um número ou escolha uma pergunta, uma constante técnica ou um cálculo.";

    /// <summary>
    /// Lê um valor do formulário: um objeto com uma só propriedade (<c>number</c>, <c>text</c>, <c>bool</c>, <c>ref</c> pelo id estável ou
    /// <c>item</c> pelo id). Nunca concatena: devolve o nó da árvore.
    /// </summary>
    public static Op? Parse(RuleContext c, JsonElement element, string path, Allow allow, NumRule rule = NumRule.Any, FormulaType? refType = null)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            c.Error(RuleErrorCodes.InvalidValue, ChooseMessage, path);
            return null;
        }

        var properties = element.EnumerateObject().Take(3).ToList();
        if (properties.Count != 1)
        {
            c.Error(RuleErrorCodes.InvalidValue, ChooseMessage, path);
            return null;
        }

        var property = properties[0];
        var name = property.Name;
        var value = property.Value;
        var field = path + "." + Names.Safe(name);
        switch (name)
        {
            case "number" when allow.HasFlag(Allow.Number):
                return ParseNumber(c, value, field, rule);
            case "text" when allow.HasFlag(Allow.Text):
                return ParseText(c, value, field);
            case "bool" when allow.HasFlag(Allow.Bool):
                return value.ValueKind is JsonValueKind.True or JsonValueKind.False
                    ? new Op(Formula.Bool(value.GetBoolean()), value.GetBoolean() ? "sim" : "não", FormulaType.Logical, Flag: value.GetBoolean())
                    : Fail(c, "Informe sim ou não.", field);
            case "ref" when allow.HasFlag(Allow.Ref):
                return ParseRef(c, value, field, refType);
            case "item" when allow.HasFlag(Allow.Item):
                return ParseItem(c, value, field);
            case "number" or "text" or "bool" or "ref" or "item":
                c.Error(RuleErrorCodes.InvalidValue, "Este campo não aceita esse tipo de valor.", field);
                return null;
            default:
                c.Error(RuleErrorCodes.UnknownField, $"Campo desconhecido: '{Names.Safe(name)}'.", field);
                return null;
        }
    }

    private static Op? Fail(RuleContext c, string message, string field)
    {
        c.Error(RuleErrorCodes.InvalidValue, message, field);
        return null;
    }

    private static Op? ParseNumber(RuleContext c, JsonElement value, string field, NumRule rule)
    {
        if (value.ValueKind != JsonValueKind.Number || !value.TryGetDecimal(out var number))
        {
            return Fail(c, "O número é inválido.", field);
        }

        if (Math.Abs(number) > MaxLiteral)
        {
            c.Error(EngineErrorCodes.LimitExceeded, "O número é grande demais.", field);
            return null;
        }

        switch (rule)
        {
            case NumRule.NonNegative when number < 0:
                return Fail(c, "Informe zero ou um número maior.", field);
            case NumRule.Positive when number <= 0:
                return Fail(c, "Informe um número maior que zero.", field);
            case NumRule.PositiveDivisor or NumRule.NonZeroDivisor when number == 0:
                c.Error(EngineErrorCodes.DivisionByZero, "Não dá para dividir por zero.", field);
                return null;
            case NumRule.PositiveDivisor when number < 0:
                return Fail(c, "Informe um número maior que zero.", field);
            default:
                return new Op(Formula.Number(number), Phrases.Number(number), FormulaType.Number, Number: Numbers.Normalize(number));
        }
    }

    private static Op? ParseText(RuleContext c, JsonElement value, string field)
    {
        if (value.ValueKind != JsonValueKind.String || value.GetString() is not { Length: > 0 } text)
        {
            return Fail(c, "Informe o texto.", field);
        }

        return CheckedText(c, text, field) ? new Op(Formula.Text(text), text, FormulaType.Text, Text: text) : null;
    }

    /// <summary>Texto digitado: até 200 caracteres e sem aspas, quebra de linha ou caractere de controle (M-1).</summary>
    public static bool CheckedText(RuleContext c, string text, string field)
    {
        if (text.Length > EngineLimits.MaxTextValueLength)
        {
            c.Error(EngineErrorCodes.LimitExceeded, $"O texto passa de {EngineLimits.MaxTextValueLength} caracteres.", field);
            return false;
        }

        if (TextRules.Problem(text) is { } problem)
        {
            c.Error(EngineErrorCodes.InvalidText, problem, field);
            return false;
        }

        return true;
    }

    private static Op? ParseRef(RuleContext c, JsonElement value, string field, FormulaType? refType)
    {
        if (value.ValueKind != JsonValueKind.String || !Guid.TryParse(value.GetString(), out var id))
        {
            return Fail(c, "A referência precisa ser o id de uma pergunta, constante técnica ou cálculo.", field);
        }

        if (c.Scope.Value(id) is not { } source)
        {
            c.Error(RuleErrorCodes.UnknownReference, "A pergunta, constante técnica ou cálculo não existe nesta definição.", field);
            return null;
        }

        if (source.Type is not (FormulaType.Number or FormulaType.Text or FormulaType.Logical))
        {
            c.Error(EngineErrorCodes.TypeMismatch, $"'{source.Label}' não tem um valor que dê para usar aqui.", field);
            return null;
        }

        if (refType is { } wanted && source.Type != wanted)
        {
            c.Error(EngineErrorCodes.TypeMismatch, $"'{source.Label}' é {Phrases.TypeName(source.Type)}, mas aqui precisa ser {Phrases.TypeName(wanted)}.", field);
            return null;
        }

        return new Op(Formula.Name(source.Key), source.Label, source.Type, Source: source);
    }

    private static Op? ParseItem(RuleContext c, JsonElement value, string field)
    {
        if (value.ValueKind != JsonValueKind.String || !Guid.TryParse(value.GetString(), out var id))
        {
            return Fail(c, "O item precisa ser o id de um item do Estoque.", field);
        }

        if (c.Scope.Items.Find(id) is not { } item)
        {
            c.Error(RuleErrorCodes.UnknownReference, "O item não existe no Estoque.", field);
            return null;
        }

        if (!CheckedText(c, item.Info.Code, field))
        {
            return null;
        }

        return new Op(Formula.Item(item.Info.Code), item.Name, FormulaType.Item, Item: item);
    }
}

/// <summary>Leitor dos campos de uma regra pronta: confere a forma inteira pela descrição do tipo antes de qualquer gerador rodar.</summary>
internal sealed class FieldReader
{
    private readonly JsonElement _object;
    private readonly string _path;
    private readonly IReadOnlyList<FieldSpec> _specs;
    private readonly RuleContext _context;
    private readonly Dictionary<string, List<FieldReader>> _lists = new(StringComparer.Ordinal);

    private FieldReader(RuleContext context, JsonElement element, string path, IReadOnlyList<FieldSpec> specs)
    {
        _context = context;
        _object = element;
        _path = path;
        _specs = specs;
    }

    public string Path => _path;

    public string PathOf(string name) => _path + "." + name;

    /// <summary>Abre e confere: objeto, campo conhecido e sem repetição, obrigatórios, limites e formato de cada campo.</summary>
    public static FieldReader? Open(RuleContext context, JsonElement element, string path, IReadOnlyList<FieldSpec> specs)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            context.Error(RuleErrorCodes.InvalidParams, "Os campos da regra precisam ser um objeto.", path);
            return null;
        }

        var reader = new FieldReader(context, element, path, specs);
        return reader.Validate() ? reader : null;
    }

    private bool Validate()
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var ok = true;
        var count = 0;
        foreach (var property in _object.EnumerateObject())
        {
            if (_specs.All(s => s.Name != property.Name))
            {
                _context.Error(RuleErrorCodes.UnknownField, $"Campo desconhecido: '{Names.Safe(property.Name)}'.", PathOf(Names.Safe(property.Name)));
                return false;
            }

            if (!seen.Add(property.Name))
            {
                _context.Error(RuleErrorCodes.InvalidParams, $"O campo '{property.Name}' aparece mais de uma vez.", PathOf(property.Name));
                return false;
            }

            if (++count > _specs.Count)
            {
                _context.Error(RuleErrorCodes.InvalidParams, "Há mais campos do que a regra descreve.", _path);
                return false;
            }
        }

        if (!ok)
        {
            return false;
        }

        foreach (var spec in _specs)
        {
            var field = PathOf(spec.Name);
            if (Raw(spec.Name) is not { } value)
            {
                if (spec.Required)
                {
                    _context.Error(RuleErrorCodes.RequiredField, $"Preencha o campo '{spec.Label}'.", field);
                    ok = false;
                }

                continue;
            }

            ok &= ValidateField(spec, value, field);
        }

        return ok;
    }

    private bool ValidateField(FieldSpec spec, JsonElement value, string field)
    {
        switch (spec.Type)
        {
            case "number":
                return ValidateNumber(spec, value, field);
            case "choice":
                if (value.ValueKind != JsonValueKind.String || spec.Choices?.All(ch => ch.Value != value.GetString()) != false)
                {
                    _context.Error(RuleErrorCodes.InvalidValue, $"Escolha uma das opções de '{spec.Label}'.", field);
                    return false;
                }

                return true;
            case "choice_list":
                return ValidateList(spec, value, field, (element, path) =>
                {
                    if (element.ValueKind != JsonValueKind.String || spec.Choices?.All(ch => ch.Value != element.GetString()) != false)
                    {
                        _context.Error(RuleErrorCodes.InvalidValue, $"Escolha uma das opções de '{spec.Label}'.", path);
                        return false;
                    }

                    return true;
                });
            case "operand_list":
                return ValidateList(spec, value, field, (element, path) =>
                {
                    if (element.ValueKind != JsonValueKind.Object)
                    {
                        _context.Error(RuleErrorCodes.InvalidValue, "Digite um número ou escolha uma pergunta, uma constante técnica ou um cálculo.", path);
                        return false;
                    }

                    return true;
                });
            case "list":
                return ValidateObjectList(spec, value, field);
            case "id":
                if (value.ValueKind != JsonValueKind.String || !Guid.TryParse(value.GetString(), out _))
                {
                    _context.Error(RuleErrorCodes.InvalidValue, $"'{spec.Label}' precisa ser um id válido.", field);
                    return false;
                }

                return true;
            case "column":
                if (value.ValueKind != JsonValueKind.String || !Names.IsValidKey(value.GetString()))
                {
                    _context.Error(RuleErrorCodes.InvalidValue, $"'{spec.Label}' precisa ser a chave de uma coluna.", field);
                    return false;
                }

                return true;
            case "formula":
                if (value.ValueKind != JsonValueKind.String || value.GetString() is not { Length: > 0 } formula)
                {
                    _context.Error(RuleErrorCodes.InvalidValue, "Digite a fórmula.", field);
                    return false;
                }

                if (formula.Length > EngineLimits.MaxFormulaLength)
                {
                    _context.Error(EngineErrorCodes.LimitExceeded, $"A fórmula passa de {EngineLimits.MaxFormulaLength} caracteres.", field);
                    return false;
                }

                return true;
            default:
                // operand, value, reference e condition: o formato depende do contexto e é conferido por quem lê o campo.
                if (value.ValueKind != JsonValueKind.Object)
                {
                    _context.Error(RuleErrorCodes.InvalidValue, "Digite um número ou escolha uma pergunta, uma constante técnica ou um cálculo.", field);
                    return false;
                }

                return true;
        }
    }

    private bool ValidateNumber(FieldSpec spec, JsonElement value, string field)
    {
        if (value.ValueKind != JsonValueKind.Number || !value.TryGetDecimal(out var number))
        {
            _context.Error(RuleErrorCodes.InvalidValue, $"'{spec.Label}' precisa ser um número.", field);
            return false;
        }

        if ((spec.Min is { } min && (spec.MinExclusive ? number <= min : number < min)) || (spec.Max is { } max && number > max))
        {
            _context.Error(RuleErrorCodes.InvalidValue, spec.MinExclusive && spec.Min is { } lower && number <= lower
                ? $"'{spec.Label}' precisa ser maior que {Phrases.Number(lower)}."
                : $"'{spec.Label}' está fora do limite permitido.", field);
            return false;
        }

        if (spec.Decimals is { } decimals && Math.Round(number, decimals) != number)
        {
            _context.Error(RuleErrorCodes.InvalidValue, $"'{spec.Label}' aceita até {decimals} casas decimais.", field);
            return false;
        }

        return true;
    }

    private bool ValidateList(FieldSpec spec, JsonElement value, string field, Func<JsonElement, string, bool> element)
    {
        if (value.ValueKind != JsonValueKind.Array)
        {
            _context.Error(RuleErrorCodes.InvalidValue, $"'{spec.Label}' precisa ser uma lista.", field);
            return false;
        }

        var count = value.GetArrayLength();
        if (count < (spec.MinItems ?? 0) || count > (spec.MaxItems ?? int.MaxValue))
        {
            _context.Error(RuleErrorCodes.InvalidValue, $"'{spec.Label}' aceita de {spec.MinItems ?? 0} a {spec.MaxItems} itens.", field);
            return false;
        }

        var ok = true;
        var index = 0;
        foreach (var item in value.EnumerateArray())
        {
            ok &= element(item, $"{field}[{index++}]");
        }

        return ok;
    }

    private bool ValidateObjectList(FieldSpec spec, JsonElement value, string field)
    {
        var readers = new List<FieldReader>();
        var ok = ValidateList(spec, value, field, (element, path) =>
        {
            var reader = Open(_context, element, path, spec.Fields ?? []);
            if (reader is null)
            {
                return false;
            }

            readers.Add(reader);
            return true;
        });
        if (ok)
        {
            _lists[spec.Name] = readers;
        }

        return ok;
    }

    private JsonElement? Raw(string name) =>
        _object.TryGetProperty(name, out var value) && value.ValueKind != JsonValueKind.Null ? value : null;

    public bool Has(string name) => Raw(name) is not null;

    public decimal? Number(string name) => Raw(name) is { } v && v.TryGetDecimal(out var number) ? number : null;

    public string? Choice(string name) => Raw(name) is { ValueKind: JsonValueKind.String } v ? v.GetString() : null;

    public string? Text(string name) => Raw(name) is { ValueKind: JsonValueKind.String } v ? v.GetString() : null;

    public Guid? Id(string name) => Raw(name) is { ValueKind: JsonValueKind.String } v && Guid.TryParse(v.GetString(), out var id) ? id : null;

    public IReadOnlyList<FieldReader> List(string name) => _lists.GetValueOrDefault(name) ?? [];

    public IReadOnlyList<string> Choices(string name) =>
        Raw(name) is { ValueKind: JsonValueKind.Array } v ? [.. v.EnumerateArray().Select(e => e.GetString() ?? string.Empty)] : [];

    /// <summary>Número, ou referência numérica, ou o padrão quando o campo foi omitido.</summary>
    public Op? Operand(string name, NumRule rule = NumRule.Any, decimal? @default = null, bool allowLiteral = true)
    {
        if (Raw(name) is not { } value)
        {
            return @default is { } d
                ? new Op(Formula.Number(d), Phrases.Number(d), FormulaType.Number, Number: Numbers.Normalize(d), IsDefault: true)
                : null;
        }

        var allow = allowLiteral ? Allow.Number | Allow.Ref : Allow.Ref;
        return Values.Parse(_context, value, PathOf(name), allow, rule, FormulaType.Number);
    }

    /// <summary>Um valor de qualquer dos tipos aceitos (<paramref name="allow"/>).</summary>
    public Op? Value(string name, Allow allow, FormulaType? refType = null, NumRule rule = NumRule.Any) =>
        Raw(name) is { } value ? Values.Parse(_context, value, PathOf(name), allow, rule, refType) : null;

    /// <summary>Os elementos de uma lista de valores (operand_list), cada um lido como <see cref="Operand"/>.</summary>
    public List<Op?> Operands(string name, NumRule rule = NumRule.Any, bool allowLiteral = true)
    {
        var result = new List<Op?>();
        if (Raw(name) is not { ValueKind: JsonValueKind.Array } array)
        {
            return result;
        }

        var allow = allowLiteral ? Allow.Number | Allow.Ref : Allow.Ref;
        var index = 0;
        foreach (var element in array.EnumerateArray())
        {
            result.Add(Values.Parse(_context, element, $"{PathOf(name)}[{index++}]", allow, rule, FormulaType.Number));
        }

        return result;
    }

    public int Count(string name) => Raw(name) is { ValueKind: JsonValueKind.Array } v ? v.GetArrayLength() : 0;

    /// <summary>Elementos de uma lista de referências, cada uma do tipo pedido para a posição (chaves de busca).</summary>
    public List<Op?> Refs(string name, Func<int, FormulaType?> typeAt)
    {
        var result = new List<Op?>();
        if (Raw(name) is not { ValueKind: JsonValueKind.Array } array)
        {
            return result;
        }

        var index = 0;
        foreach (var element in array.EnumerateArray())
        {
            result.Add(Values.Parse(_context, element, $"{PathOf(name)}[{index}]", Allow.Ref, NumRule.Any, typeAt(index)));
            index++;
        }

        return result;
    }

    /// <summary>Elementos de uma lista de valores com regra por posição (conta simples: divisor).</summary>
    public List<Op?> OperandsWith(string name, Func<int, NumRule> ruleAt)
    {
        var result = new List<Op?>();
        if (Raw(name) is not { ValueKind: JsonValueKind.Array } array)
        {
            return result;
        }

        var index = 0;
        foreach (var element in array.EnumerateArray())
        {
            result.Add(Values.Parse(_context, element, $"{PathOf(name)}[{index}]", Allow.Number | Allow.Ref, ruleAt(index), FormulaType.Number));
            index++;
        }

        return result;
    }

}
