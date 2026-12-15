using System.Text.Json;
using BemAqui.Configurator.Domain.Engine;
using BemAqui.Configurator.Domain.Registry;
using BemAqui.Inventory.Contracts;

namespace BemAqui.Configurator.Application;

public sealed partial class ConfiguratorRevisionService
{
    /// <summary>A revisão como a tela a lê: documento, tabelas na ordem da chave, nomes de quem validou e liberou, itens das células e das regras, a faixa de saúde e as dependências.</summary>
    private async Task<RevisionView> ViewAsync(ConfiguratorRevision revision, List<ConfiguratorTable> tables, CancellationToken cancellationToken)
    {
        var docs = tables.Select(ToDoc).OrderBy(t => t.Key, StringComparer.Ordinal).ToList();
        var itemMap = await ItemsByIdAsync(ItemIdsOf(docs).Concat(RuleItemIds(revision.Definition)).ToHashSet(), cancellationToken);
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
            revision.ReleasedAt, revision.ReleasedBy is { } by ? names.GetValueOrDefault(by.ToString("D")) : null, revision.UpdatedAt, revision.Version, names, labels,
            Health(revision.Definition, docs, ItemIdsOf(docs).ToHashSet(), itemMap), RuleInsightsBuilder.Build(revision.Definition, docs), OriginOf(revision), revision.TestCasesPassed);
    }

    /// <summary>"sample" ou "file" enquanto o rascunho é o que a importação gravou e ninguém salvou depois (a gravação seguinte troca o resumo e o chip some).</summary>
    private static string? OriginOf(ConfiguratorRevision revision)
    {
        if (!revision.IsDraft || revision.LastChangeSummary is not { } summary)
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(summary);
            var root = document.RootElement;
            if (root.TryGetProperty("act", out var act) && act.GetString() == "imported")
            {
                return root.TryGetProperty("source", out var source) && source.GetString() is { } text && text.StartsWith("sample:", StringComparison.Ordinal) ? "sample" : "file";
            }
        }
        catch (JsonException)
        {
            return null;
        }

        return null;
    }

    private static RevisionHealth Health(DefinitionDoc definition, List<TableDoc> tables, IReadOnlySet<Guid> tableItemIds, Dictionary<Guid, ItemSummary> itemMap)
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

        var inactive = tableItemIds.Count(id => !itemMap.TryGetValue(id, out var item) || !item.IsActive || item.IsDeleted);
        var ruleErrors = definition.Variables.Count(v => v.HasIssues) + (definition.ProductRule?.HasIssues == true ? 1 : 0) + definition.Lines.Count(l => l.HasIssues)
            + definition.Checks.Count(c => c.HasIssues);
        return new RevisionHealth(definition.Questions.Count, definition.Constants.Count,
            definition.Constants.Count(c => c.Value is not null && c.ValidationStatus == ValidationStatus.ToValidate), definition.Constants.Count(c => c.Value is null),
            tables.Count, emptyCells, inactive, definition.Variables.Count, definition.ProductRule is not null, definition.Lines.Count, ruleErrors, definition.Checks.Count, definition.Scenarios.Count(s => s.IsTestCase), definition.Scenarios.Count);
    }

    /// <summary>
    /// Leva os erros da conferência que não são de uma regra (pergunta, constante técnica, tabela e definição) para o campo certo da resposta 422
    /// (<c>questions[i]</c>, <c>constants[i]</c>, <c>tables[i]</c> ou <c>definition</c>). Os de regra já estão gravados nela como "Com erro".
    /// </summary>
    private static void AddEngineIssues(DefinitionDoc definition, IEnumerable<DefinitionIssue> issues, IReadOnlyList<TableDoc>? incoming, ValidationBag bag)
    {
        foreach (var issue in issues)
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
}
