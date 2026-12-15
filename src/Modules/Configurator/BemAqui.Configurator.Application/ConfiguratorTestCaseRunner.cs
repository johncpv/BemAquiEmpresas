using BemAqui.Configurator.Domain.Engine;
using BemAqui.Configurator.Domain.Registry;
using BemAqui.SharedKernel;

namespace BemAqui.Configurator.Application;

/// <summary>
/// O veredito de um caso de teste (CFG-02c CA 6 a 8): <see cref="Actual"/> é o resultado calculado agora (nulo quando não foi possível calcular);
/// <see cref="Message"/> e <see cref="QuestionKey"/> dizem por que não foi (resposta que não serve mais, cálculo grande demais, caso sem esperado).
/// </summary>
public sealed record CaseVerdict(ScenarioDoc Scenario, bool Passed, string? Message, string? QuestionKey, CaseExpectationDoc? Actual, CaseComparison? Comparison);

/// <summary>
/// Roda os casos de teste de uma revisão com o motor, pelo mesmo caminho do Simular (CFG-02c, regras técnicas): lê a revisão gravada, passa pelas portas de
/// concorrência e pelo prazo do <see cref="ConfiguratorCalculator"/>, não grava memorial nem nada, e nunca leva custo, preço ou saldo.
/// </summary>
public sealed class ConfiguratorTestCaseRunner(ConfiguratorDefinitionLoader loader, ConfiguratorCalculator calculator, ConfiguratorInventoryPorts ports)
{
    public const string ObsoleteMessage = "As respostas deste caso não servem mais para as perguntas atuais";

    public const string NoExpectedMessage = "Este caso não tem resultado esperado gravado. Volte a cenário e promova de novo.";

    /// <summary>Calcula o cenário com as respostas guardadas. Falha (<c>Result</c>) só por porta de concorrência cheia ou cancelamento; o resto vira veredito.</summary>
    public async Task<Result<CaseVerdict>> CalculateAsync(Domain.Registry.ConfiguratorRevision revision, ScenarioDoc scenario, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(revision);
        ArgumentNullException.ThrowIfNull(scenario);
        var doc = revision.Definition;
        var errors = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var inputs = ConfiguratorSimulationService.FromScenario(doc, scenario, errors, out var ignored);
        if (ignored > 0)
        {
            var known = doc.Questions.Select(q => q.Key).ToHashSet(StringComparer.Ordinal);
            return Obsolete(scenario, (scenario.Answers ?? []).First(a => !known.Contains(a.Key)).Key);
        }

        if (errors.Count > 0)
        {
            return Obsolete(scenario, errors.Keys.First());
        }

        var calculated = await calculator.CalculateAsync(
            async ct =>
            {
                var compiled = await loader.CompileRevisionAsync(revision, ct);
                if (compiled.IsFailure)
                {
                    return compiled.Error!;
                }

                var definition = compiled.Value;
                var converter = doc.Lines.Any(l => l.UnitId is not null) ? await ports.LoadUnitConverterAsync(definition.ItemsById.Keys.ToList(), ct) : null;
                return new PreparedCalculation(definition, inputs, converter);
            },
            includeExplanation: false,
            cancellationToken);
        if (calculated.IsFailure)
        {
            return calculated.Error!;
        }

        var result = calculated.Value.Result;
        switch (result.Status)
        {
            case CalculationStatus.InvalidInputs:
                return Obsolete(scenario, result.InputIssues.Count > 0 ? result.InputIssues[0].Key : null);
            case CalculationStatus.Aborted:
                return new CaseVerdict(scenario, false, ConfiguratorSimulationService.LimitMessage, null, null, null);
        }

        return new CaseVerdict(scenario, false, null, null, TestCaseComparer.Snapshot(result.Product, result.Lines), null);
    }

    /// <summary>Roda um caso de teste: calcula e compara com o esperado gravado.</summary>
    public async Task<Result<CaseVerdict>> RunAsync(Domain.Registry.ConfiguratorRevision revision, ScenarioDoc scenario, CancellationToken cancellationToken = default)
    {
        var calculated = await CalculateAsync(revision, scenario, cancellationToken);
        return calculated.IsFailure ? calculated : Judge(calculated.Value);
    }

    /// <summary>Roda todos os casos da lista, um depois do outro; a primeira porta cheia interrompe e devolve o erro (nada de resultado parcial que pareça completo).</summary>
    public async Task<Result<IReadOnlyList<CaseVerdict>>> RunAllAsync(Domain.Registry.ConfiguratorRevision revision, IEnumerable<ScenarioDoc> cases, CancellationToken cancellationToken = default)
    {
        var verdicts = new List<CaseVerdict>();
        // Orçamento total de tempo: acima dele a rota devolve 429 calculation_busy com Retry-After, em vez de segurar a requisição.
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        budget.CancelAfter(TotalBudget);
        try
        {
            foreach (var scenario in cases)
            {
                var run = await RunAsync(revision, scenario, budget.Token);
                if (run.IsFailure)
                {
                    return run.Error!;
                }

                verdicts.Add(run.Value);
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return Error.TooManyRequests("calculation_busy", "Os casos de teste demoraram mais que o permitido. Tente de novo em instantes.") with
            {
                Data = new Dictionary<string, object?> { ["retryAfterSeconds"] = 5 },
            };
        }

        return verdicts;
    }

    /// <summary>Tempo máximo para rodar todos os casos de uma vez (liberação e conferência).</summary>
    public static readonly TimeSpan TotalBudget = TimeSpan.FromSeconds(30);

    private static Result<CaseVerdict> Judge(CaseVerdict calculated)
    {
        if (calculated.Actual is null)
        {
            return calculated;
        }

        if (calculated.Scenario.TestExpected is not { } expected)
        {
            return calculated with { Message = NoExpectedMessage };
        }

        var comparison = TestCaseComparer.Compare(expected, calculated.Actual);
        return calculated with { Passed = comparison.Passed, Comparison = comparison };
    }

    /// <summary>
    /// CFG-06 CA 5: calcula cada cenário salvo (os de tela e os casos de teste) e devolve, em texto, as regras de roteiro cujas "Horas" deram negativo
    /// ("Cenário X: etapa B deu -2 h"). Sem regra de roteiro com horas, não calcula nada. Cenário cujas respostas não servem mais fica de fora (a trava dos
    /// casos de teste já cuida dele). Porta cheia ou prazo estourado: o erro, sem resultado parcial.
    /// </summary>
    public async Task<Result<IReadOnlyList<string>>> NegativeRoutingHoursAsync(Domain.Registry.ConfiguratorRevision revision, IEnumerable<ScenarioDoc> scenarios, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(revision);
        ArgumentNullException.ThrowIfNull(scenarios);
        var found = new List<string>();
        var doc = revision.Definition;
        if (!doc.RoutingRules.Any(r => r.Hours is not null))
        {
            return found;
        }

        using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        budget.CancelAfter(TotalBudget);
        try
        {
            foreach (var scenario in scenarios)
            {
                var errors = new Dictionary<string, List<string>>(StringComparer.Ordinal);
                var inputs = ConfiguratorSimulationService.FromScenario(doc, scenario, errors, out var ignored);
                if (ignored > 0 || errors.Count > 0)
                {
                    continue;
                }

                var calculated = await calculator.CalculateAsync(
                    async ct =>
                    {
                        var compiled = await loader.CompileRevisionAsync(revision, ct);
                        return compiled.IsFailure ? compiled.Error! : new PreparedCalculation(compiled.Value, inputs, null);
                    },
                    includeExplanation: false,
                    budget.Token);
                if (calculated.IsFailure)
                {
                    return calculated.Error!;
                }

                foreach (var outcome in calculated.Value.Result.Routing.Where(o => o.Hours is < 0m))
                {
                    found.Add($"{scenario.Name}: a etapa {outcome.Code} deu {Numbers.Format(outcome.Hours!.Value)} h.");
                }
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return Error.TooManyRequests("calculation_busy", "A conferência das regras de roteiro demorou mais que o permitido. Tente de novo em instantes.") with
            {
                Data = new Dictionary<string, object?> { ["retryAfterSeconds"] = 5 },
            };
        }

        return found;
    }

    private static CaseVerdict Obsolete(ScenarioDoc scenario, string? key) =>
        new(scenario, false, key is null ? ObsoleteMessage + "." : $"{ObsoleteMessage}: confira a pergunta \"{Names.Safe(key)}\".", key, null, null);
}
