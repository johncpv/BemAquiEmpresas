using System.Globalization;
using System.Text.Json;
using BemAqui.BuildingBlocks.Identity;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Configurator.Domain.Engine;
using BemAqui.Configurator.Domain.Registry;
using BemAqui.Inventory.Contracts;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace BemAqui.Configurator.Application;

/// <summary>
/// "Simular" (CFG-02b): calcula uma revisão gravada com as respostas dadas e devolve o resultado com o "Por quê?" de cada linha. Não grava nada (nenhuma
/// tabela, evento, auditoria ou número). Lê a revisão pelo id da URL (404 de outro configurador ou tenant), recusa entrada inválida por chave (422), passa
/// pelos semáforos e pelo prazo do <see cref="ConfiguratorCalculator"/> e nunca devolve custo, preço ou saldo: só código, nome e unidade do item.
/// </summary>
public sealed partial class ConfiguratorSimulationService(
    IConfiguratorDb db,
    ConfiguratorDefinitionLoader loader,
    ConfiguratorCalculator calculator,
    ConfiguratorInventoryPorts ports,
    IItems items,
    ITenantContext tenant,
    ICurrentUser currentUser,
    ILogger<ConfiguratorSimulationService> logger)
{
    public const string LimitCode = "calculation_limit_exceeded";
    public const string LimitMessage = "O cálculo ficou grande demais. Simplifique as regras ou as tabelas.";

    public async Task<Result<SimulationView>> SimulateAsync(Guid configuratorId, Guid revisionId, SimulateInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (input.Extra is { Count: > 0 })
        {
            return Error.Validation("validation", $"O campo '{Names.Safe(input.Extra.Keys.First())}' não existe nesta chamada.",
                new Dictionary<string, string[]> { ["body"] = [$"O campo '{Names.Safe(input.Extra.Keys.First())}' não existe nesta chamada."] });
        }

        var revision = await db.ConfiguratorRevisions.AsNoTracking().FirstOrDefaultAsync(r => r.Id == revisionId && r.ConfiguratorId == configuratorId, cancellationToken);
        if (revision is null || !await db.Configurators.AnyAsync(c => c.Id == configuratorId, cancellationToken))
        {
            return ConfiguratorRules.NotFound();
        }

        var doc = revision.Definition;
        ScenarioDoc? scenario = null;
        if (input.ScenarioId is { } scenarioId)
        {
            scenario = doc.Scenarios.FirstOrDefault(s => s.Id == scenarioId);
            if (scenario is null)
            {
                return Error.NotFound("scenario_not_found", "Cenário não encontrado nesta revisão.");
            }
        }

        var errors = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var ignored = 0;
        var inputs = input.Answers is not null
            ? FromJson(doc, input.Answers, errors)
            : scenario is not null ? FromScenario(doc, scenario, errors, out ignored) : new Dictionary<string, InputValue>(StringComparer.Ordinal);
        if (errors.Count > 0)
        {
            return InvalidInputs(errors);
        }

        CompiledDefinition? definition = null;
        var calculated = await calculator.CalculateAsync(
            async ct =>
            {
                var compiled = await loader.CompileRevisionAsync(revision, ct);
                if (compiled.IsFailure)
                {
                    return compiled.Error!;
                }

                definition = compiled.Value;
                var converter = doc.Lines.Any(l => l.UnitId is not null) ? await ports.LoadUnitConverterAsync(definition.ItemsById.Keys.ToList(), ct) : null;
                return new PreparedCalculation(definition, inputs, converter);
            },
            includeExplanation: true,
            cancellationToken);
        if (calculated.IsFailure)
        {
            LogRefused(calculated.Error!.Code, tenant.Tenant?.Id, currentUser.UserId, revisionId);
            return calculated.Error!;
        }

        var output = calculated.Value;
        var result = output.Result;
        switch (result.Status)
        {
            case CalculationStatus.InvalidInputs:
                foreach (var issue in result.InputIssues)
                {
                    Add(errors, issue.Key, issue.Message);
                }

                return InvalidInputs(errors);
            case CalculationStatus.Aborted:
                LogAborted(tenant.Tenant?.Id, currentUser.UserId, revisionId, result.Steps);
                return Error.Validation(LimitCode, LimitMessage);
        }

        var comparison = scenario is not null && input.ScenarioId is not null ? ScenarioComparer.Compare(scenario.Expected, result.Lines) : null;
        var ids = result.Lines.Where(l => l.ItemId is not null).Select(l => l.ItemId!.Value)
            .Concat(result.Product?.ItemId is { } product ? [product] : [])
            .Concat(comparison?.Rows.Select(r => r.ItemId) ?? [])
            .Distinct().ToList();
        var found = ids.Count == 0 ? [] : (await items.FindAsync(ids, cancellationToken)).Where(i => !i.IsDeleted).GroupBy(i => i.Id).ToDictionary(g => g.Key, g => g.First());
        // CFG-06 CA 4: a seção Roteiro (por letra) só no Simular; o memorial não a grava.
        return SimulationBuilder.Build(revision, doc, definition!, inputs, output, comparison, found, ignored) with { Routing = SimulationBuilder.BuildRouting(doc, output) };
    }

    internal static Result<SimulationView> InvalidInputs(Dictionary<string, List<string>> errors)
    {
        var fields = errors.ToDictionary(e => "inputs." + e.Key, e => e.Value.ToArray(), StringComparer.Ordinal);
        return Error.Validation("validation", errors.Values.First()[0], fields);
    }

    internal static void Add(Dictionary<string, List<string>> errors, string key, string message)
    {
        if (errors.Count >= RegistryLimits.MaxErrors && !errors.ContainsKey(key))
        {
            return;
        }

        if (!errors.TryGetValue(key, out var list))
        {
            errors[key] = list = [];
        }

        list.Add(message);
    }

    // ---- entradas ----

    internal static Dictionary<string, InputValue> FromJson(DefinitionDoc doc, IReadOnlyDictionary<string, JsonElement> answers, Dictionary<string, List<string>> errors)
    {
        var result = new Dictionary<string, InputValue>(StringComparer.Ordinal);
        if (answers.Count > EngineLimits.MaxQuestions)
        {
            Add(errors, "entradas", $"São respostas demais: o limite é {EngineLimits.MaxQuestions}.");
            return result;
        }

        var questions = doc.Questions.ToDictionary(q => q.Key, StringComparer.Ordinal);
        foreach (var (key, element) in answers)
        {
            if (!questions.TryGetValue(key, out var question))
            {
                Add(errors, Names.Safe(key), "Essa chave não é uma pergunta do configurador.");
                continue;
            }

            if (element.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
            {
                continue;
            }

            var parsed = question.Kind switch
            {
                QuestionKind.Boolean => element.ValueKind is JsonValueKind.True or JsonValueKind.False ? (InputValue?)InputValue.Of(element.GetBoolean()) : Wrong(errors, key, "A resposta deve ser sim ou não."),
                QuestionKind.Option => element.ValueKind == JsonValueKind.String ? InputValue.Of(element.GetString()!) : Wrong(errors, key, "A resposta deve ser uma das opções."),
                _ => element.ValueKind == JsonValueKind.Number && element.TryGetDecimal(out var number) ? InputValue.Of(number) : Wrong(errors, key, "A resposta deve ser um número."),
            };
            if (parsed is { } value)
            {
                result[key] = value;
            }
        }

        return result;
    }

    /// <summary>As respostas guardadas no cenário: a que não tem mais pergunta é ignorada (e contada); texto que não vira o tipo da pergunta é erro por chave.</summary>
    internal static Dictionary<string, InputValue> FromScenario(DefinitionDoc doc, ScenarioDoc scenario, Dictionary<string, List<string>> errors, out int ignored)
    {
        ignored = 0;
        var result = new Dictionary<string, InputValue>(StringComparer.Ordinal);
        var questions = doc.Questions.ToDictionary(q => q.Key, StringComparer.Ordinal);
        foreach (var answer in scenario.Answers ?? [])
        {
            if (!questions.TryGetValue(answer.Key, out var question))
            {
                ignored++;
                continue;
            }

            if (string.IsNullOrWhiteSpace(answer.Value))
            {
                continue;
            }

            InputValue? parsed = question.Kind switch
            {
                QuestionKind.Boolean => bool.TryParse(answer.Value, out var flag) ? InputValue.Of(flag) : Wrong(errors, answer.Key, "A resposta deve ser sim ou não."),
                QuestionKind.Option => InputValue.Of(answer.Value),
                _ => decimal.TryParse(answer.Value, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var number)
                    ? InputValue.Of(number)
                    : Wrong(errors, answer.Key, "A resposta deve ser um número."),
            };
            if (parsed is { } value)
            {
                result[answer.Key] = value;
            }
        }

        return result;
    }

    private static InputValue? Wrong(Dictionary<string, List<string>> errors, string key, string message)
    {
        Add(errors, key, message);
        return null;
    }
}

public sealed partial class ConfiguratorSimulationService
{
    // Log estruturado sem as entradas (CFG-02b, regras técnicas): só tenant, usuário e revisão.
    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "Simulação do configurador recusada ({Code}): tenant {TenantId}, usuário {UserId}, revisão {RevisionId}.")]
    private partial void LogRefused(string code, Guid? tenantId, Guid? userId, Guid revisionId);

    [LoggerMessage(EventId = 2, Level = LogLevel.Warning, Message = "Simulação do configurador abortada por limite: tenant {TenantId}, usuário {UserId}, revisão {RevisionId}, {Steps} passos.")]
    private partial void LogAborted(Guid? tenantId, Guid? userId, Guid revisionId, int steps);
}
