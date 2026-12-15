using BemAqui.Configurator.Domain.Engine;
using BemAqui.Configurator.Domain.Registry;
using BemAqui.Inventory.Contracts;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Configurator.Application;

/// <summary>
/// "Rodar" os casos de teste (CFG-02c CA 6, 7 e 17): lê a revisão gravada pelo id da URL (404 de outro configurador ou tenant), roda cada caso com o motor
/// pelo mesmo caminho do Simular (portas de concorrência e prazo, nada gravado) e devolve Passou ou Falhou com a diferença linha a linha. Nunca leva custo.
/// </summary>
public sealed class ConfiguratorTestCaseService(IConfiguratorDb db, ConfiguratorTestCaseRunner runner, IItems items)
{
    public const string CaseNotFoundCode = "test_case_not_found";

    public static Error CaseNotFound() => Error.NotFound(CaseNotFoundCode, "Caso de teste não encontrado nesta revisão.");

    public async Task<Result<TestCaseRunView>> RunAsync(Guid configuratorId, Guid revisionId, RunCasesInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var revision = await db.ConfiguratorRevisions.AsNoTracking().FirstOrDefaultAsync(r => r.Id == revisionId && r.ConfiguratorId == configuratorId, cancellationToken);
        if (revision is null || !await db.Configurators.AnyAsync(c => c.Id == configuratorId, cancellationToken))
        {
            return ConfiguratorRules.NotFound();
        }

        var scenarios = revision.Definition.Scenarios;
        List<ScenarioDoc> chosen;
        if (input.ScenarioId is { } scenarioId)
        {
            if (scenarios.FirstOrDefault(s => s.Id == scenarioId) is not { } one)
            {
                return CaseNotFound();
            }

            chosen = [one];
        }
        else
        {
            chosen = scenarios.Where(s => s.IsTestCase).ToList();
        }

        var verdicts = new List<CaseVerdict>(chosen.Count);
        foreach (var scenario in chosen)
        {
            var run = scenario.IsTestCase ? await runner.RunAsync(revision, scenario, cancellationToken) : await runner.CalculateAsync(revision, scenario, cancellationToken);
            if (run.IsFailure)
            {
                return run.Error!;
            }

            verdicts.Add(run.Value);
        }

        var itemMap = await ItemsAsync(verdicts, cancellationToken);
        var results = verdicts.Select(v => ToView(v, itemMap)).ToList();
        var cases = results.Where(r => r.IsTestCase).ToList();
        return new TestCaseRunView(configuratorId, revisionId, cases.Count, cases.Count(r => r.Passed), cases.Count(r => !r.Passed), results);
    }

    private async Task<Dictionary<Guid, CaseItemView>> ItemsAsync(IEnumerable<CaseVerdict> verdicts, CancellationToken cancellationToken)
    {
        var ids = new HashSet<Guid>();
        foreach (var verdict in verdicts)
        {
            Collect(verdict.Scenario.TestExpected, ids);
            Collect(verdict.Actual, ids);
            foreach (var line in verdict.Scenario.Expected ?? [])
            {
                ids.Add(line.ItemId);
            }
        }

        var found = ids.Count == 0 ? [] : await items.FindAsync(ids, cancellationToken);
        return found.GroupBy(i => i.Id).ToDictionary(g => g.Key, g => new CaseItemView(g.Key, g.First().Code, g.First().Name, g.First().IsActive && !g.First().IsDeleted));
    }

    private static void Collect(CaseExpectationDoc? doc, HashSet<Guid> ids)
    {
        if (doc is null)
        {
            return;
        }

        if (doc.ProductItemId is { } product)
        {
            ids.Add(product);
        }

        foreach (var line in doc.Lines)
        {
            ids.Add(line.ItemId);
        }
    }

    private static CaseItemView Item(Guid id, Dictionary<Guid, CaseItemView> map) => map.GetValueOrDefault(id) ?? new CaseItemView(id, "?", "Item não encontrado", false);

    private static CaseProductView? Product(CaseExpectationDoc? doc, Dictionary<Guid, CaseItemView> map) =>
        doc is null ? null : new CaseProductView(doc.ProductItemId is { } id ? Item(id, map) : null, doc.ProductPending);

    internal static CaseResultView ToView(CaseVerdict verdict, Dictionary<Guid, CaseItemView> map)
    {
        var scenario = verdict.Scenario;
        var hasPasted = (scenario.Expected ?? []).Count > 0;
        CaseExpectationDoc? expected = scenario.TestExpected;
        var comparison = verdict.Comparison;
        if (!scenario.IsTestCase && verdict.Actual is { } actual)
        {
            // Prévia da promoção (CA 1): o esperado é a lista que foi colada; sem ela, só o calculado.
            expected = hasPasted ? TestCaseComparer.FromPasted(scenario.Expected!, actual) : new CaseExpectationDoc(actual.ProductItemId, actual.ProductPending, [], actual.UnidentifiedPending);
            comparison = TestCaseComparer.Compare(expected, actual);
        }

        var rows = (comparison?.Rows ?? []).Select(r => new CaseRowView(Item(r.ItemId, map), r.ExpectedQuantity, r.ExpectedPending, r.CalculatedQuantity, r.CalculatedPending, r.Difference, r.Situation)).ToList();
        return new CaseResultView(scenario.Id ?? Guid.Empty, scenario.Name, scenario.IsTestCase, !scenario.IsTestCase, hasPasted, scenario.IsTestCase && verdict.Passed, verdict.Message, verdict.QuestionKey,
            verdict.Actual is { } a ? TestCaseComparer.Signature(a) : null, Product(expected, map), Product(verdict.Actual, map), expected?.UnidentifiedPending ?? 0, verdict.Actual?.UnidentifiedPending ?? 0,
            comparison?.EqualRows ?? 0, comparison?.DifferentRows ?? 0, rows);
    }
}
