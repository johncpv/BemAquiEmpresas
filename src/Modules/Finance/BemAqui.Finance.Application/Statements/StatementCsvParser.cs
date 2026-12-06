using System.Globalization;
using System.Text;
using BemAqui.SharedKernel;

namespace BemAqui.Finance.Application.Statements;

/// <summary>
/// Extrato por CSV no modelo do sistema (BNK-04 CA 2), só para conta de gateway: cabeçalho <c>data;descricao;valor;id</c> (o <c>id</c> é
/// opcional). Aceita <c>;</c> ou <c>,</c>, data <c>dd/MM/yyyy</c> ou <c>yyyy-MM-dd</c>, valor com sinal (<c>1.234,56</c> ou <c>1234.56</c>,
/// no máximo 2 casas). Qualquer linha inválida recusa o arquivo inteiro, com a lista das primeiras. Devolve o mesmo <see cref="OfxStatement"/>
/// do OFX para a importação seguir o mesmo caminho (sem duplicar, saldo, conciliação). Sem dado do arquivo na mensagem além do número da linha.
/// </summary>
public static class StatementCsvParser
{
    public const string Template = "data;descricao;valor;id\r\n05/12/2026;Repasse do dia;1500,00;REP-0001\r\n05/12/2026;Tarifa de transferência;-3,50;TAR-0001\r\n";
    public const string NotCsv = "O arquivo não está no modelo. Use o cabeçalho data;descricao;valor;id (o id é opcional) e baixe o modelo na tela.";
    /// <summary>Prefixo do id do CSV: não colide com o <c>FITID</c> de um OFX da mesma conta.</summary>
    public const string IdPrefix = "csv:";
    private const int MaxReportedErrors = 5;
    private const int MaxDescription = 300;
    private static readonly string[] DateFormats = ["dd/MM/yyyy", "yyyy-MM-dd", "d/M/yyyy"];

    /// <param name="today">Data de hoje (negócio): com ela, recusa data futura ou de mais de 5 anos atrás; sem ela (testes), não confere a janela.</param>
    public static Result<OfxStatement> Parse(byte[] content, OfxLimits? limits = null, DateOnly? today = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        limits ??= OfxLimits.Default;
        if (content.Length > limits.MaxBytes)
        {
            return Invalid("csv_size", OfxParser.TooLarge(limits));
        }

        var text = Decode(content).TrimStart('﻿');
        var lines = text.Split('\n').Select(l => l.TrimEnd('\r')).ToList();
        var headerIndex = lines.FindIndex(l => !string.IsNullOrWhiteSpace(l));
        if (headerIndex < 0)
        {
            return Invalid("csv_invalid", NotCsv);
        }

        var delimiter = lines[headerIndex].Count(c => c == ';') >= lines[headerIndex].Count(c => c == ',') ? ';' : ',';
        var header = Split(lines[headerIndex], delimiter).Select(h => Normalize(h)).ToList();
        int date = header.IndexOf("data"), description = header.IndexOf("descricao"), amount = header.IndexOf("valor"), id = header.IndexOf("id");
        if (date < 0 || description < 0 || amount < 0)
        {
            return Invalid("csv_invalid", NotCsv);
        }

        var transactions = new List<OfxTransaction>();
        var errors = new List<string>();
        var invalid = 0;
        for (var i = headerIndex + 1; i < lines.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(lines[i]))
            {
                continue;
            }

            var number = i + 1;
            var cells = Split(lines[i], delimiter);
            if (cells.Count > header.Count)
            {
                Report(errors, ref invalid, $"Linha {number}: colunas a mais (use aspas na descrição ou no valor).");
                continue;
            }

            string Cell(int index) => index >= 0 && index < cells.Count ? cells[index].Trim() : string.Empty;
            if (!DateOnly.TryParseExact(Cell(date), DateFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var day))
            {
                Report(errors, ref invalid, $"Linha {number}: data inválida (use dd/mm/aaaa).");
                continue;
            }

            if (today is { } now && (day > now || day < now.AddYears(-5)))
            {
                Report(errors, ref invalid, $"Linha {number}: data fora do período.");
                continue;
            }

            if (!TryAmount(Cell(amount), out var value) || value == 0)
            {
                Report(errors, ref invalid, $"Linha {number}: valor inválido (use 1.234,56 ou -1234,56, com até 2 casas, diferente de zero).");
                continue;
            }

            var memo = Cell(description);
            if (memo.Length is 0 or > MaxDescription)
            {
                Report(errors, ref invalid, $"Linha {number}: informe a descrição, com até {MaxDescription} caracteres.");
                continue;
            }

            var externalId = Cell(id);
            if (externalId.Length > 96)
            {
                Report(errors, ref invalid, $"Linha {number}: o id passa de 96 caracteres.");
                continue;
            }

            if (transactions.Count >= limits.MaxTransactions)
            {
                return Invalid("csv_too_many", OfxParser.TooMany(limits));
            }

            transactions.Add(new OfxTransaction(number, externalId.Length == 0 ? null : IdPrefix + externalId, day, value, null, null, memo));
        }

        if (invalid > 0)
        {
            var more = invalid > errors.Count ? $" E mais {invalid - errors.Count}." : string.Empty;
            return Invalid("csv_invalid_lines", "O arquivo foi recusado inteiro. " + string.Join(' ', errors) + more);
        }

        if (transactions.Count == 0)
        {
            return Invalid("csv_empty", "O arquivo não tem nenhuma linha de lançamento abaixo do cabeçalho.");
        }

        var dates = transactions.Select(t => t.Date).ToList();
        return new OfxStatement("csv", null, null, null, dates.Min(), dates.Max(), transactions, null, null);
    }

    private static void Report(List<string> errors, ref int invalid, string message)
    {
        invalid++;
        if (errors.Count < MaxReportedErrors)
        {
            errors.Add(message);
        }
    }

    /// <summary>Valor com sinal: vírgula decimal (com ponto de milhar) ou ponto decimal; no máximo 2 casas.</summary>
    public static bool TryAmount(string text, out decimal value)
    {
        value = 0;
        var t = text.Trim().Replace("R$", string.Empty, StringComparison.Ordinal).Replace(" ", string.Empty, StringComparison.Ordinal);
        if (t.Length == 0)
        {
            return false;
        }

        // Casas contadas no texto: "1.500" (sem vírgula, 3 dígitos depois do ponto) é ambíguo e é recusado, não lido como 1,50.
        var separator = t.Contains(',', StringComparison.Ordinal) ? ',' : '.';
        var last = t.LastIndexOf(separator);
        if (last >= 0 && t.Length - last - 1 > 2)
        {
            return false;
        }

        t = separator == ',' ? t.Replace(".", string.Empty, StringComparison.Ordinal).Replace(',', '.') : t;
        if (!decimal.TryParse(t, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out value))
        {
            return false;
        }

        return decimal.Round(value, 2) == value && Math.Abs(value) < 10_000_000_000_000_000m;
    }

    private static string Normalize(string header) =>
        new(header.Trim().ToLowerInvariant().Normalize(NormalizationForm.FormD).Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark && char.IsLetter(c)).ToArray());

    private static string Decode(byte[] content)
    {
        try
        {
            return new UTF8Encoding(false, true).GetString(content);
        }
        catch (DecoderFallbackException)
        {
            return Encoding.Latin1.GetString(content);
        }
    }

    /// <summary>Divide uma linha respeitando aspas duplas (<c>""</c> é aspa literal).</summary>
    private static List<string> Split(string line, char delimiter)
    {
        var cells = new List<string>();
        var current = new StringBuilder();
        var quoted = false;
        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (quoted)
            {
                if (c == '"' && i + 1 < line.Length && line[i + 1] == '"')
                {
                    current.Append('"');
                    i++;
                }
                else if (c == '"')
                {
                    quoted = false;
                }
                else
                {
                    current.Append(c);
                }
            }
            else if (c == '"')
            {
                quoted = true;
            }
            else if (c == delimiter)
            {
                cells.Add(current.ToString());
                current.Clear();
            }
            else
            {
                current.Append(c);
            }
        }

        cells.Add(current.ToString());
        return cells;
    }

    private static Error Invalid(string code, string message) => Error.Validation(code, message, new Dictionary<string, string[]> { ["file"] = [message] });
}
