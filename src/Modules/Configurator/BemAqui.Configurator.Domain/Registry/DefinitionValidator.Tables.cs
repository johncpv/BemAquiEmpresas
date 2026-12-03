using System.Text;
using BemAqui.Configurator.Domain.Engine;

namespace BemAqui.Configurator.Domain.Registry;

public static partial class DefinitionValidator
{
    private static List<TableDoc> Tables(IReadOnlyList<TableDoc> input, ValidationContext context, ValidationBag bag, List<ItemReference> itemRefs)
    {
        var result = new List<TableDoc>(input.Count);
        if (input.Count > EngineLimits.MaxTables)
        {
            bag.Add("tables", $"O configurador tem no máximo {EngineLimits.MaxTables} tabelas técnicas.");
            return result;
        }

        var known = context.ExistingTables.Keys.ToHashSet();
        var seen = new HashSet<Guid>();
        var keys = new HashSet<string>(context.UntouchedTableKeys, StringComparer.Ordinal);
        long cells = 0;
        for (var t = 0; t < input.Count; t++)
        {
            var table = input[t];
            var path = $"tables[{t}]";
            if (table is null)
            {
                bag.Add(path, "Tabela vazia.");
                continue;
            }

            Unknown(bag, path, table.Extra);
            var id = ResolveId(bag, path, table.Id, known, seen, context.NewId);
            var existing = table.Id is { } sent && context.ExistingTables.TryGetValue(sent, out var found) ? found : null;
            var reference = table.Id is { } own && context.ReferenceTables.TryGetValue(own, out var original) ? original : null;

            var name = TextInput.Read(bag, path + ".name", table.Name, RegistryLimits.LabelMax, true, "o nome da tabela");
            var notes = TextInput.Read(bag, path + ".notes", table.Notes, RegistryLimits.NotesMax, false, "a observação");
            var key = table.Key?.Trim();
            if (!Names.IsValidKey(key))
            {
                bag.Add(path + ".key", "A chave da tabela começa com letra minúscula e tem só minúsculas, números e _ (até 40 caracteres).");
                key = null;
            }
            else if (!keys.Add(key!))
            {
                bag.Add(path + ".key", $"A chave '{key}' já é usada por outra tabela.");
            }
            else if (reference is not null && !string.Equals(key, reference.Key, StringComparison.Ordinal))
            {
                bag.Add(path + ".key", LockedKeyMessage, locked: true);
            }

            if (!Enum.IsDefined(table.Kind))
            {
                bag.Add(path + ".kind", "Escolha o tipo da tabela: exata ou por faixa.");
            }

            var columns = Columns(table, path, existing, reference, bag, context.NewId);
            var rows = Rows(table, columns, path, t, existing, bag, itemRefs, context, ref cells);
            result.Add(new TableDoc(id, table.Version, key ?? table.Key ?? string.Empty, name ?? string.Empty, table.Kind, notes, columns, rows));
        }

        return result;
    }

    private static List<ColumnDoc> Columns(TableDoc table, string path, TableDoc? existing, TableDoc? reference, ValidationBag bag, Func<Guid> newId)
    {
        var input = table.Columns ?? [];
        var result = new List<ColumnDoc>(input.Count);
        if (input.Count is 0 or > EngineLimits.MaxColumnsPerTable)
        {
            bag.Add(path + ".columns", $"A tabela precisa de 1 a {EngineLimits.MaxColumnsPerTable} colunas.");
            return result;
        }

        var known = (existing?.Columns ?? []).Where(c => c.Id is not null).Select(c => c.Id!.Value).ToHashSet();
        var referenceColumns = (reference?.Columns ?? []).Where(c => c.Id is not null).ToDictionary(c => c.Id!.Value);
        var seen = new HashSet<Guid>();
        var keys = new HashSet<string>(StringComparer.Ordinal);
        for (var c = 0; c < input.Count; c++)
        {
            var column = input[c];
            var columnPath = $"{path}.columns[{c}]";
            if (column is null)
            {
                bag.Add(columnPath, "Coluna vazia.");
                continue;
            }

            Unknown(bag, columnPath, column.Extra);
            var id = ResolveId(bag, columnPath, column.Id, known, seen, newId);
            var key = column.Key?.Trim();
            if (!Names.IsValidKey(key))
            {
                bag.Add(columnPath + ".key", "A chave da coluna começa com letra minúscula e tem só minúsculas, números e _ (até 40 caracteres).");
                key = null;
            }
            else if (!keys.Add(key!))
            {
                bag.Add(columnPath + ".key", $"A chave '{key}' está repetida na tabela.");
            }
            else if (column.Id is { } sent && referenceColumns.TryGetValue(sent, out var original) && !string.Equals(key, original.Key, StringComparison.Ordinal))
            {
                bag.Add(columnPath + ".key", LockedKeyMessage, locked: true);
            }
            else if ((column.Id is not { } sentNew || !referenceColumns.ContainsKey(sentNew))
                && referenceColumns.Values.FirstOrDefault(r => string.Equals(r.Key, key, StringComparison.Ordinal)) is { } sameKey && sameKey.Kind != column.Kind)
            {
                bag.Add(columnPath + ".kind", "Essa chave de coluna já foi liberada com outro tipo. Use outra chave.", locked: true);
            }

            var label = TextInput.Read(bag, columnPath + ".label", column.Label, RegistryLimits.LabelMax, true, "o rótulo da coluna");
            var unit = TextInput.Read(bag, columnPath + ".unitLabel", column.UnitLabel, RegistryLimits.UnitMax, false, "a unidade");
            if (!Enum.IsDefined(column.Kind) || !Enum.IsDefined(column.Role))
            {
                bag.Add(columnPath + ".role", "Escolha o tipo e o papel da coluna.");
            }
            else if (column.Role == ColumnRole.Upto && column.Kind != ColumnKind.Number)
            {
                bag.Add(columnPath + ".kind", "A coluna \"Até\" é numérica.");
            }
            else if (column.Role == ColumnRole.Lookup && column.Kind == ColumnKind.Item)
            {
                bag.Add(columnPath + ".kind", "A coluna \"Procurar por\" é número ou texto; item só entra como valor.");
            }

            result.Add(new ColumnDoc(id, key ?? column.Key ?? string.Empty, label ?? string.Empty, column.Kind, column.Role, unit));
        }

        Roles(table, result, path, bag);
        return result;
    }

    /// <summary>CA 21: papéis coerentes com o tipo da tabela.</summary>
    private static void Roles(TableDoc table, List<ColumnDoc> columns, string path, ValidationBag bag)
    {
        if (!Enum.IsDefined(table.Kind))
        {
            return;
        }

        var lookups = columns.Count(c => c.Role == ColumnRole.Lookup);
        var upto = columns.Count(c => c.Role == ColumnRole.Upto);
        var values = columns.Count(c => c.Role == ColumnRole.Value);
        if (table.Kind == TableKind.Exact && (lookups == 0 || upto > 0))
        {
            bag.Add(path + ".columns", "A tabela exata tem ao menos uma coluna \"Procurar por\" e nenhuma coluna \"Até\".");
        }

        if (table.Kind == TableKind.Range && (upto != 1 || lookups > 0))
        {
            bag.Add(path + ".columns", "A tabela por faixa tem exatamente uma coluna \"Até\" e nenhuma \"Procurar por\".");
        }

        if (values == 0)
        {
            bag.Add(path + ".columns", "Toda tabela tem ao menos uma coluna de valor.");
        }
    }

    private static List<IReadOnlyList<string?>> Rows(
        TableDoc table, List<ColumnDoc> columns, string path, int tableIndex, TableDoc? existing, ValidationBag bag, List<ItemReference> itemRefs, ValidationContext context, ref long cells)
    {
        var input = table.Rows ?? [];
        var result = new List<IReadOnlyList<string?>>(Math.Min(input.Count, EngineLimits.MaxRowsPerTable));
        if (input.Count > EngineLimits.MaxRowsPerTable)
        {
            bag.Add(path + ".rows", $"A tabela tem no máximo {EngineLimits.MaxRowsPerTable} linhas.");
            return result;
        }

        cells += (long)input.Count * columns.Count;
        if (cells > EngineLimits.MaxCellsPerDefinition)
        {
            bag.Add(path + ".rows", $"As tabelas somam mais de {EngineLimits.MaxCellsPerDefinition} células.");
            return result;
        }

        var structural = columns.Count > 0 && columns.All(c => Names.IsValidKey(c.Key)) && Enum.IsDefined(table.Kind);
        var exact = new Dictionary<string, int>(StringComparer.Ordinal);
        decimal? previousUpto = null;
        var previousUptoRow = -1;
        for (var r = 0; r < input.Count; r++)
        {
            var row = input[r];
            var rowPath = $"{path}.rows[{r}]";
            if (row is null || row.Count != columns.Count)
            {
                bag.Add(rowPath, $"A linha precisa ter {columns.Count} células, uma por coluna.");
                result.Add(columns.Select(_ => (string?)null).ToList());
                continue;
            }

            var normalized = new string?[columns.Count];
            var lookupKey = new StringBuilder();
            decimal? upto = null;
            for (var c = 0; c < columns.Count; c++)
            {
                var column = columns[c];
                var cellPath = $"{rowPath}.cells.{(Names.IsValidKey(column.Key) ? column.Key : c.ToString(System.Globalization.CultureInfo.InvariantCulture))}";
                normalized[c] = Cell(bag, cellPath, row[c], column, tableIndex, r, itemRefs, context.KnownItemIds);
                if (normalized[c] is null)
                {
                    if (column.Role != ColumnRole.Value)
                    {
                        bag.Add(cellPath, column.Role == ColumnRole.Upto ? "Preencha o limite \"Até\"." : "Preencha a coluna \"Procurar por\".");
                    }

                    continue;
                }

                if (column.Role == ColumnRole.Lookup)
                {
                    if (column.Kind == ColumnKind.Number && decimal.TryParse(normalized[c], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var n))
                    {
                        TableKeys.AppendNumber(lookupKey, n);
                    }
                    else
                    {
                        TableKeys.AppendText(lookupKey, normalized[c]!);
                    }
                }
                else if (column.Role == ColumnRole.Upto && decimal.TryParse(normalized[c], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var limit))
                {
                    upto = Numbers.Normalize12(limit);
                }
            }

            if (structural && table.Kind == TableKind.Exact && columns.Any(c => c.Role == ColumnRole.Lookup)
                && !exact.TryAdd(lookupKey.ToString(), r) && columns.Where(c => c.Role == ColumnRole.Lookup).All(c => normalized[columns.IndexOf(c)] is not null))
            {
                bag.Add(rowPath, $"A combinação \"Procurar por\" repete a da linha {exact[lookupKey.ToString()] + 1}.");
            }

            if (structural && table.Kind == TableKind.Range && upto is { } current)
            {
                if (previousUpto is { } before && current <= before)
                {
                    var uptoColumn = columns.First(c => c.Role == ColumnRole.Upto).Key;
                    bag.Add($"{rowPath}.cells.{uptoColumn}", $"A coluna \"Até\" precisa crescer: este limite não passa o da linha {previousUptoRow + 1}.");
                }

                previousUpto = current;
                previousUptoRow = r;
            }

            result.Add(normalized);
        }

        return result;
    }

    /// <summary>Uma célula, na forma invariável do documento; <c>null</c> é vazia. Item guarda o id e entra em <paramref name="itemRefs"/> para o Estoque conferir.</summary>
    private static string? Cell(ValidationBag bag, string path, string? raw, ColumnDoc column, int tableIndex, int rowIndex, List<ItemReference> itemRefs, IReadOnlySet<Guid> knownItems)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        switch (column.Kind)
        {
            case ColumnKind.Number:
                if (!TextInput.TryNumber(raw, EngineLimits.NormalizationDecimals, out var number))
                {
                    bag.Add(path, "Número inválido. Use dígitos com vírgula ou ponto decimal, até 12 casas.");
                    return null;
                }

                return TextInput.Canonical(number);
            case ColumnKind.Item:
                if (!Guid.TryParse(raw.Trim(), out var itemId) || itemId == Guid.Empty)
                {
                    bag.Add(path, "Item inválido. Escolha o item pela busca.");
                    return null;
                }

                itemRefs.Add(new ItemReference(tableIndex, rowIndex, column.Key, itemId, !knownItems.Contains(itemId)));
                return itemId.ToString("D");
            default:
                return TextInput.Read(bag, path, raw, EngineLimits.MaxTextValueLength, false, "o texto");
        }
    }
}
