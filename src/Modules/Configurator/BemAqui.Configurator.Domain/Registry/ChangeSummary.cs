namespace BemAqui.Configurator.Domain.Registry;

/// <summary>Quantos elementos de um tipo entraram, mudaram ou saíram numa gravação.</summary>
public sealed record Counts(int Added, int Changed, int Removed)
{
    public bool IsEmpty => Added + Changed + Removed == 0;
}

/// <summary>O que mudou numa tabela técnica: a tabela inteira (incluída ou excluída) ou só a estrutura e as linhas.</summary>
public sealed record TableChange(string Key, string Change, bool ColumnsChanged, Counts Rows);

/// <summary>
/// Resumo de uma gravação do rascunho (CA 37, revisão A-3): é o que a auditoria guarda no lugar do antes e do depois inteiros. <see cref="Act"/> diz o
/// que foi feito: <c>saved</c>, <c>validated</c> (constantes marcadas), <c>released</c> ou <c>revised</c>.
/// </summary>
public sealed record ChangeSummary(
    string Act,
    string? PreviousHash,
    string NewHash,
    Counts Questions,
    Counts Constants,
    IReadOnlyList<TableChange> Tables,
    IReadOnlyList<ValidatedConstant>? ValidatedConstants = null)
{
    /// <summary>Compara o antes e o depois, elemento a elemento pelo id estável (as tabelas, pela chave estável da tabela).</summary>
    public static ChangeSummary Between(DefinitionDoc before, IReadOnlyList<TableDoc> tablesBefore, DefinitionDoc after, IReadOnlyList<TableDoc> tablesAfter, string? previousHash, string newHash)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(tablesBefore);
        ArgumentNullException.ThrowIfNull(after);
        ArgumentNullException.ThrowIfNull(tablesAfter);
        var questions = Diff(before.Questions, after.Questions, q => q.Id, DefinitionHasher.Canonical);
        var constants = Diff(before.Constants, after.Constants, c => c.Id, DefinitionHasher.Canonical);
        var oldTables = tablesBefore.ToDictionary(t => t.Id!.Value);
        var changes = new List<TableChange>();
        foreach (var table in tablesAfter)
        {
            if (!oldTables.Remove(table.Id!.Value, out var old))
            {
                changes.Add(new TableChange(table.Key, "added", true, new Counts(table.Rows.Count, 0, 0)));
                continue;
            }

            var rows = DiffRows(old.Rows, table.Rows);
            var header = !string.Equals(DefinitionHasher.CanonicalHeader(old), DefinitionHasher.CanonicalHeader(table), StringComparison.Ordinal);
            if (header || !rows.IsEmpty)
            {
                changes.Add(new TableChange(table.Key, "changed", header, rows));
            }
        }

        changes.AddRange(oldTables.Values.Select(t => new TableChange(t.Key, "removed", true, new Counts(0, 0, t.Rows.Count))));
        return new ChangeSummary("saved", previousHash, newHash, questions, constants, changes);
    }

    private static Counts Diff<T>(IReadOnlyList<T> before, IReadOnlyList<T> after, Func<T, Guid?> id, Func<T, string> canonical)
    {
        var old = before.Where(b => id(b) is not null).ToDictionary(b => id(b)!.Value);
        int added = 0, changed = 0;
        foreach (var item in after)
        {
            if (id(item) is not { } key || !old.Remove(key, out var previous))
            {
                added++;
            }
            else if (!string.Equals(canonical(previous), canonical(item), StringComparison.Ordinal))
            {
                changed++;
            }
        }

        return new Counts(added, changed, old.Count);
    }

    /// <summary>Linhas não têm id: o que sobra de um lado e do outro, comparando como conjunto de linhas (cada igual casa uma vez), vira "alterada" par a par e o resto, incluída ou excluída.</summary>
    private static Counts DiffRows(IReadOnlyList<IReadOnlyList<string?>> before, IReadOnlyList<IReadOnlyList<string?>> after)
    {
        var pool = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var row in before)
        {
            var key = DefinitionHasher.CanonicalRow(row);
            pool[key] = pool.GetValueOrDefault(key) + 1;
        }

        var unmatchedNew = 0;
        foreach (var row in after)
        {
            var key = DefinitionHasher.CanonicalRow(row);
            if (pool.TryGetValue(key, out var left) && left > 0)
            {
                pool[key] = left - 1;
            }
            else
            {
                unmatchedNew++;
            }
        }

        var unmatchedOld = pool.Values.Sum();
        var changed = Math.Min(unmatchedNew, unmatchedOld);
        return new Counts(unmatchedNew - changed, changed, unmatchedOld - changed);
    }
}

/// <summary>Constante marcada como validada: chave e valor (o ato fica na auditoria com quem e quando, CA 18).</summary>
public sealed record ValidatedConstant(string Key, decimal? Value);
