using BemAqui.Marketplaces.Domain;

namespace BemAqui.Marketplaces.Application.Connectors;

/// <summary>O que o canal suporta (modelo §5.1): o núcleo pergunta, nunca tem <c>if</c> de canal.</summary>
[Flags]
public enum ConnectorCapabilities
{
    None = 0,
    Variations = 1,
    Cart = 2,
    ChannelLabel = 4,
    InvoiceUpload = 8,
    PayoutReport = 16,
    MissedNotifications = 32,
    ChannelFulfillment = 64,
    RefreshRotates = 128,
    Pkce = 256,
}

/// <summary>
/// Limites padrão do canal (MKT-00a, "regra de terceiro é configuração"): todo número de canal mora aqui, no conector, com a fonte da documentação oficial
/// (MKT-000) em <see cref="Source"/>. O núcleo não tem número de canal.
/// <c>AccessLifetime</c> é só o valor inicial prudente: o que vale é o prazo que a resposta do canal traz (rodada em papel da ADR 0060, anexo A); o núcleo não
/// assume validade fixa nem renovação de uso único (para isso há <see cref="ConnectorCapabilities.RefreshRotates"/>).
/// </summary>
public sealed record ConnectorLimits(
    int CallsPerMinutePerAccount,
    int? CallsPerMinutePerApp,
    TimeSpan AccessLifetime,
    TimeSpan NoticeAnswerDeadline,
    TimeSpan MissedNoticeWindow,
    int BatchSize,
    string Source);

/// <summary>A conta como o conector a enxerga: só o id da conta no ERP e o id do vendedor no canal. Nunca credencial.</summary>
public sealed record ChannelAccountRef(Guid AccountId, string SellerId);

/// <summary>
/// Aplica a credencial na requisição (A-3): cabeçalho, assinatura de cada chamada ou token restrito por chamada. O conector nunca recebe o token cru;
/// quem o conhece é o serviço de tokens (MKT-00b1), que entrega um autenticador a cada chamada.
/// Recebe a requisição inteira, já montada (método, endereço e corpo): quem assina cada chamada pode usar tudo isso e pode acrescentar parte ao endereço.
/// </summary>
public interface IChannelAuthenticator
{
    ValueTask ApplyAsync(HttpRequestMessage request, CancellationToken cancellationToken = default);
}

/// <summary>A chamada montada pela fila (MKT-00d1): a conta, os limites do canal e o autenticador. Toda chamada autenticada do conector recebe uma.</summary>
public sealed record ChannelCall(ChannelAccountRef Account, IChannelAuthenticator Authenticator, ConnectorLimits Limits);

/// <summary>Dados do vendedor como o conector devolve; o núcleo trata tudo como entrada não confiável (<see cref="ConnectorGuard"/>).</summary>
public sealed record SellerInfo(string SellerId, string Nickname, string? AccountType);

/// <summary>Escopo de um limite ou de uma recusa de credencial: da conta ou do aplicativo do ERP (S-1: erro do aplicativo não é erro da conta).</summary>
public enum ConnectorScope
{
    Account,
    App,
}

/// <summary>Erros neutros do conector (modelo §5.1). <c>safeMessage</c> nunca leva dado do comprador.</summary>
public abstract record ConnectorError
{
    public static ConnectorError RateLimited(ConnectorScope scope, TimeSpan? retryAfter = null) => new RateLimitedError(scope, retryAfter);

    public static ConnectorError Unauthorized() => new UnauthorizedError();

    public static ConnectorError AppUnauthorized() => new AppUnauthorizedError();

    public static ConnectorError NotFound() => new NotFoundError();

    public static ConnectorError Conflict(string code) => new ConflictError(code);

    public static ConnectorError Transient() => new TransientError();

    public static ConnectorError Rejected(string code, string safeMessage) => new RejectedError(code, safeMessage);

    public sealed record RateLimitedError(ConnectorScope Scope, TimeSpan? RetryAfter) : ConnectorError;

    /// <summary>A credencial da <b>conta</b> não vale mais (MKT-00b2 leva a conta a "Acesso vencido", depois de reler).</summary>
    public sealed record UnauthorizedError : ConnectorError;

    /// <summary>A credencial do <b>aplicativo</b> do ERP não vale: pausa o aplicativo e avisa a plataforma; nenhuma conta muda de situação.</summary>
    public sealed record AppUnauthorizedError : ConnectorError;

    public sealed record NotFoundError : ConnectorError;

    public sealed record ConflictError(string Code) : ConnectorError;

    public sealed record TransientError : ConnectorError;

    public sealed record RejectedError(string Code, string SafeMessage) : ConnectorError;
}

/// <summary>Resultado de uma chamada do conector: o valor neutro ou um <see cref="ConnectorError"/>.</summary>
public sealed class ConnectorResult<T>
{
    private readonly T? _value;

    private ConnectorResult(T? value, ConnectorError? error)
    {
        _value = value;
        Error = error;
    }

    public ConnectorError? Error { get; }

    public bool IsSuccess => Error is null;

    public T Value => IsSuccess ? _value! : throw new InvalidOperationException("Chamada do conector com erro não tem valor.");

    public static ConnectorResult<T> Ok(T value) => new(value, null);

    public static ConnectorResult<T> Fail(ConnectorError error) => new(default, error ?? throw new ArgumentNullException(nameof(error)));
}

/// <summary>
/// Contrato do conector de um canal (ADR 0060 §2), <b>só o núcleo</b> (MKT-00a CA 9): cada grupo de métodos (autorização, avisos, anúncios, pedidos,
/// repasse) entra na história que o usa, com o conector de teste implementando junto. O conector traduz o canal para tipos neutros; não lê credencial,
/// não grava e não decide. Nada de um canal aparece fora da pasta <c>Connectors/</c> da infraestrutura e do <c>ModuleCatalog</c>.
/// </summary>
public interface IMarketplaceConnector
{
    /// <summary>Código do canal: <c>^[a-z][a-z0-9]{1,31}$</c>. Único no registro.</summary>
    string Channel { get; }

    /// <summary>Nome do canal para a tela ("{Canal} — {apelido}").</summary>
    string DisplayName { get; }

    /// <summary>Módulo do canal (<c>marketplace_&lt;canal&gt;</c>): precisa existir no <c>ModuleCatalog</c> com <c>view</c> e <c>edit</c> e ficar fora de todos os perfis (A-11).</summary>
    string RequiredModule { get; }

    ConnectorCapabilities Capabilities { get; }

    ConnectorLimits Limits { get; }

    /// <summary>O vendedor dono do acesso (MKT-00b1 conecta com isto). A chamada leva o autenticador; o token nunca aparece em assinatura.</summary>
    Task<ConnectorResult<SellerInfo>> GetSellerAsync(ChannelCall call, CancellationToken cancellationToken = default);
}

/// <summary>
/// Tudo que um conector devolve é entrada não confiável (MKT-00a CA 12): id só com letras, dígitos, hífen e sublinhado (até 40), apelido sem caractere de
/// controle (até 80), código de erro como id, <c>safeMessage</c> até 300 sem quebra de linha. Valor fora disso é recusado com um erro neutro e nada é gravado.
/// </summary>
public static class ConnectorGuard
{
    public const string InvalidValueCode = "connector_value_invalid";
    /// <summary>Teto da espera pedida pelo canal (<c>RetryAfter</c>): o canal é entrada não confiável e não pode parar a fila de uma conta por horas ou dias. Acima disso, vale o teto.</summary>
    public static readonly TimeSpan MaxRetryAfter = TimeSpan.FromHours(1);

    public const string InvalidValueMessage = "O canal devolveu uma resposta fora do esperado.";

    public static ConnectorResult<SellerInfo> Check(ConnectorResult<SellerInfo>? result)
    {
        if (result is null)
        {
            return ConnectorResult<SellerInfo>.Fail(Neutral());
        }

        if (!result.IsSuccess)
        {
            return ConnectorResult<SellerInfo>.Fail(CheckError(result.Error!));
        }

        if (result.Value is not { } seller)
        {
            return ConnectorResult<SellerInfo>.Fail(Neutral());
        }

        var typeOk = seller.AccountType is null || ChannelValues.IsExternalId(seller.AccountType);
        return ChannelValues.IsExternalId(seller.SellerId) && ChannelValues.IsNickname(seller.Nickname) && typeOk ? result : ConnectorResult<SellerInfo>.Fail(Neutral());
    }

    /// <summary>Erro com código ou mensagem fora da forma vira o erro neutro; os demais passam.</summary>
    public static ConnectorError CheckError(ConnectorError? error) => error switch
    {
        ConnectorError.RejectedError r when !ChannelValues.IsExternalId(r.Code) || !ChannelValues.IsSafeMessage(r.SafeMessage) => Neutral(),
        ConnectorError.ConflictError c when !ChannelValues.IsExternalId(c.Code) => Neutral(),
        ConnectorError.RateLimitedError { RetryAfter: { } after } when after < TimeSpan.Zero => Neutral(),
        ConnectorError.RateLimitedError { RetryAfter: { } after } r when after > MaxRetryAfter => r with { RetryAfter = MaxRetryAfter },
        null => Neutral(),
        _ => error,
    };

    private static ConnectorError Neutral() => ConnectorError.Rejected(InvalidValueCode, InvalidValueMessage);
}
