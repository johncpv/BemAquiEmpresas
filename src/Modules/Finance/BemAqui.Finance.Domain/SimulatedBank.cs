using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using BemAqui.SharedKernel;

namespace BemAqui.Finance.Domain;

/// <summary>Situação da cobrança no banco simulado (texto no banco de dados).</summary>
public enum SimulatedSlipStatus
{
    Open,
    Paid,
    Cancelled,
    Expired,
}

/// <summary>
/// Cobrança do banco simulado (<c>finance.simulated_bank_slips</c>, INT-12b CA 2 e 3): o estado que o Inter guardaria, só na empresa de teste. Código
/// <c>sim-…</c>, linha digitável do banco <c>000</c> com dígitos verificadores inválidos, sem código de barras e, no lugar do Pix, o texto <c>SIMULADO-…</c>.
/// Sem dado do pagador. Versão otimista pelo <c>xmin</c> (revisão M2): dois pagamentos simulados ao mesmo tempo não baixam duas vezes.
/// </summary>
public sealed class SimulatedBankSlip : Entity, IConcurrencyVersioned
{
    public uint Version { get; set; }

    public Guid BankIntegrationId { get; init; }

    public Guid BankAccountId { get; init; }

    public string RequestId { get; init; } = string.Empty;

    public string OurReference { get; init; } = string.Empty;

    public string OurNumber { get; init; } = string.Empty;

    public decimal Amount { get; init; }

    public DateOnly DueDate { get; set; }

    public SimulatedSlipStatus Status { get; set; } = SimulatedSlipStatus.Open;

    public string DigitableLine { get; init; } = string.Empty;

    public string PixText { get; init; } = string.Empty;

    public decimal? PaidAmount { get; set; }

    public DateOnly? PaidOn { get; set; }

    public DateOnly RequestedOn { get; init; }

    public DateTimeOffset CreatedAt { get; init; }

    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>Lançamento do extrato do banco simulado (<c>finance.simulated_statement_lines</c>, INT-12b CA 11), com o sinal (crédito positivo).</summary>
public sealed class SimulatedStatementLine : Entity
{
    public Guid BankAccountId { get; init; }

    public string ExternalId { get; init; } = string.Empty;

    public DateOnly Date { get; init; }

    public decimal Amount { get; init; }

    public string Description { get; init; } = string.Empty;

    public DateTimeOffset CreatedAt { get; init; }
}

/// <summary>
/// Regras do banco simulado (INT-12b CA 3 e 5), puras: os artefatos impagáveis (linha digitável com dígitos inválidos, texto no lugar do Pix) e os resultados
/// previsíveis pelos centavos do valor.
/// </summary>
public static class SimulatedBankRules
{
    /// <summary>Código fictício do banco simulado (o 077 é do Inter).</summary>
    public const string BankCode = "999";

    /// <summary>Código do banco na linha digitável simulada (não existe banco 000).</summary>
    public const string LineBankCode = "000";

    public const string RequestPrefix = "sim-";
    public const string PixPrefix = "SIMULADO-";
    public const string AccountName = "Banco simulado";

    /// <summary>Valor terminado em ,91: o banco simulado recusa a emissão.</summary>
    public const int RefuseCents = 91;

    /// <summary>Valor terminado em ,92: o banco simulado fica indisponível.</summary>
    public const int UnavailableCents = 92;

    /// <summary>Teto dos valores das rotas de simulação (revisão B3): cabe em <c>numeric(18,2)</c>.</summary>
    public const decimal MaxAmount = 9_999_999_999.99m;

    /// <summary>Mensagem do teto, para a validação das rotas de simulação.</summary>
    public const string MaxAmountMessage = "O valor vai até 9.999.999.999,99.";

    /// <summary>Valor das rotas de simulação: até 2 casas e no máximo <see cref="MaxAmount"/> em módulo; positivo ou, com sinal, diferente de zero.</summary>
    public static bool IsValidAmount(decimal amount, bool withSign) =>
        (withSign ? amount != 0 : amount > 0) && Math.Abs(amount) <= MaxAmount && decimal.Round(amount, 2) == amount;

    public static int Cents(decimal amount) => (int)(Math.Abs(decimal.Round(amount, 2)) * 100 % 100);

    public static string NewRequestId() => RequestPrefix + Guid.CreateVersion7().ToString("N");

    /// <summary>Texto no lugar do Pix copia e cola: não é um BR Code (não começa com <c>000201</c> nem tem CRC).</summary>
    public static string PixText(string requestId) => PixPrefix + requestId.ToUpperInvariant();

    /// <summary>
    /// Linha digitável de 47 dígitos do banco <c>000</c>, com os três dígitos dos campos (módulo 10) e o geral (módulo 11) trocados por outros: nenhum leitor de
    /// boleto aceita.
    /// </summary>
    public static string DigitableLine(string requestId, decimal amount, DateOnly dueDate)
    {
        ArgumentNullException.ThrowIfNull(requestId);
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(requestId));
        var free = string.Concat(hash.Take(25).Select(b => (b % 10).ToString(CultureInfo.InvariantCulture)));
        var factor = ((dueDate.DayNumber - new DateOnly(2025, 2, 22).DayNumber) % 9000 + 1000).ToString("0000", CultureInfo.InvariantCulture);
        var value = ((long)(decimal.Round(Math.Abs(amount), 2) * 100) % 10_000_000_000L).ToString("0000000000", CultureInfo.InvariantCulture);
        var head = LineBankCode + "9";
        var field1 = head + free[..5];
        var field2 = free[5..15];
        var field3 = free[15..25];
        var general = GeneralDigit(head + factor + value + free);
        return field1 + Wrong(Mod10(field1)) + field2 + Wrong(Mod10(field2)) + field3 + Wrong(Mod10(field3)) + (general == 9 ? 1 : general + 1).ToString(CultureInfo.InvariantCulture)
            + factor + value;
    }

    /// <summary>Validador de verdade da linha digitável do boleto bancário (47 dígitos): os três campos pelo módulo 10 e o dígito geral pelo módulo 11.</summary>
    public static bool IsValidDigitableLine(string? line)
    {
        var digits = new string((line ?? string.Empty).Where(char.IsAsciiDigit).ToArray());
        if (digits.Length != 47)
        {
            return false;
        }

        var field1 = digits[..9];
        var field2 = digits[10..20];
        var field3 = digits[21..31];
        if (Mod10(field1) != digits[9] - '0' || Mod10(field2) != digits[20] - '0' || Mod10(field3) != digits[31] - '0')
        {
            return false;
        }

        var barcodeWithoutDigit = digits[..4] + digits[33..47] + field1[4..] + field2 + field3;
        return GeneralDigit(barcodeWithoutDigit) == digits[32] - '0';
    }

    /// <summary>Validador de verdade do Pix copia e cola (BR Code EMV): começa com <c>000201</c> e termina no CRC16-CCITT do campo <c>6304</c>.</summary>
    public static bool IsValidPixBrCode(string? payload)
    {
        if (payload is null || payload.Length < 12 || !payload.StartsWith("000201", StringComparison.Ordinal))
        {
            return false;
        }

        var crcAt = payload.Length - 8;
        if (!string.Equals(payload.Substring(crcAt, 4), "6304", StringComparison.Ordinal))
        {
            return false;
        }

        var expected = Crc16(payload[..(crcAt + 4)]).ToString("X4", CultureInfo.InvariantCulture);
        return string.Equals(expected, payload[(crcAt + 4)..], StringComparison.OrdinalIgnoreCase);
    }

    private static string Wrong(int digit) => ((digit + 1) % 10).ToString(CultureInfo.InvariantCulture);

    /// <summary>Módulo 10 da FEBRABAN (pesos 2 e 1 da direita para a esquerda, somando os algarismos do produto).</summary>
    public static int Mod10(string digits)
    {
        ArgumentNullException.ThrowIfNull(digits);
        var sum = 0;
        var weight = 2;
        for (var i = digits.Length - 1; i >= 0; i--)
        {
            var product = (digits[i] - '0') * weight;
            sum += product / 10 + product % 10;
            weight = weight == 2 ? 1 : 2;
        }

        return (10 - sum % 10) % 10;
    }

    /// <summary>Dígito geral do código de barras (módulo 11, pesos 2 a 9; 0, 10 e 11 viram 1).</summary>
    public static int GeneralDigit(string digits)
    {
        ArgumentNullException.ThrowIfNull(digits);
        var sum = 0;
        var weight = 2;
        for (var i = digits.Length - 1; i >= 0; i--)
        {
            sum += (digits[i] - '0') * weight;
            weight = weight == 9 ? 2 : weight + 1;
        }

        var digit = 11 - sum % 11;
        return digit is 0 or 10 or 11 ? 1 : digit;
    }

    private static int Crc16(string text)
    {
        var crc = 0xFFFF;
        foreach (var b in Encoding.UTF8.GetBytes(text))
        {
            crc ^= b << 8;
            for (var i = 0; i < 8; i++)
            {
                crc = (crc & 0x8000) != 0 ? ((crc << 1) ^ 0x1021) & 0xFFFF : (crc << 1) & 0xFFFF;
            }
        }

        return crc;
    }
}
