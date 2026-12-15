using BemAqui.Configurator.Domain.Engine;
using BemAqui.Configurator.Domain.RuleKinds;

namespace BemAqui.Configurator.Domain.Registry;

/// <summary>Uma falha da liberação, com o atalho para onde se corrige: a aba (<c>calculos</c>, <c>produto</c>, <c>regras</c>, <c>verificacoes</c>, <c>tabelas</c>) e o id da regra ou da tabela.</summary>
public sealed record ReleaseFinding(string Tab, Guid? Id, string Message, string? Code = null);

/// <summary>Resultado das exigências de regras da liberação (CFG-02a CA 14 a 16): o que impede e o que só avisa.</summary>
public sealed record ReleaseEvaluation(IReadOnlyList<ReleaseFinding> Findings, IReadOnlyList<string> Warnings);

/// <summary>
/// Exigências de conteúdo da liberação (CFG-02a CA 14 a 16), além das da CFG-01b: nenhuma regra "Com erro", regra do Produto, ao menos uma regra de
/// material, itens possíveis do Produto do tipo Produto acabado, itens possíveis das regras de material fora Serviço e com a unidade aceita. Função
/// pura sobre o documento já conferido pelo motor (<see cref="RuleAssembler.Check"/> com a liberação ligada).
/// </summary>
public static class ReleaseRules
{
    public static ReleaseEvaluation Evaluate(DefinitionDoc checkedDoc, IReadOnlyList<DefinitionIssue> unassigned, IReadOnlyList<TableDoc> tables, IRuleItemCatalog items, IUnitConverter units)
    {
        ArgumentNullException.ThrowIfNull(checkedDoc);
        var findings = new List<ReleaseFinding>();
        foreach (var v in checkedDoc.Variables)
        {
            AddIssues(findings, "calculos", v.Id, $"Cálculo '{v.Label}'", v.Issues);
        }

        if (checkedDoc.ProductRule is null)
        {
            findings.Add(new ReleaseFinding("produto", null, "Defina o Produto deste configurador antes de liberar.", "product_missing"));
        }
        else
        {
            AddIssues(findings, "produto", checkedDoc.ProductRule.Id, "Produto deste configurador", checkedDoc.ProductRule.Issues);
            foreach (var code in PossibleCodes(checkedDoc.ProductRule.Formula, tables, items, checkedDoc.Variables))
            {
                var item = items.FindByCode(code);
                if (item is not null && (item.Kind != RuleItemKind.Finished || !item.Info.IsActive))
                {
                    findings.Add(new ReleaseFinding("produto", checkedDoc.ProductRule.Id, $"O item '{code}' pode ser o produto deste configurador, mas não é um item ativo do tipo Produto acabado.", "product_item_type"));
                }
            }
        }

        if (checkedDoc.Lines.Count == 0)
        {
            findings.Add(new ReleaseFinding("regras", null, "Cadastre ao menos uma regra de material antes de liberar.", "lines_missing"));
        }

        for (var i = 0; i < checkedDoc.Lines.Count; i++)
        {
            var line = checkedDoc.Lines[i];
            var name = $"Regra de material {i + 1}";
            AddIssues(findings, "regras", line.Id, name, line.Item?.Issues);
            AddIssues(findings, "regras", line.Id, name, line.Quantity?.Issues);
            AddIssues(findings, "regras", line.Id, name, line.When?.Issues);
            AddIssues(findings, "regras", line.Id, name, line.Problems);
            foreach (var code in PossibleCodes(line.Item?.Formula, tables, items, checkedDoc.Variables))
            {
                if (items.FindByCode(code) is not { } item)
                {
                    continue;
                }

                if (item.Kind == RuleItemKind.Service)
                {
                    findings.Add(new ReleaseFinding("regras", line.Id, $"{name}: o item '{code}' é um Serviço, e a lista de materiais não aceita Serviço.", "item_service"));
                }

                if (line.UnitId is { } unit && units.Convert(item.Info.Id, 1m, unit, item.Info.StockUnitId) is null)
                {
                    findings.Add(new ReleaseFinding("regras", line.Id, $"{name}: o item '{code}' não aceita a unidade escolhida. Cadastre a conversão no item ou mude a unidade.", EngineErrorCodes.UnitConversionMissing));
                }
            }
        }

        foreach (var c in checkedDoc.Checks)
        {
            AddIssues(findings, "verificacoes", c.Id, $"Verificação '{Short(c.Message)}'", c.Issues);
        }

        // CFG-06 CA 5: regra de roteiro "Com erro" ou letra repetida impede a liberação.
        foreach (var r in checkedDoc.RoutingRules)
        {
            var name = $"Regra de roteiro da etapa {r.Code}";
            AddIssues(findings, "roteiro", r.Id, name, r.When?.Issues);
            AddIssues(findings, "roteiro", r.Id, name, r.Hours?.Issues);
            AddIssues(findings, "roteiro", r.Id, name, r.Problems);
        }

        foreach (var issue in unassigned)
        {
            findings.Add(new ReleaseFinding("definicao", null, $"{Capital(issue.Location.ToString())}: {issue.Message}", issue.Code));
        }

        return new ReleaseEvaluation(Dedupe(findings), Warnings(checkedDoc));
    }

    /// <summary>Avisos que não impedem (CA 15 e 16): constantes vazias ou "A validar" usadas em regra e mais de 200 regras que sempre entram.</summary>
    public static IReadOnlyList<string> Warnings(DefinitionDoc doc)
    {
        var warnings = new List<string>();
        var insights = RuleInsightsBuilder.Build(doc, []);
        var usage = insights.Usage.ToDictionary(u => u.Id);
        var empty = new List<string>();
        var toValidate = new List<string>();
        foreach (var constant in doc.Constants.Where(c => c.Id is not null))
        {
            if (!usage.TryGetValue(constant.Id!.Value, out var used) || used.UsedBy.Count == 0)
            {
                continue;
            }

            var where = string.Join(", ", used.UsedBy.Take(3).Select(u => u.Label)) + (used.UsedBy.Count > 3 ? " e outras" : string.Empty);
            if (constant.Value is null)
            {
                empty.Add($"'{constant.Label}' (usada em {where})");
            }
            else if (constant.ValidationStatus == ValidationStatus.ToValidate)
            {
                toValidate.Add($"'{constant.Label}' (usada em {where})");
            }
        }

        if (empty.Count > 0)
        {
            warnings.Add($"{empty.Count} constante(s) técnica(s) sem valor cadastrado e usada(s) em regra: {string.Join("; ", empty.Take(5))}. A regra mostra \"Valor não cadastrado\" no cálculo.");
        }

        if (toValidate.Count > 0)
        {
            warnings.Add($"{toValidate.Count} constante(s) técnica(s) ainda \"A validar\" e usada(s) em regra: {string.Join("; ", toValidate.Take(5))}.");
        }

        var always = doc.Lines.Count(l => l.When is null || l.When.RuleKind == "Always");
        if (always > 200)
        {
            warnings.Add("A BOM da OS aceita até 200 linhas; este configurador pode passar disso (" + always + " regras sempre entram).");
        }

        return warnings;
    }

    private static void AddIssues(List<ReleaseFinding> findings, string tab, Guid? id, string name, IReadOnlyList<RuleIssueDoc>? issues)
    {
        foreach (var issue in issues ?? [])
        {
            findings.Add(new ReleaseFinding(tab, id, $"{name}: {issue.Message}", issue.Code));
        }
    }

    private static List<ReleaseFinding> Dedupe(List<ReleaseFinding> findings) => findings.Distinct().Take(50).ToList();

    /// <summary>Todo item que a fórmula pode resultar: os <c>ITEM("código")</c> dela, as células de item das colunas lidas por <c>BUSCAR</c> e o que os cálculos citados por nome alcançam do mesmo jeito.</summary>
    internal static IEnumerable<string> PossibleCodes(string? formula, IReadOnlyList<TableDoc> tables, IRuleItemCatalog items, IReadOnlyList<VariableDoc> variables)
    {
        if (formula is null || FormulaParser.Parse(formula) is not { IsSuccess: true, Tree: { } tree })
        {
            yield break;
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var followed = new HashSet<string>(StringComparer.Ordinal);
        var stack = new Stack<Node>();
        stack.Push(tree);
        while (stack.Count > 0)
        {
            var node = stack.Pop();

            // Item vindo de um cálculo (nome de cálculo na fórmula): segue até a fórmula dele, uma vez só por nome (protege de ciclo).
            if (node is NameNode name && followed.Add(name.Name) && variables.FirstOrDefault(v => v.Key == name.Name)?.Formula is { } inner
                && FormulaParser.Parse(inner) is { IsSuccess: true, Tree: { } innerTree })
            {
                stack.Push(innerTree);
            }

            if (node is CallNode { Function: "ITEM", Arguments: [TextNode text] } && seen.Add(text.Value))
            {
                yield return text.Value;
            }

            if (node is CallNode { Function: "BUSCAR" or "BUSCAR_FAIXA", Arguments: [NameNode table, NameNode column, ..] }
                && tables.FirstOrDefault(t => t.Key == table.Name) is { } found)
            {
                var index = found.Columns.ToList().FindIndex(c => c.Key == column.Name);
                if (index >= 0 && found.Columns[index].Kind == ColumnKind.Item)
                {
                    foreach (var row in found.Rows)
                    {
                        if (index < row.Count && Guid.TryParse(row[index], out var id) && items.Find(id)?.Info.Code is { } code && seen.Add(code))
                        {
                            yield return code;
                        }
                    }
                }
            }

            foreach (var child in node.Children)
            {
                stack.Push(child);
            }
        }
    }

    private static string Short(string text) => text.Length > 40 ? text[..40] + "…" : text;

    private static string Capital(string text) => text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];
}
