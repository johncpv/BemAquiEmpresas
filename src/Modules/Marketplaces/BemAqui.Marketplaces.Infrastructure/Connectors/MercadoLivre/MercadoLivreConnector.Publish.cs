using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Domain;

namespace BemAqui.Marketplaces.Infrastructure.Connectors.MercadoLivre;

/// <summary>
/// Conector do Mercado Livre, leitura e preparo da publicação (MKT-06h1): perfil da conta, árvore e detalhe de categoria, atributos e condições de venda,
/// preditor, tipos de anúncio, obrigatórios condicionais, envio direto de foto e descrição. O que é da
/// categoria (o cache comum) só com o acesso do <b>aplicativo</b>, pelo job de plataforma (R-07); o que é por conta (sugestões, tipos, condicionais, foto,
/// descrição) com o token da conta, nunca no cache. Cada chamada é contada no orçamento como declarado. Corpo limitado; texto do canal limpo e cortado; nenhuma
/// URL do canal sai daqui. Caminhos e campos da leitura pública (08-achados), a confirmar na MKT-06z. A escrita (criar, editar, encerrar) está em
/// <c>MercadoLivreConnector.PublishWrites.cs</c> (MKT-06h2).
/// </summary>
public sealed partial class MercadoLivreConnector
{
    /// <summary>Recusa da leitura de categoria com o token de uma conta (R-07): o cache comum só se escreve com o acesso do aplicativo.</summary>
    public const string AppAccessRequiredCode = "category_app_access_required";

    public const string AppAccessRequiredMessage = "A leitura de categorias do canal é feita só pela plataforma.";

    /// <summary>O que é por conta (sugestões, tipos de anúncio, conferência, foto, descrição) nunca sai com o acesso do aplicativo (R-07): recusado sem chamada.</summary>
    public const string AccountAccessRequiredCode = "account_access_required";

    public const string AccountAccessRequiredMessage = "Esta chamada é da conta conectada: o acesso do aplicativo não serve.";

    /// <summary>403 de um recurso que não é o principal: recusa do canal, sem repassar o corpo.</summary>
    public const string PublishForbiddenCode = "publish_resource_forbidden";

    public const string PublishForbiddenMessage = "O canal negou o acesso a este recurso da conta.";

    public const string PictureFormatCode = "format";

    public const string PictureFormatMessage = "Formato não aceito pelo canal: envie JPEG ou PNG de até 10 MB.";

    public const string PictureRefusedCode = "picture_refused";

    public const string PictureRefusedMessage = "o canal recusou o arquivo (formato, tamanho ou conteúdo).";

    public const string DescriptionRefusedCode = "description_refused";

    public const string DescriptionRefusedMessage = "o canal recusou o texto (tamanho, formato ou termo não permitido).";

    public ListingSpecRules SpecRules => MercadoLivrePublish.Rules;

    public ListingMediaRules MediaRules => MercadoLivrePublish.MediaRules;

    public string CategorySite => MercadoLivreLimits.BrazilSite;

    public int CategoryAttributesCalls => MercadoLivreLimits.CategoryAttributesCalls;

    public int SetDescriptionCalls => MercadoLivreLimits.SetDescriptionCalls;

    // ---- perfil da conta (CA 2, R-19)

    /// <summary>
    /// <c>GET /users/{vendedor}</c> com o token da conta: a etiqueta <c>user_product_seller</c> é o modelo novo (um anúncio por variação, título do canal); sem ela,
    /// ou sem a lista de etiquetas, o modelo antigo. 403 é do recurso principal: <c>NotFound</c>. Resposta de outro vendedor: fora do esperado.
    /// </summary>
    public async Task<ConnectorResult<PublishProfile>> GetPublishProfileAsync(ChannelCall call, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(call);
        var seller = call.Account.SellerId;
        if (!IsNumericId(seller))
        {
            return Invalid<PublishProfile>();
        }

        return await PublishGetAsync(call, "/users/" + seller, root => MercadoLivrePublish.ReadProfile(root, seller), app: false, forbiddenIsNotFound: true,
            MercadoLivreLimits.MaxResponseBytes, cancellationToken);
    }

    // ---- categorias (CA 3): só com o acesso do aplicativo, pelo job de plataforma

    /// <summary>A raiz da árvore do Brasil (<c>GET /sites/MLB/categories</c>), com o acesso do aplicativo.</summary>
    public Task<ConnectorResult<IReadOnlyList<ChannelCategoryNodeData>>> ListRootCategoriesAsync(ChannelCall call, CancellationToken cancellationToken = default) =>
        ListRootCategoriesAsync(call, new ChannelCallMeter(), cancellationToken);

    /// <summary>A raiz, contando a chamada em <paramref name="meter"/> só quando ela sai (B3).</summary>
    public async Task<ConnectorResult<IReadOnlyList<ChannelCategoryNodeData>>> ListRootCategoriesAsync(ChannelCall call, ChannelCallMeter meter, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(call);
        ArgumentNullException.ThrowIfNull(meter);
        if (!IsAppCall(call))
        {
            return AppOnly<IReadOnlyList<ChannelCategoryNodeData>>();
        }

        var read = await PublishGetAsync(call, "/sites/" + MercadoLivreLimits.BrazilSite + "/categories",
            root => MercadoLivrePublish.ReadRoots(root) is { } nodes ? new Box<IReadOnlyList<ChannelCategoryNodeData>>(nodes) : null,
            app: true, forbiddenIsNotFound: false, MercadoLivreLimits.MaxCategoryResponseBytes, cancellationToken, meter);
        return Unbox(read);
    }

    /// <summary>
    /// A categoria (<c>GET /categories/{id}</c>), com o acesso do aplicativo; id fora de <c>^MLB[0-9]{1,12}$</c> nem sai. 404: a categoria não existe mais.
    /// </summary>
    public Task<ConnectorResult<ChannelCategoryData>> GetCategoryAsync(ChannelCall call, string categoryId, CancellationToken cancellationToken = default) =>
        GetCategoryAsync(call, categoryId, new ChannelCallMeter(), cancellationToken);

    /// <summary>A categoria, contando a chamada em <paramref name="meter"/> só quando ela sai (B3).</summary>
    public async Task<ConnectorResult<ChannelCategoryData>> GetCategoryAsync(ChannelCall call, string categoryId, ChannelCallMeter meter, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(call);
        ArgumentNullException.ThrowIfNull(meter);
        if (!IsAppCall(call))
        {
            return AppOnly<ChannelCategoryData>();
        }

        if (!MercadoLivrePublish.IsCategoryId(categoryId))
        {
            return Invalid<ChannelCategoryData>();
        }

        return await PublishGetAsync(call, "/categories/" + categoryId, root => MercadoLivrePublish.ReadCategory(root, categoryId), app: true, forbiddenIsNotFound: false,
            MercadoLivreLimits.MaxCategoryResponseBytes, cancellationToken, meter);
    }

    /// <summary>
    /// Os atributos (<c>GET /categories/{id}/attributes</c>) e as condições de venda de garantia e prazo (<c>GET /categories/{id}/sale_terms</c>): duas chamadas
    /// (<see cref="CategoryAttributesCalls"/>), com o acesso do aplicativo. Categoria sem condições de venda (404 na segunda) fica só com os atributos.
    /// </summary>
    public Task<ConnectorResult<IReadOnlyList<ChannelAttributeData>>> GetCategoryAttributesAsync(ChannelCall call, string categoryId, CancellationToken cancellationToken = default) =>
        GetCategoryAttributesAsync(call, categoryId, new ChannelCallMeter(), cancellationToken);

    /// <summary>Os atributos e as condições de venda, contando em <paramref name="meter"/> cada chamada que sai (B3: falha na primeira, a segunda nem conta).</summary>
    public async Task<ConnectorResult<IReadOnlyList<ChannelAttributeData>>> GetCategoryAttributesAsync(ChannelCall call, string categoryId, ChannelCallMeter meter, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(call);
        ArgumentNullException.ThrowIfNull(meter);
        if (!IsAppCall(call))
        {
            return AppOnly<IReadOnlyList<ChannelAttributeData>>();
        }

        if (!MercadoLivrePublish.IsCategoryId(categoryId))
        {
            return Invalid<IReadOnlyList<ChannelAttributeData>>();
        }

        var attributes = Unbox(await PublishGetAsync(call, "/categories/" + categoryId + "/attributes",
            root => MercadoLivrePublish.ReadAttributes(root) is { } list ? new Box<IReadOnlyList<ChannelAttributeData>>(list) : null,
            app: true, forbiddenIsNotFound: false, MercadoLivreLimits.MaxCategoryResponseBytes, cancellationToken, meter));
        if (!attributes.IsSuccess)
        {
            return attributes;
        }

        var terms = Unbox(await PublishGetAsync(call, "/categories/" + categoryId + "/sale_terms",
            root => MercadoLivrePublish.ReadAttributes(root, MercadoLivrePublish.SaleTerms) is { } list ? new Box<IReadOnlyList<ChannelAttributeData>>(list) : null,
            app: true, forbiddenIsNotFound: false, MercadoLivreLimits.MaxCategoryResponseBytes, cancellationToken, meter));
        if (!terms.IsSuccess)
        {
            return terms.Error is ConnectorError.NotFoundError ? attributes : terms;
        }

        var known = attributes.Value.Select(a => a.Id).Where(id => id.Length > 0).ToHashSet(StringComparer.Ordinal);
        return ConnectorResult<IReadOnlyList<ChannelAttributeData>>.Ok(attributes.Value.Concat(terms.Value.Where(t => !known.Contains(t.Id))).ToList());
    }

    // ---- por conta (CA 4 a 6): com o token da conta, nunca no cache comum

    /// <summary>
    /// O preditor (<c>GET /sites/MLB/domain_discovery/search?limit=…&amp;q=…</c>) com o título cortado a 200 e sem caractere de controle e o token da conta;
    /// <c>limit</c> de 1 a 8. Lista vazia: nenhuma sugestão (a tela manda escolher na árvore).
    /// </summary>
    public async Task<ConnectorResult<IReadOnlyList<CategoryPredictionData>>> PredictCategoryAsync(ChannelCall call, string title, int limit, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(call);
        if (IsAppCall(call))
        {
            return AccountOnly<IReadOnlyList<CategoryPredictionData>>();
        }

        if (MercadoLivrePublish.PredictTitle(title) is not { } query)
        {
            return Invalid<IReadOnlyList<CategoryPredictionData>>();
        }

        var size = Math.Clamp(limit, 1, MercadoLivreLimits.PredictLimitMax);
        var read = await PublishGetAsync(call,
            "/sites/" + MercadoLivreLimits.BrazilSite + "/domain_discovery/search?limit=" + size.ToString(CultureInfo.InvariantCulture) + "&q=" + Uri.EscapeDataString(query),
            root => MercadoLivrePublish.ReadPredictions(root, size) is { } list ? new Box<IReadOnlyList<CategoryPredictionData>>(list) : null,
            app: false, forbiddenIsNotFound: false, MercadoLivreLimits.MaxResponseBytes, cancellationToken);
        return Unbox(read);
    }

    /// <summary>Os tipos de anúncio da conta na categoria (<c>GET /users/{vendedor}/available_listing_types?category_id=…</c>), com o token da conta (R-07).</summary>
    public async Task<ConnectorResult<IReadOnlyList<ListingTypeData>>> ListListingTypesAsync(ChannelCall call, string categoryId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(call);
        if (IsAppCall(call))
        {
            return AccountOnly<IReadOnlyList<ListingTypeData>>();
        }

        if (!IsNumericId(call.Account.SellerId) || !MercadoLivrePublish.IsCategoryId(categoryId))
        {
            return Invalid<IReadOnlyList<ListingTypeData>>();
        }

        var read = await PublishGetAsync(call, "/users/" + call.Account.SellerId + "/available_listing_types?category_id=" + categoryId,
            root => MercadoLivrePublish.ReadListingTypes(root) is { } list ? new Box<IReadOnlyList<ListingTypeData>>(list) : null,
            app: false, forbiddenIsNotFound: false, MercadoLivreLimits.MaxResponseBytes, cancellationToken);
        return Unbox(read);
    }

    /// <summary>
    /// A conferência dos obrigatórios condicionais (<c>POST /categories/{id}/attributes/conditional</c>) com os atributos da ficha e o token da conta (CA 5). Cada
    /// obrigatório condicional que a ficha não preencheu volta como causa que bloqueia; lista vazia = conferido. É a primeira das duas chamadas de
    /// <see cref="ValidateListingAsync"/> (a segunda, a ficha inteira, é da MKT-06h2).
    /// </summary>
    private async Task<ConnectorResult<IReadOnlyList<ListingCheckCauseData>>> ConditionalAsync(ChannelCall call, ListingDraftData draft, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(call);
        if (IsAppCall(call))
        {
            return AccountOnly<IReadOnlyList<ListingCheckCauseData>>();
        }

        ArgumentNullException.ThrowIfNull(draft);
        if (!MercadoLivrePublish.IsCategoryId(draft.CategoryId))
        {
            return Invalid<IReadOnlyList<ListingCheckCauseData>>();
        }

        var features = draft.Attributes ?? [];
        using var request = new HttpRequestMessage(HttpMethod.Post, "https://" + ApiHost + "/categories/" + draft.CategoryId + "/attributes/conditional")
        {
            Content = new StringContent(MercadoLivrePublish.ConditionalBody(features), Encoding.UTF8, "application/json"),
        };
        await call.Authenticator.ApplyAsync(request, cancellationToken);
        var read = await SendAsync(request, body => Parse(body, root => MercadoLivrePublish.ReadConditional(root, features) is { } list
                ? new Box<IReadOnlyList<ListingCheckCauseData>>(list) : null),
            Errors(app: false, forbiddenIsNotFound: false), cancellationToken, MercadoLivreLimits.MaxResponseBytes);
        return Unbox(read);
    }

    // ---- foto e descrição (CA 8 e 9)

    /// <summary>
    /// Envia a foto pelos bytes (<c>POST /pictures/items/upload</c>, multipart, campo <c>file</c>), com o token da conta. JPEG ou PNG (conferido pela assinatura do
    /// arquivo) até 10 MB; outro tipo nem sai: <c>Rejected("format")</c>. Só o <c>id</c> da resposta é lido (forma conferida); as URLs devolvidas são descartadas.
    /// Não existe caminho de foto por endereço.
    /// </summary>
    public async Task<ConnectorResult<ChannelPictureData>> UploadPictureAsync(ChannelCall call, ReadOnlyMemory<byte> content, string contentType, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(call);
        if (IsAppCall(call))
        {
            return AccountOnly<ChannelPictureData>();
        }

        if (!MercadoLivrePublish.IsAcceptedPicture(content.Span, contentType))
        {
            return ConnectorResult<ChannelPictureData>.Fail(ConnectorError.Rejected(PictureFormatCode, PictureFormatMessage));
        }

        var file = new ReadOnlyMemoryContent(content);
        file.Headers.ContentType = new MediaTypeHeaderValue(contentType);
        using var form = new MultipartFormDataContent { { file, "file", contentType == "image/png" ? "foto.png" : "foto.jpg" } };
        using var request = new HttpRequestMessage(HttpMethod.Post, "https://" + ApiHost + "/pictures/items/upload") { Content = form };
        await call.Authenticator.ApplyAsync(request, cancellationToken);
        var accountErrors = Errors(app: false, forbiddenIsNotFound: false);
        return await SendAsync(request, body => Parse(body, MercadoLivrePublish.ReadPicture),
            (status, body, retryAfter) => (int)status is 400 or 413 or 415 or 422
                ? ConnectorError.Rejected(PictureRefusedCode, PictureRefusedMessage)
                : accountErrors(status, body, retryAfter),
            cancellationToken, MercadoLivreLimits.MaxResponseBytes);
    }

    /// <summary>A descrição sem medidor (as chamadas são contadas num medidor novo).</summary>
    public Task<ConnectorResult<ChannelDescriptionWrite>> SetDescriptionAsync(ChannelCall call, string listingId, string text, CancellationToken cancellationToken = default) =>
        SetDescriptionAsync(call, listingId, text, new ChannelCallMeter(), cancellationToken);

    /// <summary>
    /// A descrição em texto simples (<c>POST /items/{id}/description</c> com <c>plain_text</c>, quebras como <c>\n</c>) e, quando o canal diz que ela já existe,
    /// <c>PUT</c> no mesmo endereço (no máximo <see cref="SetDescriptionCalls"/> chamadas, contadas em <paramref name="meter"/>). 403 é do anúncio (o recurso
    /// principal): <c>NotFound</c>. Recusa: <c>Rejected</c> com a mensagem do ERP, nunca a do canal.
    /// </summary>
    public async Task<ConnectorResult<ChannelDescriptionWrite>> SetDescriptionAsync(ChannelCall call, string listingId, string text, ChannelCallMeter meter, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(call);
        if (IsAppCall(call))
        {
            return AccountOnly<ChannelDescriptionWrite>();
        }

        ArgumentNullException.ThrowIfNull(meter);
        if (!MercadoLivreListings.IsListingId(listingId) || MercadoLivrePublish.PlainText(text) is not { } plain)
        {
            return Invalid<ChannelDescriptionWrite>();
        }

        var body = MercadoLivrePublish.DescriptionBody(plain);
        var path = "/items/" + listingId + "/description";
        using var post = Json(HttpMethod.Post, path, body);
        await call.Authenticator.ApplyAsync(post, cancellationToken);
        var sent = await ExchangeAsync(post, meter, cancellationToken, MercadoLivreLimits.MaxResponseBytes);
        if (sent.IsRefusal && sent.Status != HttpStatusCode.Forbidden && MercadoLivrePublish.DescriptionExists(sent.Body))
        {
            using var put = Json(HttpMethod.Put, path, body);
            await call.Authenticator.ApplyAsync(put, cancellationToken);
            sent = await ExchangeAsync(put, meter, cancellationToken, MercadoLivreLimits.MaxResponseBytes);
        }

        if (sent.Error is not null)
        {
            return ConnectorResult<ChannelDescriptionWrite>.Fail(sent.Error);
        }

        if (sent.IsSuccess)
        {
            return ConnectorResult<ChannelDescriptionWrite>.Ok(new ChannelDescriptionWrite(true));
        }

        return ConnectorResult<ChannelDescriptionWrite>.Fail(sent.Status == HttpStatusCode.Forbidden
            ? ConnectorError.NotFound()
            : ConnectorError.Rejected(DescriptionRefusedCode, DescriptionRefusedMessage));
    }

    // ---- HTTP da publicação

    /// <summary>A chamada é do job de plataforma (sem conta): só ela lê categoria (R-07).</summary>
    private static bool IsAppCall(ChannelCall call) => call.Account.AccountId == Guid.Empty && string.IsNullOrEmpty(call.Account.SellerId);

    private static ConnectorResult<T> AccountOnly<T>() => ConnectorResult<T>.Fail(ConnectorError.Rejected(AccountAccessRequiredCode, AccountAccessRequiredMessage));

    private static ConnectorResult<T> AppOnly<T>() => ConnectorResult<T>.Fail(ConnectorError.Rejected(AppAccessRequiredCode, AppAccessRequiredMessage));

    private static ConnectorResult<T> Invalid<T>() => ConnectorResult<T>.Fail(ConnectorError.Rejected(ConnectorGuard.InvalidValueCode, ConnectorGuard.InvalidValueMessage));

    /// <summary>
    /// Mapa de erros da publicação (CA 11): 429 e 5xx como hoje; 401 é da conta (<c>Unauthorized</c>) ou, no acesso do aplicativo, do aplicativo
    /// (<c>AppUnauthorized</c>), e 403 do aplicativo também; com a conta, 403 é <c>NotFound</c> só no recurso principal e recusa nos demais.
    /// </summary>
    private static ErrorMap Errors(bool app, bool forbiddenIsNotFound) => (status, body, retryAfter) =>
    {
        var code = (int)status;
        if (app && code is 401 or 403)
        {
            return ConnectorError.AppUnauthorized();
        }

        if (code == 403)
        {
            return forbiddenIsNotFound ? ConnectorError.NotFound() : ConnectorError.Rejected(PublishForbiddenCode, PublishForbiddenMessage);
        }

        return MercadoLivreErrors.FromApiResponse(status, body, retryAfter);
    };

    private async Task<ConnectorResult<T>> PublishGetAsync<T>(
        ChannelCall call, string path, Func<JsonElement, T?> read, bool app, bool forbiddenIsNotFound, int maxBytes, CancellationToken cancellationToken,
        ChannelCallMeter? meter = null)
        where T : class
    {
        meter?.Count();
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://" + ApiHost + path);
        await call.Authenticator.ApplyAsync(request, cancellationToken);
        return await SendAsync(request, body => Parse(body, read), Errors(app, forbiddenIsNotFound), cancellationToken, maxBytes);
    }

    private static ConnectorResult<T> Parse<T>(byte[] body, Func<JsonElement, T?> read)
        where T : class
    {
        try
        {
            using var document = JsonDocument.Parse(body, new JsonDocumentOptions { MaxDepth = MercadoLivreLimits.CategoryJsonDepth });
            if (read(document.RootElement) is { } value)
            {
                return ConnectorResult<T>.Ok(value);
            }
        }
        catch (JsonException)
        {
            // Corpo que não é JSON: recusado sem repassar nada.
        }

        return Invalid<T>();
    }

    /// <summary>Embrulho para ler lista (o leitor genérico pede classe).</summary>
    private sealed record Box<T>(T Value);

    private static ConnectorResult<T> Unbox<T>(ConnectorResult<Box<T>> result) =>
        result.IsSuccess ? ConnectorResult<T>.Ok(result.Value.Value) : ConnectorResult<T>.Fail(result.Error!);
}
