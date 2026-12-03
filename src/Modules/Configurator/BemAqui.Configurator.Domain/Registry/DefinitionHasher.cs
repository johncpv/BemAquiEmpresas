using System.Security.Cryptography;
using System.Text;
using BemAqui.Configurator.Domain.Engine;

namespace BemAqui.Configurator.Domain.Registry;

/// <summary>
/// <c>definition_hash</c> (CA 29): SHA-256 da serialização canônica da definição e das tabelas técnicas. Campos em ordem fixa, texto com o tamanho
/// na frente (sem ambiguidade de separador), números normalizados (1,0 e 1,00 dão o mesmo hash), tabelas ordenadas pela chave. A situação de
/// validação das constantes não entra: o hash identifica o conteúdo que calcula, e "Marcar como validado" não o muda.
/// </summary>
public static class DefinitionHasher
{
    public static string Compute(DefinitionDoc definition, IEnumerable<TableDoc> tables)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(tables);
        var text = new StringBuilder();
        text.Append('v').Append(definition.SchemaVersion).Append('\n');
        text.Append("questions:").Append(definition.Questions.Count).Append('\n');
        foreach (var question in definition.Questions)
        {
            Question(text, question);
        }

        text.Append("constants:").Append(definition.Constants.Count).Append('\n');
        foreach (var constant in definition.Constants)
        {
            Constant(text, constant);
        }

        var ordered = tables.OrderBy(t => t.Key, StringComparer.Ordinal).ToList();
        text.Append("tables:").Append(ordered.Count).Append('\n');
        foreach (var table in ordered)
        {
            Table(text, table);
        }

        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString()))).ToLowerInvariant();
    }

    /// <summary>Forma canônica de um elemento, para comparar "mudou ou não" no resumo da auditoria.</summary>
    internal static string Canonical(QuestionDoc question)
    {
        var text = new StringBuilder();
        Question(text, question);
        return text.ToString();
    }

    internal static string Canonical(ConstantDoc constant)
    {
        var text = new StringBuilder();
        Constant(text, constant);
        return text.ToString();
    }

    internal static string CanonicalHeader(TableDoc table)
    {
        var text = new StringBuilder();
        Header(text, table);
        return text.ToString();
    }

    internal static string CanonicalRow(IReadOnlyList<string?> row)
    {
        var text = new StringBuilder();
        foreach (var cell in row)
        {
            Write(text, cell);
        }

        return text.ToString();
    }

    private static void Question(StringBuilder text, QuestionDoc q)
    {
        Write(text, q.Id?.ToString("D"));
        Write(text, q.Key);
        Write(text, q.Label);
        Write(text, q.Kind.ToString());
        Write(text, q.UnitLabel);
        Write(text, q.IsRequired ? "1" : "0");
        Write(text, Number(q.Min));
        Write(text, Number(q.Max));
        text.Append("o:").Append(q.Options?.Count ?? 0).Append(';');
        foreach (var option in q.Options ?? [])
        {
            Write(text, option.Value);
            Write(text, option.Label);
        }

        Write(text, q.DefaultValue);
        Write(text, q.GroupName);
        Write(text, q.AnsweredBy.ToString());
        Write(text, q.IsCommercial ? "1" : "0");
        Write(text, q.InSpecification ? "1" : "0");
        Write(text, q.CheckOnQuality ? "1" : "0");
        Write(text, q.HelpText);
        text.Append('\n');
    }

    private static void Constant(StringBuilder text, ConstantDoc c)
    {
        Write(text, c.Id?.ToString("D"));
        Write(text, c.Key);
        Write(text, c.Label);
        Write(text, Number(c.Value));
        Write(text, c.UnitLabel);
        Write(text, c.Notes);
        text.Append('\n');
    }

    private static void Header(StringBuilder text, TableDoc t)
    {
        Write(text, t.Id?.ToString("D"));
        Write(text, t.Key);
        Write(text, t.Name);
        Write(text, t.Kind.ToString());
        Write(text, t.Notes);
        text.Append("c:").Append(t.Columns.Count).Append(';');
        foreach (var column in t.Columns)
        {
            Write(text, column.Id?.ToString("D"));
            Write(text, column.Key);
            Write(text, column.Label);
            Write(text, column.Kind.ToString());
            Write(text, column.Role.ToString());
            Write(text, column.UnitLabel);
        }
    }

    private static void Table(StringBuilder text, TableDoc t)
    {
        Header(text, t);
        text.Append("r:").Append(t.Rows.Count).Append('\n');
        foreach (var row in t.Rows)
        {
            text.Append(CanonicalRow(row)).Append('\n');
        }
    }

    private static string? Number(decimal? value) => value is { } v ? Numbers.Format(v) : null;

    private static void Write(StringBuilder text, string? value)
    {
        if (value is null)
        {
            text.Append("~;");
            return;
        }

        text.Append(value.Length).Append(':').Append(value).Append(';');
    }
}
