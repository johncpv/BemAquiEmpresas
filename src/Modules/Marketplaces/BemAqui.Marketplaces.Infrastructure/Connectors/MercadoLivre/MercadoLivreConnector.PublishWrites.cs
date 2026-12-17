using System.Globalization;
using System.Net;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Domain;

namespace BemAqui.Marketplaces.Infrastructure.Connectors.MercadoLivre;

/// <summary>
/// Conector do Mercado Livre, escrita da publicação (MKT-06h2): validar (<c>POST /items/validate</c>), criar nos dois modelos, procurar pelo SKU para a conferência
/// sem duplicar, ler a revisão do canal, estimar o custo de vender, editar só o que mudou e pausar, reativar ou encerrar. O conector traduz e não decide: não
/// escolhe nem ajusta preço, não repete criação, não aceita categoria. Tudo com o token da conta (nunca o do aplicativo), contado no orçamento como declarado.
/// Corpo limitado, ids com forma conferida, texto do canal limpo e cortado, link só <c>https</c> no domínio do canal, anúncio de outro vendedor recusado.
/// Caminhos e campos da leitura pública (08-achados), a confirmar na MKT-06z com usuário de teste.
/// </summary>
public sealed partial class MercadoLivreConnector
{
    /// <summary>Revisão M1: o motivo da escrita que o canal negou (403), depois do prefixo da recusa.</summary>
    public const string WriteForbiddenMessage = "o canal negou o acesso a este anúncio (conta com restrição, sem permissão ou anúncio bloqueado no canal).";

    public int ValidateListingCalls => MercadoLivreLimits.ValidateListingCalls;

    public int FindListingsCalls => MercadoLivreLimits.FindListingsCalls;

    public int GetModerationCalls => MercadoLivreLimits.GetModerationCalls;

    public int UpdateListingCalls => MercadoLivreLimits.UpdateListingCalls;

    public int SetListingStatusCalls => MercadoLivreLimits.SetListingStatusCalls;

    public int EstimateFeesCalls => MercadoLivreLimits.EstimateFeesCalls;

    /// <summary>
    /// Variações no Mercado Livre (08 §8, F8): até 100 por anúncio no modelo antigo (a categoria pode dar mais; a ficha usa o teto da categoria quando o tem), com o
    /// mesmo preço para todas; no modelo novo, um anúncio por variação (sem teto publicado de anúncios na família).
    /// </summary>
    public VariationPublishRules VariationRules { get; } = new(MercadoLivreLimits.MaxVariationsPerListing, null, true, null);

    /// <summary>
    /// Impressão digital do conteúdo sem a descrição (que <c>GET /items</c> não traz) e sem a ficha técnica (o canal acrescenta atributos que infere): só título (ou
    /// nome do grupo), fotos, categoria e tipo de anúncio contam para "Alterado no canal".
    /// </summary>
    public string ContentHash(ListingContent content)
    {
        ArgumentNullException.ThrowIfNull(content);
        return ListingContentRules.Hash(content with { Description = null, Attributes = [] });
    }

    // ---- validar (CA 1)

    /// <summary>
    /// A conferência da ficha no canal: os obrigatórios condicionais (MKT-06h1) e a ficha inteira em <c>POST /items/validate</c> com o corpo do modelo da conta
    /// (<see cref="ValidateListingCalls"/> chamadas). 204: sem causa. 400: cada causa traduzida (erro = pendência, aviso = atenção). Ficha sem fotos (a conferência
    /// do rascunho, antes de subir as fotos) não ganha a causa "exige foto": essa pendência é da 06c.
    /// </summary>
    public async Task<ConnectorResult<IReadOnlyList<ListingCheckCauseData>>> ValidateListingAsync(ChannelCall call, ListingDraftData draft, CancellationToken cancellationToken = default)
    {
        var conditional = await ConditionalAsync(call, draft, cancellationToken);
        if (!conditional.IsSuccess || MercadoLivrePublishWrites.CreateBody(draft, out _) is not { } body)
        {
            // Sem corpo montável (título, tipo ou SKU ainda faltam): as pendências da ficha já dizem o quê; vale o que os condicionais disseram.
            return conditional;
        }

        using var request = Json(HttpMethod.Post, "/items/validate", body);
        await call.Authenticator.ApplyAsync(request, cancellationToken);
        var sent = await ExchangeAsync(request, new ChannelCallMeter(), cancellationToken, MercadoLivreLimits.MaxResponseBytes);
        if (sent.Error is not null)
        {
            return ConnectorResult<IReadOnlyList<ListingCheckCauseData>>.Fail(sent.Error);
        }

        if (sent.Status == HttpStatusCode.Forbidden)
        {
            return ConnectorResult<IReadOnlyList<ListingCheckCauseData>>.Fail(ConnectorError.Rejected(PublishForbiddenCode, PublishForbiddenMessage));
        }

        IReadOnlyList<MercadoLivrePublishWrites.Cause> causes = [];
        if (!sent.IsSuccess)
        {
            if (MercadoLivrePublishWrites.ReadCauses(sent.Body) is not { } read)
            {
                return Invalid<IReadOnlyList<ListingCheckCauseData>>();
            }

            var noPictures = (draft.PictureIds ?? []).Count == 0 && (draft.Variations ?? []).All(v => (v.PictureIds ?? []).Count == 0);
            causes = read.Where(c => !(noPictures && c.Id is { } id && MercadoLivrePublishWrites.PictureMissingCauses.Contains(id))).ToList();
        }

        var merged = conditional.Value.Concat(MercadoLivrePublishWrites.ToCheckCauses(causes))
            .DistinctBy(c => (c.AttributeId, c.Code)).Take(ListingSpecLimits.MaxCauses).ToList();
        return ConnectorResult<IReadOnlyList<ListingCheckCauseData>>.Ok(merged);
    }

    // ---- criar (CA 2 a 5)

    /// <summary>
    /// <c>POST /items</c> no modelo da ficha: título e variações (antigo) ou nome do grupo, um anúncio por variação (novo). O anúncio criado volta no tipo neutro da
    /// importação (com o <c>user_product_id</c> nos dados do conector). Só o que o canal recusou <b>antes</b> de criar (429, 401) volta como limite ou acesso; tudo o
    /// que pode ter criado (tempo esgotado, conexão caída, 5xx, 409, resposta fora da forma ou de outro vendedor) é <c>Transient</c>, e o núcleo procura antes de
    /// qualquer nova tentativa (nunca repete às cegas). 400 que indica formato errado: <c>ConflictError("publish_shape_changed")</c>; as outras recusas,
    /// <c>Rejected</c> com a causa traduzida (preço mínimo da categoria, automatização de preço): o preço nunca é ajustado aqui.
    /// </summary>
    public async Task<ConnectorResult<ListingData>> CreateListingAsync(ChannelCall call, ListingDraftData draft, Guid attemptKey, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(call);
        ArgumentNullException.ThrowIfNull(draft);
        if (IsAppCall(call))
        {
            return AccountOnly<ListingData>();
        }

        if (!IsNumericId(call.Account.SellerId))
        {
            return Invalid<ListingData>();
        }

        if (MercadoLivrePublishWrites.CreateBody(draft, out var refusal) is not { } body)
        {
            return ConnectorResult<ListingData>.Fail(ConnectorError.Rejected(MercadoLivrePublishWrites.DraftInvalidCode, refusal ?? MercadoLivrePublishWrites.DraftInvalidMessage));
        }

        using var request = Json(HttpMethod.Post, "/items", body);
        await call.Authenticator.ApplyAsync(request, cancellationToken);
        var sent = await ExchangeAsync(request, new ChannelCallMeter(), cancellationToken);
        if (sent.Error is not null)
        {
            // 401 e 429 o canal recusa antes de criar (a fila repete); o resto (rede, tempo, 5xx, 409, 404 inesperado) pode ter criado.
            return ConnectorResult<ListingData>.Fail(sent.Error is ConnectorError.UnauthorizedError or ConnectorError.RateLimitedError
                ? sent.Error
                : ConnectorError.Transient());
        }

        if (sent.IsSuccess)
        {
            return MercadoLivrePublishWrites.ReadCreated(sent.Body, draft, call.Account.SellerId) is { } created
                ? ConnectorResult<ListingData>.Ok(created)
                : ConnectorResult<ListingData>.Fail(ConnectorError.Transient());
        }

        if (sent.Status == HttpStatusCode.Forbidden)
        {
            return ConnectorResult<ListingData>.Fail(ConnectorError.Rejected(PublishForbiddenCode, PublishForbiddenMessage));
        }

        var causes = MercadoLivrePublishWrites.ReadCauses(sent.Body);
        if (causes is not null && MercadoLivrePublishWrites.IsShapeRefusal(causes))
        {
            return ConnectorResult<ListingData>.Fail(ConnectorError.Conflict(PublishSupport.ShapeChangedCode));
        }

        return ConnectorResult<ListingData>.Fail(ConnectorError.Rejected(MercadoLivrePublishWrites.CreateRefusedCode,
            MercadoLivrePublishWrites.RefusalMessage("O canal recusou o anúncio: ", causes)));
    }

    // ---- procurar pelo SKU (CA 6)

    /// <summary>
    /// <c>GET /users/{vendedor}/items/search?seller_sku=</c> e <c>?sku=</c> (anúncios antigos), e o lote dos achados (<c>/items/bulk</c>): só os do vendedor da conta,
    /// criados desde <paramref name="since"/>. No formato família, o núcleo procura pelo SKU de cada variação. Só lê.
    /// Revisão M2: o lote aceita 20 ids; antes do corte, os achados das duas buscas vão do mais novo ao mais antigo pelo número do anúncio (o canal numera em
    /// sequência), para o recém-criado nunca ficar fora quando o mesmo SKU tem mais de 20 anúncios. A busca não leva parâmetro de ordenação: o nome aceito não
    /// foi confirmado na leitura pública (pendência da MKT-06z).
    /// </summary>
    public async Task<ConnectorResult<IReadOnlyList<ChannelListingMatch>>> FindListingsBySkuAsync(
        ChannelCall call, string sku, DateTimeOffset since, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(call);
        if (IsAppCall(call))
        {
            return AccountOnly<IReadOnlyList<ChannelListingMatch>>();
        }

        var seller = call.Account.SellerId;
        if (!IsNumericId(seller) || MercadoLivrePublishWrites.SearchSku(sku) is not { } clean)
        {
            return Invalid<IReadOnlyList<ChannelListingMatch>>();
        }

        var ids = new List<string>();
        foreach (var field in new[] { "seller_sku", "sku" })
        {
            using var search = new HttpRequestMessage(HttpMethod.Get, "https://" + ApiHost + "/users/" + seller + "/items/search?" + field + "=" + Uri.EscapeDataString(clean)
                + "&limit=" + MercadoLivreLimits.SearchSkuLimit.ToString(CultureInfo.InvariantCulture));
            await call.Authenticator.ApplyAsync(search, cancellationToken);
            var found = await SendAsync(search, body => MercadoLivreListings.ReadSearch(body, MercadoLivreLimits.SearchSkuLimit) is { } page
                    ? ConnectorResult<MercadoLivreListings.SearchPage>.Ok(page) : Invalid<MercadoLivreListings.SearchPage>(),
                Errors(app: false, forbiddenIsNotFound: false), cancellationToken, MercadoLivreLimits.MaxResponseBytes);
            if (!found.IsSuccess)
            {
                return ConnectorResult<IReadOnlyList<ChannelListingMatch>>.Fail(found.Error!);
            }

            ids.AddRange(found.Value.Ids.OfType<string>());
        }

        var unique = MercadoLivrePublishWrites.NewestFirst(ids).Take(MercadoLivreLimits.SearchMatchesMax).ToList();
        if (unique.Count == 0)
        {
            return ConnectorResult<IReadOnlyList<ChannelListingMatch>>.Ok([]);
        }

        using var bulk = new HttpRequestMessage(HttpMethod.Get, "https://" + ApiHost + "/items/bulk?ids=" + string.Join(',', unique));
        await call.Authenticator.ApplyAsync(bulk, cancellationToken);
        return await SendAsync(bulk, body => MercadoLivrePublishWrites.ReadMatches(body, unique, seller, since, clean) is { } matches
                ? ConnectorResult<IReadOnlyList<ChannelListingMatch>>.Ok(matches) : Invalid<IReadOnlyList<ChannelListingMatch>>(),
            Errors(app: false, forbiddenIsNotFound: false), cancellationToken, MercadoLivreLimits.MaxListingResponseBytes);
    }

    // ---- revisão (CA 7)

    /// <summary>
    /// A situação e as subsituações do anúncio (<c>GET /items/{id}</c>) traduzidas para a revisão neutra e, quando o canal pede correção, esconde ou encerra, o
    /// motivo, como corrigir e a parte da ficha (<c>GET /moderations/last_moderation/{id}-ITM</c>). 404 no anúncio: <c>NotFound</c>; anúncio de outro vendedor:
    /// fora do esperado. Só lê.
    /// </summary>
    public async Task<ConnectorResult<ChannelModerationData>> GetModerationAsync(ChannelCall call, string listingId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(call);
        if (IsAppCall(call))
        {
            return AccountOnly<ChannelModerationData>();
        }

        var item = await ItemStateAsync(call, listingId, new ChannelCallMeter(), cancellationToken);
        if (!item.IsSuccess)
        {
            return ConnectorResult<ChannelModerationData>.Fail(item.Error!);
        }

        var state = MercadoLivrePublishWrites.StateOf(item.Value.Status, item.Value.SubStatus);
        var fallback = item.Value.SubStatus.Contains("pending_documentation") ? ListingNoteKinds.Message(ListingNoteKinds.DocumentationRequested)
            : item.Value.Status == "closed" ? MercadoLivrePublishWrites.ClosedByChannelReason : null;
        if (!MercadoLivrePublishWrites.NeedsReason(state))
        {
            return ConnectorResult<ChannelModerationData>.Ok(new ChannelModerationData(state, null, null, null));
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, "https://" + ApiHost + "/moderations/last_moderation/" + listingId + MercadoLivrePublishWrites.ModerationSuffix);
        await call.Authenticator.ApplyAsync(request, cancellationToken);
        var read = await SendAsync(request, body => MercadoLivrePublishWrites.ReadModeration(body, state) is { } data
                ? ConnectorResult<ChannelModerationData>.Ok(data) : Invalid<ChannelModerationData>(),
            Errors(app: false, forbiddenIsNotFound: false), cancellationToken, MercadoLivreLimits.MaxResponseBytes);
        if (!read.IsSuccess)
        {
            // 404: a revisão já foi resolvida ou não existe; vale a situação do anúncio com o motivo padrão.
            return read.Error is ConnectorError.NotFoundError
                ? ConnectorResult<ChannelModerationData>.Ok(new ChannelModerationData(state, fallback, null, null))
                : read;
        }

        return ConnectorResult<ChannelModerationData>.Ok(read.Value with { Reason = read.Value.Reason ?? fallback });
    }

    // ---- custo de vender (CA 9)

    /// <summary>
    /// <c>GET /sites/MLB/listing_prices?price=…&amp;currency_id=BRL&amp;category_id=…</c> com o token da conta ("Custos por vender"): a tarifa por unidade de cada
    /// tipo pedido, em reais com 2 casas. Estimativa para a prévia, nunca lançamento. Preço fora da forma ou categoria fora da forma: nada sai.
    /// </summary>
    public async Task<ConnectorResult<IReadOnlyList<ChannelFeeEstimate>>> EstimateFeesAsync(
        ChannelCall call, string? categoryId, IReadOnlyList<string> listingTypes, decimal price, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(call);
        if (IsAppCall(call))
        {
            return AccountOnly<IReadOnlyList<ChannelFeeEstimate>>();
        }

        var types = (listingTypes ?? []).Where(MercadoLivrePublishWrites.IsListingType).ToHashSet(StringComparer.Ordinal);
        if (price is <= 0 or > 99_999_999m || (categoryId is not null && !MercadoLivrePublish.IsCategoryId(categoryId)))
        {
            return Invalid<IReadOnlyList<ChannelFeeEstimate>>();
        }

        var query = "price=" + decimal.Round(price, 2).ToString("0.00", CultureInfo.InvariantCulture) + "&currency_id=" + MercadoLivrePublishWrites.Currency
            + (categoryId is null ? string.Empty : "&category_id=" + categoryId);
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://" + ApiHost + "/sites/" + MercadoLivreLimits.BrazilSite + "/listing_prices?" + query);
        await call.Authenticator.ApplyAsync(request, cancellationToken);
        return await SendAsync(request, body => MercadoLivrePublishWrites.ReadFees(body, types) is { } fees
                ? ConnectorResult<IReadOnlyList<ChannelFeeEstimate>>.Ok(fees) : Invalid<IReadOnlyList<ChannelFeeEstimate>>(),
            Errors(app: false, forbiddenIsNotFound: false), cancellationToken, MercadoLivreLimits.MaxResponseBytes);
    }

    // ---- editar (CA 10 e 11)

    public Task<ConnectorResult<ListingData>> UpdateListingAsync(ChannelCall call, string listingId, ListingChanges changes, CancellationToken cancellationToken = default) =>
        UpdateListingAsync(call, listingId, changes, new ChannelCallMeter(), cancellationToken);

    /// <summary>
    /// Só os campos que mudaram (CA 11), dentro das travas (CA 10): relê o anúncio (vendedor, situação, modelo e vendas); <c>PUT /items/{id}</c> sem <c>price</c>
    /// (título, ou nome do grupo no modelo novo; fotos por <c>id</c> na ordem nova; ficha técnica); <c>POST /items/{id}/listing_type</c> para o tipo; <c>PUT</c> da
    /// descrição (<c>POST</c> se ainda não existe). Título com vendas no modelo antigo é recusado antes de sair. 200 com aviso de campo ignorado vira recusa daquele
    /// campo. No modelo novo, o anúncio devolvido traz a observação de que o canal replica a mudança aos anúncios do mesmo produto.
    /// </summary>
    public async Task<ConnectorResult<ListingData>> UpdateListingAsync(ChannelCall call, string listingId, ListingChanges changes, ChannelCallMeter meter, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(call);
        ArgumentNullException.ThrowIfNull(changes);
        ArgumentNullException.ThrowIfNull(meter);
        if (IsAppCall(call))
        {
            return AccountOnly<ListingData>();
        }

        if (changes.ListingType is { } wanted && !MercadoLivrePublishWrites.IsListingType(wanted))
        {
            return Invalid<ListingData>();
        }

        var state = await ItemStateAsync(call, listingId, meter, cancellationToken);
        if (!state.IsSuccess)
        {
            return ConnectorResult<ListingData>.Fail(state.Error!);
        }

        var item = state.Value;
        if (item.Status == "closed")
        {
            return ConnectorResult<ListingData>.Fail(ConnectorError.Rejected(MercadoLivrePublishWrites.ClosedCode, MercadoLivrePublishWrites.ClosedEditMessage));
        }

        if (changes.Title is not null && item.SoldQuantity > 0 && !item.Family)
        {
            return ConnectorResult<ListingData>.Fail(ConnectorError.Rejected(MercadoLivrePublishWrites.TitleLockedCode, MercadoLivrePublishWrites.TitleLockedMessage));
        }

        var result = item.Listing;
        if (MercadoLivrePublishWrites.UpdateBody(changes, item.Family, item.Listing.SellerSku, out var fields) is { } body)
        {
            using var put = Json(HttpMethod.Put, "/items/" + listingId, body);
            await call.Authenticator.ApplyAsync(put, cancellationToken);
            var sent = await ExchangeAsync(put, meter, cancellationToken);
            if (WriteError(sent, MercadoLivrePublishWrites.UpdateRefusedCode, "O canal recusou a alteração: ") is { } error)
            {
                return ConnectorResult<ListingData>.Fail(error);
            }

            if (MercadoLivrePublishWrites.IgnoredField(sent.Body, fields) is { } ignored)
            {
                return ConnectorResult<ListingData>.Fail(ConnectorError.Rejected(MercadoLivrePublishWrites.FieldIgnoredCode,
                    "O canal ignorou a alteração de " + ListingContentFields.Label(ignored).ToLowerInvariant() + "."));
            }

            if (sent.Body is { Length: > 0 })
            {
                if (MercadoLivrePublishWrites.ReadState(sent.Body) is not { } after || after.Id != listingId || after.Seller != call.Account.SellerId)
                {
                    return Invalid<ListingData>();
                }

                result = after.Listing;
            }
        }

        if (changes.ListingType is { } type && !string.Equals(type, item.Listing.Content?.ListingType, StringComparison.Ordinal))
        {
            using var post = Json(HttpMethod.Post, "/items/" + listingId + "/listing_type", MercadoLivrePublishWrites.ListingTypeBody(type));
            await call.Authenticator.ApplyAsync(post, cancellationToken);
            var sent = await ExchangeAsync(post, meter, cancellationToken);
            if (sent.Error is not null)
            {
                return ConnectorResult<ListingData>.Fail(sent.Error);
            }

            if (!sent.IsSuccess)
            {
                return ConnectorResult<ListingData>.Fail(ConnectorError.Rejected(MercadoLivrePublishWrites.ListingTypeRefusedCode, MercadoLivrePublishWrites.ListingTypeRefusedMessage));
            }
        }

        if (changes.Description is { } description)
        {
            var written = await DescriptionAsync(call, listingId, MercadoLivrePublish.PlainText(description) ?? string.Empty, meter, cancellationToken);
            if (written is not null)
            {
                return ConnectorResult<ListingData>.Fail(written);
            }
        }

        if (item.Family)
        {
            result = result with { Notes = [.. result.Notes ?? [], new ListingNote(ListingNoteKinds.SharedProductEdit)] };
        }

        return ConnectorResult<ListingData>.Ok(result);
    }

    /// <summary>A descrição da edição: <c>PUT</c> (a descrição já existe) e, se o canal diz que não existe (404), <c>POST</c>. Nulo: aceita.</summary>
    private async Task<ConnectorError?> DescriptionAsync(ChannelCall call, string listingId, string text, ChannelCallMeter meter, CancellationToken cancellationToken)
    {
        var body = MercadoLivrePublish.DescriptionBody(text);
        var path = "/items/" + listingId + "/description";
        using var put = Json(HttpMethod.Put, path, body);
        await call.Authenticator.ApplyAsync(put, cancellationToken);
        var sent = await ExchangeAsync(put, meter, cancellationToken, MercadoLivreLimits.MaxResponseBytes);
        if (sent.Error is ConnectorError.NotFoundError)
        {
            using var post = Json(HttpMethod.Post, path, body);
            await call.Authenticator.ApplyAsync(post, cancellationToken);
            sent = await ExchangeAsync(post, meter, cancellationToken, MercadoLivreLimits.MaxResponseBytes);
        }

        if (sent.Error is not null)
        {
            return sent.Error;
        }

        return sent.IsSuccess ? null : ConnectorError.Rejected(DescriptionRefusedCode, "A descrição não foi aceita: " + DescriptionRefusedMessage);
    }

    // ---- pausar, reativar e encerrar (CA 12)

    /// <summary>
    /// <c>PUT /items/{id}</c> com <c>status</c> <c>paused</c>, <c>active</c> ou <c>closed</c>. Reativar relê antes: encerrado é definitivo e é recusado sem a
    /// escrita. Reativar sem estoque devolve o que o canal diz (pausado sem estoque), sem erro. A resposta de outro vendedor é falha de integração.
    /// </summary>
    public async Task<ConnectorResult<ChannelStatusWrite>> SetListingStatusAsync(ChannelCall call, string listingId, ListingStatusChange status, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(call);
        if (IsAppCall(call))
        {
            return AccountOnly<ChannelStatusWrite>();
        }

        if (!Enum.IsDefined(status) || !MercadoLivreListings.IsListingId(listingId) || !IsNumericId(call.Account.SellerId))
        {
            return Invalid<ChannelStatusWrite>();
        }

        var meter = new ChannelCallMeter();
        if (status == ListingStatusChange.Activate)
        {
            var state = await ItemStateAsync(call, listingId, meter, cancellationToken);
            if (!state.IsSuccess)
            {
                return ConnectorResult<ChannelStatusWrite>.Fail(state.Error!);
            }

            if (state.Value.Status == "closed" || state.Value.Listing.Status == ListingStatus.Closed)
            {
                return ConnectorResult<ChannelStatusWrite>.Fail(ConnectorError.Rejected(MercadoLivrePublishWrites.ClosedCode, MercadoLivrePublishWrites.ClosedMessage));
            }
        }

        using var put = Json(HttpMethod.Put, "/items/" + listingId, MercadoLivrePublishWrites.StatusBody(status));
        await call.Authenticator.ApplyAsync(put, cancellationToken);
        var sent = await ExchangeAsync(put, meter, cancellationToken);
        if (WriteError(sent, MercadoLivrePublishWrites.StatusRefusedCode, "O canal recusou a mudança de situação: ") is { } error)
        {
            return ConnectorResult<ChannelStatusWrite>.Fail(error);
        }

        if (sent.Body is not { Length: > 0 })
        {
            // Aceita com a resposta acima do teto: vale o status pedido (a gravação aceita nunca vira recusa).
            return ConnectorResult<ChannelStatusWrite>.Ok(new ChannelStatusWrite(status switch
            {
                ListingStatusChange.Pause => ListingStatus.Paused,
                ListingStatusChange.Activate => ListingStatus.Active,
                _ => ListingStatus.Closed,
            }));
        }

        // Revisão B7: 200 com resposta fora da forma (ou de outro anúncio ou vendedor) não é recusa, a gravação pode ter valido. Passageira: a fila repete e o
        // canal diz a situação de novo (pedir a situação em que o anúncio já está é inofensivo).
        return MercadoLivrePublishWrites.ReadState(sent.Body) is { } after && after.Id == listingId && after.Seller == call.Account.SellerId
            ? ConnectorResult<ChannelStatusWrite>.Ok(new ChannelStatusWrite(after.Listing.Status))
            : ConnectorResult<ChannelStatusWrite>.Fail(ConnectorError.Transient());
    }

    // ---- apoio

    /// <summary>Relê o anúncio para a escrita ou a revisão (uma chamada no medidor): id na forma, do vendedor da conta (outro vendedor: fora do esperado).</summary>
    private async Task<ConnectorResult<MercadoLivrePublishWrites.ItemState>> ItemStateAsync(ChannelCall call, string listingId, ChannelCallMeter meter, CancellationToken cancellationToken)
    {
        if (!MercadoLivreListings.IsListingId(listingId) || !IsNumericId(call.Account.SellerId))
        {
            return Invalid<MercadoLivrePublishWrites.ItemState>();
        }

        meter.Count();
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://" + ApiHost + "/items/" + listingId);
        await call.Authenticator.ApplyAsync(request, cancellationToken);
        var read = await SendAsync(request, body => MercadoLivrePublishWrites.ReadState(body) is { } state
                ? ConnectorResult<MercadoLivrePublishWrites.ItemState>.Ok(state) : Invalid<MercadoLivrePublishWrites.ItemState>(),
            Errors(app: false, forbiddenIsNotFound: true), cancellationToken, MercadoLivreLimits.MaxListingResponseBytes);
        if (!read.IsSuccess)
        {
            return read;
        }

        return read.Value.Id == listingId && read.Value.Seller == call.Account.SellerId ? read : Invalid<MercadoLivrePublishWrites.ItemState>();
    }

    /// <summary>
    /// O erro de uma escrita em anúncio existente: o neutro já decidido ou a recusa com a causa. Revisão M1: 403 numa escrita (conta com restrição, sem permissão,
    /// anúncio bloqueado) é recusa, nunca "não encontrado": o anúncio continua no canal e não pode ser dado como removido. Só as leituras tratam 403 como não
    /// encontrado.
    /// </summary>
    private static ConnectorError? WriteError(Exchange sent, string code, string prefix)
    {
        if (sent.Error is not null)
        {
            return sent.Error;
        }

        if (sent.IsSuccess)
        {
            return null;
        }

        if (sent.Status == HttpStatusCode.Forbidden)
        {
            return ConnectorError.Rejected(PublishForbiddenCode, ListingDraftText.Line(prefix + WriteForbiddenMessage, ChannelValues.SafeMessageMax) ?? PublishForbiddenMessage);
        }

        return sent.IsRefusal
            ? ConnectorError.Rejected(code, MercadoLivrePublishWrites.RefusalMessage(prefix, MercadoLivrePublishWrites.ReadCauses(sent.Body)))
            : MercadoLivreErrors.FromApiResponse(sent.Status, sent.Body, sent.RetryAfter);
    }
}
