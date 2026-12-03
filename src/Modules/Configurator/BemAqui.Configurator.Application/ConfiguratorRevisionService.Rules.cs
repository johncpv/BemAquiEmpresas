using BemAqui.BuildingBlocks.Persistence;
using BemAqui.Configurator.Domain.Engine;
using BemAqui.Configurator.Domain.Registry;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Configurator.Application;

public sealed partial class ConfiguratorRevisionService
{
    private const int MaxRuleItemIds = 5_000;

    /// <summary>Todo item que a regra cita: ids guardados pela regra pronta (Produto e "Qual item") e códigos de <c>ITEM("...")</c> na fórmula livre.</summary>
    private static (HashSet<Guid> Ids, HashSet<string> Codes, HashSet<Guid> Units) RuleRefs(DefinitionDoc doc)
    {
        var ids = new HashSet<Guid>();
        var codes = new HashSet<string>(StringComparer.Ordinal);
        var units = new HashSet<Guid>();
        foreach (var part in ItemParts(doc))
        {
            if (part.RuleParams is { } parameters && ids.Count < MaxRuleItemIds)
            {
                RuleJson.CollectIds(parameters, ids);
            }
        }

        foreach (var part in AllParts(doc))
        {
            if (part.RuleKind == "Free" && part.RuleParams is { ValueKind: System.Text.Json.JsonValueKind.Object } p && p.TryGetProperty("formula", out var f)
                && f.ValueKind == System.Text.Json.JsonValueKind.String && FormulaParser.Parse(f.GetString()) is { IsSuccess: true, Tree: { } tree })
            {
                foreach (var code in ItemCodes(tree))
                {
                    if (codes.Count < MaxRuleItemIds)
                    {
                        codes.Add(code);
                    }
                }
            }
        }

        foreach (var line in doc.Lines.Where(l => l.UnitId is not null))
        {
            units.Add(line.UnitId!.Value);
        }

        return (ids, codes, units);
    }

    private static IEnumerable<string> ItemCodes(Node tree)
    {
        var stack = new Stack<Node>();
        stack.Push(tree);
        while (stack.Count > 0)
        {
            var node = stack.Pop();
            if (node is CallNode { Function: "ITEM", Arguments: [TextNode text] })
            {
                yield return text.Value;
            }

            foreach (var child in node.Children)
            {
                stack.Push(child);
            }
        }
    }

    private static IEnumerable<RuleFields> ItemParts(DefinitionDoc doc)
    {
        if (doc.ProductRule is not null)
        {
            yield return doc.ProductRule;
        }

        foreach (var line in doc.Lines.Where(l => l.Item is not null))
        {
            yield return line.Item!;
        }
    }

    private static IEnumerable<RuleFields> AllParts(DefinitionDoc doc)
    {
        foreach (var variable in doc.Variables)
        {
            yield return variable;
        }

        if (doc.ProductRule is not null)
        {
            yield return doc.ProductRule;
        }

        foreach (var line in doc.Lines)
        {
            foreach (var part in new[] { line.Item, line.Quantity, line.When }.Where(p => p is not null))
            {
                yield return part!;
            }
        }

        foreach (var check in doc.Checks)
        {
            yield return check;
        }
    }

    /// <summary>Ids de item citados pelas regras (para a tela mostrar código e nome do item fixo).</summary>
    internal static HashSet<Guid> RuleItemIds(DefinitionDoc doc) => RuleRefs(doc).Ids;

    /// <summary>Os itens das tabelas e das regras, as conversões e as unidades, numa leitura só do Estoque (M-6).</summary>
    private Task<RuleKit> LoadKitAsync(DefinitionDoc doc, IEnumerable<TableDoc> tables, CancellationToken cancellationToken)
    {
        var (ids, codes, units) = RuleRefs(doc);
        ids.UnionWith(ItemIdsOf(tables));
        return ports.LoadRuleKitAsync(ids, codes, units, cancellationToken);
    }

    /// <summary>
    /// "Excluir cálculo" (CFG-02a CA 6): o cálculo usado por outra regra só sai com a confirmação; sem ela, 422 <c>in_use</c> com a lista de quem o usa. Nada é
    /// apagado em cascata: as regras que o usavam ficam "Com erro" no mesmo salvar.
    /// </summary>
    public async Task<Result<RevisionView>> DeleteVariableAsync(Guid configuratorId, Guid revisionId, Guid variableId, DeleteVariableInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var loaded = await LoadDraftAsync(configuratorId, revisionId, input.Version, cancellationToken);
        if (loaded.IsFailure)
        {
            return loaded.Error!;
        }

        var revision = loaded.Value;
        var variable = revision.Definition.Variables.FirstOrDefault(v => v.Id == variableId);
        if (variable is null)
        {
            return Error.NotFound("variable_not_found", "Cálculo não encontrado nesta revisão.");
        }

        var tables = (await db.ConfiguratorTables.AsNoTracking().Where(t => t.RevisionId == revisionId).ToListAsync(cancellationToken)).Select(ToDoc).ToList();
        var usedBy = RuleInsightsBuilder.Build(revision.Definition, tables).Usage.FirstOrDefault(u => u.Id == variableId)?.UsedBy ?? [];
        if (usedBy.Count > 0 && !input.ConfirmUse)
        {
            var list = string.Join(", ", usedBy.Take(10).Select(u => u.Label));
            return Error.Validation("in_use", $"O cálculo '{variable.Label}' é usado em {usedBy.Count} regra(s): {list}. Confirme a exclusão para deixá-las \"Com erro\".",
                new Dictionary<string, string[]> { ["variableId"] = [.. usedBy.Select(u => u.Label)] });
        }

        var definition = revision.Definition with { Variables = revision.Definition.Variables.Where(v => v.Id != variableId).ToList() };
        return await SaveAsync(configuratorId, revisionId, new SaveRevisionInput(input.Version, definition, [], []), cancellationToken);
    }
}
