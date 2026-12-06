using BemAqui.Configurator.Domain.Engine;

namespace BemAqui.Configurator.Domain.Registry;

/// <summary>O que o validador precisa saber da revisão aberta, sem tocar banco: o conteúdo atual, a referência da chave travada e a fábrica de ids.</summary>
public sealed class ValidationContext
{
    /// <summary>Gera o id estável de um elemento novo (o domínio não sorteia id: quem chama entrega a fábrica).</summary>
    public required Func<Guid> NewId { get; init; }

    /// <summary>A definição gravada hoje no rascunho: só os ids dela são aceitos, e as constantes que não mudaram guardam a validação.</summary>
    public DefinitionDoc Existing { get; init; } = DefinitionDoc.Empty;

    /// <summary>As tabelas gravadas hoje no rascunho, pelo id estável.</summary>
    public IReadOnlyDictionary<Guid, TableDoc> ExistingTables { get; init; } = new Dictionary<Guid, TableDoc>();

    /// <summary>A revisão de onde o rascunho partiu (CA 16): chave de pergunta, constante, tabela e coluna, e tipo da pergunta, não mudam em relação a ela.</summary>
    public DefinitionDoc? Reference { get; init; }

    public IReadOnlyDictionary<Guid, TableDoc> ReferenceTables { get; init; } = new Dictionary<Guid, TableDoc>();

    /// <summary>Chaves das tabelas que ficam como estão (não vieram no corpo): uma tabela nova não pode repetir uma delas.</summary>
    public IReadOnlySet<string> UntouchedTableKeys { get; init; } = new HashSet<string>(StringComparer.Ordinal);

    /// <summary>Conteúdo vindo de arquivo importado: nada é "o que o servidor já tinha", então a mensagem de verificação é conferida como num salvar de conteúdo novo (CFG-02e, revisão I-3).</summary>
    public bool IsImport { get; init; }

    /// <summary>Ids de item que já estão numa coluna de item da tabela gravada: só os novos são conferidos no Estoque ao salvar.</summary>
    public IReadOnlySet<Guid> KnownItemIds { get; init; } = new HashSet<Guid>();
}

/// <summary>Célula de item de uma tabela a conferir no Estoque (o domínio não conhece o Estoque).</summary>
public sealed record ItemReference(int TableIndex, int RowIndex, string ColumnKey, Guid ItemId, bool IsNew);

/// <summary>Resultado da validação: o conteúdo normalizado, com os ids atribuídos, e as células de item a conferir.</summary>
public sealed record ValidatedContent(DefinitionDoc Definition, IReadOnlyList<TableDoc> Tables, IReadOnlyList<ItemReference> ItemReferences);

/// <summary>
/// Valida e normaliza o conteúdo que o cliente manda ao salvar o rascunho (CA 8 a 25): ids estáveis, chaves, limites, tipos, faixas, opções, linhas
/// das tabelas. Nada é aceito por confiança no que veio do cliente. Não confere item no Estoque nem a checagem completa do motor: isso é da aplicação.
/// </summary>
public static partial class DefinitionValidator
{
    public const string LockedKeyMessage = "A chave já foi liberada e não muda. Crie outra pergunta se precisar de outra chave.";

    public static ValidatedContent Validate(DefinitionDoc input, IReadOnlyList<TableDoc> tables, ValidationContext context, ValidationBag bag)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(tables);
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(bag);

        if (input.SchemaVersion is < DefinitionDoc.BaseSchemaVersion or > DefinitionDoc.CurrentSchemaVersion)
        {
            bag.Add("definition.schemaVersion", $"Versão do documento desconhecida. As versões aceitas vão da {DefinitionDoc.BaseSchemaVersion} à {DefinitionDoc.CurrentSchemaVersion}.");
        }

        Unknown(bag, "definition", input.Extra);
        var keys = new HashSet<string>(StringComparer.Ordinal);
        var questions = Questions(input.Questions ?? [], context, bag, keys);
        var constants = Constants(input.Constants ?? [], context, bag, keys);
        var shapes = Rules(input, context, bag, keys);
        var itemRefs = new List<ItemReference>();
        var validatedTables = Tables(tables, context, bag, itemRefs);
        var definition = new DefinitionDoc(DefinitionDoc.CurrentSchemaVersion, questions, constants)
        {
            Variables = shapes.Variables, ProductRule = shapes.ProductRule, Lines = shapes.Lines, Checks = shapes.Checks,
            Scenarios = Scenarios(input.Scenarios ?? [], context, bag),
            RoutingRules = RoutingRules(input.RoutingRules ?? [], context, bag),
            RoutingReference = RoutingReference(input.RoutingReference, bag),
        };
        definition = definition with { SchemaVersion = DefinitionDoc.SchemaVersionFor(definition) };
        return new ValidatedContent(definition, validatedTables, itemRefs);
    }

    /// <summary>Campo que o contrato não conhece (CA 9): 422 com o nome.</summary>
    internal static void Unknown(ValidationBag bag, string path, Dictionary<string, System.Text.Json.JsonElement>? extra)
    {
        if (extra is not { Count: > 0 })
        {
            return;
        }

        foreach (var name in extra.Keys.Take(5))
        {
            bag.Add(path, $"O campo '{Names.Safe(name)}' não existe neste documento.");
        }
    }

    /// <summary>Id do cliente: <c>null</c> = elemento novo (o servidor atribui); id que já existe na revisão fica; id desconhecido ou repetido é recusado.</summary>
    internal static Guid ResolveId(ValidationBag bag, string path, Guid? sent, IReadOnlySet<Guid> known, HashSet<Guid> seen, Func<Guid> newId)
    {
        if (sent is null)
        {
            var id = newId();
            seen.Add(id);
            return id;
        }

        if (!known.Contains(sent.Value))
        {
            bag.Add(path + ".id", "Identificador desconhecido nesta revisão.");
        }
        else if (!seen.Add(sent.Value))
        {
            bag.Add(path + ".id", "Identificador repetido.");
        }

        return sent.Value;
    }

    // ---- perguntas ----

    private static List<QuestionDoc> Questions(IReadOnlyList<QuestionDoc> input, ValidationContext context, ValidationBag bag, HashSet<string> keys)
    {
        var result = new List<QuestionDoc>(input.Count);
        if (input.Count > EngineLimits.MaxQuestions)
        {
            bag.Add("questions", $"O configurador tem no máximo {EngineLimits.MaxQuestions} perguntas.");
            return result;
        }

        var known = context.Existing.Questions.Where(q => q.Id is not null).Select(q => q.Id!.Value).ToHashSet();
        var reference = context.Reference?.Questions.Where(q => q.Id is not null).ToDictionary(q => q.Id!.Value);
        var seen = new HashSet<Guid>();
        for (var i = 0; i < input.Count; i++)
        {
            var q = input[i];
            var path = $"questions[{i}]";
            if (q is null)
            {
                bag.Add(path, "Pergunta vazia.");
                continue;
            }

            Unknown(bag, path, q.Extra);
            var id = ResolveId(bag, path, q.Id, known, seen, context.NewId);
            var key = Key(bag, path + ".key", q.Key, keys);
            var label = TextInput.Read(bag, path + ".label", q.Label, RegistryLimits.LabelMax, true, "o rótulo");
            var unit = TextInput.Read(bag, path + ".unitLabel", q.UnitLabel, RegistryLimits.UnitMax, false, "a unidade");
            var group = TextInput.Read(bag, path + ".groupName", q.GroupName, RegistryLimits.GroupMax, false, "o grupo");
            var help = TextInput.Read(bag, path + ".helpText", q.HelpText, RegistryLimits.HelpMax, false, "o texto de ajuda");
            if (!Enum.IsDefined(q.Kind))
            {
                bag.Add(path + ".kind", "Tipo de pergunta inválido.");
            }

            if (!Enum.IsDefined(q.AnsweredBy))
            {
                bag.Add(path + ".answeredBy", "Escolha quem responde.");
            }

            if (reference is not null && key is not null && (q.Id is not { } sentId || !reference.ContainsKey(sentId))
                && context.Reference!.Questions.FirstOrDefault(r => string.Equals(r.Key, key, StringComparison.Ordinal)) is { } sameKey && sameKey.Kind != q.Kind)
            {
                // Pergunta nova que reaproveita a chave de uma já liberada com outro tipo (a chave liberada fica presa ao tipo).
                bag.Add(path + ".kind", "Essa chave já foi liberada com outro tipo de pergunta. Use outra chave.", locked: true);
            }

            if (q.Id is { } existing && reference is not null && reference.TryGetValue(existing, out var original))
            {
                if (key is not null && !string.Equals(key, original.Key, StringComparison.Ordinal))
                {
                    bag.Add(path + ".key", LockedKeyMessage, locked: true);
                }

                if (q.Kind != original.Kind)
                {
                    bag.Add(path + ".kind", "O tipo de uma pergunta já liberada não muda. Crie outra pergunta se precisar de outro tipo.", locked: true);
                }
            }

            var (min, max) = Range(bag, path, q);
            var options = Options(bag, path, q);
            var initial = Initial(bag, path, q, options, min, max);
            result.Add(new QuestionDoc(id, key ?? q.Key ?? string.Empty, label ?? string.Empty, q.Kind, unit, q.IsRequired, min, max, options, initial, group,
                q.AnsweredBy, q.IsCommercial, q.InSpecification, q.CheckOnQuality, help));
        }

        return result;
    }

    /// <summary>Chave de valor (pergunta ou constante): formato do motor e única entre perguntas e constantes técnicas (CA 14).</summary>
    internal static string? Key(ValidationBag bag, string path, string? raw, HashSet<string> keys)
    {
        var key = raw?.Trim();
        if (!Names.IsValidKey(key))
        {
            bag.Add(path, "A chave começa com letra minúscula e tem só minúsculas, números e _ (até 40 caracteres).");
            return null;
        }

        if (!keys.Add(key!))
        {
            bag.Add(path, $"A chave '{key}' já é usada por outra pergunta, constante técnica ou cálculo.");
        }

        return key;
    }

    private static (decimal? Min, decimal? Max) Range(ValidationBag bag, string path, QuestionDoc q)
    {
        var numeric = q.Kind is QuestionKind.Integer or QuestionKind.Decimal;
        if (!numeric)
        {
            if (q.Min is not null || q.Max is not null)
            {
                bag.Add(path + ".min", "Mínimo e máximo valem só para pergunta numérica.");
            }

            return (null, null);
        }

        var min = Bound(bag, path + ".min", q.Min, q.Kind);
        var max = Bound(bag, path + ".max", q.Max, q.Kind);
        if (min is { } lo && max is { } hi && lo > hi)
        {
            bag.Add(path + ".min", "O mínimo é maior que o máximo.");
        }

        return (min, max);
    }

    private static decimal? Bound(ValidationBag bag, string path, decimal? value, QuestionKind kind)
    {
        if (value is not { } v)
        {
            return null;
        }

        if (Math.Abs(v) > RegistryLimits.NumberCeiling || Math.Round(v, RegistryLimits.ConstantDecimals) != v)
        {
            bag.Add(path, "Número fora do limite (até 12 dígitos e 6 casas).");
            return null;
        }

        if (kind == QuestionKind.Integer && v != decimal.Truncate(v))
        {
            bag.Add(path, "Pergunta de número inteiro aceita só números inteiros.");
            return null;
        }

        return Numbers.Normalize(v);
    }

    private static List<OptionDoc>? Options(ValidationBag bag, string path, QuestionDoc q)
    {
        var input = q.Options ?? [];
        if (q.Kind != QuestionKind.Option)
        {
            if (input.Count > 0)
            {
                bag.Add(path + ".options", "Opções valem só para pergunta de escolha.");
            }

            return null;
        }

        if (input.Count is 0 or > EngineLimits.MaxOptionsPerQuestion)
        {
            bag.Add(path + ".options", $"Pergunta de escolha precisa de 1 a {EngineLimits.MaxOptionsPerQuestion} opções.");
            return [];
        }

        var result = new List<OptionDoc>(input.Count);
        var seen = new HashSet<string>(TableKeys.TextComparer);
        for (var j = 0; j < input.Count; j++)
        {
            var option = input[j];
            var optionPath = $"{path}.options[{j}]";
            if (option is null)
            {
                bag.Add(optionPath + ".value", "Opção vazia.");
                continue;
            }

            var value = TextInput.Read(bag, optionPath + ".value", option.Value, EngineLimits.MaxTextValueLength, true, "o valor da opção");
            var label = TextInput.Read(bag, optionPath + ".label", option.Label ?? option.Value, RegistryLimits.LabelMax, true, "o rótulo da opção");
            if (value is not null && !seen.Add(value))
            {
                bag.Add(optionPath + ".value", $"A opção '{value}' está repetida.");
            }

            result.Add(new OptionDoc(value ?? string.Empty, label ?? value ?? string.Empty));
        }

        return result;
    }

    private static string? Initial(ValidationBag bag, string path, QuestionDoc q, List<OptionDoc>? options, decimal? min, decimal? max)
    {
        var raw = q.DefaultValue;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        var at = path + ".defaultValue";
        switch (q.Kind)
        {
            case QuestionKind.Integer or QuestionKind.Decimal:
                if (!TextInput.TryNumber(raw, RegistryLimits.ConstantDecimals, out var number) || (q.Kind == QuestionKind.Integer && number != decimal.Truncate(number)))
                {
                    bag.Add(at, q.Kind == QuestionKind.Integer ? "O valor inicial precisa ser um número inteiro." : "O valor inicial precisa ser um número.");
                    return null;
                }

                if ((min is { } lo && number < lo) || (max is { } hi && number > hi))
                {
                    bag.Add(at, "O valor inicial está fora do mínimo e do máximo.");
                    return null;
                }

                return TextInput.Canonical(number);
            case QuestionKind.Option:
                var cleaned = TextInput.TryClean(raw, out var text) ? text : string.Empty;
                var match = options?.FirstOrDefault(o => TableKeys.TextEquals(o.Value, cleaned));
                if (match is null)
                {
                    bag.Add(at, "O valor inicial precisa ser uma das opções.");
                    return null;
                }

                return match.Value;
            case QuestionKind.Boolean:
                var lower = raw.Trim().ToLowerInvariant();
                if (lower is not ("true" or "false"))
                {
                    bag.Add(at, "O valor inicial de sim ou não é true ou false.");
                    return null;
                }

                return lower;
            default:
                return null;
        }
    }

    // ---- constantes técnicas ----

    private static List<ConstantDoc> Constants(IReadOnlyList<ConstantDoc> input, ValidationContext context, ValidationBag bag, HashSet<string> keys)
    {
        var result = new List<ConstantDoc>(input.Count);
        if (input.Count > EngineLimits.MaxConstants)
        {
            bag.Add("constants", $"O configurador tem no máximo {EngineLimits.MaxConstants} constantes técnicas.");
            return result;
        }

        var existing = context.Existing.Constants.Where(c => c.Id is not null).ToDictionary(c => c.Id!.Value);
        var known = existing.Keys.ToHashSet();
        var reference = context.Reference?.Constants.Where(c => c.Id is not null).ToDictionary(c => c.Id!.Value);
        var seen = new HashSet<Guid>();
        for (var i = 0; i < input.Count; i++)
        {
            var c = input[i];
            var path = $"constants[{i}]";
            if (c is null)
            {
                bag.Add(path, "Constante técnica vazia.");
                continue;
            }

            Unknown(bag, path, c.Extra);
            var id = ResolveId(bag, path, c.Id, known, seen, context.NewId);
            var key = Key(bag, path + ".key", c.Key, keys);
            var label = TextInput.Read(bag, path + ".label", c.Label, RegistryLimits.LabelMax, true, "o rótulo");
            var unit = TextInput.Read(bag, path + ".unitLabel", c.UnitLabel, RegistryLimits.UnitMax, false, "a unidade");
            var notes = TextInput.Read(bag, path + ".notes", c.Notes, RegistryLimits.NotesMax, false, "a observação");
            if (c.Id is { } sent && reference is not null && reference.TryGetValue(sent, out var original) && key is not null && !string.Equals(key, original.Key, StringComparison.Ordinal))
            {
                bag.Add(path + ".key", LockedKeyMessage, locked: true);
            }

            decimal? value = null;
            if (c.Value is { } v)
            {
                if (Math.Abs(v) > RegistryLimits.NumberCeiling || Math.Round(v, RegistryLimits.ConstantDecimals) != v)
                {
                    bag.Add(path + ".value", "Número fora do limite (até 12 dígitos e 6 casas decimais).");
                }
                else
                {
                    value = Numbers.Normalize(v);
                }
            }

            // E-4: constante nova ou com valor, chave ou unidade mudados volta a "A validar"; só o conjunto igual guarda a validação que já tinha.
            var status = new ConstantDoc(id, key ?? c.Key ?? string.Empty, label ?? string.Empty, value, unit, notes);
            if (c.Id is { } own && existing.TryGetValue(own, out var before) && before.Value == value && value is not null && before.ValidationStatus == ValidationStatus.Validated
                && string.Equals(before.Key, status.Key, StringComparison.Ordinal) && string.Equals(before.UnitLabel, unit, StringComparison.Ordinal))
            {
                status = status with { ValidationStatus = ValidationStatus.Validated, ValidatedAt = before.ValidatedAt, ValidatedBy = before.ValidatedBy };
            }

            result.Add(status);
        }

        return result;
    }
}
