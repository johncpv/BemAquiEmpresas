using System.Security.Cryptography;
using System.Text;
using BemAqui.Configurator.Domain.Engine;
using BemAqui.Configurator.Domain.Registry;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Configurator.Application;

/// <summary>
/// Análise de uma fórmula em edição (CFG-02d CA 2): roda só o analisador e a conferência estática sobre a revisão <b>gravada</b> mais o texto digitado, sem calcular
/// e sem consultar o Estoque (o <c>ITEM</c> é conferido ao salvar). Devolve os erros com a posição ou o tipo do resultado. Os limites de tamanho são os do motor
/// (o analisador recusa o texto grande antes de qualquer trabalho) e o uso tem política de taxa por usuário na rota.
/// </summary>
public sealed class ConfiguratorAnalysisService(IConfiguratorDb db)
{
    private const string TemporaryKey = "analise_edicao";

    public async Task<Result<AnalysisView>> AnalyzeAsync(Guid configuratorId, Guid revisionId, AnalyzeInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var revision = await db.ConfiguratorRevisions.AsNoTracking().FirstOrDefaultAsync(r => r.Id == revisionId && r.ConfiguratorId == configuratorId, cancellationToken);
        if (revision is null || !await db.Configurators.AnyAsync(c => c.Id == configuratorId, cancellationToken))
        {
            return ConfiguratorRules.NotFound();
        }

        var text = input.Formula ?? string.Empty;
        var parsed = FormulaParser.Parse(text);
        if (parsed is { IsSuccess: false, Error: { } error })
        {
            return new AnalysisView(false, null, null, [new AnalysisIssue(error.Code, error.Message, error.Start, error.End)]);
        }

        var tables = (await db.ConfiguratorTables.AsNoTracking().Where(t => t.RevisionId == revisionId).ToListAsync(cancellationToken)).Select(ConfiguratorRevisionService.ToDoc).ToList();
        var definition = DefinitionMapper.ToEngine(revision.Definition, tables, _ => null, includeBroken: true);
        var expected = Enum.TryParse<FormulaType>(input.Expected, out var wanted) && Enum.IsDefined(wanted) && wanted != FormulaType.Any ? wanted : (FormulaType?)null;
        var existing = input.VariableId is { } variableId ? revision.Definition.Variables.FirstOrDefault(v => v.Id == variableId) : null;
        var key = existing?.Key ?? UniqueKey(definition);
        var calculations = definition.Calculations.Where(c => c.Key != key).ToList();
        calculations.Add(new CalculationDef(key, text, expected));
        var check = DefinitionChecker.Check(definition with { Calculations = calculations }, new AnyItemLookup());
        var errors = check.Errors
            .Where(e => (e.Location.Kind == LocationKind.Calculation && e.Location.Key == key) || (e.Code == EngineErrorCodes.Cycle && e.Message.Contains(key, StringComparison.Ordinal)))
            .Select(e => new AnalysisIssue(e.Code, e.Message, e.Start, e.End)).ToList();
        if (errors.Count > 0)
        {
            return new AnalysisView(false, null, null, errors);
        }

        var type = check.CalculationTypes.TryGetValue(key, out var found) ? found.ToString() : null;
        return new AnalysisView(true, type, UnitOf(parsed.Tree, revision.Definition), []);
    }

    /// <summary>Quando a fórmula é um valor só (<c>area</c>), a unidade dele; fórmula composta não tem unidade conhecida.</summary>
    private static string? UnitOf(Node? tree, DefinitionDoc definition)
    {
        if (tree is not NameNode name)
        {
            return null;
        }

        return definition.Questions.FirstOrDefault(q => q.Key == name.Name)?.UnitLabel
            ?? definition.Constants.FirstOrDefault(c => c.Key == name.Name)?.UnitLabel
            ?? definition.Variables.FirstOrDefault(v => v.Key == name.Name)?.UnitLabel;
    }

    private static string UniqueKey(ConfiguratorDefinition definition)
    {
        var taken = definition.Questions.Select(q => q.Key).Concat(definition.Constants.Select(c => c.Key)).Concat(definition.Calculations.Select(c => c.Key)).ToHashSet(StringComparer.Ordinal);
        var key = TemporaryKey;
        for (var i = 2; taken.Contains(key); i++)
        {
            key = TemporaryKey + i.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        return key;
    }

    /// <summary>Aceita qualquer código: a análise não consulta o Estoque. O id sai do código para dois itens nunca repetirem o id.</summary>
    private sealed class AnyItemLookup : IItemLookup
    {
        public ItemInfo? Find(string code)
        {
            var hash = SHA256.HashData(Encoding.UTF8.GetBytes(code));
            return new ItemInfo(new Guid(hash.AsSpan(0, 16)), code, true, Guid.Empty);
        }
    }
}
