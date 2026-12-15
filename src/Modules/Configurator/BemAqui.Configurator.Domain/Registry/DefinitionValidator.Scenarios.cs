using BemAqui.Configurator.Domain.Engine;

namespace BemAqui.Configurator.Domain.Registry;

public static partial class DefinitionValidator
{
    /// <summary>Cenários por configurador (CFG-02b CA 15).</summary>
    public const int MaxScenarios = 100;

    public const int ScenarioNameMax = 80;

    public const int ScenarioNotesMax = 200;

    /// <summary>Linhas da lista esperada de um cenário: no máximo as regras de material que o motor aceita.</summary>
    public const int MaxExpectedLines = EngineLimits.MaxMaterialRules;

    public const int QuantityDecimals = 4;

    /// <summary>
    /// Cenários (CFG-02b CA 15 e 17): id estável atribuído aqui, nome e observação limpos, respostas com chave válida e valor curto, lista esperada
    /// com item único e quantidade de 0 a 12 dígitos inteiros e 4 casas. Não confere se a chave ainda é pergunta (o cenário sobrevive à exclusão da
    /// pergunta) nem se o item existe: o item é conferido no Estoque pela aplicação, em lote.
    /// </summary>
    internal static List<ScenarioDoc> Scenarios(IReadOnlyList<ScenarioDoc> input, ValidationContext context, ValidationBag bag)
    {
        var result = new List<ScenarioDoc>(input.Count);
        if (input.Count > MaxScenarios)
        {
            bag.Add("scenarios", $"O configurador tem no máximo {MaxScenarios} cenários.");
            return result;
        }

        var known = context.Existing.Scenarios.Where(s => s.Id is not null).Select(s => s.Id!.Value).ToHashSet();
        var stored = context.Existing.Scenarios.Where(s => s.Id is not null).ToDictionary(s => s.Id!.Value);
        var seen = new HashSet<Guid>();
        for (var i = 0; i < input.Count; i++)
        {
            var s = input[i];
            var path = $"scenarios[{i}]";
            if (s is null)
            {
                bag.Add(path, "Cenário vazio.");
                continue;
            }

            Unknown(bag, path, s.Extra);
            var id = ResolveId(bag, path, s.Id, known, seen, context.NewId);
            var name = TextInput.Read(bag, path + ".name", s.Name, ScenarioNameMax, true, "o nome do cenário");
            var notes = TextInput.Read(bag, path + ".notes", s.Notes, ScenarioNotesMax, false, "a observação");
            // Caso de teste (CFG-02c): marca, esperado e conferência são do servidor. O que o cliente mandou nesses campos é descartado; o gravado volta.
            var scenario = new ScenarioDoc(id, name ?? string.Empty, notes, ScenarioAnswers(s.Answers ?? [], path, bag), ExpectedLines(s.Expected ?? [], path, bag));
            if (stored.TryGetValue(id, out var previous) && previous.IsTestCase)
            {
                scenario = scenario with { IsTestCase = true, TestExpected = previous.TestExpected, CheckedBy = previous.CheckedBy, CheckedAt = previous.CheckedAt };
            }

            result.Add(scenario);
        }

        return result;
    }

    private static List<ScenarioAnswerDoc> ScenarioAnswers(IReadOnlyList<ScenarioAnswerDoc> input, string scenarioPath, ValidationBag bag)
    {
        var result = new List<ScenarioAnswerDoc>(input.Count);
        if (input.Count > EngineLimits.MaxQuestions)
        {
            bag.Add(scenarioPath + ".answers", $"Um cenário tem no máximo {EngineLimits.MaxQuestions} respostas.");
            return result;
        }

        var keys = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < input.Count; i++)
        {
            var a = input[i];
            var path = $"{scenarioPath}.answers[{i}]";
            if (a is null)
            {
                bag.Add(path, "Resposta vazia.");
                continue;
            }

            Unknown(bag, path, a.Extra);
            if (!Names.IsValidKey(a.Key?.Trim()))
            {
                bag.Add(path + ".key", "A chave da resposta é inválida.");
                continue;
            }

            var key = a.Key!.Trim();
            if (!keys.Add(key))
            {
                bag.Add(path + ".key", $"A resposta '{key}' está repetida.");
            }

            var value = TextInput.Read(bag, path + ".value", a.Value, EngineLimits.MaxTextValueLength, true, "o valor da resposta");
            if (value is not null)
            {
                result.Add(new ScenarioAnswerDoc(key, value));
            }
        }

        return result;
    }

    private static List<ExpectedLineDoc> ExpectedLines(IReadOnlyList<ExpectedLineDoc> input, string scenarioPath, ValidationBag bag)
    {
        var result = new List<ExpectedLineDoc>(input.Count);
        if (input.Count > MaxExpectedLines)
        {
            bag.Add(scenarioPath + ".expected", $"A lista esperada tem no máximo {MaxExpectedLines} linhas.");
            return result;
        }

        var items = new HashSet<Guid>();
        for (var i = 0; i < input.Count; i++)
        {
            var e = input[i];
            var path = $"{scenarioPath}.expected[{i}]";
            if (e is null)
            {
                bag.Add(path, "Linha vazia.");
                continue;
            }

            Unknown(bag, path, e.Extra);
            if (e.ItemId == Guid.Empty)
            {
                bag.Add(path + ".itemId", "Escolha o item.");
            }
            else if (!items.Add(e.ItemId))
            {
                bag.Add(path + ".itemId", "O item está repetido na lista esperada.");
            }

            if (e.Quantity < 0m || e.Quantity > RegistryLimits.NumberCeiling || Math.Round(e.Quantity, QuantityDecimals) != e.Quantity)
            {
                bag.Add(path + ".quantity", $"A quantidade vai de 0 a {Numbers.Format(RegistryLimits.NumberCeiling)}, com até {QuantityDecimals} casas decimais.");
            }

            result.Add(e with { Extra = null });
        }

        return result;
    }
}
