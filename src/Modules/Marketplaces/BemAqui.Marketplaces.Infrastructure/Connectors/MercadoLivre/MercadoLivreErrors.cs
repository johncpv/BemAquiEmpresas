using System.Net;
using System.Text.Json;
using BemAqui.Marketplaces.Application.Authorization;
using BemAqui.Marketplaces.Application.Connectors;

namespace BemAqui.Marketplaces.Infrastructure.Connectors.MercadoLivre;

/// <summary>
/// Mapa de erros do Mercado Livre (MKT-01a CA 6, S-1): erro do <b>aplicativo</b> × erro da <b>conta</b>, pela tabela de códigos da MKT-000 (07-achados §1). O
/// que a tabela marca como ambíguo, ou não cobre, nem leva conta a "vencido" nem pausa o aplicativo por uma conta só (ver <see cref="Table"/>); API de recurso nunca pausa o aplicativo. A resposta do canal nunca vai para a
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
    /// A tabela de códigos de credencial do <b>ponto de token</b> (F1, lida em 04/12/2026; revisão de segurança M1/M2). Só o que está comprovado como do aplicativo
    /// (<c>invalid_client</c>, <c>unauthorized_application</c>) é do aplicativo. <c>invalid_grant</c> mistura causas da conta (concessão vencida, revogada, renovação
    /// já usada) e do aplicativo (troca do segredo, <c>redirect_uri</c> errado), e <c>unauthorized_client</c>, <c>forbidden</c> e o desconhecido também: são
    /// <b>ambíguos</b> até a MKT-000b separar as causas. Ambíguo nunca leva a conta a "Acesso vencido" (não derruba contas em massa) e só entra na corroboração por
    /// empresas distintas, com cada conta contando no máximo N vezes seguidas (a conta repetida não alimenta a pausa do aplicativo).
    /// </summary>
    public static IReadOnlyDictionary<string, CredentialErrorClass> Table { get; } = new Dictionary<string, CredentialErrorClass>(StringComparer.Ordinal)
    {
        ["invalid_client"] = CredentialErrorClass.App,
        ["unauthorized_application"] = CredentialErrorClass.App,
        ["unsupported_grant_type"] = CredentialErrorClass.Ambiguous,
        ["invalid_request"] = CredentialErrorClass.Ambiguous,
        ["invalid_scope"] = CredentialErrorClass.Ambiguous,
        ["unauthorized_client"] = CredentialErrorClass.Ambiguous,
        ["forbidden"] = CredentialErrorClass.Ambiguous,
        ["invalid_grant"] = CredentialErrorClass.Ambiguous,
        ["invalid_token"] = CredentialErrorClass.Account,
    };

    /// <summary>
    /// Resposta de erro do <b>ponto de token</b> (troca do código e renovação), já sem redirecionamento. Aqui, e só aqui, a tabela de credencial decide entre
    /// aplicativo, conta e ambíguo. <paramref name="body"/> é lido só para achar o código; nunca é repassado.
    /// <paramref name="codeExchange"/>: é a troca do código de autorização (não a renovação).
    /// </summary>
    public static ConnectorError FromTokenResponse(HttpStatusCode status, ReadOnlySpan<byte> body, TimeSpan? retryAfter, bool codeExchange = false)
    {
        if (Common(status, retryAfter) is { } common)
        {
            return common;
        }

        var code = (int)status;
        if (code is 400 or 401 or 403)
        {
            var error = ErrorCode(body);
            if (string.Equals(error, OperatorCode, StringComparison.Ordinal))
            {
                return ConnectorError.Rejected(ChannelAuthorizationService.NotAccountOwnerCode, NotOwnerMessage);
            }

            if (codeExchange && string.Equals(error, "invalid_grant", StringComparison.Ordinal))
            {
                // Troca do código de autorização: `invalid_grant` é, quase sempre, o código vencido ou já usado (ou o verificador do PKCE trocado): a autorização não
                // concluiu e nada é conectado. Não conta como recusa do aplicativo (um código ruim de quem usa a tela não corrobora pausa); só a renovação o trata como ambíguo.
                return ConnectorError.Rejected("authorization_failed", RefusedMessage);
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

    /// <summary>
    /// Resposta de erro de uma <b>API de recurso</b> (<c>/users/me</c>, desconexão e as próximas): 401 é da conta (<c>Unauthorized</c>; quem resolve é a renovação);
    /// 403 é recusa do recurso (<c>Rejected</c>), nunca do aplicativo; nenhum código do ponto de token vale aqui, e uma conta nunca pausa o aplicativo por esta via.
    /// </summary>
    public static ConnectorError FromApiResponse(HttpStatusCode status, ReadOnlySpan<byte> body, TimeSpan? retryAfter)
    {
        if (Common(status, retryAfter) is { } common)
        {
            return common;
        }

        _ = body; // o corpo da API não decide nada: só o status
        return (int)status == 401 ? ConnectorError.Unauthorized() : ConnectorError.Rejected("channel_request_refused", RefusedMessage);
    }

    /// <summary>O que os dois tipos de resposta tratam igual: limite de uso, erro do servidor, redirecionamento e não encontrado; nulo se for outro caso.</summary>
    private static ConnectorError? Common(HttpStatusCode status, TimeSpan? retryAfter)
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

        return code == 404 ? ConnectorError.NotFound() : null;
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
