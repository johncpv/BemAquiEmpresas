using System.Text.Json;
using System.Text.Json.Nodes;

namespace BemAqui.BuildingBlocks.WhatsApp;

/// <summary>Regras puras do transporte (ATD-06a): telefone, link, transições, tentativas e validade do opt-in. Testadas por unidade.</summary>
public static class WhatsAppRules
{
    /// <summary>Falhas informadas pelo Conecta até <c>Failed</c> (WPP-01: 3 com espera crescente).</summary>
    public const int MaxAttempts = 3;

    /// <summary>Sem <c>sent</c> neste tempo, o aviso é reenviado uma vez (CA 8).</summary>
    public static readonly TimeSpan ResendAfter = TimeSpan.FromMinutes(15);

    public const int MaxNotices = 2;

    /// <summary>Validade padrão de um aviso sem <c>not_after</c> do chamador.</summary>
    public static readonly TimeSpan DefaultLifetime = TimeSpan.FromHours(24);

    public const string NotConnectedReason = "Conecta desconectado ou sem permissão para WhatsApp";
    public const string DisabledReason = "Envio de avisos pelo WhatsApp do Conecta desligado";
    public const string DailyCapReason = "Limite do dia";
    public const string NotConfirmedReason = "O Conecta não confirmou o envio";
    public const string OptedOutReason = "Pediu para sair pelo WhatsApp";
    public const string OptInMissingReason = "Sem opt-in válido para avisos pelo WhatsApp";

    /// <summary>Espera antes da nova tentativa depois da falha <paramref name="attempt"/> (1 → 5 min, 2 → 30 min).</summary>
    public static TimeSpan RetryDelay(int attempt) => attempt <= 1 ? TimeSpan.FromMinutes(5) : TimeSpan.FromMinutes(30);

    /// <summary>
    /// Telefone em E.164 (<c>+</c> e 8 a 15 dígitos, sem zero no começo do país); aceita o número do Brasil sem o <c>+55</c> (10 ou 11 dígitos com DDD).
    /// Fora disso, null.
    /// </summary>
    public static string? E164(string? phone)
    {
        var text = (phone ?? string.Empty).Trim();
        if (text.Length == 0 || text.Length > 24)
        {
            return null;
        }

        var digits = new string(text.Where(char.IsAsciiDigit).ToArray());
        if (text.Any(c => !char.IsAsciiDigit(c) && c is not ('+' or ' ' or '(' or ')' or '-' or '.')))
        {
            return null;
        }

        if (!text.StartsWith('+'))
        {
            return digits.Length is 10 or 11 && digits[0] != '0' ? "+55" + digits : null;
        }

        return digits.Length is >= 8 and <= 15 && digits[0] != '0' ? "+" + digits : null;
    }

    /// <summary>
    /// Link da mensagem (CA 3): só um caminho do próprio host do tenant (começa com <c>/</c>, sem <c>//</c>, sem query, fragmento ou credencial). Nunca
    /// leva token na URL: o cliente entra no portal com o login dele.
    /// </summary>
    public static bool IsSafeLinkPath(string? path) =>
        path is { Length: > 1 and <= 200 } && path.StartsWith('/') && !path.StartsWith("//", StringComparison.Ordinal)
        && path.All(c => char.IsAsciiLetterOrDigit(c) || c is '/' or '-' or '_' or '.');

    /// <summary>O status só anda para a frente (CA 5): <c>Pending</c> → <c>Sent</c> → <c>Delivered</c> → <c>Read</c>.</summary>
    public static bool IsForward(WhatsAppStatus current, WhatsAppStatus next) => Rank(next) > Rank(current) && Rank(current) > 0;

    private static int Rank(WhatsAppStatus status) => status switch
    {
        WhatsAppStatus.Pending => 1,
        WhatsAppStatus.Sent => 2,
        WhatsAppStatus.Delivered => 3,
        WhatsAppStatus.Read => 4,
        _ => 0,
    };

    /// <summary>
    /// O opt-in ainda vale (CA 3 e 9)? Autenticação não depende de opt-in (é pedida pela pessoa). Aviso precisa de opt-in carimbado e mais novo que a
    /// última marca de saída: o VOLTAR não recria o opt-in.
    /// </summary>
    public static bool OptInValid(WhatsAppTemplateCategory category, DateTimeOffset? optInAt, DateTimeOffset? optedOutAt)
    {
        if (category == WhatsAppTemplateCategory.Authentication)
        {
            return true;
        }

        return optInAt is { } at && (optedOutAt is null || at > optedOutAt);
    }

    /// <summary>Início do próximo dia de negócio (São Paulo), para a mensagem parada no teto do dia (CA 7).</summary>
    public static DateTimeOffset NextBusinessDay(DateTimeOffset now) => Time.BusinessTime.StartOfDayUtc(Day(now).AddDays(1));

    /// <summary>Início do dia de negócio de <paramref name="now"/> (base dos tetos do dia).</summary>
    public static DateTimeOffset DayStart(DateTimeOffset now) => Time.BusinessTime.StartOfDayUtc(Day(now));

    private static DateOnly Day(DateTimeOffset now) => DateOnly.FromDateTime(Time.BusinessTime.ToBusiness(now).DateTime);
}

/// <summary>Variáveis da mensagem em JSON (snake_case, na ordem do contrato).</summary>
public static class WhatsAppVariables
{
    public static string Serialize(IReadOnlyDictionary<string, string?> variables) => JsonSerializer.Serialize(variables);

    public static Dictionary<string, string?> Parse(string json) =>
        JsonSerializer.Deserialize<Dictionary<string, string?>>(json) ?? new Dictionary<string, string?>(StringComparer.Ordinal);

    /// <summary>Apaga as variáveis secretas (o código de verificação) depois do envio ou do fim da mensagem.</summary>
    public static string Redact(string json)
    {
        if (JsonNode.Parse(json) is not JsonObject node)
        {
            return json;
        }

        var changed = false;
        foreach (var key in WhatsAppTemplates.Secret)
        {
            if (node.ContainsKey(key))
            {
                node[key] = null;
                changed = true;
            }
        }

        return changed ? node.ToJsonString() : json;
    }
}
