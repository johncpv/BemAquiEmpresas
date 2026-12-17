using System.Globalization;
using System.Net;
using System.Text.Json;
using BemAqui.BuildingBlocks.Modules;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Domain;
using BemAqui.SharedKernel;

namespace BemAqui.Marketplaces.Infrastructure.Connectors.MercadoLivre;

/// <summary>
/// Conector do Mercado Livre, grupo de autorização (MKT-01a; ADR 0060 §2 e §3). Traduz o canal para os tipos neutros: não lê token do banco, não grava e
/// não decide (A-3). Toda chamada autenticada usa o <see cref="IChannelAuthenticator"/> que a base entrega; a credencial do aplicativo é aplicada pelo
/// <see cref="IChannelAppAuthenticator"/>. Só <c>https</c> nos hosts fixos do canal, sem seguir redirecionamento, com tempo limite próprio; corpo de resposta
/// nunca vai para mensagem nem log. PKCE <c>S256</c> sempre (S-5).
/// </summary>
public sealed partial class MercadoLivreConnector(IHttpClientFactory httpClients, Microsoft.Extensions.Options.IOptions<MercadoLivreOptions>? options = null) : IMarketplaceConnector
{
    public const string ChannelCode = "mercadolivre";
    public const string Name = "Mercado Livre";

    /// <summary>Host da página de autorização do canal no Brasil.</summary>
    public const string AuthorizationHost = "auth.mercadolivre.com.br";

    /// <summary>Host da API do canal (o mesmo para todos os sites).</summary>
    public const string ApiHost = "api.mercadolibre.com";

    /// <summary>Código neutro da conta de vendedor fora da operação brasileira (a base mostra a mensagem segura).</summary>
    public const string SiteNotSupportedCode = BemAqui.Marketplaces.Application.Authorization.ChannelAuthorizationService.SellerNotSupportedCode;

    /// <summary>Os únicos hosts que o conector chama (CA 7). Qualquer outro é recusado antes de sair.</summary>
    public static IReadOnlySet<string> ApiHosts { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ApiHost };

    public string Channel => ChannelCode;

    public string DisplayName => Name;

    public string RequiredModule => ModuleCatalog.MercadoLivreCode;

    /// <summary>
    /// PKCE e renovação de uso único (F1). Sem <c>RevokesByToken</c>: no Mercado Livre o consentimento é por usuário e aplicativo, e revogar o token descartado
    /// derrubaria uma conexão legítima já existente (achado I-2 da MKT-00b1). Guarda os avisos que não conseguiu entregar por 2 dias (F2, MKT-01b). Anúncio com
    /// variações e anúncio no centro do canal (Full) (MKT-01c). Carrinho: os pedidos do mesmo pacote viram um pedido só (MKT-01e).
    /// MKT-01f: a nota do pedido (InvoiceUpload) só com Marketplaces:MercadoLivre:InvoiceUploadEnabled ligada (a confirmar na MKT-000b). Preparo da publicação
    /// (MKT-06h1): sugestão de categoria pelo título, conferência dos obrigatórios condicionais e foto por envio direto. Publicar, editar e mudar a situação
    /// (<c>ListingPublish</c>, <c>ListingEdit</c>, <c>ListingStatus</c>, MKT-06h2).
    /// </summary>
    public ConnectorCapabilities Capabilities => ConnectorCapabilities.Pkce | ConnectorCapabilities.RefreshRotates | ConnectorCapabilities.MissedNotifications
        | ConnectorCapabilities.Variations | ConnectorCapabilities.ChannelFulfillment | ConnectorCapabilities.StockByOrigin | ConnectorCapabilities.TestUsers
        | ConnectorCapabilities.Cart | ConnectorCapabilities.CategoryPredict | ConnectorCapabilities.ListingValidate | ConnectorCapabilities.PictureUpload
        | ConnectorCapabilities.ListingPublish | ConnectorCapabilities.ListingEdit | ConnectorCapabilities.ListingStatus
        | (InvoiceUploadEnabled ? ConnectorCapabilities.InvoiceUpload : ConnectorCapabilities.None)
        | (PayoutByApi ? ConnectorCapabilities.PayoutReport : ConnectorCapabilities.None);

    public ConnectorLimits Limits => MercadoLivreLimits.Defaults;

    public IReadOnlyCollection<string> AuthorizationHosts { get; } = [AuthorizationHost];

    /// <summary>Domínio dos anúncios no Brasil (MKT-01c CA 15 e 19): "Abrir no Mercado Livre" só para endereço <c>https</c> dele ou de um subdomínio.</summary>
    public const string ListingHost = "mercadolivre.com.br";

    public IReadOnlyCollection<string> ChannelHosts { get; } = [ListingHost];

    // ---- anúncios (MKT-01c)

    /// <summary>
    /// Uma página dos anúncios da conta (CA 2 e 3): a busca de ids do vendedor (<c>/users/{vendedor}/items/search</c>) e o detalhe em lote (<c>/items/bulk</c>),
    /// duas chamadas por página. Até <see cref="MercadoLivreLimits.ScanThreshold"/> anúncios, paginação comum; acima disso, a primeira chamada só descobre o
    /// tamanho e devolve a página vazia com o cursor da varredura (<c>search_type=scan</c>), para não repetir nem perder anúncio. A varredura cujo
    /// <c>scroll_id</c> venceu (404) recomeça do início, até <see cref="MercadoLivreLimits.ScanMaxRestarts"/> vezes: repetir é inofensivo, perder não. Só lê.
    /// </summary>
    public async Task<ConnectorResult<ListingPage>> ListListingsAsync(ChannelCall call, string? cursor, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(call);
        if (!IsNumericId(call.Account.SellerId) || MercadoLivreListings.ParseCursor(cursor) is not { } position)
        {
            return ConnectorResult<ListingPage>.Fail(ConnectorError.Rejected(ConnectorGuard.InvalidValueCode, ConnectorGuard.InvalidValueMessage));
        }

        var pageSize = Math.Clamp(call.Limits.BatchSize, 1, MercadoLivreLimits.SearchPageMax);
        var limit = "limit=" + pageSize.ToString(CultureInfo.InvariantCulture);
        // Com scroll_id não vai limit nem offset (F5: não se misturam); o tamanho da página fica o da primeira chamada da varredura.
        var query = position.Scan
            ? "search_type=scan&" + (position.Scroll.Length > 0 ? "scroll_id=" + Uri.EscapeDataString(position.Scroll) : limit)
            : limit + "&offset=" + position.Offset.ToString(CultureInfo.InvariantCulture);
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://" + ApiHost + "/users/" + call.Account.SellerId + "/items/search?" + query);
        await call.Authenticator.ApplyAsync(request, cancellationToken);
        var search = await SendAsync(request, body => MercadoLivreListings.ReadSearch(body, pageSize) is { } page
            ? ConnectorResult<MercadoLivreListings.SearchPage>.Ok(page)
            : ConnectorResult<MercadoLivreListings.SearchPage>.Fail(ConnectorError.Rejected(ConnectorGuard.InvalidValueCode, ConnectorGuard.InvalidValueMessage)),
            MercadoLivreErrors.FromApiResponse, cancellationToken, MercadoLivreLimits.MaxListingResponseBytes);
        if (!search.IsSuccess)
        {
            if (position.Scan && position.Scroll.Length > 0 && search.Error is ConnectorError.NotFoundError)
            {
                // Só o 404 é scroll_id vencido (5 minutos, F5; a confirmar). 400 e 403 são recusa de verdade e falham. Recomeça do início, com limite de recomeços.
                if (position.Restarts >= MercadoLivreLimits.ScanMaxRestarts)
                {
                    return ConnectorResult<ListingPage>.Fail(ConnectorError.Rejected(ListingErrorCodes.ScanRestartsExceeded, ListingErrorCodes.ScanRestartsExceededMessage));
                }

                return ConnectorResult<ListingPage>.Ok(new ListingPage([], MercadoLivreListings.ScanCursor(position.ScanPage + 1, string.Empty, position.Restarts + 1)));
            }

            return ConnectorResult<ListingPage>.Fail(search.Error!);
        }

        var found = search.Value;
        if (!position.Scan && position.Offset == 0 && found.Total > MercadoLivreLimits.ScanThreshold)
        {
            return ConnectorResult<ListingPage>.Ok(new ListingPage([], MercadoLivreListings.ScanCursor(0, string.Empty)));
        }

        // B1: a paginação por deslocamento não tem ordem garantida documentada. Se o total mudou desde a primeira página, algum anúncio pode ter sido pulado: a
        // página avisa a base (lista instável), que não marca nada como removido nesta rodada.
        var unstable = !position.Scan && position.Offset > 0 && (position.Total is null || found.Total != position.Total);
        string? next;
        if (position.Scan)
        {
            next = found.Ids.Count == 0 || found.Scroll is null ? null : MercadoLivreListings.ScanCursor(position.ScanPage + 1, found.Scroll, position.Restarts);
        }
        else
        {
            var after = position.Offset + found.Ids.Count;
            var firstTotal = position.Offset == 0 ? found.Total : position.Total;
            next = found.Ids.Count == 0 || found.Total is not { } total || after >= total ? null
                : after >= MercadoLivreLimits.ScanThreshold ? MercadoLivreListings.ScanCursor(0, string.Empty) // a lista cresceu no meio: segue pela varredura
                : MercadoLivreListings.OffsetCursor(after, firstTotal);
        }

        if (found.Ids.Count == 0)
        {
            return ConnectorResult<ListingPage>.Ok(new ListingPage([], next, unstable));
        }

        var ids = found.Ids.OfType<string>().Distinct(StringComparer.Ordinal).ToList();
        IReadOnlyList<ListingData> details = [];
        if (ids.Count > 0)
        {
            var bulk = await DetailsAsync(call, ids, cancellationToken);
            if (!bulk.IsSuccess)
            {
                return ConnectorResult<ListingPage>.Fail(bulk.Error!);
            }

            details = bulk.Value;
        }

        // Id fora do formato na busca vira item recusado (conta na saúde e deixa a importação incompleta); nunca some calado.
        var items = details.Concat(found.Ids.Where(id => id is null).Select(_ => MercadoLivreListings.Refused)).ToList();
        return ConnectorResult<ListingPage>.Ok(new ListingPage(items, next, unstable));
    }

    /// <summary>Uma página faz até duas chamadas (a busca e o lote): a fila desconta as duas do orçamento antes de executar (M4).</summary>
    public int ListListingsCalls => MercadoLivreLimits.ListPageCalls;

    /// <summary>
    /// Relê um anúncio (CA 6): <c>GET /items/{id}</c>, com o id conferido antes de sair. "Não existe" é <c>NotFound</c> (a base marca como removido); "muitas
    /// chamadas" e "não autorizado" são os erros neutros da fila. A resposta de outro vendedor volta como está: a base a descarta (CA 16).
    /// </summary>
    public async Task<ConnectorResult<ListingData>> GetListingAsync(ChannelCall call, string listingId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(call);
        if (!MercadoLivreListings.IsListingId(listingId))
        {
            return ConnectorResult<ListingData>.Fail(ConnectorError.Rejected(ConnectorGuard.InvalidValueCode, ConnectorGuard.InvalidValueMessage));
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, "https://" + ApiHost + "/items/" + listingId);
        await call.Authenticator.ApplyAsync(request, cancellationToken);
        return await SendAsync(request, body => MercadoLivreListings.ReadSingle(body) is { } data
            ? ConnectorResult<ListingData>.Ok(data)
            : ConnectorResult<ListingData>.Fail(ConnectorError.Rejected(ConnectorGuard.InvalidValueCode, ConnectorGuard.InvalidValueMessage)),
            MercadoLivreErrors.FromApiResponse, cancellationToken, MercadoLivreLimits.MaxListingResponseBytes);
    }

    /// <summary>O detalhe dos ids da página num lote só (ids já conferidos no formato do canal).</summary>
    private async Task<ConnectorResult<IReadOnlyList<ListingData>>> DetailsAsync(ChannelCall call, IReadOnlyList<string> ids, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://" + ApiHost + "/items/bulk?ids=" + string.Join(',', ids));
        await call.Authenticator.ApplyAsync(request, cancellationToken);
        return await SendAsync(request, body => MercadoLivreListings.ReadBulk(body, ids) is { } list
            ? ConnectorResult<IReadOnlyList<ListingData>>.Ok(list)
            : ConnectorResult<IReadOnlyList<ListingData>>.Fail(ConnectorError.Rejected(ConnectorGuard.InvalidValueCode, ConnectorGuard.InvalidValueMessage)),
            MercadoLivreErrors.FromApiResponse, cancellationToken, MercadoLivreLimits.MaxListingResponseBytes);
    }

    /// <summary>
    /// URL da página de autorização (F1): <c>client_id</c> e URL de retorno do cadastro, o <c>state</c> da base, o desafio <c>S256</c> e os escopos da tabela.
    /// Nada vem da requisição do usuário. Sem desafio, recusa: PKCE é obrigatório (S-5).
    /// </summary>
    public Uri BuildAuthorizationUrl(ChannelApp app, string state, string? pkceChallenge)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentException.ThrowIfNullOrEmpty(state);
        if (string.IsNullOrEmpty(pkceChallenge))
        {
            throw new InvalidOperationException("O conector do canal exige PKCE: a URL de autorização não é montada sem o desafio.");
        }

        var query = string.Join('&',
            Pair("response_type", "code"),
            Pair("client_id", app.ClientId),
            Pair("redirect_uri", app.RedirectUri.AbsoluteUri),
            Pair("state", state),
            Pair("code_challenge", pkceChallenge),
            Pair("code_challenge_method", "S256"),
            Pair("scope", MercadoLivreLimits.Scopes));
        return new Uri("https://" + AuthorizationHost + "/authorization?" + query);
    }

    /// <summary>Troca o código pelos tokens (F1), sempre com o verificador do PKCE e a URL de retorno do cadastro.</summary>
    public async Task<ConnectorResult<ChannelTokens>> ExchangeCodeAsync(ChannelApp app, Secret code, Secret? pkceVerifier, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(code);
        if (pkceVerifier is null)
        {
            return ConnectorResult<ChannelTokens>.Fail(ConnectorError.Rejected("pkce_required", "A autorização exige a verificação do PKCE."));
        }

        using var request = TokenRequest(
        [
            new("grant_type", "authorization_code"),
            new("code", code.Reveal()),
            new("redirect_uri", app.RedirectUri.AbsoluteUri),
            new("code_verifier", pkceVerifier.Reveal()),
        ]);
        await app.Authenticator.ApplyAsync(request, AppCredentialPlacement.FormBody, cancellationToken);
        return await SendAsync(request, ReadTokens, (s, b, r) => MercadoLivreErrors.FromTokenResponse(s, b, r, codeExchange: true), cancellationToken);
    }

    /// <summary>Renova o acesso (F1): o canal devolve um par novo e o token de renovação usado deixa de valer.</summary>
    public async Task<ConnectorResult<ChannelTokens>> RefreshAsync(ChannelApp app, Secret refreshToken, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(refreshToken);
        using var request = TokenRequest([new("grant_type", "refresh_token"), new("refresh_token", refreshToken.Reveal())]);
        await app.Authenticator.ApplyAsync(request, AppCredentialPlacement.FormBody, cancellationToken);
        return await SendAsync(request, ReadTokens, (s, b, r) => MercadoLivreErrors.FromTokenResponse(s, b, r), cancellationToken);
    }

    /// <summary>
    /// O acesso do dono do aplicativo (MKT-01b2), para ler a lista de avisos perdidos, que é do aplicativo inteiro: <c>grant_type=client_credentials</c> com a
    /// credencial do aplicativo no corpo. Concessão e formato da resposta <see cref="MercadoLivreLimits.AppAccessToConfirm"/>. Sem token de renovação.
    /// </summary>
    public async Task<ConnectorResult<ChannelTokens>> RequestAppAccessAsync(ChannelApp app, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(app);
        using var request = TokenRequest([new("grant_type", "client_credentials")]);
        await app.Authenticator.ApplyAsync(request, AppCredentialPlacement.FormBody, cancellationToken);
        return await SendAsync(request, ReadAppTokens, (s, b, r) => MercadoLivreErrors.FromTokenResponse(s, b, r), cancellationToken);
    }

    /// <summary>
    /// Cria um usuário de teste na conta do dono do aplicativo (MKT-000b1, F6): <c>POST /users/test_user</c> com o site do Brasil. A chamada leva o acesso do dono,
    /// obtido na hora. A resposta traz a senha uma única vez; ela volta como <see cref="Secret"/> e nunca vai a log nem a mensagem.
    /// </summary>
    public async Task<ConnectorResult<ChannelTestUser>> CreateTestUserAsync(ChannelCall call, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(call);
        using var request = new HttpRequestMessage(HttpMethod.Post, "https://" + ApiHost + "/users/test_user")
        {
            Content = new StringContent("{\"site_id\":\"" + MercadoLivreLimits.BrazilSite + "\"}", System.Text.Encoding.UTF8, "application/json"),
        };
        await call.Authenticator.ApplyAsync(request, cancellationToken);
        return await SendAsync(request, ReadTestUser, MercadoLivreErrors.FromApiResponse, cancellationToken);
    }

    /// <summary>O vendedor dono do acesso (<c>GET /users/me</c>): id numérico, apelido e o tipo da conta; conta de outro site é recusada (CA 11).</summary>
    public async Task<ConnectorResult<SellerInfo>> GetSellerAsync(ChannelCall call, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(call);
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://" + ApiHost + "/users/me");
        await call.Authenticator.ApplyAsync(request, cancellationToken);
        return await SendAsync(request, ReadSeller, MercadoLivreErrors.FromApiResponse, cancellationToken);
    }

    /// <summary>
    /// Desconectar (CA 11): revoga a autorização do aplicativo para o vendedor (<c>DELETE /users/{vendedor}/applications/{aplicativo}</c>). Melhor esforço: a
    /// base não espera o resultado e a falha não bloqueia.
    /// </summary>
    public async Task RevokeAsync(ChannelApp app, ChannelCall call, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(call);
        if (!IsNumericId(call.Account.SellerId) || !ChannelValues.IsExternalId(app.ClientId))
        {
            return;
        }

        using var request = new HttpRequestMessage(HttpMethod.Delete,
            "https://" + ApiHost + "/users/" + call.Account.SellerId + "/applications/" + Uri.EscapeDataString(app.ClientId));
        await call.Authenticator.ApplyAsync(request, cancellationToken);
        _ = await SendAsync(request, static _ => ConnectorResult<bool>.Ok(true), MercadoLivreErrors.FromApiResponse, cancellationToken);
    }

    // ---- avisos (MKT-01b)

    /// <summary>Lê o aviso do canal (CA 2 e 3): só vendedor, aplicativo, tópico neutro, id do recurso e instante de envio. Função pura.</summary>
    public ChannelNotice? ParseNotification(ReadOnlyMemory<byte> body) => MercadoLivreNotices.Parse(body);

    /// <summary>Formato do id do recurso por tópico neutro (conferido pelo núcleo e na subida pelo registro).</summary>
    public IReadOnlyDictionary<string, string> NoticeResourceFormats => MercadoLivreNotices.ResourceFormats;

    /// <summary>
    /// Uma página dos avisos perdidos (CA 9): <c>GET /missed_feeds?app_id=…&amp;topic=…&amp;limit=…&amp;offset=…</c>, um tópico por chamada, com o site do Brasil
    /// para <c>items</c> (sem ele, 400). O cursor é do conector ("tópico:deslocamento"); fora da forma, a chamada nem sai. A lista é do aplicativo inteiro: o
    /// núcleo descarta o que não é do vendedor da conta.
    /// </summary>
    public async Task<ConnectorResult<MissedNoticePage>> ListMissedNoticesAsync(ChannelCall call, string appId, string? cursor, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(call);
        if (!IsNumericId(appId) || MercadoLivreNotices.ParseCursor(cursor) is not { } position)
        {
            return ConnectorResult<MissedNoticePage>.Fail(ConnectorError.Rejected(ConnectorGuard.InvalidValueCode, ConnectorGuard.InvalidValueMessage));
        }

        var pageSize = Math.Clamp(call.Limits.MissedNoticePageSize, 1, 50);
        var topic = MercadoLivreNotices.MissedTopics[position.Topic];
        var query = "app_id=" + appId + "&topic=" + Uri.EscapeDataString(topic) + "&limit=" + pageSize.ToString(CultureInfo.InvariantCulture)
            + "&offset=" + position.Offset.ToString(CultureInfo.InvariantCulture) + (topic == "items" ? "&site_id=" + MercadoLivreLimits.BrazilSite : string.Empty);
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://" + ApiHost + "/missed_feeds?" + query);
        await call.Authenticator.ApplyAsync(request, cancellationToken);
        return await SendAsync(request, body =>
        {
            var notices = MercadoLivreNotices.ReadMissed(body, out var read);
            return notices is null
                ? ConnectorResult<MissedNoticePage>.Fail(ConnectorError.Rejected(ConnectorGuard.InvalidValueCode, ConnectorGuard.InvalidValueMessage))
                : ConnectorResult<MissedNoticePage>.Ok(new MissedNoticePage(notices, MercadoLivreNotices.NextCursor(position.Topic, position.Offset, read, pageSize)));
        }, MercadoLivreErrors.FromApiResponse, cancellationToken);
    }

    // ---- HTTP

    /// <summary>A URL vai a um host fixo do canal, só em <c>https</c>, porta padrão, sem usuário (CA 7).</summary>
    public static bool IsAllowedApiUri(Uri? uri) =>
        uri is { IsAbsoluteUri: true } && uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort && string.IsNullOrEmpty(uri.UserInfo) && ApiHosts.Contains(uri.IdnHost);

    private static HttpRequestMessage TokenRequest(IEnumerable<KeyValuePair<string, string>> form) =>
        new(HttpMethod.Post, "https://" + ApiHost + "/oauth/token") { Content = new FormUrlEncodedContent(form) };

    /// <summary>
    /// Envia e traduz. Host fora da lista: recusa sem sair. Redirecionamento: nunca seguido (o handler não segue) e tratado como passageiro. Tempo limite:
    /// <see cref="MercadoLivreLimits.CallTimeout"/>, separado do cancelamento de quem chamou. Falha de rede ou tempo esgotado: <c>Transient</c>.
    /// </summary>
    private async Task<ConnectorResult<T>> SendAsync<T>(
        HttpRequestMessage request, Func<byte[], ConnectorResult<T>> read, ErrorMap errors, CancellationToken cancellationToken, int maxBytes = MercadoLivreLimits.MaxResponseBytes,
        Func<bool, ConnectorResult<T>>? overCap = null)
    {
        if (!IsAllowedApiUri(request.RequestUri) && !IsAllowedPayoutUri(request.RequestUri))
        {
            return ConnectorResult<T>.Fail(ConnectorError.Rejected(ConnectorGuard.InvalidValueCode, ConnectorGuard.InvalidValueMessage));
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(MercadoLivreLimits.CallTimeout);
        try
        {
            var client = httpClients.CreateClient(ChannelConnectors.HttpClientName);
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            var body = await ReadBodyAsync(response, maxBytes, timeout.Token);
            if (body is null)
            {
                // Corpo acima do teto: recusado sem ler o resto; quem já entregou algo (o XML da nota) diz o que isso significa (revisão de segurança B4 da MKT-01f).
                return overCap?.Invoke(response.IsSuccessStatusCode)
                    ?? ConnectorResult<T>.Fail(ConnectorError.Rejected(ConnectorGuard.InvalidValueCode, ConnectorGuard.InvalidValueMessage));
            }

            return response.IsSuccessStatusCode
                ? read(body)
                : ConnectorResult<T>.Fail(errors(response.StatusCode, body, RetryAfter(response)));
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return ConnectorResult<T>.Fail(ConnectorError.Transient());
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException)
        {
            // Inclui HttpIOException: a conexão caiu no meio do corpo (revisão de segurança B1). Passageira; a trava da renovação é solta pela base (RefreshLockedAsync).
            return ConnectorResult<T>.Fail(ConnectorError.Transient());
        }
    }

    /// <summary>Tradutor do erro do canal: um para o ponto de token e outro para as APIs de recurso (revisão de segurança M2).</summary>
    private delegate ConnectorError ErrorMap(HttpStatusCode status, ReadOnlySpan<byte> body, TimeSpan? retryAfter);

    /// <summary>Lê o corpo até o teto; acima dele, nulo (a resposta é recusada sem ler o resto).</summary>
    private static async Task<byte[]?> ReadBodyAsync(HttpResponseMessage response, int maxBytes, CancellationToken cancellationToken)
    {
        if (response.Content.Headers.ContentLength > maxBytes)
        {
            return null;
        }

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var buffer = new MemoryStream();
        var chunk = new byte[8192];
        int read;
        while ((read = await stream.ReadAsync(chunk, cancellationToken)) > 0)
        {
            if (buffer.Length + read > maxBytes)
            {
                return null;
            }

            buffer.Write(chunk, 0, read);
        }

        return buffer.ToArray();
    }

    private static TimeSpan? RetryAfter(HttpResponseMessage response) =>
        response.Headers.RetryAfter?.Delta is { } delta && delta >= TimeSpan.Zero ? delta : null;

    // ---- leitura das respostas (entrada não confiável: campo ausente, tipo errado ou valor fora do esperado recusa a resposta inteira)

    /// <summary>
    /// Resposta de token (troca e renovação): <c>access_token</c> e <c>refresh_token</c> texto não vazio, <c>expires_in</c> inteiro positivo, <c>user_id</c>
    /// numérico positivo, <c>scope</c> texto se presente e <c>token_type</c> <c>bearer</c> se presente. Qualquer desvio: <c>Rejected</c> neutro (CA 5).
    /// </summary>
    public static ConnectorResult<ChannelTokens> ReadTokens(byte[] body)
    {
        ArgumentNullException.ThrowIfNull(body);
        return Read(body, root =>
        {
            if (Text(root, "access_token") is not { Length: > 0 } access || Text(root, "refresh_token") is not { Length: > 0 } refresh
                || !root.TryGetProperty("expires_in", out var expires) || expires.ValueKind != JsonValueKind.Number || !expires.TryGetInt64(out var seconds) || seconds <= 0
                || seconds > (long)TimeSpan.MaxValue.TotalSeconds / 2
                || Id(root, "user_id") is not { } seller)
            {
                return null;
            }

            string? scopes = null;
            if (root.TryGetProperty("scope", out var scope))
            {
                if (scope.ValueKind != JsonValueKind.String)
                {
                    return null;
                }

                scopes = scope.GetString();
            }

            if (root.TryGetProperty("token_type", out var type) && (type.ValueKind != JsonValueKind.String || !string.Equals(type.GetString(), "bearer", StringComparison.OrdinalIgnoreCase)))
            {
                return null;
            }

            return new ChannelTokens(new Secret(access), new Secret(refresh), TimeSpan.FromSeconds(seconds), MercadoLivreLimits.RefreshLifetime, scopes, seller);
        });
    }

    /// <summary>
    /// Resposta do acesso do dono do aplicativo (MKT-01b2): <c>access_token</c> texto não vazio, <c>expires_in</c> inteiro positivo e <c>token_type</c>
    /// <c>bearer</c> se presente. Token de renovação, escopo e usuário são ignorados: o acesso vale só para a conferência que o pediu. Desvio: <c>Rejected</c> neutro.
    /// </summary>
    public static ConnectorResult<ChannelTokens> ReadAppTokens(byte[] body)
    {
        ArgumentNullException.ThrowIfNull(body);
        return Read(body, root =>
        {
            if (Text(root, "access_token") is not { Length: > 0 } access
                || !root.TryGetProperty("expires_in", out var expires) || expires.ValueKind != JsonValueKind.Number || !expires.TryGetInt64(out var seconds) || seconds <= 0
                || seconds > (long)TimeSpan.MaxValue.TotalSeconds / 2)
            {
                return null;
            }

            if (root.TryGetProperty("token_type", out var type) && (type.ValueKind != JsonValueKind.String || !string.Equals(type.GetString(), "bearer", StringComparison.OrdinalIgnoreCase)))
            {
                return null;
            }

            return new ChannelTokens(new Secret(access), null, TimeSpan.FromSeconds(seconds), null, null, null);
        });
    }

    /// <summary>
    /// Resposta de <c>/users/me</c>: <c>id</c> numérico, <c>nickname</c> texto e <c>site_id</c> texto. Conta de outro site: recusada com a mensagem de só
    /// Brasil. O tipo da conta vem do tipo do documento (CPF: pessoa; CNPJ: empresa), sem ler o número.
    /// </summary>
    public static ConnectorResult<SellerInfo> ReadSeller(byte[] body)
    {
        ArgumentNullException.ThrowIfNull(body);
        string? site = null;
        var result = Read(body, root =>
        {
            if (Id(root, "id") is not { } id || Text(root, "nickname") is not { Length: > 0 } nickname || Text(root, "site_id") is not { Length: > 0 } siteId)
            {
                return null;
            }

            site = siteId;
            string? accountType = null;
            if (root.TryGetProperty("identification", out var identification) && identification.ValueKind == JsonValueKind.Object
                && identification.TryGetProperty("type", out var docType) && docType.ValueKind == JsonValueKind.String)
            {
                accountType = docType.GetString() switch
                {
                    "CPF" => "person",
                    "CNPJ" => "company",
                    _ => null,
                };
            }

            return new SellerInfo(id, nickname, accountType);
        });
        if (result.IsSuccess && !string.Equals(site, MercadoLivreLimits.BrazilSite, StringComparison.Ordinal))
        {
            return ConnectorResult<SellerInfo>.Fail(ConnectorError.Rejected(SiteNotSupportedCode, MercadoLivreErrors.SiteNotSupportedMessage));
        }

        return result;
    }

    /// <summary>
    /// Resposta de <c>POST /users/test_user</c> (F6): <c>id</c> numérico, <c>nickname</c> e <c>password</c> texto não vazio. <c>site_status</c> e o resto são
    /// ignorados. Desvio: <c>Rejected</c> neutro (sem repassar nada do corpo).
    /// </summary>
    public static ConnectorResult<ChannelTestUser> ReadTestUser(byte[] body)
    {
        ArgumentNullException.ThrowIfNull(body);
        return Read(body, root => Id(root, "id") is { } id && Text(root, "nickname") is { Length: > 0 } nickname && Text(root, "password") is { Length: > 0 } password
            ? new ChannelTestUser(id, nickname, new Secret(password))
            : null);
    }

    private static ConnectorResult<T> Read<T>(byte[] body, Func<JsonElement, T?> map)
        where T : class
    {
        try
        {
            using var document = JsonDocument.Parse(body, new JsonDocumentOptions { MaxDepth = 16 });
            if (document.RootElement.ValueKind == JsonValueKind.Object && map(document.RootElement) is { } value)
            {
                return ConnectorResult<T>.Ok(value);
            }
        }
        catch (JsonException)
        {
            // Corpo que não é JSON: recusado sem repassar nada.
        }

        return ConnectorResult<T>.Fail(ConnectorError.Rejected(ConnectorGuard.InvalidValueCode, ConnectorGuard.InvalidValueMessage));
    }

    private static string? Text(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    /// <summary>Id do canal: número inteiro positivo (texto, tipo errado ou fração recusam).</summary>
    private static string? Id(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var id) && id > 0
            ? id.ToString(CultureInfo.InvariantCulture)
            : null;

    private static bool IsNumericId(string? value) => value is { Length: > 0 and <= 20 } && value.All(char.IsAsciiDigit);

    private static string Pair(string key, string value) => key + "=" + Uri.EscapeDataString(value);
}
