using System.Text.Json;
using BemAqui.Configurator.Domain.Registry;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Configurator.Application;

public sealed partial class ConfiguratorRevisionService
{
    public const string ResultChangedCode = "test_case_result_changed";

    /// <summary>
    /// "Promover a caso de teste" (CFG-02c CA 1 e 2): o servidor calcula o cenário de novo (o resultado mostrado na tela não é aceito do cliente) e só grava se a
    /// assinatura do calculado for a que a pessoa viu. Com lista colada que difere do calculado, a pessoa escolhe qual vale (<c>pasted</c> ou <c>calculated</c>):
    /// não há promoção silenciosa. Fica na auditoria com o cenário, as linhas e o hash do esperado.
    /// </summary>
    public async Task<Result<RevisionView>> PromoteTestCaseAsync(Guid configuratorId, Guid revisionId, Guid scenarioId, PromoteCaseInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var loaded = await LoadDraftAsync(configuratorId, revisionId, input.Version, cancellationToken);
        if (loaded.IsFailure)
        {
            return loaded.Error!;
        }

        var revision = loaded.Value;
        if (revision.Definition.Scenarios.FirstOrDefault(s => s.Id == scenarioId) is not { } scenario)
        {
            return ConfiguratorTestCaseService.CaseNotFound();
        }

        if (scenario.IsTestCase)
        {
            return Error.Conflict("already_test_case", "Este cenário já é um caso de teste.");
        }

        var source = input.Source?.Trim();
        if (source is not (null or "" or "pasted" or "calculated"))
        {
            return ConfiguratorRules.Invalid("source", "Escolha \"a lista que colei\" ou \"o resultado calculado agora\".");
        }

        var calculated = await testCases.CalculateAsync(revision, scenario, cancellationToken);
        if (calculated.IsFailure)
        {
            return calculated.Error!;
        }

        if (calculated.Value.Actual is not { } actual)
        {
            return ConfiguratorRules.Invalid("scenario", calculated.Value.Message ?? ConfiguratorTestCaseRunner.ObsoleteMessage + ".");
        }

        if (!string.Equals(TestCaseComparer.Signature(actual), input.Signature, StringComparison.Ordinal))
        {
            return Error.Conflict(ResultChangedCode, "O resultado calculado mudou desde que você o conferiu. Confira de novo.");
        }

        var pasted = scenario.Expected ?? [];
        var expectation = actual;
        if (pasted.Count > 0)
        {
            var asPasted = TestCaseComparer.FromPasted(pasted, actual);
            var equal = TestCaseComparer.Compare(asPasted, actual).Passed;
            if (string.IsNullOrEmpty(source) && !equal)
            {
                return ConfiguratorRules.Invalid("source", "A lista que você colou é diferente do resultado calculado. Escolha qual vale como esperado.");
            }

            expectation = source == "pasted" ? asPasted : actual;
        }
        else if (source == "pasted")
        {
            return ConfiguratorRules.Invalid("source", "Este cenário não tem lista colada. Use o resultado calculado agora.");
        }

        var promoted = scenario with { IsTestCase = true, TestExpected = expectation, CheckedBy = currentUser.UserId, CheckedAt = clock.GetUtcNow() };
        return await ReplaceScenarioAsync(revision, promoted, "test_case_promoted", new TestCaseAudit(scenario.Name, expectation.Lines.Count, null, TestCaseComparer.Signature(expectation)), input.Version, cancellationToken);
    }

    /// <summary>"Gravar o resultado atual como esperado" (CA 3): a pessoa viu a diferença (assinatura do calculado) e confirmou; o servidor recalcula e só então troca.</summary>
    public async Task<Result<RevisionView>> AcceptCurrentResultAsync(Guid configuratorId, Guid revisionId, Guid scenarioId, AcceptCaseInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var loaded = await LoadDraftAsync(configuratorId, revisionId, input.Version, cancellationToken);
        if (loaded.IsFailure)
        {
            return loaded.Error!;
        }

        var revision = loaded.Value;
        if (revision.Definition.Scenarios.FirstOrDefault(s => s.Id == scenarioId && s.IsTestCase) is not { } scenario)
        {
            return ConfiguratorTestCaseService.CaseNotFound();
        }

        var calculated = await testCases.CalculateAsync(revision, scenario, cancellationToken);
        if (calculated.IsFailure)
        {
            return calculated.Error!;
        }

        if (calculated.Value.Actual is not { } actual)
        {
            return ConfiguratorRules.Invalid("scenario", calculated.Value.Message ?? ConfiguratorTestCaseRunner.ObsoleteMessage + ".");
        }

        if (!string.Equals(TestCaseComparer.Signature(actual), input.Signature, StringComparison.Ordinal))
        {
            return Error.Conflict(ResultChangedCode, "O resultado calculado mudou desde que você o conferiu. Confira de novo.");
        }

        var before = scenario.TestExpected;
        var previousHash = before is null ? null : TestCaseComparer.Signature(before);
        var newHash = TestCaseComparer.Signature(actual);
        if (string.Equals(previousHash, newHash, StringComparison.Ordinal))
        {
            return await GetAsync(configuratorId, revisionId, cancellationToken);
        }

        var changed = before is null ? actual.Lines.Count : TestCaseComparer.Compare(before, actual).DifferentRows;
        var updated = scenario with { TestExpected = actual, CheckedBy = currentUser.UserId, CheckedAt = clock.GetUtcNow() };
        return await ReplaceScenarioAsync(revision, updated, "test_case_accepted", new TestCaseAudit(scenario.Name, changed, previousHash, newHash), input.Version, cancellationToken);
    }

    /// <summary>"Voltar a cenário" (CA 4): deixa de travar a liberação e mantém as respostas e a lista colada; só o esperado conferido sai.</summary>
    public async Task<Result<RevisionView>> DemoteTestCaseAsync(Guid configuratorId, Guid revisionId, Guid scenarioId, VersionInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var loaded = await LoadDraftAsync(configuratorId, revisionId, input.Version, cancellationToken);
        if (loaded.IsFailure)
        {
            return loaded.Error!;
        }

        var revision = loaded.Value;
        if (revision.Definition.Scenarios.FirstOrDefault(s => s.Id == scenarioId && s.IsTestCase) is not { } scenario)
        {
            return ConfiguratorTestCaseService.CaseNotFound();
        }

        var previousHash = scenario.TestExpected is { } expected ? TestCaseComparer.Signature(expected) : null;
        var demoted = scenario with { IsTestCase = false, TestExpected = null, CheckedBy = null, CheckedAt = null };
        return await ReplaceScenarioAsync(revision, demoted, "test_case_demoted", new TestCaseAudit(scenario.Name, 0, previousHash, null), input.Version, cancellationToken);
    }

    /// <summary>Troca um cenário no rascunho (o hash do conteúdo não muda: cenário fica fora dele) e grava o resumo do ato na auditoria da revisão.</summary>
    private async Task<Result<RevisionView>> ReplaceScenarioAsync(ConfiguratorRevision revision, ScenarioDoc replacement, string act, TestCaseAudit audit, uint version, CancellationToken cancellationToken)
    {
        var scenarios = revision.Definition.Scenarios.Select(s => s.Id == replacement.Id ? replacement : s).ToList();
        var definition = revision.Definition with { Scenarios = scenarios };
        var tables = await db.ConfiguratorTables.Where(t => t.RevisionId == revision.Id).ToListAsync(cancellationToken);
        var hash = DefinitionHasher.Compute(definition, tables.Select(ToDoc));
        var summary = new ChangeSummary(act, revision.DefinitionHash, hash, new Counts(0, 0, 0), new Counts(0, 0, 0), [],
            Scenarios: new ScenarioChanges(new Counts(0, 1, 0), [new RuleChangeItem("scenario", "changed", replacement.Name.Length > 80 ? replacement.Name[..80] : replacement.Name)])) { TestCase = audit };
        db.Entry(revision).Property(r => r.Version).OriginalValue = version;
        revision.Replace(definition, hash, tables.Count, JsonSerializer.Serialize(summary, Json), clock.GetUtcNow(), currentUser.UserId);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return ConfiguratorRules.Stale();
        }

        return await ViewAsync(revision, tables, cancellationToken);
    }
}
