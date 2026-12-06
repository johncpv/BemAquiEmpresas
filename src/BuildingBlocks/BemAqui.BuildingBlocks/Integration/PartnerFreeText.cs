using System.Text.RegularExpressions;
using BemAqui.SharedKernel;

namespace BemAqui.BuildingBlocks.Integration;

/// <summary>
/// Texto livre que o aplicativo parceiro manda (<c>memo</c>, <c>description</c>; plano 4.2 e seção 7 da API financeira, INT-14a CA 9): sem dado pessoal. Recusa CPF ou
/// CNPJ válido (com ou sem pontuação, com espaço, ou no meio de uma sequência maior de dígitos), telefone do Brasil (com DDD, com ou sem <c>+55</c>, ou sem DDD com
/// hífen), e-mail e chave Pix aleatória (UUID). Puro: testado por unidade.
/// </summary>
public static partial class PartnerFreeText
{
    public const string PersonalDataCode = "personal_data_not_allowed";

    /// <summary>O texto tem algo que parece dado pessoal?</summary>
    public static bool HasPersonalData(string? text) =>
        !string.IsNullOrWhiteSpace(text) && (RandomPixKey().IsMatch(text) || HasPersonalDataInCode(text));

    /// <summary>
    /// O identificador do aplicativo (<c>externalId</c>, contrato, título) tem CPF, CNPJ, telefone ou e-mail? A chave Pix aleatória (UUID) não conta aqui: UUID é um
    /// formato comum de identificador e sozinho não diz de quem é.
    /// </summary>
    public static bool HasPersonalDataInCode(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        if (Email().IsMatch(text) || Phone().IsMatch(text) || LocalPhone().IsMatch(text))
        {
            return true;
        }

        // CPF e CNPJ: cada sequência de dígitos (separados por ponto, barra, hífen ou espaço); dentro dela, cada janela de 11 e de 14 dígitos validada pelo dígito
        // verificador. Número de pedido comum não é recusado; CPF seguido de mais dígitos ("12345678909/12") é.
        foreach (Match candidate in DocumentCandidate().Matches(text))
        {
            var digits = string.Concat(candidate.Value.Where(char.IsAsciiDigit));
            if (HasValidWindow(digits, 11) || HasValidWindow(digits, 14))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Null se o texto serve; senão o 422 <c>personal_data_not_allowed</c> apontando <paramref name="field"/>.</summary>
    public static Error? Validate(string? text, string field) =>
        HasPersonalData(text)
            ? Error.Validation(PersonalDataCode, "Texto livre não pode ter dado pessoal (CPF, telefone, e-mail ou chave Pix).",
                new Dictionary<string, string[]> { [field] = ["Tire o CPF, o telefone, o e-mail ou a chave Pix do texto."] })
            : null;

    private static bool HasValidWindow(string digits, int size)
    {
        for (var start = 0; start + size <= digits.Length; start++)
        {
            if (BrazilianDocuments.IsValid(digits.Substring(start, size)))
            {
                return true;
            }
        }

        return false;
    }

    [GeneratedRegex(@"[A-Za-z0-9._%+-]+@[A-Za-z0-9-]+(\.[A-Za-z0-9-]+)+", RegexOptions.CultureInvariant)]
    private static partial Regex Email();

    [GeneratedRegex(@"\b[0-9a-fA-F]{8}-?[0-9a-fA-F]{4}-?[0-9a-fA-F]{4}-?[0-9a-fA-F]{4}-?[0-9a-fA-F]{12}\b", RegexOptions.CultureInvariant)]
    private static partial Regex RandomPixKey();

    /// <summary>Celular ou fixo com DDD: (11) 99999-8888, (11) 9 9999-8888, 11 3333-4444, +55 11 999998888, 11999998888.</summary>
    [GeneratedRegex(@"(?<![0-9])(?:\+?55[ .-]?)?\(?[1-9][0-9]\)?[ .-]?(?:9[ .]?[0-9]{4}|[2-8][0-9]{3})[ .-]?[0-9]{4}(?![0-9])", RegexOptions.CultureInvariant)]
    private static partial Regex Phone();

    /// <summary>Telefone sem DDD, sempre com hífen: 9999-8888, 3333-4444, 99999-8888, 9 9999-8888. Data (2026-12-05) e código grudado em letra ("NF-1234-5678") passam.</summary>
    [GeneratedRegex(@"(?<![0-9A-Za-z_./-])(?:9[ .]?[0-9]{4}|[2-9][0-9]{3})-[0-9]{4}(?![0-9-])", RegexOptions.CultureInvariant)]
    private static partial Regex LocalPhone();

    /// <summary>Sequência de dígitos com separadores simples entre eles (ponto, barra, hífen ou espaço), com 11 dígitos ou mais.</summary>
    [GeneratedRegex(@"(?<![0-9])[0-9](?:[./ -]?[0-9]){10,}(?![0-9])", RegexOptions.CultureInvariant)]
    private static partial Regex DocumentCandidate();
}
