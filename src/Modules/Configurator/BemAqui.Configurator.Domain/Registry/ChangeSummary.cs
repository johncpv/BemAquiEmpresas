namespace BemAqui.Configurator.Domain.Registry;

/// <summary>Resumo de um ato de caso de teste (CFG-02c CA 3): o cenário, quantas linhas mudaram e o hash do esperado antes e depois.</summary>
public sealed record TestCaseAudit(string Case, int LinesChanged, string? PreviousHash, string? NewHash);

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
    IReadOnlyList<ValidatedConstant>? ValidatedConstants = null,
    RuleChanges? Rules = null,
    ScenarioChanges? Scenarios = null)
{
    /// <summary>De onde veio o conteúdo, quando o ato é uma importação (CFG-02e): <c>file</c> ou <c>sample:{chave}</c>. A tela mostra o chip "Exemplo" até a primeira gravação feita pela pessoa.</summary>
    public string? Source { get; init; }

    /// <summary>O que um ato de caso de teste (CFG-02c) fez: promover, voltar a cenário ou gravar o resultado atual como esperado. Só o resumo: nunca o esperado inteiro.</summary>
    public TestCaseAudit? TestCase { get; init; }

    /// <summary>Quantos casos de teste passaram na liberação (CFG-02c CA 10).</summary>
    public int? TestCasesPassed { get; init; }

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
        return new ChangeSummary("saved", previousHash, newHash, questions, constants, changes, Rules: RuleChanges.Between(before, after), Scenarios: ScenarioChanges.Between(before.Scenarios, after.Scenarios));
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

/// <summary>Um cálculo, regra de material ou verificação incluído, alterado ou excluído, com o rótulo para a auditoria (CFG-02a CA 18).</summary>
public sealed record RuleChangeItem(string Kind, string Change, string Label);

/// <summary>Resumo das partes de regras numa gravação: contagens, a regra do Produto e o rótulo de cada elemento que mudou (até 50).</summary>
public sealed record RuleChanges(Counts Variables, Counts Lines, Counts Checks, string Product, IReadOnlyList<RuleChangeItem> Items)
{
    private const int MaxItems = 50;

    public static RuleChanges Between(DefinitionDoc before, DefinitionDoc after)
    {
        var items = new List<RuleChangeItem>();
        var variables = Diff(before.Variables, after.Variables, v => v.Id, DefinitionHasher.Canonical, v => v.Label, "variable", items);
        var lines = Diff(before.Lines, after.Lines, l => l.Id, DefinitionHasher.Canonical, LineLabel, "line", items);
        var checks = Diff(before.Checks, after.Checks, c => c.Id, DefinitionHasher.Canonical, c => c.Message, "check", items);
        var product = (before.ProductRule, after.ProductRule) switch
        {
            (null, null) => "none",
            (null, not null) => "added",
            (not null, null) => "removed",
            var (b, a) => DefinitionHasher.Canonical(b!) == DefinitionHasher.Canonical(a!) ? "unchanged" : "changed",
        };
        return new RuleChanges(variables, lines, checks, product, items);
    }

    private static string LineLabel(LineDoc line) => line.Item?.Phrase ?? line.Item?.RuleKind ?? "regra de material";

    private static Counts Diff<T>(IReadOnlyList<T> before, IReadOnlyList<T> after, Func<T, Guid?> id, Func<T, string> canonical, Func<T, string> label, string kind, List<RuleChangeItem> items)
    {
        var old = before.Where(b => id(b) is not null).ToDictionary(b => id(b)!.Value);
        int added = 0, changed = 0;
        foreach (var item in after)
        {
            if (id(item) is not { } key || !old.Remove(key, out var previous))
            {
                added++;
                Note(items, kind, "added", label(item));
            }
            else if (!string.Equals(canonical(previous), canonical(item), StringComparison.Ordinal))
            {
                changed++;
                Note(items, kind, "changed", label(item));
            }
        }

        foreach (var gone in old.Values)
        {
            Note(items, kind, "removed", label(gone));
        }

        return new Counts(added, changed, old.Count);
    }

    private static void Note(List<RuleChangeItem> items, string kind, string change, string label)
    {
        if (items.Count < MaxItems)
        {
            items.Add(new RuleChangeItem(kind, change, label.Length > 80 ? label[..80] : label));
        }
    }
}

/// <summary>
/// Cenários incluídos, alterados e excluídos numa gravação (CFG-02b CA 15): a auditoria guarda o resumo ("cenário incluído: {nome}"), nunca as
/// respostas nem a lista esperada. <c>null</c> quando nada mudou.
/// </summary>
public sealed record ScenarioChanges(Counts Counts, IReadOnlyList<RuleChangeItem> Items)
{
    private const int MaxItems = 50;

    public static ScenarioChanges? Between(IReadOnlyList<ScenarioDoc> before, IReadOnlyList<ScenarioDoc> after)
    {
        var old = before.Where(b => b.Id is not null).ToDictionary(b => b.Id!.Value);
        var items = new List<RuleChangeItem>();
        int added = 0, changed = 0;
        foreach (var scenario in after)
        {
            if (scenario.Id is not { } id || !old.Remove(id, out var previous))
            {
                added++;
                Note(items, "added", scenario.Name);
            }
            else if (!string.Equals(Canonical(previous), Canonical(scenario), StringComparison.Ordinal))
            {
                changed++;
                Note(items, "changed", scenario.Name);
            }
        }

        foreach (var gone in old.Values)
        {
            Note(items, "removed", gone.Name);
        }

        var counts = new Counts(added, changed, old.Count);
        return counts.IsEmpty ? null : new ScenarioChanges(counts, items);
    }

    private static string Canonical(ScenarioDoc s) =>
        string.Join('|', s.Name, s.Notes ?? string.Empty, s.IsTestCase ? "caso" : "cenario",
            string.Join(',', (s.Answers ?? []).OrderBy(a => a.Key, StringComparer.Ordinal).Select(a => a.Key + "=" + a.Value)),
            string.Join(',', (s.Expected ?? []).OrderBy(e => e.ItemId).Select(e => e.ItemId + "=" + Engine.Numbers.Format(e.Quantity))));

    private static void Note(List<RuleChangeItem> items, string change, string label)
    {
        if (items.Count < MaxItems)
        {
            items.Add(new RuleChangeItem("scenario", change, label.Length > 80 ? label[..80] : label));
        }
    }
}
