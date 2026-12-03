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
