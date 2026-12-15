using System.Globalization;
using System.Text.RegularExpressions;

namespace BemAqui.Marketplaces.Domain;

/// <summary>
/// Regras de forma dos valores que vêm de fora (MKT-00a CA 12): tudo que um conector devolve é entrada não confiável. O núcleo confere antes de gravar
/// ou de mostrar; valor fora da regra é recusado, nunca cortado nem "limpo".
/// </summary>
public static partial class ChannelValues
{
    public const int ExternalIdMax = 40;
    public const int NicknameMax = 80;
    public const int LabelMax = 80;
    public const int ErrorCodeMax = 40;
    public const int SafeMessageMax = 300;
    public const int StatusReasonMax = 200;

    /// <summary>Código do canal: <c>^[a-z][a-z0-9]{1,31}$</c> (o mesmo do conector, do módulo do canal e da coluna <c>channel</c>).</summary>
    [GeneratedRegex("^[a-z][a-z0-9]{1,31}$")]
    private static partial Regex ChannelPattern();

    [GeneratedRegex(@"^[a-z0-9]([a-z0-9-]*[a-z0-9])?(\.[a-z0-9]([a-z0-9-]*[a-z0-9])?)+$")]
    private static partial Regex HostPattern();

    [GeneratedRegex("^[A-Za-z0-9_-]+$")]
    private static partial Regex ExternalIdPattern();

    public static bool IsChannelCode(string? value) => value is not null && ChannelPattern().IsMatch(value);

    /// <summary>Domínio do canal para links (S-11): minúsculas, ao menos um ponto, sem esquema, caminho nem porta (até 100 caracteres).</summary>
    public static bool IsChannelHost(string? value) =>
        value is { Length: > 0 and <= 100 } && HostPattern().IsMatch(value) && !(value.Count(c => c == '.') == 1 && value[(value.LastIndexOf('.') + 1)..].Length == 2);

    /// <summary>Id externo (vendedor, anúncio, código de erro): só letras, dígitos, hífen e sublinhado, de 1 a 40 caracteres.</summary>
    public static bool IsExternalId(string? value) => value is { Length: > 0 and <= ExternalIdMax } && ExternalIdPattern().IsMatch(value);

    /// <summary>Apelido: de 1 a 80 caracteres, sem caractere de controle nem invisível de formatação (quebra de linha, U+202E, U+200B).</summary>
    public static bool IsNickname(string? value) => value is { Length: > 0 and <= NicknameMax } && !HasControl(value);

    /// <summary>Mensagem segura do canal: até 300 caracteres e sem quebra de linha nem outro caractere de controle.</summary>
    public static bool IsSafeMessage(string? value) => value is { Length: > 0 and <= SafeMessageMax } && !HasControl(value);

    /// <summary>Texto livre curto digitado por pessoa (apelido no ERP): sem caractere de controle, já sem espaços nas pontas.</summary>
    public static bool IsLabel(string? value) => value is { Length: > 0 and <= LabelMax } && !HasControl(value);

    private static bool HasControl(string value) => value.Any(c => char.IsControl(c) || char.GetUnicodeCategory(c) == UnicodeCategory.Format);
}
