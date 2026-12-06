using System.Globalization;
using System.Text.RegularExpressions;
using BemAqui.BuildingBlocks.Integration;
using BemAqui.Finance.Domain;
using BemAqui.SharedKernel;

namespace BemAqui.Finance.Application.PartnerSettlement;

/// <summary>
/// Conferência do corpo do lote, sem banco (INT-14a CA 2, 2b, 2e, 6 e 9; plano 4.2): formatos, sinais, janela de datas, dado pessoal no <c>memo</c> e totais. Pura:
/// testada por unidade. O que depende do tenant (chave de conta, mapa, contrato, período) é conferido pelo serviço depois.
/// </summary>
public static partial class SettlementBatchValidation
{
    public const string TotalsMismatchCode = "totals_mismatch";
    public const string DateOutOfWindowCode = "date_out_of_window";

    /// <summary>Janela padrão (CA 6): lote de até 45 dias atrás; data futura nunca.</summary>
    public const int DefaultWindowDays = 45;

    public const int MaxLines = 500;
    public const int MaxReceivablesPerLine = 100;
    public const int MaxMemoLength = 80;
    public const int MaxCount = 1_000_000;
    public const decimal MaxAmount = 9_999_999_999.99m;

    /// <summary>Null se o corpo serve; senão o primeiro erro (422).</summary>
    public static Error? Validate(PartnerSettlementBatchBody? body, DateOnly today, int windowDays = DefaultWindowDays)
    {
        if (body is null)
        {
            return Invalid("body", "Envie o lote.");
        }

        if (ExternalId(body.ExternalId, "externalId") is { } badId)
        {
            return badId;
        }

        if (!IsKey(body.AccountKey))
        {
            return Invalid("accountKey", "Informe a chave da conta (minúsculas, números e _, até 40 caracteres).");
        }

        if (body.Date is not { } date)
        {
            return Invalid("date", "Informe a data do lote (AAAA-MM-DD).");
        }

        if (date > today || date < today.AddDays(-windowDays))
        {
            return Error.Validation(DateOutOfWindowCode, $"A data do lote não pode ser futura nem de mais de {windowDays} dias atrás.",
                new Dictionary<string, string[]> { ["date"] = [$"Use uma data entre {today.AddDays(-windowDays):yyyy-MM-dd} e {today:yyyy-MM-dd}."] });
        }

        if (body.Lines is not { Count: > 0 } lines || lines.Count > MaxLines)
        {
            return Invalid("lines", $"Envie de 1 a {MaxLines} linhas.");
        }

        for (var i = 0; i < lines.Count; i++)
        {
            if (Line(lines[i], $"lines[{i}]", body.AccountKey!) is { } lineError)
            {
                return lineError;
            }
        }

        if (body.Totals is not { } totals)
        {
            return Invalid("totals", "Informe os totais do lote (in, out, net e lines).");
        }

        var expected = SettlementBatchRules.Totals(lines.Select(l => (l.Type!, l.Amount)).ToList());
        if (totals.In != expected.In || totals.Out != expected.Out || totals.Net != expected.Net || totals.Lines != expected.Lines)
        {
            return Error.Validation(TotalsMismatchCode, "A soma das linhas é diferente dos totais informados. Nada foi gravado.") with
            {
                Data = new Dictionary<string, object?> { ["expected"] = new PartnerSettlementTotals(expected.In, expected.Out, expected.Net, expected.Lines) },
            };
        }

        return null;
    }

    private static Error? Line(PartnerSettlementLineBody? line, string field, string accountKey)
    {
        if (line is null || line.Type is not { } type || !SettlementBatchRules.Types.Contains(type))
        {
            return Invalid(field + ".type", "Tipo de linha desconhecido. Use: " + string.Join(", ", SettlementBatchRules.Types) + ".");
        }

        if (decimal.Round(line.Amount, 2) != line.Amount || Math.Abs(line.Amount) > MaxAmount)
        {
            return Invalid(field + ".amount", "Valor com até 2 casas decimais.");
        }

        // CA 2e: só o ajuste aceita valor negativo (é saída); os demais tipos, só positivo (o tipo dá o sinal).
        if (type == SettlementBatchRules.Adjustment ? line.Amount == 0 : line.Amount <= 0)
        {
            return Invalid(field + ".amount", type == SettlementBatchRules.Adjustment ? "O ajuste não pode ser zero." : "Valor maior que zero: o tipo da linha dá o sinal; só o ajuste aceita negativo.");
        }

        if (line.Count is { } count && count is < 1 or > MaxCount)
        {
            return Invalid(field + ".count", "A quantidade de movimentos vai de 1 a 1.000.000.");
        }

        if (line.ContractExternalId is { } contract && ExternalId(contract, field + ".contractExternalId") is { } badContract)
        {
            return badContract;
        }

        // CA 2b: a recarga pré-paga é do contrato; sem ele não há de quem é o adiantamento.
        if (type == SettlementBatchRules.CustomerAdvance && string.IsNullOrEmpty(line.ContractExternalId))
        {
            return Invalid(field + ".contractExternalId", "O adiantamento de cliente exige o contrato.");
        }

        if (line.Category is { } category && !IsKey(category))
        {
            return Invalid(field + ".category", "Categoria com minúsculas, números e _, até 40 caracteres.");
        }

        if (line.Memo is { } memo)
        {
            if (memo.Length > MaxMemoLength)
            {
                return Invalid(field + ".memo", $"O memo tem até {MaxMemoLength} caracteres.");
            }

            // CA 9: texto livre sem CPF, telefone, e-mail nem chave Pix.
            if (PartnerFreeText.Validate(memo, field + ".memo") is { } personal)
            {
                return personal;
            }
        }

        if (line.ReceivableExternalIds is { Count: > 0 } receivables)
        {
            if (type != SettlementBatchRules.Receipt || receivables.Count > MaxReceivablesPerLine || receivables.Distinct(StringComparer.Ordinal).Count() != receivables.Count)
            {
                return Invalid(field + ".receivableExternalIds", $"Títulos só na linha recebimento, até {MaxReceivablesPerLine}, sem repetir.");
            }

            foreach (var receivable in receivables)
            {
                if (ExternalId(receivable, field + ".receivableExternalIds") is { } badReceivable)
                {
                    return badReceivable;
                }
            }
        }

        // CA 4: a transferência sai da conta do lote e entra na counterAccountKey; só ela tem a conta de destino.
        if (type == SettlementBatchRules.Transfer)
        {
            if (!IsKey(line.CounterAccountKey) || line.CounterAccountKey == accountKey)
            {
                return Invalid(field + ".counterAccountKey", "Informe a chave da conta de destino, diferente da conta do lote.");
            }
        }
        else if (line.CounterAccountKey is not null)
        {
            return Invalid(field + ".counterAccountKey", "Conta de destino só na linha transferencia.");
        }

        return null;
    }

    /// <summary>
    /// Código do aplicativo (plano 4.2): até 80 caracteres de letras, números, <c>-</c>, <c>_</c>, <c>:</c> e <c>.</c>; nunca CPF, CNPJ, telefone nem e-mail, inteiro ou
    /// dentro do código (o do lote, o do contrato e o de cada título).
    /// </summary>
    public static Error? ExternalId(string? value, string field) =>
        !string.IsNullOrEmpty(value) && value.Length <= SettlementBatch.MaxExternalIdLength && CodePattern().IsMatch(value) && !BrazilianDocuments.IsValid(value)
            && !PartnerFreeText.HasPersonalDataInCode(value)
            ? null
            : Invalid(field, "Use até 80 caracteres: letras, números, '-', '_', ':' e '.'. Não pode ser CPF nem CNPJ, nem outro dado pessoal.");

    public static bool IsKey(string? value) => value is not null && KeyPattern().IsMatch(value);

    /// <summary>Valor para a mensagem (R$ 1.234,56).</summary>
    public static string Money(decimal value) => value.ToString("C2", CultureInfo.GetCultureInfo("pt-BR"));

    private static Error Invalid(string field, string message) => ReceivableService.Invalid(field, message);

    [GeneratedRegex("^[A-Za-z0-9_:.-]+$")]
    private static partial Regex CodePattern();

    [GeneratedRegex("^[a-z][a-z0-9_]{0,39}$")]
    private static partial Regex KeyPattern();
}
