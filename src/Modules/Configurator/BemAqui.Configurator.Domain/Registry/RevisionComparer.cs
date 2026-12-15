using System.Text.Json;
using BemAqui.Configurator.Domain.Engine;

namespace BemAqui.Configurator.Domain.Registry;

/// <summary>
/// Uma mudança entre duas revisões, em frase legível. <see cref="Kind"/> é <c>added</c>, <c>removed</c> ou <c>changed</c>; <see cref="Element"/> é o tipo do
/// elemento (<c>question</c>, <c>constant</c>, <c>table</c>, <c>variable</c>, <c>product</c>, <c>line</c>, <c>check</c> ou <c>scenario</c>) e <see cref="ElementId"/>,
/// o id estável dele (para o atalho da tela).
/// </summary>
public sealed record ComparisonChange(string Kind, string Element, Guid? ElementId, string Text);

public sealed record ComparisonSection(string Key, string Title, IReadOnlyList<ComparisonChange> Changes);

/// <summary>O que entrou, saiu e mudou entre duas revisões, por seção (CFG-02d CA 10). <see cref="Truncated"/> avisa que uma seção passou do teto de frases.</summary>
public sealed record RevisionComparison(IReadOnlyList<ComparisonSection> Sections, int Added, int Removed, int Changed, bool Truncated)
{
    public bool IsEmpty => Added + Removed + Changed == 0;
}

/// <summary>
/// Compara dois documentos de definição e as tabelas técnicas de duas revisões (CFG-02d CA 10 e 11). Os elementos são casados pelo <b>id estável</b>
/// (revisão A-1 e A-2), então renomear não aparece como "saiu e entrou". Regra pronta é comparada pelos campos do formulário e pela versão do tipo,
/// e mostrada pela frase; fórmula livre é comparada pelo texto. Só o conteúdo de regra: nunca custo, preço ou saldo.
/// </summary>
public static class RevisionComparer
{
    /// <summary>Teto de frases por seção e de frases de linha por tabela: o resto vira "e mais N alterações".</summary>
    public const int MaxChangesPerSection = 200;

    private const int MaxRowChangesPerTable = 30;
    private const string FreeKind = "Free";

    public static RevisionComparison Compare(DefinitionDoc before, IReadOnlyList<TableDoc> tablesBefore, DefinitionDoc after, IReadOnlyList<TableDoc> tablesAfter, Func<Guid, string?>? itemLabel = null)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(tablesBefore);
        ArgumentNullException.ThrowIfNull(after);
        ArgumentNullException.ThrowIfNull(tablesAfter);
        var labelOf = itemLabel ?? (_ => null);
        var sections = new List<ComparisonSection>
        {
            Section("questions", "Perguntas", Questions(before, after)),
            Section("constants", "Constantes técnicas", Constants(before, after)),
            Section("tables", "Tabelas", Tables(tablesBefore, tablesAfter, labelOf)),
            Section("variables", "Cálculos", Variables(before, after)),
            Section("product", "Regra do Produto", Product(before, after)),
            Section("lines", "Regras de material", Lines(before, after)),
            Section("checks", "Verificações", Checks(before, after)),
            Section("scenarios", "Cenários", Scenarios(before, after, labelOf)),
        };
        var truncated = sections.Any(s => s.Changes.Count > MaxChangesPerSection);
        sections = sections.Select(s => s.Changes.Count > MaxChangesPerSection
            ? s with { Changes = [.. s.Changes.Take(MaxChangesPerSection), new ComparisonChange("changed", "more", null, $"e mais {s.Changes.Count - MaxChangesPerSection} alterações nesta seção")] }
            : s).ToList();
        var all = sections.SelectMany(s => s.Changes).Where(c => c.Element != "more").ToList();
        return new RevisionComparison(sections, all.Count(c => c.Kind == "added"), all.Count(c => c.Kind == "removed"), all.Count(c => c.Kind == "changed"), truncated);
    }

    private static ComparisonSection Section(string key, string title, List<ComparisonChange> changes) => new(key, title, changes);

    // ---- casamento pelo id ----

    private static List<ComparisonChange> Match<T>(IReadOnlyList<T> before, IReadOnlyList<T> after, Func<T, Guid?> id, string element, Func<T, string> describe, Func<T, T, string?> diff, string addedVerb, string removedVerb)
    {
        var result = new List<ComparisonChange>();
        var old = new Dictionary<Guid, T>();
        foreach (var item in before.Where(b => id(b) is not null))
        {
            old.TryAdd(id(item)!.Value, item);
        }

        var seen = new HashSet<Guid>();
        foreach (var item in after)
        {
            if (id(item) is not { } key)
            {
                continue;
            }

            seen.Add(key);
            if (!old.TryGetValue(key, out var previous))
            {
                result.Add(new ComparisonChange("added", element, key, $"{addedVerb} {describe(item)}."));
            }
            else if (diff(previous, item) is { } text)
            {
                result.Add(new ComparisonChange("changed", element, key, $"{Capital(describe(item))}: {text}."));
            }
        }

        result.AddRange(old.Where(o => !seen.Contains(o.Key)).Select(o => new ComparisonChange("removed", element, o.Key, $"{removedVerb} {describe(o.Value)}.")));
        return result;
    }

    // ---- perguntas e constantes ----

    private static List<ComparisonChange> Questions(DefinitionDoc before, DefinitionDoc after) => Match(before.Questions, after.Questions, q => q.Id, "question",
        q => $"a pergunta \"{Name(q.Label, q.Key)}\"", QuestionDiff, "Entrou", "Saiu");

    private static string? QuestionDiff(QuestionDoc a, QuestionDoc b)
    {
        var list = new List<string>();
        Field(list, "rótulo", a.Label, b.Label);
        Field(list, "chave", a.Key, b.Key);
        Field(list, "tipo", QuestionKindName(a.Kind), QuestionKindName(b.Kind));
        Field(list, "unidade", a.UnitLabel, b.UnitLabel);
        Field(list, "obrigatória", YesNo(a.IsRequired), YesNo(b.IsRequired));
        Field(list, "mínimo", Number(a.Min), Number(b.Min));
        Field(list, "máximo", Number(a.Max), Number(b.Max));
        var oldOptions = (a.Options ?? []).Select(o => o.Value).ToList();
        var newOptions = (b.Options ?? []).Select(o => o.Value).ToList();
        if (newOptions.Except(oldOptions, StringComparer.Ordinal).ToList() is { Count: > 0 } added)
        {
            list.Add("opções novas: " + string.Join(", ", added.Select(o => $"\"{o}\"")));
        }

        if (oldOptions.Except(newOptions, StringComparer.Ordinal).ToList() is { Count: > 0 } removed)
        {
            list.Add("opções retiradas: " + string.Join(", ", removed.Select(o => $"\"{o}\"")));
        }

        foreach (var option in (b.Options ?? []).Where(o => (a.Options ?? []).Any(p => p.Value == o.Value && p.Label != o.Label)))
        {
            list.Add($"rótulo da opção \"{option.Value}\": \"{(a.Options ?? []).First(p => p.Value == option.Value).Label}\" → \"{option.Label}\"");
        }

        Field(list, "valor inicial", a.DefaultValue, b.DefaultValue);
        Field(list, "grupo", a.GroupName, b.GroupName);
        Field(list, "quem responde", a.AnsweredBy == AnsweredBy.Sales ? "Comercial" : "Engenharia", b.AnsweredBy == AnsweredBy.Sales ? "Comercial" : "Engenharia");
        Field(list, "comercial", YesNo(a.IsCommercial), YesNo(b.IsCommercial));
        Field(list, "na especificação", YesNo(a.InSpecification), YesNo(b.InSpecification));
        Field(list, "conferir na qualidade", YesNo(a.CheckOnQuality), YesNo(b.CheckOnQuality));
        Field(list, "texto de ajuda", a.HelpText, b.HelpText);
        return Join(list);
    }

    private static List<ComparisonChange> Constants(DefinitionDoc before, DefinitionDoc after) => Match(before.Constants, after.Constants, c => c.Id, "constant",
        c => $"a constante técnica \"{Name(c.Label, c.Key)}\"", ConstantDiff, "Entrou", "Saiu");

    private static string? ConstantDiff(ConstantDoc a, ConstantDoc b)
    {
        var list = new List<string>();
        if (a.Value != b.Value)
        {
            list.Add($"{WithUnit(a.Value, a.UnitLabel)} → {WithUnit(b.Value, b.UnitLabel)}");
        }
        else if (!string.Equals(a.UnitLabel, b.UnitLabel, StringComparison.Ordinal))
        {
            Field(list, "unidade", a.UnitLabel, b.UnitLabel);
        }

        Field(list, "rótulo", a.Label, b.Label);
        Field(list, "chave", a.Key, b.Key);
        Field(list, "observações", a.Notes, b.Notes);
        return Join(list);
    }

    // ---- tabelas ----

    private static List<ComparisonChange> Tables(IReadOnlyList<TableDoc> before, IReadOnlyList<TableDoc> after, Func<Guid, string?> itemLabel) => Match(before, after, t => t.Id, "table",
        t => $"a tabela \"{Name(t.Name, t.Key)}\"", (a, b) => TableDiff(a, b, itemLabel), "Entrou", "Saiu");

    private static string? TableDiff(TableDoc a, TableDoc b, Func<Guid, string?> itemLabel)
    {
        var list = new List<string>();
        Field(list, "nome", a.Name, b.Name);
        Field(list, "chave", a.Key, b.Key);
        Field(list, "tipo", a.Kind == TableKind.Range ? "por faixa" : "exata", b.Kind == TableKind.Range ? "por faixa" : "exata");
        Field(list, "observações", a.Notes, b.Notes);
        var oldColumns = a.Columns.GroupBy(ColumnId).ToDictionary(g => g.Key, g => g.First());
        foreach (var column in b.Columns)
        {
            if (!oldColumns.TryGetValue(ColumnId(column), out var was))
            {
                list.Add($"coluna nova \"{Name(column.Label, column.Key)}\"");
            }
            else
            {
                var changes = new List<string>();
                Field(changes, "rótulo", was.Label, column.Label);
                Field(changes, "chave", was.Key, column.Key);
                Field(changes, "unidade", was.UnitLabel, column.UnitLabel);
                Field(changes, "papel", RoleName(was.Role), RoleName(column.Role));
                if (was.Kind != column.Kind)
                {
                    list.Add($"coluna \"{Name(column.Label, column.Key)}\": tipo mudou");
                }

                if (changes.Count > 0)
                {
                    list.Add($"coluna \"{Name(column.Label, column.Key)}\": {string.Join(", ", changes)}");
                }

                oldColumns.Remove(ColumnId(column));
            }
        }

        list.AddRange(oldColumns.Values.Select(c => $"coluna retirada \"{Name(c.Label, c.Key)}\""));
        list.AddRange(RowDiff(a, b, itemLabel));
        return Join(list);
    }

    private static Guid ColumnId(ColumnDoc column) => column.Id ?? KeyId(column.Key);

    /// <summary>Id derivado da chave para a coluna sem id (documento antigo): a mesma chave dá o mesmo id nas duas revisões.</summary>
    private static Guid KeyId(string key)
    {
        var bytes = new byte[16];
        var text = System.Text.Encoding.UTF8.GetBytes(key ?? string.Empty);
        for (var i = 0; i < text.Length; i++)
        {
            bytes[i % 16] ^= (byte)(text[i] + i);
        }

        return new Guid(bytes);
    }

    private static List<string> RowDiff(TableDoc a, TableDoc b, Func<Guid, string?> itemLabel)
    {
        var result = new List<string>();
        var oldKeyColumns = KeyColumns(a);
        var newKeyColumns = KeyColumns(b);
        if (oldKeyColumns.Count == 0 || newKeyColumns.Count == 0)
        {
            return result;
        }

        var oldRows = new Dictionary<string, IReadOnlyList<string?>>(StringComparer.Ordinal);
        foreach (var row in a.Rows)
        {
            oldRows.TryAdd(RowKey(a, row, oldKeyColumns), row);
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var lines = new List<string>();
        foreach (var row in b.Rows)
        {
            var key = RowKey(b, row, newKeyColumns);
            seen.Add(key);
            var label = RowLabel(b, row, newKeyColumns, itemLabel);
            if (!oldRows.TryGetValue(key, out var was))
            {
                lines.Add($"linha nova {label}");
                continue;
            }

            var cells = new List<string>();
            for (var c = 0; c < b.Columns.Count; c++)
            {
                var column = b.Columns[c];
                var index = a.Columns.ToList().FindIndex(x => ColumnId(x) == ColumnId(column));
                if (index < 0 || column.Role != ColumnRole.Value)
                {
                    continue;
                }

                var oldValue = index < was.Count ? was[index] : null;
                var newValue = c < row.Count ? row[c] : null;
                if (!string.Equals(oldValue, newValue, StringComparison.Ordinal))
                {
                    cells.Add($"{Name(column.Label, column.Key)} {Cell(a.Columns[index], oldValue, itemLabel)} → {Cell(column, newValue, itemLabel)}");
                }
            }

            if (cells.Count > 0)
            {
                lines.Add($"linha {label}: {string.Join(", ", cells)}");
            }
        }

        foreach (var row in a.Rows.Where(r => !seen.Contains(RowKey(a, r, oldKeyColumns))))
        {
            lines.Add($"linha retirada {RowLabel(a, row, oldKeyColumns, itemLabel)}");
        }

        result.AddRange(lines.Take(MaxRowChangesPerTable));
        if (lines.Count > MaxRowChangesPerTable)
        {
            result.Add($"e mais {lines.Count - MaxRowChangesPerTable} alterações de linha");
        }

        return result;
    }

    private static List<int> KeyColumns(TableDoc table) => table.Columns.Select((c, i) => (c, i)).Where(x => x.c.Role != ColumnRole.Value).Select(x => x.i).ToList();

    private static string RowKey(TableDoc table, IReadOnlyList<string?> row, List<int> keys) => string.Join("\u001f", keys.Select(i => i < row.Count ? row[i] ?? string.Empty : string.Empty));

    private static string RowLabel(TableDoc table, IReadOnlyList<string?> row, List<int> keys, Func<Guid, string?> itemLabel) =>
        "\"" + string.Join(" / ", keys.Select(i => table.Columns[i].Role == ColumnRole.Upto ? "até " + Cell(table.Columns[i], i < row.Count ? row[i] : null, itemLabel) : Cell(table.Columns[i], i < row.Count ? row[i] : null, itemLabel))) + "\"";

    private static string Cell(ColumnDoc column, string? raw, Func<Guid, string?> itemLabel)
    {
        if (raw is null)
        {
            return "(valor não cadastrado)";
        }

        if (column.Kind == ColumnKind.Item && Guid.TryParse(raw, out var id))
        {
            return itemLabel(id) ?? "(item)";
        }

        return column.Kind == ColumnKind.Number ? raw.Replace('.', ',') : raw;
    }

    // ---- cálculos, produto, regras de material, verificações ----

    private static List<ComparisonChange> Variables(DefinitionDoc before, DefinitionDoc after) => Match(before.Variables, after.Variables, v => v.Id, "variable",
        v => $"o cálculo \"{Name(v.Label, v.Key)}\"", (a, b) =>
        {
            var list = new List<string>();
            Field(list, "rótulo", a.Label, b.Label);
            Field(list, "chave", a.Key, b.Key);
            Field(list, "unidade", a.UnitLabel, b.UnitLabel);
            Field(list, "casas decimais", a.Decimals?.ToString(System.Globalization.CultureInfo.InvariantCulture), b.Decimals?.ToString(System.Globalization.CultureInfo.InvariantCulture));
            Field(list, "na especificação", YesNo(a.InSpecification), YesNo(b.InSpecification));
            if (RuleDelta(a, b) is { } rule)
            {
                list.Add(rule);
            }

            return Join(list);
        }, "Entrou", "Saiu");

    private static List<ComparisonChange> Product(DefinitionDoc before, DefinitionDoc after)
    {
        var id = after.ProductRule?.Id ?? before.ProductRule?.Id;
        if (before.ProductRule is null && after.ProductRule is null)
        {
            return [];
        }

        if (before.ProductRule is null)
        {
            return [new ComparisonChange("added", "product", id, $"Entrou a regra do Produto: \"{Shown(after.ProductRule!)}\".")];
        }

        if (after.ProductRule is null)
        {
            return [new ComparisonChange("removed", "product", id, "Saiu a regra do Produto.")];
        }

        return RuleDelta(before.ProductRule, after.ProductRule) is { } delta ? [new ComparisonChange("changed", "product", id, $"Regra do Produto: {delta}.")] : [];
    }

    private static List<ComparisonChange> Lines(DefinitionDoc before, DefinitionDoc after)
    {
        string Constant(DefinitionDoc doc, Guid? id) => doc.Constants.FirstOrDefault(c => c.Id == id) is { } c ? Name(c.Label, c.Key) : "(constante removida)";
        return Match(before.Lines, after.Lines, l => l.Id, "line", l => $"a regra de material \"{LineName(l)}\"", (a, b) =>
        {
            var list = new List<string>();
            if (RuleDelta(a.Item, b.Item, "sempre") is { } item)
            {
                list.Add("qual item " + item);
            }

            if (RuleDelta(a.Quantity, b.Quantity, "sem quantidade") is { } quantity)
            {
                list.Add("quanto " + quantity);
            }

            if (RuleDelta(a.When, b.When, "sempre") is { } when)
            {
                list.Add("quando entra " + when);
            }

            Field(list, "grupo", a.GroupName, b.GroupName);
            if (a.UnitId != b.UnitId)
            {
                list.Add("unidade de medida mudou");
            }

            Field(list, "perda", a.ScrapConstantId is null ? Number(a.ScrapPct) is { } p ? p + "%" : null : Constant(before, a.ScrapConstantId),
                b.ScrapConstantId is null ? Number(b.ScrapPct) is { } q ? q + "%" : null : Constant(after, b.ScrapConstantId));
            Field(list, "observações", a.Notes, b.Notes);
            return Join(list);
        }, "Entrou", "Saiu");
    }

    private static string LineName(LineDoc line) => line.Item?.Phrase ?? line.Item?.Formula ?? "regra de material";

    private static List<ComparisonChange> Checks(DefinitionDoc before, DefinitionDoc after) => Match(before.Checks, after.Checks, c => c.Id, "check",
        c => $"a verificação \"{c.Message}\"", (a, b) =>
        {
            var list = new List<string>();
            Field(list, "mensagem", a.Message, b.Message);
            Field(list, "efeito", a.Severity == CheckSeverity.Block ? "bloqueia" : "só avisa", b.Severity == CheckSeverity.Block ? "bloqueia" : "só avisa");
            if (RuleDelta(a, b) is { } rule)
            {
                list.Add(rule);
            }

            return Join(list);
        }, "Entrou", "Saiu");

    // ---- cenários ----

    private static List<ComparisonChange> Scenarios(DefinitionDoc before, DefinitionDoc after, Func<Guid, string?> itemLabel) => Match(before.Scenarios, after.Scenarios, s => s.Id, "scenario",
        s => $"o cenário \"{s.Name}\"", (a, b) =>
        {
            var list = new List<string>();
            Field(list, "nome", a.Name, b.Name);
            var oldAnswers = (a.Answers ?? []).ToDictionary(x => x.Key, x => x.Value, StringComparer.Ordinal);
            foreach (var answer in b.Answers ?? [])
            {
                if (!oldAnswers.Remove(answer.Key, out var was))
                {
                    list.Add($"resposta nova {answer.Key} = {answer.Value}");
                }
                else if (was != answer.Value)
                {
                    list.Add($"resposta {answer.Key} {was} → {answer.Value}");
                }
            }

            list.AddRange(oldAnswers.Keys.Select(k => $"resposta retirada {k}"));
            if (ExpectedText(a.Expected, itemLabel) != ExpectedText(b.Expected, itemLabel))
            {
                list.Add("lista esperada mudou");
            }

            if (a.IsTestCase != b.IsTestCase)
            {
                list.Add(b.IsTestCase ? "virou caso de teste" : "voltou a ser cenário");
            }
            else if (b.IsTestCase && CaseText(a.TestExpected) != CaseText(b.TestExpected))
            {
                list.Add("resultado esperado do caso mudou");
            }

            return Join(list);
        }, "Entrou", "Saiu");

    private static string ExpectedText(IReadOnlyList<ExpectedLineDoc>? lines, Func<Guid, string?> itemLabel) =>
        string.Join("|", (lines ?? []).OrderBy(l => l.ItemId).Select(l => $"{l.ItemId:N}={l.Quantity.ToString(System.Globalization.CultureInfo.InvariantCulture)}"));

    private static string CaseText(CaseExpectationDoc? expectation) => expectation is null
        ? string.Empty
        : $"{expectation.ProductItemId:N}/{expectation.ProductPending}/{expectation.UnidentifiedPending}/" + string.Join("|", expectation.Lines.OrderBy(l => l.ItemId).Select(l => $"{l.ItemId:N}={l.Quantity?.ToString(System.Globalization.CultureInfo.InvariantCulture)}:{l.Pending}"));

    // ---- regra pronta ou livre ----

    private static string Shown(RuleFields rule) => rule.Phrase ?? rule.Formula ?? rule.RuleKind ?? "sem regra";

    private static string? FormulaOf(RuleFields rule) =>
        rule.RuleParams is { ValueKind: JsonValueKind.Object } p && p.TryGetProperty("formula", out var f) && f.ValueKind == JsonValueKind.String ? f.GetString() : rule.Formula;

    /// <summary>
    /// "de X para Y" quando a regra mudou. Regra pronta nas duas: pelo tipo, pela versão do tipo e pelos campos do formulário (a frase mostra; o texto gerado
    /// não decide, para um gerador novo não parecer mudança). Fórmula livre em alguma: pelo texto. <paramref name="none"/> é o que se mostra quando um lado não tem regra.
    /// </summary>
    private static string? RuleDelta(RuleFields? a, RuleFields? b, string none = "sem regra")
    {
        if (a is null && b is null)
        {
            return null;
        }

        if (a is null || b is null)
        {
            return $"de \"{(a is null ? none : Shown(a))}\" para \"{(b is null ? none : Shown(b))}\"";
        }

        if (a.RuleKind == FreeKind || b.RuleKind == FreeKind)
        {
            return string.Equals(FormulaOf(a), FormulaOf(b), StringComparison.Ordinal) && a.RuleKind == b.RuleKind
                ? null
                : $"de \"{FormulaOf(a) ?? Shown(a)}\" para \"{FormulaOf(b) ?? Shown(b)}\"";
        }

        if (a.RuleKind != b.RuleKind || !SameParams(a.RuleParams, b.RuleParams))
        {
            return $"de \"{Shown(a)}\" para \"{Shown(b)}\"";
        }

        return a.RuleKindVersion != b.RuleKindVersion ? $"versão do tipo de regra {a.RuleKindVersion?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "?"} → {b.RuleKindVersion?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "?"}" : null;
    }

    private static bool SameParams(JsonElement? a, JsonElement? b) =>
        a is null || b is null ? a is null && b is null : string.Equals(RuleJson.Canonical(a.Value), RuleJson.Canonical(b.Value), StringComparison.Ordinal);

    // ---- texto ----

    private static void Field(List<string> list, string name, string? before, string? after)
    {
        if (!string.Equals(before ?? string.Empty, after ?? string.Empty, StringComparison.Ordinal))
        {
            list.Add($"{name} {Quote(before)} → {Quote(after)}");
        }
    }

    private static string Quote(string? value) => string.IsNullOrEmpty(value) ? "vazio" : value;

    private static string? Join(List<string> list) => list.Count == 0 ? null : string.Join("; ", list);

    private static string Name(string label, string key) => string.IsNullOrWhiteSpace(label) ? key : label;

    private static string Capital(string text) => text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];

    private static string YesNo(bool value) => value ? "sim" : "não";

    private static string? Number(decimal? value) => value is { } v ? Numbers.Format(v).Replace('.', ',') : null;

    private static string WithUnit(decimal? value, string? unit) => value is null ? "sem valor" : Number(value) + (string.IsNullOrWhiteSpace(unit) ? string.Empty : " " + unit);

    private static string QuestionKindName(QuestionKind kind) => kind switch
    {
        QuestionKind.Integer => "número inteiro",
        QuestionKind.Decimal => "número",
        QuestionKind.Option => "escolha",
        _ => "sim ou não",
    };

    private static string RoleName(ColumnRole role) => role switch
    {
        ColumnRole.Lookup => "Procurar por",
        ColumnRole.Upto => "Até",
        _ => "Valor",
    };
}
