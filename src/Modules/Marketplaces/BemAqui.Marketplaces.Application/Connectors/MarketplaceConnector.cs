using BemAqui.Marketplaces.Domain;
using BemAqui.SharedKernel;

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

    /// <summary>
    /// Revogar <b>um token</b> revoga só aquele token (MKT-00b1, achado I-2). Sem esta capability o ERP nunca revoga o token recém-obtido que descarta: em canal
    /// cujo consentimento é por usuário e aplicativo (Mercado Livre), revogar derruba também a conexão legítima já existente de outra empresa.
    /// </summary>
    RevokesByToken = 512,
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
    string Source)
{
    /// <summary>
    /// Teto da validade do acesso que o ERP aceita na resposta do canal (MKT-00b1 CA 17): acima disso a resposta é recusada como fora do esperado. Sobrescrito
    /// por <c>marketplace_apps.max_access_lifetime_seconds</c>. O padrão é só a rede de segurança genérica; o conector declara o do canal.
    /// </summary>
    public TimeSpan MaxAccessLifetime { get; init; } = TimeSpan.FromDays(1);

    /// <summary>Teto da validade da renovação, quando o canal a informa (CA 17); sobrescrito por <c>marketplace_apps.max_refresh_lifetime_seconds</c>.</summary>
    public TimeSpan MaxRefreshLifetime { get; init; } = TimeSpan.FromDays(400);
}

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

/// <summary>Onde o canal espera a credencial do aplicativo na troca do código: no corpo do formulário (<c>client_id</c> e <c>client_secret</c>) ou em Basic.</summary>
public enum AppCredentialPlacement
{
    FormBody,
    BasicHeader,
}

/// <summary>
/// Aplica a credencial do <b>aplicativo</b> do ERP na requisição de troca do código (MKT-00b1, S-12): o conector monta a requisição sem o segredo e o
/// autenticador, montado pelo serviço de tokens, acrescenta. O segredo do aplicativo nunca chega ao conector.
/// </summary>
public interface IChannelAppAuthenticator
{
    ValueTask ApplyAsync(HttpRequestMessage request, AppCredentialPlacement placement, CancellationToken cancellationToken = default);
}

/// <summary>O aplicativo do ERP no canal como o conector o enxerga: o <c>client_id</c> (público), a URL de retorno do cadastro e o autenticador. Nunca o segredo.</summary>
public sealed record ChannelApp(string ClientId, Uri RedirectUri, IChannelAppAuthenticator Authenticator);

/// <summary>
/// O que a troca do código devolve (MKT-00b1), traduzido pelo conector: os tokens como <see cref="Secret"/> (nunca em log nem JSON), as validades que a
/// <b>resposta</b> traz (o <c>AccessLifetime</c> dos limites é só o valor inicial), os escopos e o vendedor dono do acesso, quando o canal o informa.
/// Tudo é entrada não confiável: o núcleo confere com <see cref="ConnectorGuard.CheckTokens"/> antes de usar.
/// </summary>
public sealed record ChannelTokens(Secret AccessToken, Secret? RefreshToken, TimeSpan? AccessLifetime, TimeSpan? RefreshLifetime, string? Scopes, string? SellerId)
{
    /// <summary>Nunca os tokens na representação.</summary>
    public override string ToString() => "ChannelTokens { seller = " + SellerId + " }";
}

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


/// <summary>Atributo de uma variação como o conector devolve (cor, tamanho). Texto não confiável: o núcleo limpa e corta.</summary>
public sealed record ListingAttributeData(string Name, string Value);

/// <summary>Variação de um anúncio em tipo neutro (MKT-00e1). Preço e quantidade são os que o canal informou.</summary>
public sealed record ListingVariationData(
    string ExternalId, string? SellerSku, string? Barcode, IReadOnlyList<ListingAttributeData> Attributes, decimal? Price, decimal? Quantity, string? ConnectorData = null);

/// <summary>
/// Anúncio em tipo neutro (MKT-00e1): o conector traduz situação, logística e variações do canal; nenhum nome de canal passa daqui. <c>SellerId</c> é o vendedor dono do
/// anúncio, conferido em toda leitura (anúncio de outro vendedor nunca entra). Sem foto: a política de conteúdo do site bloqueia imagem de fora.
/// </summary>
public sealed record ListingData(
    string ExternalId, string SellerId, string Title, string? SellerSku, string? Barcode, ListingStatus Status, ListingFulfillment Fulfillment, bool IsCatalog, decimal? Price,
    decimal? Quantity, string? Permalink, IReadOnlyList<ListingVariationData> Variations, string? ConnectorData = null);

/// <summary>Uma página da lista de anúncios; <c>NextCursor</c> nulo ou vazio é a última.</summary>
public sealed record ListingPage(IReadOnlyList<ListingData> Items, string? NextCursor);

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

    // -- autorização, parte 1 (MKT-00b1)

    /// <summary>Hosts em que a página de autorização do canal pode estar (CA 9): a URL montada fora deles é recusada pelo núcleo.</summary>
    IReadOnlyCollection<string> AuthorizationHosts { get; }

    /// <summary>
    /// A URL da página de autorização do canal, com o <c>client_id</c>, a URL de retorno do cadastro (nunca da requisição), o <c>state</c> e, com PKCE, o
    /// desafio com o método <c>S256</c> (CA 10). Função pura: não chama o canal.
    /// </summary>
    Uri BuildAuthorizationUrl(ChannelApp app, string state, string? pkceChallenge);

    /// <summary>
    /// Troca o código pelos tokens, sempre com o verificador do PKCE quando houver (CA 10). A credencial do aplicativo é aplicada por
    /// <see cref="ChannelApp.Authenticator"/>. Erros neutros: <c>AppUnauthorized</c> é do aplicativo (S-1); <c>Rejected("not_account_owner", …)</c> quando quem
    /// autorizou não é o titular da conta (operador ou colaborador).
    /// </summary>
    Task<ConnectorResult<ChannelTokens>> ExchangeCodeAsync(ChannelApp app, Secret code, Secret? pkceVerifier, CancellationToken cancellationToken = default);

    /// <summary>
    /// Revoga o acesso recém-obtido (melhor esforço: o resultado não muda o fluxo). A chamada leva o autenticador com o token a revogar. O núcleo só chama
    /// quando o conector declara <see cref="ConnectorCapabilities.RevokesByToken"/>.
    /// </summary>
    Task RevokeAsync(ChannelApp app, ChannelCall call, CancellationToken cancellationToken = default);

    /// <summary>
    /// Domínios do canal para links (MKT-00e1, S-11): "Ver no canal" só é guardado se for <c>https</c> e de um host daqui (o próprio domínio ou um subdomínio dele).
    /// Em minúsculas, sem esquema nem porta. Vazio: nenhum anúncio do canal ganha link.
    /// </summary>
    IReadOnlyCollection<string> ChannelHosts => [];

    /// <summary>Endereço onde o lojista cria um anúncio no canal (o ERP não publica anúncio, U-15). Só <c>https</c> e num host de <see cref="ChannelHosts"/>; nulo: a tela não mostra o link.</summary>
    Uri? CreateListingUrl => null;

    /// <summary>
    /// Uma página da lista de anúncios da conta, com as variações e sem foto (MKT-00e1). <paramref name="cursor"/> nulo é a primeira página; o cursor devolvido em
    /// <c>NextCursor</c> volta aqui para a próxima. Só lê: nenhuma chamada altera anúncio, estoque ou preço.
    /// </summary>
    Task<ConnectorResult<ListingPage>> ListListingsAsync(ChannelCall call, string? cursor, CancellationToken cancellationToken = default) =>
        Task.FromResult(ConnectorResult<ListingPage>.Fail(ConnectorError.Rejected("listings_not_supported", "Este canal ainda não importa anúncios.")));

    /// <summary>Um anúncio da conta (releitura por aviso de anúncio alterado). <c>NotFound</c>: o anúncio não existe mais no canal.</summary>
    Task<ConnectorResult<ListingData>> GetListingAsync(ChannelCall call, string listingId, CancellationToken cancellationToken = default) =>
        Task.FromResult(ConnectorResult<ListingData>.Fail(ConnectorError.Rejected("listings_not_supported", "Este canal ainda não importa anúncios.")));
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

    /// <summary>Teto do tamanho de um token devolvido pelo canal: acima disso a resposta é recusada (nada de guardar texto arbitrário).</summary>
    public const int TokenMax = 4096;

    /// <summary>Teto do texto de escopos (o mesmo da coluna).</summary>
    public const int ScopesMax = 500;

    /// <summary>
    /// Resposta da troca do código (MKT-00b1 CA 17): sem token de renovação, com validade nula, negativa ou acima do teto, com vendedor fora do formato, com
    /// escopos acima do tamanho ou com token vazio ou enorme é recusada com o erro neutro, e nada é gravado.
    /// </summary>
    public static ConnectorResult<ChannelTokens> CheckTokens(ConnectorResult<ChannelTokens>? result, TimeSpan maxAccessLifetime, TimeSpan maxRefreshLifetime)
    {
        if (result is null)
        {
            return ConnectorResult<ChannelTokens>.Fail(Neutral());
        }

        if (!result.IsSuccess)
        {
            return ConnectorResult<ChannelTokens>.Fail(CheckError(result.Error!));
        }

        if (result.Value is not { } tokens)
        {
            return ConnectorResult<ChannelTokens>.Fail(Neutral());
        }

        var access = tokens.AccessToken?.Reveal();
        var refresh = tokens.RefreshToken?.Reveal();
        var ok = access is { Length: > 0 and <= TokenMax }
            && refresh is { Length: > 0 and <= TokenMax }
            && tokens.AccessLifetime is { } accessLife && accessLife > TimeSpan.Zero && accessLife <= maxAccessLifetime
            && (tokens.RefreshLifetime is null || (tokens.RefreshLifetime > TimeSpan.Zero && tokens.RefreshLifetime <= maxRefreshLifetime))
            && (tokens.SellerId is null || ChannelValues.IsExternalId(tokens.SellerId))
            && (tokens.Scopes is null || (tokens.Scopes.Length <= ScopesMax && !tokens.Scopes.Any(char.IsControl)));
        return ok ? result : ConnectorResult<ChannelTokens>.Fail(Neutral());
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
