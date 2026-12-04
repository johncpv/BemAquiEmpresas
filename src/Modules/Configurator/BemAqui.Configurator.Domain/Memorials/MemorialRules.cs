using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using BemAqui.Configurator.Domain.Engine;
using BemAqui.Configurator.Domain.Registry;

namespace BemAqui.Configurator.Domain.Memorials;

/// <summary>O que falta para validar: <c>Kind</c> é <c>product</c>, <c>line</c>, <c>calculation</c>, <c>check</c>, <c>blocked</c> ou <c>outdated</c>.</summary>
public sealed record ValidationIssue(string Kind, string Title, Guid? LineId = null);

/// <summary>Regras puras do memorial (CFG-03a): estimativas (S-7), respostas gravadas, <c>validated_hash</c> (S-3) e o que impede validar (CA 28, S-4, S-8).</summary>
public static class MemorialRules
{
    /// <summary>Teto de linhas da BOM da OS (<c>BomRules.MaxLines</c> da Engenharia), avisado na validação (revisão §8.7). Cópia do valor: o Configurador não lê a Engenharia.</summary>
    public const int BomMaxLines = 200;

    /// <summary>
    /// CFG-04a CA 13 (S-5): alguma resposta de pergunta "muda o que foi vendido" (<paramref name="commercialKeys"/>) é diferente entre as duas listas
    /// (ausente de um lado e presente do outro também conta). Número compara normalizado (1,0 = 1,00).
    /// </summary>
    public static bool CommercialChanged(IEnumerable<AnswerDoc> before, IEnumerable<AnswerDoc> after, IReadOnlySet<string> commercialKeys)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        ArgumentNullException.ThrowIfNull(commercialKeys);
        if (commercialKeys.Count == 0)
        {
            return false;
        }

        var old = before.Where(a => commercialKeys.Contains(a.Key)).ToDictionary(a => a.Key, Normal, StringComparer.Ordinal);
        var now = after.Where(a => commercialKeys.Contains(a.Key)).ToDictionary(a => a.Key, Normal, StringComparer.Ordinal);
        return old.Count != now.Count || old.Any(o => !now.TryGetValue(o.Key, out var value) || !string.Equals(value, o.Value, StringComparison.Ordinal));
    }

    /// <summary>
    /// Completa as respostas de Engenharia que ninguém informou com o valor inicial da pergunta e as marca como "Estimado" (S-7). Pergunta do Comercial e
    /// pergunta sem valor inicial ficam como vieram (a obrigatória ausente é recusada pelo motor). Informar a medida tira a marca.
    /// </summary>
    public static (Dictionary<string, InputValue> Inputs, List<string> Estimated) FillEstimates(DefinitionDoc definition, IReadOnlyDictionary<string, InputValue> informed)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(informed);
        var inputs = new Dictionary<string, InputValue>(informed, StringComparer.Ordinal);
        var estimated = new List<string>();
        foreach (var question in definition.Questions.Where(q => q.AnsweredBy == AnsweredBy.Engineering && !string.IsNullOrWhiteSpace(q.DefaultValue)))
        {
            if (inputs.ContainsKey(question.Key) || Parse(question.Kind, question.DefaultValue!) is not { } value)
            {
                continue;
            }

            inputs[question.Key] = value;
            estimated.Add(question.Key);
        }

        estimated.Sort(StringComparer.Ordinal);
        return (inputs, estimated);
    }

    /// <summary>O texto invariável de uma resposta no tipo da pergunta; o que não vira o tipo devolve <c>null</c>.</summary>
    public static InputValue? Parse(QuestionKind kind, string text) => kind switch
    {
        QuestionKind.Boolean => bool.TryParse(text, out var flag) ? InputValue.Of(flag) : null,
        QuestionKind.Option => InputValue.Of(text),
        _ => decimal.TryParse(text, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var number) ? InputValue.Of(number) : null,
    };

    /// <summary>As respostas como o memorial as grava (ordenadas pela chave, número normalizado).</summary>
    public static List<AnswerDoc> ToDocs(IReadOnlyDictionary<string, InputValue> inputs)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        return inputs.OrderBy(i => i.Key, StringComparer.Ordinal).Select(i => new AnswerDoc(i.Key, i.Value.Kind, i.Value.Kind switch
        {
            InputKind.Number => Numbers.Format(i.Value.Number),
            InputKind.Logical => i.Value.Flag ? "true" : "false",
            _ => i.Value.Text ?? string.Empty,
        })).ToList();
    }

    /// <summary>As respostas gravadas de volta para o motor, sem as estimativas (que são preenchidas de novo pelo valor inicial vigente).</summary>
    public static Dictionary<string, InputValue> FromDocs(IEnumerable<AnswerDoc> answers, IEnumerable<string> estimated)
    {
        ArgumentNullException.ThrowIfNull(answers);
        var skip = estimated?.ToHashSet(StringComparer.Ordinal) ?? [];
        var result = new Dictionary<string, InputValue>(StringComparer.Ordinal);
        foreach (var answer in answers.Where(a => !skip.Contains(a.Key)))
        {
            InputValue? value = answer.Kind switch
            {
                InputKind.Number => decimal.TryParse(answer.Value, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var n) ? InputValue.Of(n) : null,
                InputKind.Logical => InputValue.Of(answer.Value == "true"),
                _ => InputValue.Of(answer.Value),
            };
            if (value is { } v)
            {
                result[answer.Key] = v;
            }
        }

        return result;
    }

    /// <summary>
    /// <c>validated_hash</c> (S-3): SHA-256 da serialização canônica da raiz e da revisão do memorial (o hash de um não vale para outro, M2), das respostas,
    /// das estimativas, do produto (e se foi definido pela Engenharia), das linhas finais com os ajustes e do <c>definition_hash</c> e da versão do motor.
    /// Campos com o tamanho na frente e números normalizados (1,0 e 1,00 dão o mesmo hash).
    /// </summary>
    public static string ValidatedHash(Configuration configuration, IEnumerable<ConfigurationLine> lines)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(lines);
        var text = new StringBuilder();
        Field(text, "root", configuration.RootId.ToString("D"));
        Field(text, "revision", configuration.Revision.ToString(CultureInfo.InvariantCulture));
        Field(text, "definition", configuration.DefinitionHash);
        Field(text, "engine", configuration.EngineVersion.ToString(CultureInfo.InvariantCulture));
        Field(text, "configurator_revision", configuration.ConfiguratorRevisionId.ToString("D"));
        foreach (var answer in configuration.Inputs.OrderBy(a => a.Key, StringComparer.Ordinal))
        {
            Field(text, "answer", answer.Key + "=" + answer.Kind + ":" + Normal(answer));
        }

        foreach (var key in configuration.EstimatedKeys.Order(StringComparer.Ordinal))
        {
            Field(text, "estimated", key);
        }

        Field(text, "product", configuration.ProductItemId?.ToString("D") ?? "-");
        Field(text, "product_defined", configuration.ProductDefinedReason ?? "-");
        foreach (var line in lines.OrderBy(l => l.Sequence).ThenBy(l => l.Id))
        {
            Field(text, "line", string.Join('|',
                line.Sequence.ToString(CultureInfo.InvariantCulture),
                line.Source.ToString(),
                line.ItemId?.ToString("D") ?? "-",
                line.Quantity is { } q ? Numbers.Format(q) : "-",
                line.UnitId?.ToString("D") ?? "-",
                Numbers.Format(line.ScrapPct),
                line.IsRemoved ? "removed" : "kept",
                line.OverrideReason ?? "-",
                line.OriginalItemId?.ToString("D") ?? "-",
                line.OriginalQuantity is { } o ? Numbers.Format(o) : "-"));
        }

        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString()))).ToLowerInvariant();
    }

    private static string Normal(AnswerDoc answer) =>
        answer.Kind == InputKind.Number && decimal.TryParse(answer.Value, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var n)
            ? Numbers.Format(n)
            : answer.Value;

    private static void Field(StringBuilder text, string name, string value) =>
        text.Append(name).Append(':').Append(value.Length.ToString(CultureInfo.InvariantCulture)).Append(':').Append(value).Append('\n');

    /// <summary>
    /// O que impede validar (CA 28, S-4, S-8): revisão do configurador substituída ("Regras desatualizadas"), verificação que bloqueia, produto não definido,
    /// linha com pendência e cálculo ou verificação sem valor. Alerta não impede. A lista vem na ordem da tela. Sem <paramref name="detailed"/> (quem só tem
    /// <c>configurator.configure</c>, S-1), o motivo da linha não vem (pode citar constante ou tabela) e a mensagem da verificação sai sem as marcas <c>{chave}</c>.
    /// </summary>
    public static IReadOnlyList<ValidationIssue> Issues(
        Configuration configuration, IEnumerable<ConfigurationLine> lines, IEnumerable<ConfigurationCheck> checks, bool rulesOutdated, int notePendings, bool detailed = true)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(lines);
        ArgumentNullException.ThrowIfNull(checks);
        var issues = new List<ValidationIssue>();
        if (rulesOutdated)
        {
            issues.Add(new ValidationIssue("outdated", "Regras desatualizadas: recalcule com a revisão liberada vigente do configurador."));
        }

        foreach (var check in checks.Where(c => c.Severity == CheckSeverity.Block && c.State == CheckState.Failed))
        {
            var text = check.Message ?? check.Label;
            issues.Add(new ValidationIssue("blocked", "Não pode seguir: " + (detailed ? text : Plain(text))));
        }

        if (configuration.ProductItemId is null)
        {
            issues.Add(new ValidationIssue("product", "Produto não definido: use \"Definir produto\"."));
        }

        foreach (var line in lines.Where(l => !l.IsRemoved && l.Pending != PendingKind.None).OrderBy(l => l.Sequence))
        {
            issues.Add(new ValidationIssue("line", (line.Pending == PendingKind.ToDefine ? "Valor não cadastrado" : "Fora das regras") + " na linha " + line.Sequence.ToString(CultureInfo.InvariantCulture)
                + (detailed && line.PendingReason is { } reason ? ": " + reason : "."), line.Id));
        }

        if (notePendings > 0)
        {
            issues.Add(new ValidationIssue("calculation", notePendings == 1 ? "1 cálculo ou verificação sem valor: mude as respostas ou corrija a regra." : $"{notePendings} cálculos ou verificações sem valor: mude as respostas ou corrija a regra."));
        }

        return issues;
    }

    /// <summary>
    /// Texto do autor sem as marcas <c>{chave}</c> que o motor não trocou (ficam "…"): para quem não vê a explicação, nenhuma chave de constante ou cálculo
    /// sai do servidor (S-1). Vazio vira "Verificação".
    /// </summary>
    public static string Plain(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return "Verificação";
        }

        var builder = new StringBuilder(text.Length);
        var i = 0;
        while (i < text.Length)
        {
            var close = text[i] == '{' ? text.IndexOf('}', i + 1) : -1;
            if (close > i)
            {
                builder.Append('…');
                i = close + 1;
            }
            else
            {
                builder.Append(text[i]);
                i++;
            }
        }

        return builder.ToString();
    }
}
