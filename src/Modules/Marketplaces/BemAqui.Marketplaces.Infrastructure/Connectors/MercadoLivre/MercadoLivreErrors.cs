using System.Net;
using System.Text.Json;
using BemAqui.Marketplaces.Application.Authorization;
using BemAqui.Marketplaces.Application.Connectors;

namespace BemAqui.Marketplaces.Infrastructure.Connectors.MercadoLivre;

/// <summary>
/// Mapa de erros do Mercado Livre (MKT-01a CA 6, S-1): erro do <b>aplicativo</b> × erro da <b>conta</b>, pela tabela de códigos da MKT-000 (07-achados §1). O
/// que a tabela não cobre, e o que ela marca como ambíguo, é do aplicativo (pausa o aplicativo; nenhuma conta muda). A resposta do canal nunca vai para a
/// mensagem, o log ou a tela: daqui só sai o erro neutro.
/// </summary>
public static class MercadoLivreErrors
{
    /// <summary>Quem autorizou não é o titular (operador ou colaborador da conta).</summary>
    public const string OperatorCode = "invalid_operator_user_id";

    /// <summary>Conta de vendedor fora da operação brasileira (CA 11).</summary>
    public const string SiteNotSupportedMessage = "Por enquanto o BemAqui conecta só contas do Mercado Livre Brasil.";

    public const string NotOwnerMessage = "Quem autorizou não é o usuário principal da conta de vendedor.";

    public const string RefusedMessage = "O canal recusou o pedido.";

    /// <summary>
    /// A tabela de códigos de credencial do canal (F1, lida em 04/12/2026). <c>invalid_grant</c> é da conta (concessão inválida, vencida, revogada pelo
    /// vendedor ou renovação já usada, CA 6); a renovação em massa com esse erro abre o disjuntor da MKT-00b2. <c>unauthorized_client</c> e <c>forbidden</c>
    /// são ambíguos (podem ser do aplicativo): tratados como do aplicativo.
    /// </summary>
    public static IReadOnlyDictionary<string, CredentialErrorClass> Table { get; } = new Dictionary<string, CredentialErrorClass>(StringComparer.Ordinal)
    {
        ["invalid_client"] = CredentialErrorClass.App,
        ["unauthorized_application"] = CredentialErrorClass.App,
        ["unsupported_grant_type"] = CredentialErrorClass.App,
        ["invalid_request"] = CredentialErrorClass.App,
        ["invalid_scope"] = CredentialErrorClass.App,
        ["unauthorized_client"] = CredentialErrorClass.Ambiguous,
        ["forbidden"] = CredentialErrorClass.Ambiguous,
        ["invalid_grant"] = CredentialErrorClass.Account,
        ["invalid_token"] = CredentialErrorClass.Account,
    };

    /// <summary>
    /// Traduz uma resposta de erro do canal (já sem redirecionamento) para o erro neutro. <paramref name="body"/> é lido só para achar o código; nunca é
    /// repassado.
    /// </summary>
    public static ConnectorError FromResponse(HttpStatusCode status, ReadOnlySpan<byte> body, TimeSpan? retryAfter)
    {
        var code = (int)status;
        if (code == 429)
        {
            // "Principalmente por Client ID" (F3): o limite é do aplicativo.
            return ConnectorError.RateLimited(ConnectorScope.App, retryAfter);
        }

        if (code >= 500 || code is 408 or >= 300 and < 400)
        {
            // Erro do servidor, tempo esgotado ou redirecionamento (nunca seguido): passageiro.
            return ConnectorError.Transient();
        }

        if (code == 404)
        {
            return ConnectorError.NotFound();
        }

        if (code is 400 or 401 or 403)
        {
            var error = ErrorCode(body);
            if (string.Equals(error, OperatorCode, StringComparison.Ordinal))
            {
                return ConnectorError.Rejected(ChannelAuthorizationService.NotAccountOwnerCode, NotOwnerMessage);
            }

            if (code == 400 && error is not null && !Table.ContainsKey(error))
            {
                // 400 com código fora da tabela de credencial: pedido recusado (validação), não é credencial.
                return ConnectorError.Rejected("channel_request_refused", RefusedMessage);
            }

            return CredentialErrors.Classify(error, Table);
        }

        return ConnectorError.Rejected("channel_request_refused", RefusedMessage);
    }

    /// <summary>O campo <c>error</c> do corpo, se for texto curto no formato de id; senão nulo (código desconhecido).</summary>
    public static string? ErrorCode(ReadOnlySpan<byte> body)
    {
        if (body.IsEmpty)
        {
            return null;
        }

        try
        {
            var reader = new Utf8JsonReader(body, new JsonReaderOptions { MaxDepth = 16 });
            using var document = JsonDocument.ParseValue(ref reader);
            return document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("error", out var error)
                && error.ValueKind == JsonValueKind.String
                && error.GetString() is { Length: > 0 and <= 64 } value
                && value.All(c => char.IsAsciiLetterOrDigit(c) || c == '_')
                ? value
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
