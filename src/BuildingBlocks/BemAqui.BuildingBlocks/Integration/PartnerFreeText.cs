using System.Text.RegularExpressions;
using BemAqui.SharedKernel;

namespace BemAqui.BuildingBlocks.Integration;

/// <summary>
/// Texto livre que o aplicativo parceiro manda (<c>memo</c>, <c>description</c>; plano 4.2 e seção 7 da API financeira, INT-14a CA 9): sem dado pessoal. Recusa CPF ou
/// CNPJ válido (com ou sem pontuação), telefone do Brasil (com DDD, com ou sem <c>+55</c>), e-mail e chave Pix aleatória (UUID). Puro: testado por unidade.
/// </summary>
public static partial class PartnerFreeText
{
    public const string PersonalDataCode = "personal_data_not_allowed";

    /// <summary>O texto tem algo que parece dado pessoal?</summary>
    public static bool HasPersonalData(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        if (Email().IsMatch(text) || RandomPixKey().IsMatch(text) || Phone().IsMatch(text))
        {
            return true;
        }

        // CPF e CNPJ: cada sequência de dígitos e pontuação de documento, validada pelo dígito verificador (número de pedido comum não é recusado).
        return DocumentCandidate().Matches(text).Any(m => BrazilianDocuments.IsValid(BrazilianDocuments.Normalize(m.Value)));
    }

    /// <summary>Null se o texto serve; senão o 422 <c>personal_data_not_allowed</c> apontando <paramref name="field"/>.</summary>
    public static Error? Validate(string? text, string field) =>
        HasPersonalData(text)
            ? Error.Validation(PersonalDataCode, "Texto livre não pode ter dado pessoal (CPF, telefone, e-mail ou chave Pix).",
                new Dictionary<string, string[]> { [field] = ["Tire o CPF, o telefone, o e-mail ou a chave Pix do texto."] })
            : null;

    [GeneratedRegex(@"[A-Za-z0-9._%+-]+@[A-Za-z0-9-]+(\.[A-Za-z0-9-]+)+")]
    private static partial Regex Email();

    [GeneratedRegex(@"\b[0-9a-fA-F]{8}-?[0-9a-fA-F]{4}-?[0-9a-fA-F]{4}-?[0-9a-fA-F]{4}-?[0-9a-fA-F]{12}\b")]
    private static partial Regex RandomPixKey();

    /// <summary>Celular ou fixo com DDD: (11) 99999-8888, 11 3333-4444, +55 11 999998888, 11999998888.</summary>
    [GeneratedRegex(@"(?<!\d)(?:\+?55[\s.-]?)?\(?[1-9]\d\)?[\s.-]?(?:9\d{4}|[2-8]\d{3})[\s.-]?\d{4}(?!\d)")]
    private static partial Regex Phone();

    [GeneratedRegex(@"(?<!\d)\d[\d./-]{9,17}\d(?!\d)")]
    private static partial Regex DocumentCandidate();
}
