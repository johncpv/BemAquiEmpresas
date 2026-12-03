using System.Text.Json;
using System.Text.Json.Serialization;
using BemAqui.Configurator.Domain.Engine;
using BemAqui.Configurator.Domain.Registry;
using BemAqui.Configurator.Domain.RuleKinds;

namespace BemAqui.Configurator.Domain.Portable;

/// <summary>Como o item do arquivo se encontra no Estoque do tenant (CFG-02e CA 5).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ItemSituation>))]
public enum ItemSituation
{
    /// <summary>Casou pelo código com um item ativo e compatível.</summary>
    Matched,

    /// <summary>Casou porque a pessoa escolheu o item dela ("Usar itens meus").</summary>
    Mapped,

    NotFound,

    Inactive,

    /// <summary>Casou com um item de tipo que o lugar não aceita (Serviço numa regra de material; o Produto precisa ser Produto acabado).</summary>
    Incompatible,
}

/// <summary>Onde o item aparece: <see cref="Kind"/> é <c>product</c>, <c>rule</c>, <c>calculation</c>, <c>check</c>, <c>table</c> ou <c>scenario</c>.</summary>
public sealed record ItemUse(string Kind, string Label);

/// <summary>Um código de item do arquivo, com a situação no Estoque e onde o arquivo o usa (só os usos que ficaram sem item).</summary>
public sealed record ImportedItem(string Code, ItemSituation Situation, string? MatchedName, IReadOnlyList<ItemUse> Uses);

/// <summary>O conteúdo do arquivo já com ids novos (ou preservados) e itens do tenant, pronto para o validador do salvar. Nada aqui é confiável ainda.</summary>
public sealed record PreparedImport(DefinitionDoc Definition, IReadOnlyList<TableDoc> Tables, IReadOnlyList<ImportedItem> Items);

/// <summary>As portas da importação: a fábrica de ids, o catálogo de itens do tenant (com os itens escolhidos) e a unidade por código.</summary>
public sealed record ImportServices(Func<Guid> NewId, IRuleItemCatalog Items, Func<string, Guid?> UnitByCode, IReadOnlySet<string> MappedCodes);

/// <summary>O conteúdo do qual o rascunho parte, ao importar como nova revisão: os ids que casam são preservados (A-2) e as chaves liberadas travam.</summary>
public sealed record ImportBase(DefinitionDoc Definition, IReadOnlyList<TableDoc> Tables);

/// <summary>
/// Do arquivo para o documento (CFG-02e CA 3 a 8). Faz só a tradução: ids do arquivo por ids novos (ou os preservados, na reimportação do mesmo
/// configurador), código de item e de unidade pelo item e a unidade do tenant, sem enumerar o Estoque (o código que não existe é só "não encontrado").
/// Não confia em nada: o resultado passa pelo mesmo <see cref="DefinitionValidator"/> e pelo mesmo <see cref="RuleAssembler"/> do salvar, que regeram fórmula
/// e frase pelos geradores e conferem forma, limites, texto e referências.
/// </summary>
public static class PortableImporter
{
    private const int MaxUsesPerItem = 20;

    /// <summary>Teto de caracteres de um código de item (o mesmo do cadastro do Estoque).</summary>
    public const int MaxItemCodeLength = 100;

    /// <summary>
    /// A primeira contagem do arquivo que passa dos limites do motor, ou <c>null</c> (revisão I-1). Quem importa confere isto <b>antes</b> de traduzir: a tradução
    /// e a busca de códigos só percorrem o que cabe nos limites, e o validador recusaria o arquivo de qualquer jeito.
    /// </summary>
    public static string? OverLimit(ConfiguratorFile file)
    {
        ArgumentNullException.ThrowIfNull(file);
        if (file.Variables?.Count > EngineLimits.MaxCalculations)
        {
            return $"O arquivo tem cálculos demais (no máximo {EngineLimits.MaxCalculations}).";
        }

        if (file.Lines?.Count > EngineLimits.MaxMaterialRules)
        {
            return $"O arquivo tem regras de material demais (no máximo {EngineLimits.MaxMaterialRules}).";
        }

        if (file.Checks?.Count > EngineLimits.MaxChecks)
        {
            return $"O arquivo tem verificações demais (no máximo {EngineLimits.MaxChecks}).";
        }

        if (file.Tables?.Count > EngineLimits.MaxTables)
        {
            return $"O arquivo tem tabelas demais (no máximo {EngineLimits.MaxTables}).";
        }

        if (file.Scenarios?.Count > DefinitionValidator.MaxScenarios)
        {
            return $"O arquivo tem cenários demais (no máximo {DefinitionValidator.MaxScenarios}).";
        }

        foreach (var table in file.Tables ?? [])
        {
            if (table?.Columns?.Count > EngineLimits.MaxColumnsPerTable)
            {
                return $"Uma tabela do arquivo tem colunas demais (no máximo {EngineLimits.MaxColumnsPerTable}).";
            }

            if (table?.Rows?.Count > EngineLimits.MaxRowsPerTable)
            {
                return $"Uma tabela do arquivo tem linhas demais (no máximo {EngineLimits.MaxRowsPerTable}).";
            }
        }

        foreach (var scenario in file.Scenarios ?? [])
        {
            if (scenario?.Expected?.Count > DefinitionValidator.MaxExpectedLines)
            {
                return $"Um cenário do arquivo tem linhas esperadas demais (no máximo {DefinitionValidator.MaxExpectedLines}).";
            }
        }

        return null;
    }

    /// <summary>
    /// Códigos de item que o arquivo cita (campos das regras, fórmulas livres, células de tabela e listas esperadas), no máximo <see cref="ConfiguratorFileLimits.MaxDistinctItemCodes"/>.
    /// Com <paramref name="bag"/>, o código com mais de <see cref="MaxItemCodeLength"/> caracteres ou com caractere de controle ou de formatação (revisão M-4) é recusado
    /// com erro e não entra no conjunto: nunca vai ao Estoque nem volta cru na prévia.
    /// </summary>
    public static IReadOnlySet<string> ItemCodes(ConfiguratorFile file, ValidationBag? bag = null)
    {
        ArgumentNullException.ThrowIfNull(file);
        var codes = new HashSet<string>(StringComparer.Ordinal);
        void Part(RuleFields? part)
        {
            if (part?.RuleParams is not { ValueKind: JsonValueKind.Object } parameters)
            {
                return;
            }

            PortableParams.CollectItemCodes(parameters, codes);
            if (part.RuleKind == "Free" && parameters.TryGetProperty("formula", out var formula) && formula.ValueKind == JsonValueKind.String
                && formula.GetString() is { Length: > 0 and <= EngineLimits.MaxFormulaLength } text && FormulaParser.Parse(text) is { IsSuccess: true, Tree: { } tree })
            {
                FreeCodes(tree, codes);
            }
        }

        foreach (var variable in (file.Variables ?? []).Take(EngineLimits.MaxCalculations + 1))
        {
            Part(variable);
        }

        Part(file.ProductRule);
        foreach (var line in (file.Lines ?? []).Take(EngineLimits.MaxMaterialRules + 1))
        {
            Part(line?.Item);
            Part(line?.Quantity);
            Part(line?.When);
        }

        foreach (var check in (file.Checks ?? []).Take(EngineLimits.MaxChecks + 1))
        {
            Part(check);
        }

        foreach (var table in (file.Tables ?? []).Take(EngineLimits.MaxTables + 1))
        {
            foreach (var column in ItemColumns(table))
            {
                foreach (var row in table!.Rows!.Take(EngineLimits.MaxRowsPerTable + 1))
                {
                    if (row is not null && column < row.Count && row[column] is { Length: > 0 } code)
                    {
                        codes.Add(code);
                    }
                }
            }
        }

        foreach (var scenario in (file.Scenarios ?? []).Take(DefinitionValidator.MaxScenarios + 1))
        {
            foreach (var expected in (scenario?.Expected ?? []).Take(DefinitionValidator.MaxExpectedLines + 1))
            {
                if (expected?.ItemCode is { Length: > 0 } code)
                {
                    codes.Add(code);
                }
            }
        }

        if (bag is not null)
        {
            var invalid = codes.Where(c => c.Length > MaxItemCodeLength || TextRules.Problem(c) is not null).ToList();
            foreach (var code in invalid.Take(5))
            {
                bag.Add("itemCodes", $"O código de item '{Display(code)}' não é válido: use até {MaxItemCodeLength} caracteres, sem aspas, quebra de linha nem caractere de controle.");
            }

            codes.ExceptWith(invalid);
        }

        return codes.Take(ConfiguratorFileLimits.MaxDistinctItemCodes + 1).ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>Códigos de unidade que as regras de material do arquivo citam.</summary>
    public static IReadOnlySet<string> UnitCodes(ConfiguratorFile file)
    {
        ArgumentNullException.ThrowIfNull(file);
        return (file.Lines ?? []).Take(EngineLimits.MaxMaterialRules + 1).Select(l => l?.UnitCode).Where(c => !string.IsNullOrWhiteSpace(c) && c.Length <= 40)
            .Select(c => c!.Trim()).ToHashSet(StringComparer.Ordinal);
    }

    public static PreparedImport Prepare(ConfiguratorFile file, ImportServices services, ImportBase? baseline, ValidationBag bag)
    {
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(bag);
        var run = new Run(services, baseline, bag);
        return run.Build(file);
    }

    /// <summary>Texto do arquivo que volta na prévia (rótulo de regra, nome de tabela): corta em 60 e troca o que não é imprimível, mas mantém as letras acentuadas.</summary>
    private static string Display(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        var builder = new System.Text.StringBuilder();
        foreach (var c in text.Length > 60 ? text[..60] : text)
        {
            var category = char.GetUnicodeCategory(c);
            var bad = char.IsControl(c) || category is System.Globalization.UnicodeCategory.Format or System.Globalization.UnicodeCategory.LineSeparator or System.Globalization.UnicodeCategory.ParagraphSeparator
                or System.Globalization.UnicodeCategory.PrivateUse or System.Globalization.UnicodeCategory.OtherNotAssigned or System.Globalization.UnicodeCategory.Surrogate;
            builder.Append(bad ? '?' : c);
        }

        return builder.ToString();
    }

    private static IEnumerable<int> ItemColumns(FileTable? table) =>
        table?.Columns is null || table.Rows is null || table.Columns.Count > EngineLimits.MaxColumnsPerTable
            ? []
            : table.Columns.Select((c, i) => (c, i)).Where(x => x.c is { Kind: ColumnKind.Item }).Select(x => x.i);

    private static void FreeCodes(Node tree, HashSet<string> codes)
    {
        var stack = new Stack<Node>();
        stack.Push(tree);
        var seen = 0;
        while (stack.Count > 0 && seen++ < EngineLimits.MaxNodes * 4)
        {
            var node = stack.Pop();
            if (node is CallNode { Function: "ITEM", Arguments: [TextNode text] })
            {
                codes.Add(text.Value);
            }

            foreach (var child in node.Children)
            {
                stack.Push(child);
            }
        }
    }

    private sealed class Entry(string code)
    {
        public string Code { get; } = code;

        public ItemSituation Situation { get; set; } = ItemSituation.Matched;

        public string? Name { get; set; }

        public List<ItemUse> Uses { get; } = [];
    }

    private sealed class Run(ImportServices services, ImportBase? baseline, ValidationBag bag)
    {
        private readonly Dictionary<Guid, Guid> _ids = [];
        private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);
        private readonly HashSet<Guid> _fileIds = [];

        public PreparedImport Build(ConfiguratorFile file)
        {
            var baseDoc = baseline?.Definition ?? DefinitionDoc.Empty;
            var baseTables = (baseline?.Tables ?? []).ToDictionary(t => t.Id!.Value);
            var questions = file.Questions ?? [];
            var constants = file.Constants ?? [];

            // Os mesmos cortes de ItemCodes: o que passa do limite fica um acima dele (o validador recusa) e nunca é traduzido (revisão I-1).
            var variables = (file.Variables ?? []).Take(EngineLimits.MaxCalculations + 1).ToList();
            var lines = (file.Lines ?? []).Take(EngineLimits.MaxMaterialRules + 1).ToList();
            var checks = (file.Checks ?? []).Take(EngineLimits.MaxChecks + 1).ToList();
            var scenarios = (file.Scenarios ?? []).Take(DefinitionValidator.MaxScenarios + 1).ToList();
            var tables = (file.Tables ?? []).Take(EngineLimits.MaxTables + 1).ToList();

            // Passo 1: todo id do arquivo ganha o seu id final antes de qualquer campo ser traduzido (um cálculo cita outro que vem depois).
            var questionIds = Assign("questions", questions.Select(q => q?.Id), Ids(baseDoc.Questions.Select(q => q.Id)));
            var constantIds = Assign("constants", constants.Select(c => c?.Id), Ids(baseDoc.Constants.Select(c => c.Id)));
            var variableIds = Assign("variables", variables.Select(v => v?.Id), Ids(baseDoc.Variables.Select(v => v.Id)));
            var productId = Assign("productRule", [file.ProductRule?.Id], Ids([baseDoc.ProductRule?.Id]))[0];
            var lineIds = Assign("lines", lines.Select(l => l?.Id), Ids(baseDoc.Lines.Select(l => l.Id)));
            var checkIds = Assign("checks", checks.Select(c => c?.Id), Ids(baseDoc.Checks.Select(c => c.Id)));
            var scenarioIds = Assign("scenarios", scenarios.Select(s => s?.Id), Ids(baseDoc.Scenarios.Select(s => s.Id)));
            var tableIds = Assign("tables", tables.Select(t => t?.Id), Ids(baseTables.Keys.Select(k => (Guid?)k)));
            var columnIds = new List<IReadOnlyList<Guid?>>();
            for (var t = 0; t < tables.Count; t++)
            {
                var knownColumns = tableIds[t] is { } tableId && baseTables.TryGetValue(tableId, out var before)
                    ? Ids(before.Columns.Select(c => c.Id))
                    : new HashSet<Guid>();
                columnIds.Add(Assign($"tables[{t}].columns", (tables[t]?.Columns ?? []).Select(c => c?.Id), knownColumns));
            }

            Guid Element(Guid fileId) => _ids.TryGetValue(fileId, out var final) ? final : _ids[fileId] = services.NewId();

            // Passo 2: monta os documentos.
            var questionDocs = questions.Select((q, i) => q is null ? null! : q with { Id = questionIds[i] }).ToList();
            var constantDocs = constants.Select((c, i) => c is null ? null! : new ConstantDoc(constantIds[i], c.Key!, c.Label!, c.Value, c.UnitLabel, c.Notes) { Extra = c.Extra }).ToList();
            var variableDocs = variables.Select((v, i) => v is null ? null! : (VariableDoc)Rule(v, $"Cálculo '{Display(v.Label ?? v.Key)}'", "calculation", false, Element) with { Id = variableIds[i] }).ToList();
            ProductRuleDoc? product = file.ProductRule is { } p
                ? (ProductRuleDoc)Rule(p, "Regra do Produto", "product", true, Element) with { Id = productId }
                : null;
            var lineDocs = lines.Select((l, i) => l is null ? null! : Line(l, i, lineIds[i], Element)).ToList();
            var checkDocs = checks.Select((c, i) => c is null ? null! : (CheckDoc)Rule(c, $"Verificação {i + 1}", "check", false, Element) with { Id = checkIds[i] }).ToList();
            var scenarioDocs = scenarios.Select((s, i) => s is null ? null! : Scenario(s, scenarioIds[i])).ToList();
            var tableDocs = tables.Select((t, i) => t is null ? null! : Table(t, i, tableIds[i], columnIds[i])).ToList();

            var definition = new DefinitionDoc(DefinitionDoc.CurrentSchemaVersion, questionDocs, constantDocs)
            {
                Variables = variableDocs, ProductRule = product, Lines = lineDocs, Checks = checkDocs, Scenarios = scenarioDocs, Extra = file.Extra,
            };
            var items = _entries.Values.OrderBy(e => e.Code, StringComparer.Ordinal).Select(e => new ImportedItem(e.Code, e.Situation, e.Name, e.Uses)).ToList();
            return new PreparedImport(definition, tableDocs, items);
        }

        private static HashSet<Guid> Ids(IEnumerable<Guid?> ids) => ids.Where(i => i is not null).Select(i => i!.Value).ToHashSet();

        private List<Guid?> Assign(string path, IEnumerable<Guid?> fileIds, HashSet<Guid> known)
        {
            var result = new List<Guid?>();
            var index = 0;
            foreach (var fileId in fileIds)
            {
                if (fileId is not { } id)
                {
                    result.Add(services.NewId());
                }
                else if (!_fileIds.Add(id))
                {
                    bag.Add($"{path}[{index}].id", "O identificador está repetido no arquivo.");
                    result.Add(services.NewId());
                }
                else
                {
                    result.Add(_ids[id] = known.Contains(id) ? id : services.NewId());
                }

                index++;
            }

            return result;
        }

        private RuleFields Rule(RuleFields rule, string label, string kind, bool finished, Func<Guid, Guid> element) => rule switch
        {
            VariableDoc v => v with { RuleParams = Params(rule, label, kind, finished, element), Formula = null, Phrase = null, Issues = null, ResultType = null },
            ProductRuleDoc p => p with { RuleParams = Params(rule, label, kind, finished, element), Formula = null, Phrase = null, Issues = null, ResultType = null },
            CheckDoc c => c with { RuleParams = Params(rule, label, kind, finished, element), Formula = null, Phrase = null, Issues = null, ResultType = null },
            _ => rule,
        };

        private RulePartDoc? Part(RulePartDoc? part, string label, Func<Guid, Guid> element) =>
            part is null ? null : part with { RuleParams = Params(part, label, "rule", false, element), Formula = null, Phrase = null, Issues = null, ResultType = null };

        private JsonElement? Params(RuleFields rule, string label, string kind, bool finished, Func<Guid, Guid> element)
        {
            if (rule.RuleParams is not { ValueKind: JsonValueKind.Object } parameters)
            {
                return rule.RuleParams;
            }

            if (rule.RuleKind == "Free" && parameters.TryGetProperty("formula", out var formula) && formula.ValueKind == JsonValueKind.String
                && formula.GetString() is { Length: > 0 and <= EngineLimits.MaxFormulaLength } text && FormulaParser.Parse(text) is { IsSuccess: true, Tree: { } tree })
            {
                var codes = new HashSet<string>(StringComparer.Ordinal);
                FreeCodes(tree, codes);
                foreach (var code in codes)
                {
                    Resolve(code, new ItemUse(kind, label), false);
                }
            }

            return PortableParams.FromFile(parameters, code => Resolve(code, new ItemUse(kind, label), finished), element);
        }

        private LineDoc Line(FileLine line, int index, Guid? id, Func<Guid, Guid> element)
        {
            var label = $"Regra de material {index + 1}";
            Guid? unit = null;
            if (!string.IsNullOrWhiteSpace(line.UnitCode) && line.UnitCode.Length <= 40)
            {
                unit = services.UnitByCode(line.UnitCode.Trim());
            }

            return new LineDoc
            {
                Id = id,
                GroupName = line.GroupName,
                Item = Part(line.Item, label + " (Qual item)", element),
                Quantity = Part(line.Quantity, label + " (Quanto)", element),
                When = Part(line.When, label + " (Quando entra)", element),
                UnitId = unit,
                ScrapPct = line.ScrapPct,
                ScrapConstantId = line.ScrapConstantId is { } constant ? element(constant) : null,
                Notes = line.Notes,
                Extra = line.Extra,
            };
        }

        private ScenarioDoc Scenario(FileScenario scenario, Guid? id)
        {
            var label = $"Cenário '{Display(scenario.Name)}' (lista esperada)";
            List<ExpectedLineDoc>? expected = null;
            if (scenario.Expected is { } lines)
            {
                var resolved = new List<ExpectedLineDoc>();
                var complete = true;
                foreach (var line in lines.Take(DefinitionValidator.MaxExpectedLines + 1))
                {
                    if (line is null)
                    {
                        complete = false;
                        continue;
                    }

                    var item = Resolve(line.ItemCode, new ItemUse("scenario", label), false);
                    if (item is null)
                    {
                        complete = false;
                    }
                    else
                    {
                        resolved.Add(new ExpectedLineDoc(item.Value, line.Quantity) { Extra = line.Extra });
                    }
                }

                // Lista esperada incompleta daria diferença falsa em todo "Rodar": sem a lista inteira, o cenário fica só com as respostas.
                expected = complete ? resolved : null;
            }

            return new ScenarioDoc(id, scenario.Name!, scenario.Notes, scenario.Answers?.Select(a => a!).ToList(), expected) { Extra = scenario.Extra };
        }

        private TableDoc Table(FileTable table, int index, Guid? id, IReadOnlyList<Guid?> columnIds)
        {
            var columns = (table.Columns ?? []).Select((c, i) => c is null ? null! : c with { Id = columnIds[i] }).ToList();
            var rows = new List<IReadOnlyList<string?>>();
            var itemColumns = columns.Count <= EngineLimits.MaxColumnsPerTable;
            foreach (var (row, r) in (table.Rows ?? []).Take(EngineLimits.MaxRowsPerTable + 1).Select((row, r) => (row, r)))
            {
                if (row is null)
                {
                    rows.Add(null!);
                    continue;
                }

                rows.Add(row.Select((cell, c) => c < columns.Count && itemColumns && columns[c] is { Kind: ColumnKind.Item } && cell is not null
                    ? Resolve(cell, new ItemUse("table", $"Tabela '{Display(table.Name ?? table.Key)}', linha {r + 1}, coluna '{Display(columns[c].Key)}'"), false)?.ToString("D")
                    : cell).ToList());
            }

            return new TableDoc(id, null, table.Key!, table.Name!, table.Kind, table.Notes, columns, rows) { Extra = table.Extra };
        }

        /// <summary>O item do tenant pelo código do arquivo, ou <c>null</c> (e o relatório "Itens não encontrados" ganha o uso). Nunca lança e nunca enumera.</summary>
        private Guid? Resolve(string? code, ItemUse use, bool finished)
        {
            if (string.IsNullOrWhiteSpace(code))
            {
                return null;
            }

            if (!_entries.TryGetValue(code, out var entry))
            {
                entry = _entries[code] = new Entry(code);
            }

            var item = services.Items.FindByCode(code);
            ItemSituation? failure = item is null ? ItemSituation.NotFound
                : !item.Info.IsActive ? ItemSituation.Inactive
                : item.Kind == RuleItemKind.Service || (finished && item.Kind != RuleItemKind.Finished) ? ItemSituation.Incompatible
                : null;
            if (failure is { } reason)
            {
                entry.Situation = entry.Situation == ItemSituation.Matched || entry.Situation == ItemSituation.Mapped ? reason : entry.Situation;
                if (entry.Uses.Count < MaxUsesPerItem)
                {
                    entry.Uses.Add(use);
                }

                return null;
            }

            entry.Name ??= item!.Name;
            if (entry.Situation == ItemSituation.Matched && services.MappedCodes.Contains(code))
            {
                entry.Situation = ItemSituation.Mapped;
            }

            return item!.Info.Id;
        }
    }

}
