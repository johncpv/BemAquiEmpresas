using BemAqui.Configurator.Domain.Engine;
using BemAqui.Configurator.Domain.Registry;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Configurator.Application;

public sealed partial class ConfiguratorRevisionService
{
    internal static Error RevisionNotFound() => Error.NotFound("revision_not_found", "Revisão não encontrada neste configurador.");

    /// <summary>
    /// Comparar duas revisões do mesmo configurador (CFG-02d CA 10 a 12). As duas precisam ser do configurador da URL (e do tenant): outra, de outro configurador ou
    /// inexistente é 404 <c>revision_not_found</c>, sem dizer qual. Só o conteúdo das regras; nunca custo.
    /// </summary>
    public async Task<Result<RevisionCompareView>> CompareAsync(Guid configuratorId, Guid fromRevisionId, Guid toRevisionId, CancellationToken cancellationToken = default)
    {
        if (!await db.Configurators.AnyAsync(c => c.Id == configuratorId, cancellationToken))
        {
            return ConfiguratorRules.NotFound();
        }

        var revisions = await db.ConfiguratorRevisions.AsNoTracking().Where(r => r.ConfiguratorId == configuratorId && (r.Id == fromRevisionId || r.Id == toRevisionId)).ToListAsync(cancellationToken);
        var from = revisions.FirstOrDefault(r => r.Id == fromRevisionId);
        var to = revisions.FirstOrDefault(r => r.Id == toRevisionId);
        if (from is null || to is null)
        {
            return RevisionNotFound();
        }

        var fromTables = await TablesOfAsync(from.Id, cancellationToken);
        var toTables = from.Id == to.Id ? fromTables : await TablesOfAsync(to.Id, cancellationToken);
        var comparison = await CompareDocumentsAsync(from, fromTables, to, toTables, cancellationToken);
        return new RevisionCompareView(from.Id, from.Revision, to.Id, to.Revision, comparison);
    }

    private async Task<List<TableDoc>> TablesOfAsync(Guid revisionId, CancellationToken cancellationToken) =>
        (await db.ConfiguratorTables.AsNoTracking().Where(t => t.RevisionId == revisionId).ToListAsync(cancellationToken)).Select(ToDoc).OrderBy(t => t.Key, StringComparer.Ordinal).ToList();

    private async Task<RevisionComparison> CompareDocumentsAsync(ConfiguratorRevision from, List<TableDoc> fromTables, ConfiguratorRevision to, List<TableDoc> toTables, CancellationToken cancellationToken)
    {
        var ids = ItemIdsOf(fromTables).Concat(ItemIdsOf(toTables)).ToHashSet();
        var map = await ItemsByIdAsync(ids, cancellationToken);
        return RevisionComparer.Compare(from.Definition, fromTables, to.Definition, toTables, id => map.TryGetValue(id, out var item) ? $"{item.Code} · {item.Name}" : null);
    }

    /// <summary>
    /// A prévia do "Renomear" (CFG-02d CA 9): para as chaves que a pessoa trocou (valor pelo id), as fórmulas livres gravadas que usam a chave antiga, com o antes e o
    /// depois. Roda sobre a revisão gravada e não grava nada; a reescrita vai no salvar, com <c>rewriteFormulas</c>.
    /// </summary>
    public async Task<Result<RenamePreview>> PreviewRenameAsync(Guid configuratorId, Guid revisionId, RenamePreviewInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var revision = await db.ConfiguratorRevisions.AsNoTracking().FirstOrDefaultAsync(r => r.Id == revisionId && r.ConfiguratorId == configuratorId, cancellationToken);
        if (revision is null || !await db.Configurators.AnyAsync(c => c.Id == configuratorId, cancellationToken))
        {
            return ConfiguratorRules.NotFound();
        }

        var definition = revision.Definition;
        var current = definition.Questions.Select(q => (q.Id, q.Key)).Concat(definition.Constants.Select(c => (c.Id, c.Key))).Concat(definition.Variables.Select(v => (v.Id, v.Key)))
            .Where(x => x.Id is not null).GroupBy(x => x.Id!.Value).ToDictionary(g => g.Key, g => g.First().Key);
        var items = new List<RenameItem>();
        foreach (var request in (input.Renames ?? []).Take(RegistryLimits.MaxErrors))
        {
            if (request?.NewKey is { } newKey && Names.IsValidKey(newKey) && current.TryGetValue(request.Id, out var oldKey) && !string.Equals(oldKey, newKey, StringComparison.Ordinal)
                && items.All(i => i.Id != request.Id))
            {
                items.Add(new RenameItem(request.Id, oldKey, newKey));
            }
        }

        var map = items.ToDictionary(i => i.OldKey, i => i.NewKey, StringComparer.Ordinal);
        // Troca cruzada ou em cadeia: o mesmo aviso que a gravação devolve, sem a lista (a gravação vai recusar).
        return FormulaRenamer.Conflict(map) is { } tangled ? new RenamePreview(items, [], tangled) : new RenamePreview(items, FormulaRenamer.Apply(definition, map).Rewritten, null);
    }

    /// <summary>As contagens da comparação com a revisão liberada que esta vai substituir (CA 13), ou <c>null</c> na primeira liberação.</summary>
    private async Task<ReleaseChanges?> ChangesSinceReleasedAsync(ConfiguratorRevision revision, List<TableDoc> tables, CancellationToken cancellationToken)
    {
        var previous = await db.ConfiguratorRevisions.AsNoTracking().FirstOrDefaultAsync(r => r.ConfiguratorId == revision.ConfiguratorId && r.Status == RevisionStatus.Released && r.Id != revision.Id, cancellationToken);
        if (previous is null)
        {
            return null;
        }

        var comparison = await CompareDocumentsAsync(previous, await TablesOfAsync(previous.Id, cancellationToken), revision, tables, cancellationToken);
        return new ReleaseChanges(previous.Revision, comparison.Added, comparison.Removed, comparison.Changed);
    }
}
