using System.Text.RegularExpressions;
using BemAqui.SharedKernel;

namespace BemAqui.BuildingBlocks.Integration;

/// <summary>
/// Códigos que o aplicativo parceiro dá aos próprios objetos (<c>externalId</c> do contrato e da assinatura, referência do acordo, categoria; plano 4.2 e ADR 0058 §8):
/// até 80 caracteres de letras, números, <c>-</c>, <c>_</c>, <c>:</c> e <c>.</c>, e <b>nunca dado pessoal</b>: CPF ou CNPJ válido (com ou sem pontuação) é recusado.
/// </summary>
public static partial class PartnerCodes
{
    public const int MaxLength = 80;

    /// <summary>Null se o código serve; senão o 422 <c>validation</c> apontando <paramref name="field"/>.</summary>
    public static Error? Validate(string? value, string field, int maxLength = MaxLength) =>
        !string.IsNullOrEmpty(value) && value.Length <= maxLength && Pattern().IsMatch(value) && !BrazilianDocuments.IsValid(value)
            ? null
            : Error.Validation(Error.Codes.Validation, $"O campo {field} tem até {maxLength} caracteres: letras, números, '-', '_', ':' e '.'.",
                new Dictionary<string, string[]> { [field] = [$"Use até {maxLength} caracteres: letras, números, '-', '_', ':' e '.'. Não pode ser CPF nem CNPJ, nem outro dado pessoal."] });

    [GeneratedRegex("^[A-Za-z0-9_:.-]+$")]
    private static partial Regex Pattern();
}
