using System.Text.Json;
using BemAqui.Configurator.Domain.Engine;

namespace BemAqui.Configurator.Domain.RuleKinds;

/// <summary>
/// Registro dos geradores de regra pronta (CFG-01c). <see cref="Default"/> é o do produto; o construtor aceita outra lista para provar a
/// convivência de duas versões de um tipo (CA 6). Sem estado, relógio ou cultura: a mesma entrada dá sempre a mesma saída (CA 5).
/// </summary>
public sealed class RuleGeneratorRegistry
{
    private readonly Dictionary<(string Kind, int Version), RuleKindDefinition> _byVersion = [];
    private readonly List<RuleKindDefinition> _latest = [];

    private RuleGeneratorRegistry(IEnumerable<RuleKindDefinition> definitions)
    {
        foreach (var definition in definitions)
        {
            if (!_byVersion.TryAdd((definition.Kind, definition.Version), definition))
            {
                throw new ArgumentException($"O tipo {definition.Kind} versão {definition.Version} está repetido.", nameof(definitions));
            }
        }

        foreach (var definition in definitions.Where(d => d.Version == definitions.Where(o => o.Kind == d.Kind).Max(o => o.Version)))
        {
            _latest.Add(definition);
        }
    }

    public static RuleGeneratorRegistry Default { get; } = new(RuleKindDefinitions.All);

    public static RuleGeneratorRegistry Of(IEnumerable<RuleKindDefinition> definitions) =>
        new(definitions ?? throw new ArgumentNullException(nameof(definitions)));

    /// <summary>A versão mais nova de um tipo (<c>null</c> se o tipo não existe).</summary>
    public int? LatestVersion(string kind) => _latest.FirstOrDefault(d => d.Kind == kind)?.Version;

    /// <summary>Descrição estática por lugar, na ordem de exibição, para o front montar os formulários (CA 30).</summary>
    public RuleKindsDescription Describe() => new(
        [.. Enum.GetValues<RuleSite>().Select(site => new RuleSiteDescription(
            RuleSites.Code(site),
            [.. _latest.Where(d => d.Sites.Contains(site)).Select(d =>
                new RuleKindDescription(d.Kind, d.Version, d.Name, d.Explanation, d.Example, d.IsReadyRule, d.Fields))]))]);

    /// <summary>
    /// Confere só a forma da regra (tipo, versão, lugar e campos declarados), sem gerar nada, e devolve os ids de cálculo, pergunta ou constante
    /// (<c>ref</c>) e de item (<c>item</c>) que os campos de valor declarados citam. Serve para ordenar os cálculos antes de gerar: id fora dos campos declarados não conta.
    /// </summary>
    public IReadOnlyList<RuleFieldError> CheckShape(RuleSite site, string? kind, int? version, JsonElement ruleParams, RuleScope scope, out IReadOnlyList<Guid> referencedIds, out IReadOnlyList<Guid> itemIds)
    {
        ArgumentNullException.ThrowIfNull(scope);
        referencedIds = [];
        itemIds = [];
        var latest = kind is null ? null : LatestVersion(kind);
        if (latest is null)
        {
            return [new(RuleErrorCodes.UnknownRuleKind, "Esse tipo de regra não existe.", "ruleKind")];
        }

        if (!_byVersion.TryGetValue((kind!, version ?? latest.Value), out var definition))
        {
            return [new(RuleErrorCodes.UnknownRuleKindVersion, "Essa versão do tipo de regra não existe.", "ruleKindVersion")];
        }

        if (!definition.Sites.Contains(site))
        {
            return [new(RuleErrorCodes.RuleKindNotAllowed, $"O tipo '{definition.Name}' não serve neste lugar.", "ruleKind")];
        }

        var context = new RuleContext(site, scope);
        if (FieldReader.Open(context, ruleParams, "ruleParams", definition.Fields) is null)
        {
            return context.Errors;
        }

        var ids = new HashSet<Guid>();
        var items = new HashSet<Guid>();
        CollectRefs(definition.Fields, ruleParams, ids, items, 0);
        referencedIds = [.. ids];
        itemIds = [.. items];
        return [];
    }

    private static void CollectRefs(IReadOnlyList<FieldSpec> specs, JsonElement element, HashSet<Guid> ids, HashSet<Guid> items, int depth)
    {
        if (depth > 8 || element.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        foreach (var spec in specs)
        {
            if (!element.TryGetProperty(spec.Name, out var value))
            {
                continue;
            }

            switch (spec.Type)
            {
                case "list":
                    if (value.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var child in value.EnumerateArray())
                        {
                            CollectRefs(spec.Fields ?? [], child, ids, items, depth + 1);
                        }
                    }

                    break;
                case "operand_list":
                    if (value.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var child in value.EnumerateArray())
                        {
                            AddRef(child, ids, items);
                        }
                    }

                    break;
                case "operand" or "value" or "reference":
                    AddRef(value, ids, items);
                    break;
            }
        }
    }

    private static void AddRef(JsonElement value, HashSet<Guid> ids, HashSet<Guid> items)
    {
        if (value.ValueKind == JsonValueKind.Object && value.TryGetProperty("item", out var item) && item.ValueKind == JsonValueKind.String && Guid.TryParse(item.GetString(), out var itemId))
        {
            items.Add(itemId);
        }

        if (value.ValueKind == JsonValueKind.Object && value.TryGetProperty("ref", out var reference) && reference.ValueKind == JsonValueKind.String
            && Guid.TryParse(reference.GetString(), out var id))
        {
            ids.Add(id);
        }
    }

    /// <summary>
    /// Valida os campos, monta a árvore, imprime e confere. <paramref name="version"/> <c>null</c> usa a mais nova; a regra gravada passa a
    /// versão em que nasceu e é regerada pelo gerador dela. Nunca lança por entrada de usuário: tudo vira erro por campo.
    /// </summary>
    public RuleGeneration Generate(RuleSite site, string kind, int? version, JsonElement ruleParams, RuleScope scope)
    {
        ArgumentNullException.ThrowIfNull(scope);
        if (scope.HasDuplicates)
        {
            return RuleGeneration.Fail(Names.Safe(kind), version ?? 0, [new(RuleErrorCodes.GeneratorDefect, "A definição tem nomes repetidos. Corrija a definição e tente de novo.", "scope")]);
        }

        var latest = kind is null ? null : LatestVersion(kind);
        if (latest is null)
        {
            return RuleGeneration.Fail(Names.Safe(kind), version ?? 0, [new(RuleErrorCodes.UnknownRuleKind, "Esse tipo de regra não existe.", "ruleKind")]);
        }

        var wanted = version ?? latest.Value;
        if (!_byVersion.TryGetValue((kind!, wanted), out var definition))
        {
            return RuleGeneration.Fail(kind!, wanted, [new(RuleErrorCodes.UnknownRuleKindVersion, "Essa versão do tipo de regra não existe.", "ruleKindVersion")]);
        }

        if (!definition.Sites.Contains(site))
        {
            return RuleGeneration.Fail(kind!, wanted, [new(RuleErrorCodes.RuleKindNotAllowed, $"O tipo '{definition.Name}' não serve neste lugar.", "ruleKind")]);
        }

        var context = new RuleContext(site, scope);
        try
        {
            RuleBuilt? built = null;
            if (FieldReader.Open(context, ruleParams, "ruleParams", definition.Fields) is { } reader)
            {
                built = definition.Build!(context, reader);
            }

            if (context.Failed || built is null)
            {
                if (!context.Failed)
                {
                    context.Error(RuleErrorCodes.GeneratorDefect, "A regra não gerou resultado. Avise o suporte.", "ruleParams");
                }

                return RuleGeneration.Fail(kind!, wanted, context.Errors);
            }

            if (built.Tree is null)
            {
                return RuleGeneration.Ok(kind!, wanted, null, null, built.Phrase, built.Type);
            }

            var checkedFormula = RuleChecker.Run(context, built.Tree, RuleSites.Expected(site), definition.Kind == "Free" ? "ruleParams.formula" : "ruleParams");
            return checkedFormula is null
                ? RuleGeneration.Fail(kind!, wanted, context.Errors)
                : RuleGeneration.Ok(kind!, wanted, built.Tree, checkedFormula.Value.Formula, built.Phrase, checkedFormula.Value.Type);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Defeito do gerador ou do escopo: nunca chega a quem chamou como exceção.
            context.Error(RuleErrorCodes.GeneratorDefect, "A regra não pôde ser gerada com esses campos. Avise o suporte.", "ruleParams");
            return RuleGeneration.Fail(kind!, wanted, context.Errors);
        }
    }
}
