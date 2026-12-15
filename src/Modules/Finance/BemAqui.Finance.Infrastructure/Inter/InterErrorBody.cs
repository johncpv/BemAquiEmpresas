using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace BemAqui.Finance.Infrastructure.Inter;

/// <summary>
/// Resumo, para o log, do corpo de erro que o Inter devolve (4xx e 5xx). Guarda só os campos de diagnóstico (<c>title</c>, <c>detail</c>,
/// <c>message</c>, <c>error</c>, <c>error_description</c>, <c>type</c> e, de <c>violacoes</c>, a razão e a propriedade), cada um truncado, e passa tudo por
/// uma limpeza: o client id e o client secret da credencial, "Bearer …", códigos longos que parecem token e sequências de 11 ou mais
/// dígitos (CPF e CNPJ) saem do texto. Nunca copia o corpo inteiro, o valor das violações nem dados do boleto.
/// </summary>
public static partial class InterErrorBody
{
    public const int FieldMaxLength = 200;
    public const int TotalMaxLength = 600;
    private const int MaxViolations = 5;
    private const int MaxBodyChars = 65_536;
    private const string Omitted = "[omitido]";

    private static readonly string[] TextFields = ["title", "detail", "message", "error", "error_description", "type"];

    /// <summary>Resumo seguro do corpo, ou <c>null</c> quando não há nada de diagnóstico (corpo vazio, não JSON ou sem os campos conhecidos).</summary>
    public static string? Summarize(string? body, params string?[] secrets)
    {
        if (string.IsNullOrWhiteSpace(body))
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(body.Length > MaxBodyChars ? body[..MaxBodyChars] : body);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            var parts = new List<string>();
            foreach (var name in TextFields)
            {
                if (document.RootElement.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 } text)
                {
                    parts.Add($"{name}={Clean(text, secrets)}");
                }
            }

            if (document.RootElement.TryGetProperty("violacoes", out var violations) && violations.ValueKind == JsonValueKind.Array)
            {
                foreach (var violation in violations.EnumerateArray().Take(MaxViolations))
                {
                    if (violation.ValueKind != JsonValueKind.Object)
                    {
                        continue;
                    }

                    var reason = Field(violation, "razao", secrets);
                    var property = Field(violation, "propriedade", secrets);
                    if (reason is not null || property is not null)
                    {
                        parts.Add($"violacao={property ?? "?"}: {reason ?? "?"}");
                    }
                }
            }

            if (parts.Count == 0)
            {
                return null;
            }

            var joined = string.Join("; ", parts);
            return joined.Length <= TotalMaxLength ? joined : joined[..TotalMaxLength] + "…";
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? Field(JsonElement element, string name, string?[] secrets) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 } text ? Clean(text, secrets) : null;

    private static string Clean(string text, string?[] secrets)
    {
        var builder = new StringBuilder(text.Length > FieldMaxLength * 2 ? text[..(FieldMaxLength * 2)] : text);
        foreach (var secret in secrets)
        {
            if (secret is { Length: >= 3 })
            {
                builder.Replace(secret, Omitted);
            }
        }

        var cleaned = LongDigits().Replace(BearerToken().Replace(builder.ToString(), Omitted), "[número]");
        cleaned = Email().Replace(TokenLike().Replace(cleaned, Omitted), "[e-mail]");
        cleaned = LineBreaks().Replace(cleaned, " ");
        return cleaned.Length <= FieldMaxLength ? cleaned : cleaned[..FieldMaxLength] + "…";
    }

    [GeneratedRegex(@"Bearer\s+\S+", RegexOptions.IgnoreCase)]
    private static partial Regex BearerToken();

    [GeneratedRegex(@"\d(?:[.\-/\s]?\d){10,}")]
    private static partial Regex LongDigits();

    [GeneratedRegex(@"[A-Za-z0-9_\-+/=.]{32,}")]
    private static partial Regex TokenLike();

    // Chave Pix de e-mail e contato do pagador.
    [GeneratedRegex(@"[^\s@""']+@[^\s@""']+")]
    private static partial Regex Email();

    // Controles (\r, \n, \t, \u0085...) e separadores de linha/parágrafo Unicode: evita log injection.
    [GeneratedRegex(@"[\p{Cc}  ]")]
    private static partial Regex LineBreaks();
}
