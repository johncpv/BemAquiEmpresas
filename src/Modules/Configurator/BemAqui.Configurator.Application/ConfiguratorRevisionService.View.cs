using BemAqui.Configurator.Domain.Engine;
using BemAqui.Configurator.Domain.Registry;
using BemAqui.Inventory.Contracts;

namespace BemAqui.Configurator.Application;

public sealed partial class ConfiguratorRevisionService
{
    /// <summary>A revisão como a tela a lê: documento, tabelas na ordem da chave, nomes de quem validou e liberou, itens das células e a faixa de saúde.</summary>
    private async Task<RevisionView> ViewAsync(ConfiguratorRevision revision, List<ConfiguratorTable> tables, CancellationToken cancellationToken)
    {
        var docs = tables.Select(ToDoc).OrderBy(t => t.Key, StringComparer.Ordinal).ToList();
        var itemMap = await ItemsByIdAsync(ItemIdsOf(docs), cancellationToken);
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var userId in revision.Definition.Constants.Select(c => c.ValidatedBy).Append(revision.ReleasedBy).Where(u => u is not null).Select(u => u!.Value).Distinct())
        {
            if (await users.DisplayNameAsync(userId, cancellationToken) is { } name)
            {
                names[userId.ToString("D")] = name;
            }
        }

        var labels = itemMap.Values.OrderBy(i => i.Code, StringComparer.Ordinal).Select(i => new ItemLabel(i.Id, i.Code, i.Name, i.IsActive && !i.IsDeleted)).ToList();
        return new RevisionView(revision.Id, revision.ConfiguratorId, revision.Revision, revision.Status, !revision.IsDraft, revision.Definition, docs, revision.DefinitionHash,
            revision.ReleasedAt, revision.ReleasedBy is { } by ? names.GetValueOrDefault(by.ToString("D")) : null, revision.UpdatedAt, revision.Version, names, labels, Health(revision.Definition, docs, itemMap));
    }

    private static RevisionHealth Health(DefinitionDoc definition, List<TableDoc> tables, Dictionary<Guid, ItemSummary> itemMap)
    {
        var emptyCells = 0;
        foreach (var table in tables)
        {
            for (var c = 0; c < table.Columns.Count; c++)
            {
                if (table.Columns[c].Role == ColumnRole.Value)
                {
                    emptyCells += table.Rows.Count(row => c < row.Count && row[c] is null);
                }
            }
        }

        var inactive = ItemIdsOf(tables).Count(id => !itemMap.TryGetValue(id, out var item) || !item.IsActive || item.IsDeleted);
        return new RevisionHealth(definition.Questions.Count, definition.Constants.Count,
            definition.Constants.Count(c => c.Value is not null && c.ValidationStatus == ValidationStatus.ToValidate), definition.Constants.Count(c => c.Value is null),
            tables.Count, emptyCells, inactive);
    }

    /// <summary>
    /// Checagem completa do motor sobre a definição inteira (ciclos, tipos, limites, chaves repetidas entre perguntas, constantes e cálculos, tabelas e
    /// itens), sempre que se grava. Os problemas voltam por campo (<c>questions[i]</c>, <c>constants[i]</c>, <c>tables[i]</c>) ou em <c>definition</c>.
    /// </summary>
    private static void CheckEngine(DefinitionDoc definition, List<TableDoc> tables, Dictionary<Guid, ItemSummary> itemMap, bool forRelease, ValidationBag bag, IReadOnlyList<TableDoc>? incoming)
    {
        var engine = DefinitionMapper.ToEngine(definition, tables, id => itemMap.TryGetValue(id, out var item) && !item.IsDeleted ? item.Code : null);
        var known = itemMap.Values.Where(i => !i.IsDeleted).GroupBy(i => i.Code, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => new ItemInfo(g.First().Id, g.First().Code, g.First().IsActive, g.First().UnitId), StringComparer.Ordinal);
        var check = ConfiguratorEngine.Check(engine, new Snapshot(known), new CheckOptions(forRelease));
        foreach (var issue in check.Errors)
        {
            var location = issue.Location;
            var path = location.Kind switch
            {
                LocationKind.Question when definition.Questions.ToList().FindIndex(q => q.Key == location.Key) is var q and >= 0 => $"questions[{q}]",
                LocationKind.Constant when definition.Constants.ToList().FindIndex(c => c.Key == location.Key) is var c and >= 0 => $"constants[{c}]",
                LocationKind.Table when incoming?.ToList().FindIndex(t => t.Key == location.Key) is { } t and >= 0 => $"tables[{t}]",
                LocationKind.Table => "tables",
                _ => "definition",
            };
            bag.Add(path, path is "definition" or "tables" ? $"{Capital(location.ToString())}: {issue.Message}" : issue.Message);
        }
    }

    private static string Capital(string text) => text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];

    private sealed class Snapshot(IReadOnlyDictionary<string, ItemInfo> byCode) : IItemLookup
    {
        public ItemInfo? Find(string code) => byCode.GetValueOrDefault(code);
    }
}
