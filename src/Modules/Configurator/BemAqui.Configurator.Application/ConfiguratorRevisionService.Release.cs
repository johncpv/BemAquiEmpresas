using System.Text.Json;
using BemAqui.BuildingBlocks.Persistence;
using BemAqui.Configurator.Contracts;
using BemAqui.Configurator.Domain.Engine;
using BemAqui.Configurator.Domain.Registry;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Configurator.Application;

public sealed partial class ConfiguratorRevisionService
{
    /// <summary>A confirmação de "Liberar revisão" (CA 28): o resumo, o que impede a liberação e o texto completo do aviso de responsabilidade.</summary>
    public async Task<Result<ReleasePreview>> PreviewReleaseAsync(Guid configuratorId, Guid revisionId, CancellationToken cancellationToken = default)
    {
        var revision = await db.ConfiguratorRevisions.AsNoTracking().FirstOrDefaultAsync(r => r.Id == revisionId && r.ConfiguratorId == configuratorId, cancellationToken);
        var configurator = await db.Configurators.AsNoTracking().FirstOrDefaultAsync(c => c.Id == configuratorId, cancellationToken);
        if (revision is null || configurator is null)
        {
            return ConfiguratorRules.NotFound();
        }

        if (!revision.IsDraft)
        {
            return ConfiguratorRules.NotDraft();
        }

        var tables = (await db.ConfiguratorTables.AsNoTracking().Where(t => t.RevisionId == revisionId).ToListAsync(cancellationToken)).Select(ToDoc).OrderBy(t => t.Key, StringComparer.Ordinal).ToList();
        var itemMap = await ItemsByIdAsync(ItemIdsOf(tables), cancellationToken);
        var (evaluation, unassigned) = await EvaluateAsync(revision.Definition, tables, cancellationToken);
        var health = Health(revision.Definition, tables, ItemIdsOf(tables), itemMap);
        var findings = new List<ReleaseFinding>();
        if (revision.Definition.Questions.Count == 0)
        {
            findings.Add(new ReleaseFinding("perguntas", null, "Inclua ao menos uma pergunta antes de liberar a revisão.", "questions_missing"));
        }

        findings.AddRange(evaluation.Findings);
        var problems = findings.Select(f => f.Message).Distinct().Take(20).ToList();

        return new ReleasePreview(revision.Revision, health.Questions, health.ConstantsToValidate, health.ConstantsEmpty, health.InactiveItems, problems.Count == 0, problems,
            configurator.ResponsibilityNotice, findings.Take(50).ToList(), evaluation.Warnings);
    }

    /// <summary>
    /// "Liberar revisão" (CA 28 a 30): exige ao menos uma pergunta, nenhum erro de validação e todo item referido ativo. Na mesma transação a revisão
    /// vira <c>Released</c> (com quem e quando, o hash e a versão do motor), a liberada anterior vira <c>Superseded</c> e o evento vai para o outbox.
    /// Duas liberações ao mesmo tempo: uma grava, a outra recebe 409 (versão e índice único). O 2FA recente é da rota.
    /// </summary>
    public async Task<Result<RevisionView>> ReleaseAsync(Guid configuratorId, Guid revisionId, VersionInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var loaded = await LoadDraftAsync(configuratorId, revisionId, input.Version, cancellationToken);
        if (loaded.IsFailure)
        {
            return loaded.Error!;
        }

        var revision = loaded.Value;
        var configurator = await db.Configurators.AsNoTracking().FirstOrDefaultAsync(c => c.Id == configuratorId, cancellationToken);
        if (configurator is null)
        {
            return ConfiguratorRules.NotFound();
        }

        var tableRows = await db.ConfiguratorTables.Where(t => t.RevisionId == revisionId).ToListAsync(cancellationToken);
        var tables = tableRows.Select(ToDoc).OrderBy(t => t.Key, StringComparer.Ordinal).ToList();
        var bag = new ValidationBag();
        await CheckForReleaseAsync(revision.Definition, tables, bag, cancellationToken);
        if (!bag.IsEmpty)
        {
            return Invalid(bag);
        }

        var hash = DefinitionHasher.Compute(revision.Definition, tables);
        var summary = JsonSerializer.Serialize(new ChangeSummary("released", revision.DefinitionHash, hash, new Counts(0, 0, 0), new Counts(0, 0, 0), []), Json);
        var previous = await db.ConfiguratorRevisions.FirstOrDefaultAsync(r => r.ConfiguratorId == configuratorId && r.Status == RevisionStatus.Released && r.Id != revisionId, cancellationToken);
        var now = clock.GetUtcNow();
        try
        {
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            db.Entry(revision).Property(r => r.Version).OriginalValue = input.Version;
            if (previous is not null)
            {
                previous.Supersede(now, currentUser.UserId);
                await db.SaveChangesAsync(cancellationToken);
            }

            revision.Release(hash, EngineLimits.EngineVersion, summary, configurator.ResponsibilityNotice, now, currentUser.UserId);
            events.Publish(new ConfiguratorRevisionReleased(configuratorId, revision.Id, revision.Revision, hash));
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (ex is DbUpdateConcurrencyException || DbErrors.IsUniqueViolation(ex, ConfiguratorRules.ReleasedIndex))
        {
            return Error.Conflict("concurrency_conflict", "Outra revisão deste configurador foi liberada ou alterada agora. Recarregue.");
        }

        return await ViewAsync(revision, tableRows, cancellationToken);
    }

    /// <summary>
    /// As exigências da liberação: ao menos uma pergunta, a checagem completa do motor com a regra "item ativo" e a perda divergente ligadas, e as exigências
    /// de regras da CFG-02a (CA 14): nenhuma regra "Com erro", Produto, regras de material, tipo e unidade dos itens possíveis.
    /// </summary>
    private async Task CheckForReleaseAsync(DefinitionDoc definition, List<TableDoc> tables, ValidationBag bag, CancellationToken cancellationToken)
    {
        if (definition.Questions.Count == 0)
        {
            bag.Add("questions", "Inclua ao menos uma pergunta antes de liberar a revisão.");
        }

        var (evaluation, unassigned) = await EvaluateAsync(definition, tables, cancellationToken);
        AddEngineIssues(definition, unassigned, null, bag);
        foreach (var finding in evaluation.Findings.Where(f => f.Tab != "definicao"))
        {
            bag.Add(finding.Tab switch { "calculos" => "variables", "produto" => "productRule", "regras" => "lines", "verificacoes" => "checks", _ => "definition" }, finding.Message);
        }
    }

    private async Task<(ReleaseEvaluation Evaluation, IReadOnlyList<DefinitionIssue> Unassigned)> EvaluateAsync(DefinitionDoc definition, List<TableDoc> tables, CancellationToken cancellationToken)
    {
        var kit = await LoadKitAsync(definition, tables, cancellationToken);
        var checkedResult = RuleAssembler.Check(definition, tables, kit.Items, forRelease: true);
        return (ReleaseRules.Evaluate(checkedResult.Definition, checkedResult.Unassigned, tables, kit.Items, kit.Units), checkedResult.Unassigned);
    }
}
