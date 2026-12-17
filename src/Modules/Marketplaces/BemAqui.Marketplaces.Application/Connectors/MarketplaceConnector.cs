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

    /// <summary>
    /// O canal tem anúncio com estoque por origem (depósito do vendedor no canal), em que a quantidade do anúncio não manda (MKT-01d CA 4): a conta ganha o
    /// parâmetro <see cref="ConnectorSettingKeys.StockOriginId"/> e o conector escolhe o caminho da escrita.
    /// </summary>
    StockByOrigin = 1024,

    // -- publicar anúncio (MKT-06a): o núcleo pergunta antes de oferecer; cada operação entra na história que a usa (06b a 06f).

    /// <summary>Cria anúncio a partir da ficha (06d). Sem ela, a tela não oferece "Publicar este produto".</summary>
    ListingPublish = 2048,

    /// <summary>Envia alterações do anúncio publicado pelo sistema (06f).</summary>
    ListingEdit = 4096,

    /// <summary>Pausa, reativa e encerra anúncio (06f).</summary>
    ListingStatus = 8192,

    /// <summary>Envia a foto direto ao canal, sem URL pública (06c).</summary>
    PictureUpload = 16384,

    /// <summary>Sugere a categoria pelo título (06b).</summary>
    CategoryPredict = 32768,

    /// <summary>Valida a ficha no canal sem publicar (06d).</summary>
    ListingValidate = 65536,

    /// <summary>
    /// O canal cria usuários de teste por API para o dono do aplicativo (MKT-000b1): a plataforma pede com o acesso do dono, obtido na hora e descartado. O
    /// limite de usuários por conta é <see cref="ConnectorLimits.TestUserLimit"/>.
    /// </summary>
    TestUsers = 131072,
}

/// <summary>Atributo (característica) da ficha técnica como o núcleo o entrega ao conector (06b): id do atributo no canal e o valor (id do valor ou texto até 255).</summary>
public sealed record ListingDraftFeature(string AttributeId, string? ValueId, string? Value);

/// <summary>Embalagem para envio em tipo neutro (CAT-10a): peso em gramas inteiros e medidas em cm (MKT-06e: a da variação ou a do pai).</summary>
public sealed record ListingDraftPackage(int WeightG, decimal HeightCm, decimal WidthCm, decimal LengthCm);

/// <summary>
/// Variação a publicar (06e): SKU (o código do produto da variação), os atributos que variam (já ligados aos do canal), as fotos já enviadas, preço (da tabela
/// da conta, nunca abaixo do mínimo da variação) e quantidade (o estoque publicado da variação), calculados na hora, o código de barras e a embalagem.
/// </summary>
public sealed record ListingDraftVariationData(string Sku, IReadOnlyList<ListingDraftFeature> Attributes, IReadOnlyList<string> PictureIds, decimal Price, int Quantity)
{
    public string? Barcode { get; init; }

    public ListingDraftPackage? Package { get; init; }

    public override string ToString() => "ListingDraftVariationData { sku = " + Sku + " }";
}

/// <summary>
/// O anúncio a publicar em tipo neutro (MKT-06a CA 9): o núcleo monta a partir da ficha e do produto, o conector traduz para o canal. Título ou nome do grupo
/// (perfil com <c>ChannelAssignsTitle</c>), categoria, atributos, condição, garantia em meses, prazo de fabricação em dias, tipo de anúncio, ids das fotos já
/// enviadas ao canal, SKU, preço (da tabela da conta, nunca abaixo do mínimo) e quantidade (o estoque publicado), e as variações. A ficha guardada não tem preço
/// nem quantidade (R-11): os dois entram aqui só na hora de publicar. Nenhum texto deste tipo vai a log (R-17).
/// </summary>
public sealed record ListingDraftData(
    string? Title, string? GroupName, string? CategoryId, IReadOnlyList<ListingDraftFeature> Attributes, ListingCondition Condition, int? WarrantyMonths,
    int? ManufacturingDays, string? ListingType, IReadOnlyList<string> PictureIds, string Sku, decimal Price, int Quantity,
    IReadOnlyList<ListingDraftVariationData> Variations)
{
    /// <summary>
    /// MKT-06e: o código de barras e a embalagem do anúncio, quando ele é de uma variação só (formato "um anúncio por variação": cada anúncio da família leva os
    /// da sua variação; <see cref="GroupName"/> é o nome do grupo que junta a família).
    /// </summary>
    public string? Barcode { get; init; }

    public ListingDraftPackage? Package { get; init; }

    /// <summary>Nunca o texto da ficha na representação (R-17).</summary>
    public override string ToString() => "ListingDraftData { sku = " + Sku + " }";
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

    /// <summary>Avisos perdidos por página da consulta (MKT-01b CA 9): o conector usa na chamada; o núcleo só repassa.</summary>
    public int MissedNoticePageSize { get; init; } = 10;

    /// <summary>Usuários de teste por conta do dono do aplicativo (MKT-000b1), com <see cref="ConnectorCapabilities.TestUsers"/>. Zero: o canal não cria.</summary>
    public int TestUserLimit { get; init; }

    /// <summary>De quanto em quanto tempo a conferência dos avisos perdidos roda para cada conta (MKT-01b CA 9).</summary>
    public TimeSpan MissedNoticeInterval { get; init; } = TimeSpan.FromMinutes(30);

    /// <summary>
    /// Teto de páginas de uma conferência (cada página é uma chamada, dentro do orçamento da conta). Atingido, a conferência fecha (a marca anda) e a posição do
    /// canal fica guardada na marca: a próxima conferência continua dali, não do início, para que todos os tópicos sejam lidos; só depois do fim da lista ela
    /// recomeça do início.
    /// </summary>
    public int MissedNoticeMaxPages { get; init; } = 30;

    /// <summary>
    /// Página oficial do canal com os IPs de origem dos avisos (MKT-00c3): o "Sincronizar" da plataforma lê só este endereço, fixo no conector. Nula quando o
    /// canal não publica a lista; a lista continua podendo ser colada à mão.
    /// </summary>
    public Uri? NoticeSourcesUrl { get; init; }

    /// <summary>
    /// MKT-01i: até quantos dias depois do pagamento a varredura de ocorrências relê o pedido (reclamações e devoluções que o canal ainda aceita abrir). Zero: o
    /// canal não informa ocorrências por <see cref="IMarketplaceConnector.GetIncidentsAsync"/> e não há varredura. O pedido com ocorrência aberta é relido
    /// enquanto ela estiver aberta, mesmo fora da janela.
    /// </summary>
    public TimeSpan IncidentWindow { get; init; }

    /// <summary>MKT-01i: de quanto em quanto tempo a varredura de ocorrências recomeça para cada conta (uma volta inteira pelos pedidos da janela).</summary>
    public TimeSpan IncidentSweepInterval { get; init; } = TimeSpan.FromHours(4);

    /// <summary>
    /// MKT-01f CA 4: espera até a próxima tentativa quando o envio ainda não aceita a nota no canal (pagamento ou envio em preparação). Não conta como falha.
    /// </summary>
    public TimeSpan InvoiceNotReadyWait { get; init; } = TimeSpan.FromHours(1);

    /// <summary>
    /// MKT-01f CA 4: quantas vezes a entrega espera o envio ficar pronto antes de desistir com "Nota não entregue ao canal" (nunca em laço). Zero: não espera.
    /// </summary>
    public int InvoiceNotReadyMaxWaits { get; init; }

    /// <summary>
    /// MKT-01f CA 3: depois de entregue, quanto tempo esperar o canal aceitar a nota antes do alerta "O canal ainda não aceitou a nota" (sem reenviar). Zero: sem
    /// alerta (o canal responde na hora).
    /// </summary>
    public TimeSpan InvoiceAcceptanceWait { get; init; }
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

/// <summary>O usuário de teste criado pelo canal (MKT-000b1): id e apelido no canal e a senha, como <see cref="Secret"/>. Entrada não confiável.</summary>
public sealed record ChannelTestUser(string UserId, string Nickname, Secret Password)
{
    /// <summary>Nunca a senha na representação.</summary>
    public override string ToString() => "ChannelTestUser { user = " + UserId + " }";
}

/// <summary>Dados do vendedor como o conector devolve; o núcleo trata tudo como entrada não confiável (<see cref="ConnectorGuard"/>).</summary>
public sealed record SellerInfo(string SellerId, string Nickname, string? AccountType);

/// <summary>Escopo de um limite ou de uma recusa de credencial: da conta ou do aplicativo do ERP (S-1: erro do aplicativo não é erro da conta).</summary>
public enum ConnectorScope
{
    Account,
    App,

    /// <summary>
    /// Limite de um recurso do canal (MKT-01d: a leitura do estoque por origem tem limite próprio por aplicativo). A fila adia só o pedido, sem tentativa, sem pausar a
    /// conta nem o aplicativo: as outras chamadas seguem.
    /// </summary>
    Resource,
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
/// <c>Notes</c> (MKT-01c) são as observações neutras do conector sobre o anúncio (situação desconhecida, moeda fora do real): a base as transforma em evento de
/// saúde informativo; nunca mudam o que é gravado.
/// </summary>
public sealed record ListingData(
    string ExternalId, string SellerId, string Title, string? SellerSku, string? Barcode, ListingStatus Status, ListingFulfillment Fulfillment, bool IsCatalog, decimal? Price,
    decimal? Quantity, string? Permalink, IReadOnlyList<ListingVariationData> Variations, string? ConnectorData = null, IReadOnlyList<ListingNote>? Notes = null)
{
    /// <summary>
    /// MKT-06f CA 4: o conteúdo do anúncio em campos neutros, quando o conector o lê (título, descrição, fotos, categoria, ficha técnica, tipo). Texto do canal:
    /// entrada não confiável, limpa pelo núcleo. Nulo: o conector não leu o conteúdo nesta leitura (nada é comparado).
    /// </summary>
    public ListingContent? Content { get; init; }

    /// <summary>MKT-06f CA 1 (R-23): as travas do canal para editar este anúncio, quando o conector as lê.</summary>
    public ListingEditRules? EditRules { get; init; }
}

/// <summary>
/// Observação neutra do conector sobre um anúncio (MKT-01c CA 4 e 15). <see cref="Code"/> é o código do canal que motivou a observação (por exemplo, a situação
/// desconhecida), entrada não confiável: só vai à mensagem de saúde se tiver a forma de id.
/// </summary>
public sealed record ListingNote(string Kind, string? Code = null);

/// <summary>Tipos de <see cref="ListingNote"/>.</summary>
public static class ListingNoteKinds
{
    /// <summary>Situação que o conector não conhece: o anúncio vem como <c>UnderReview</c> (não recebe nada).</summary>
    public const string UnknownStatus = "unknown_status";

    /// <summary>Preço em moeda diferente do real: o anúncio (ou a variação) vem sem preço.</summary>
    public const string CurrencyNotSupported = "currency_not_supported";

    /// <summary>MKT-06h2 CA 8: o canal marcou as fotos (ou a miniatura) do anúncio como de baixa qualidade. Não muda a situação; vira "Atenção".</summary>
    public const string PoorPictures = "poor_pictures";

    /// <summary>MKT-06h2 CA 8: o canal marcou a ficha técnica como incompleta. Não muda a situação; vira "Atenção".</summary>
    public const string IncompleteSpecs = "incomplete_specs";

    /// <summary>MKT-06h2 CA 7: o anúncio está no ar, mas o canal pede uma correção (se não for feita, o canal o esconde).</summary>
    public const string CorrectionPending = "correction_pending";

    /// <summary>MKT-06h2 CA 7: o canal pediu documentação (denúncia de marca) e o anúncio está em revisão.</summary>
    public const string DocumentationRequested = "documentation_requested";

    /// <summary>
    /// MKT-06h2 CA 11: no formato "um anúncio por variação", a alteração enviada é replicada pelo canal a todos os anúncios do mesmo produto do vendedor no canal
    /// (sem prazo certo).
    /// </summary>
    public const string SharedProductEdit = "shared_product_edit";

    /// <summary>O texto neutro (PT-BR) das observações de qualidade e de revisão; nulo para as que a base trata de outro jeito.</summary>
    public static string? Message(string? kind) => kind switch
    {
        PoorPictures => "Fotos de baixa qualidade: o anúncio perde exposição.",
        IncompleteSpecs => "Ficha técnica incompleta: o anúncio perde exposição.",
        CorrectionPending => "O canal pede uma correção no anúncio: corrija para ele não ser escondido.",
        DocumentationRequested => "Documentação pedida pelo canal.",
        SharedProductEdit => "O canal replica esta alteração a todos os anúncios do mesmo produto no canal.",
        _ => null,
    };
}

/// <summary>
/// Chaves neutras dos dados próprios do conector no anúncio (<c>listings.connector_data</c>, MKT-01c CA 14) que a base lê só para mostrar. O resto do objeto é do
/// conector e a base não o interpreta.
/// </summary>
public static class ListingConnectorDataKeys
{
    /// <summary><c>true</c>: o estoque do anúncio é controlado por origem no canal (o campo de quantidade do anúncio não manda). A MKT-01d escolhe o caminho de envio.</summary>
    public const string StockByOrigin = "stock_by_origin";

    /// <summary>Lê a marca de estoque por origem do objeto guardado (já conferido pela base); qualquer desvio é <c>false</c>.</summary>
    public static bool IsStockByOrigin(string? connectorData)
    {
        if (string.IsNullOrEmpty(connectorData))
        {
            return false;
        }

        try
        {
            using var document = System.Text.Json.JsonDocument.Parse(connectorData);
            return document.RootElement.ValueKind == System.Text.Json.JsonValueKind.Object
                && document.RootElement.TryGetProperty(StockByOrigin, out var value) && value.ValueKind == System.Text.Json.JsonValueKind.True;
        }
        catch (System.Text.Json.JsonException)
        {
            return false;
        }
    }
}

/// <summary>
/// Uma página da lista de anúncios; <c>NextCursor</c> nulo ou vazio é a última. <see cref="Unstable"/>: o conector percebeu que a lista mudou no meio da importação
/// (ex.: o total mudou numa paginação por deslocamento sem ordem garantida), então algum anúncio pode ter sido pulado: a importação fica incompleta e nada é
/// marcado como removido nesta rodada.
/// </summary>
public sealed record ListingPage(IReadOnlyList<ListingData> Items, string? NextCursor, bool Unstable = false);

/// <summary>O que o canal aceitou na gravação do estoque (MKT-00g2): a quantidade que ele diz ter gravado, se informar (entrada não confiável, conferida no núcleo).</summary>
public sealed record ChannelStockWrite(decimal? Quantity);

/// <summary>Resposta do canal à nota entregue (MKT-00p): aceita na hora ou ainda aguardando.</summary>
public sealed record ChannelInvoiceReceipt(bool Accepted);

/// <summary>
/// Código do conflito "nota já enviada" (conta como aceita, MKT-00p CA 14). O conector só devolve depois de conferir no canal que a nota do envio é a mesma (chave
/// igual); sem conferir, devolve passageira (revisão de segurança M1 da MKT-01f).
/// </summary>
public static class ChannelInvoiceCodes
{
    public const string AlreadySent = "invoice_already_sent";

    /// <summary>MKT-01f CA 5 e 8: <c>ConflictError</c> — o envio já saiu, foi entregue ou cancelado, ou é do centro do canal: a nota não é mais necessária.</summary>
    public const string NotRequired = "invoice_not_required";

    /// <summary>MKT-01f CA 4: <c>ConflictError</c> — o envio ainda não aceita a nota (pagamento ou envio em preparação): a base espera e tenta de novo.</summary>
    public const string NotReady = "invoice_not_ready";

    /// <summary>MKT-01f CA 8: <c>RejectedError</c> — a nota não vai pelo sistema (pedido com mais de um envio): a pessoa a envia no painel do canal.</summary>
    public const string SendInChannel = "invoice_send_in_channel";

    /// <summary>
    /// MKT-01f (revisão de segurança B3): <c>ConflictError</c> — o canal não informou uma situação conhecida do envio ou da nota. A base avisa na Saúde e espera, com
    /// o teto de esperas; nunca libera a nota como "não precisa" em silêncio.
    /// </summary>
    public const string StateUnknown = "invoice_state_unknown";
}

/// <summary>O que o canal aceitou na gravação do preço (MKT-00h): o preço que ele diz ter gravado, se informar (entrada não confiável, conferida no núcleo, CA 20).</summary>
public sealed record ChannelPriceWrite(decimal? Price);

/// <summary>
/// O que a escrita de estoque ou de preço precisa saber do anúncio e da conta (MKT-01d): os ids no canal, os dados próprios do conector guardados na importação
/// (<c>listings.connector_data</c> e <c>listing_variations.connector_data</c>, já conferidos pela base) e os parâmetros do conector na conta
/// (<c>channel_accounts.connector_settings</c>). Tudo da <b>mesma conta</b> da <see cref="ChannelCall"/>: o executor lê o vínculo e a conta pela conta da chamada.
/// <see cref="Meter"/> conta as chamadas que o conector fez de fato (a fila devolve ao orçamento as declaradas e não feitas).
/// </summary>
public sealed record ChannelWriteTarget(string ListingId, string? VariationId, string? ListingData = null, string? VariationData = null, string? AccountSettings = null)
{
    public ChannelCallMeter Meter { get; init; } = new();

    /// <summary>A leitura feita antes da gravação (<see cref="IMarketplaceConnector.ReadStockAsync"/>): o conector grava com ela, sem ler de novo.</summary>
    public ChannelStockRead? Read { get; init; }
}

/// <summary>
/// O estoque que a gravação vai substituir, lido no canal antes de gravar (MKT-01d, revisão M1): no anúncio com estoque por origem, a quantidade <b>da origem que
/// recebe o envio</b>, não a soma do anúncio. Nula: o canal não informou (o núcleo trata como alta). <see cref="State"/> é do conector (o que ele precisa para gravar
/// sem reler); a base não o lê, não o guarda e não o mostra.
/// </summary>
public sealed record ChannelStockRead(decimal? Quantity)
{
    public object? State { get; init; }
}

/// <summary>
/// Códigos neutros de recusa de estoque que a base trata de forma própria (MKT-01d): a recusa por falta da origem (ou por origem que não está no anúncio) deixa de
/// valer quando a origem escolhida na conta muda; as outras, só quando o anúncio muda.
/// </summary>
public static class ConnectorStockCodes
{
    public const string OriginRequired = "stock_origin_required";
    public const string OriginNotFound = "stock_origin_not_found";

    public static bool IsOriginRefusal(string? code) => code is OriginRequired or OriginNotFound;
}

/// <summary>Contador de chamadas ao canal de uma escrita (MKT-01d): o conector soma uma a cada requisição que sai.</summary>
public sealed class ChannelCallMeter
{
    private int _made;

    public int Made => Volatile.Read(ref _made);

    public void Count() => Interlocked.Increment(ref _made);
}

/// <summary>
/// Chaves neutras dos parâmetros do conector na conta (<c>channel_accounts.connector_settings</c>, MKT-01d). O valor é sempre texto curto; quem confere a forma
/// é o conector (<see cref="IMarketplaceConnector.IsValidSetting"/>).
/// </summary>
public static class ConnectorSettingKeys
{
    /// <summary>A origem (depósito do vendedor no canal) que recebe o estoque do anúncio com estoque por origem.</summary>
    public const string StockOriginId = "stock_origin_id";

    /// <summary>Teto do valor de um parâmetro.</summary>
    public const int ValueMax = 40;

    /// <summary>Lê um parâmetro do objeto guardado; qualquer desvio (JSON inválido, tipo errado, texto grande) é nulo.</summary>
    public static string? Read(string? settings, string key)
    {
        if (string.IsNullOrEmpty(settings))
        {
            return null;
        }

        try
        {
            using var document = System.Text.Json.JsonDocument.Parse(settings, new System.Text.Json.JsonDocumentOptions { MaxDepth = 4 });
            return document.RootElement.ValueKind == System.Text.Json.JsonValueKind.Object
                && document.RootElement.TryGetProperty(key, out var value) && value.ValueKind == System.Text.Json.JsonValueKind.String
                && value.GetString() is { Length: > 0 and <= ValueMax } text
                ? text
                : null;
        }
        catch (System.Text.Json.JsonException)
        {
            return null;
        }
    }
}

/// <summary>Códigos neutros da importação de anúncios que a base trata de forma própria.</summary>
public static class ListingErrorCodes
{
    /// <summary>A varredura da lista grande do canal venceu e recomeçou vezes demais: a importação em andamento é abandonada (sem marcar removidos).</summary>
    public const string ScanRestartsExceeded = "listing_scan_restarts_exceeded";

    public const string ScanRestartsExceededMessage = "A leitura da lista de anúncios do canal venceu várias vezes seguidas: a importação foi interrompida e recomeça na próxima vez.";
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

    /// <summary>
    /// Modelo do endereço do pedido no painel do vendedor no canal (MKT-00j2 CA 13), com <c>{order}</c> no lugar do id do pedido. O núcleo só usa o endereço montado se
    /// for <c>https</c> e num host de <see cref="ChannelHosts"/>; nulo: as saídas "… no {canal} (abre em outra aba)" não aparecem.
    /// </summary>
    string? OrderPanelUrlTemplate => null;

    /// <summary>Endereço onde o lojista cria um anúncio no canal (o ERP não publica anúncio, U-15). Só <c>https</c> e num host de <see cref="ChannelHosts"/>; nulo: a tela não mostra o link.</summary>
    Uri? CreateListingUrl => null;

    /// <summary>
    /// Uma página da lista de anúncios da conta, com as variações e sem foto (MKT-00e1). <paramref name="cursor"/> nulo é a primeira página; o cursor devolvido em
    /// <c>NextCursor</c> volta aqui para a próxima. Só lê: nenhuma chamada altera anúncio, estoque ou preço.
    /// </summary>
    Task<ConnectorResult<ListingPage>> ListListingsAsync(ChannelCall call, string? cursor, CancellationToken cancellationToken = default) =>
        Task.FromResult(ConnectorResult<ListingPage>.Fail(ConnectorError.Rejected("listings_not_supported", "Este canal ainda não importa anúncios.")));

    /// <summary>Quantas chamadas ao canal uma página de <see cref="ListListingsAsync"/> faz, no máximo (a fila desconta isso do orçamento antes). Padrão: uma.</summary>
    int ListListingsCalls => 1;

    /// <summary>Um anúncio da conta (releitura por aviso de anúncio alterado). <c>NotFound</c>: o anúncio não existe mais no canal.</summary>
    Task<ConnectorResult<ListingData>> GetListingAsync(ChannelCall call, string listingId, CancellationToken cancellationToken = default) =>
        Task.FromResult(ConnectorResult<ListingData>.Fail(ConnectorError.Rejected("listings_not_supported", "Este canal ainda não importa anúncios.")));

    /// <summary>
    /// MKT-06i CA 3: lê o conteúdo do anúncio para a adoção (<b>só leitura</b>, nunca escrita), com a capability <see cref="ConnectorCapabilities.ListingEdit"/>:
    /// o anúncio no tipo neutro (com <see cref="ListingData.Content"/>), a descrição, a condição, se o título é do canal (vira "Nome do grupo") e os trechos
    /// secundários que o canal não deixou ler. 403 no anúncio (o recurso principal) volta como <c>NotFound</c>, igual ao de inexistente ou de outro vendedor; 403
    /// num trecho secundário vai em <see cref="ListingContentRead.Unreadable"/>. Cada chamada que sai conta em <paramref name="meter"/>. Padrão: a leitura do
    /// anúncio, sem descrição.
    /// </summary>
    async Task<ConnectorResult<ListingContentRead>> ReadListingContentAsync(ChannelCall call, string listingId, ChannelCallMeter meter, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(meter);
        meter.Count();
        var read = await GetListingAsync(call, listingId, cancellationToken);
        return read.IsSuccess
            ? ConnectorResult<ListingContentRead>.Ok(new ListingContentRead(read.Value, null, null, false, []))
            : ConnectorResult<ListingContentRead>.Fail(read.Error!);
    }

    /// <summary>Quantas chamadas a leitura da adoção faz, no máximo (o anúncio e a descrição). A fila desconta antes e devolve o que não usou.</summary>
    int ReadListingContentCalls => 1;

    // -- pedidos (MKT-00j1)

    /// <summary>
    /// Um pedido da conta, relido no canal com a credencial da conta (MKT-00j1 CA 5). <c>NotFound</c>: o pedido não existe ou não é deste vendedor. Só lê: nenhuma
    /// chamada cancela, fatura ou muda nada no canal (CA 19).
    /// </summary>
    Task<ConnectorResult<ChannelOrderData>> GetOrderAsync(ChannelCall call, string orderId, CancellationToken cancellationToken = default) =>
        Task.FromResult(ConnectorResult<ChannelOrderData>.Fail(ConnectorError.Rejected("orders_not_supported", "Este canal ainda não importa pedidos.")));

    /// <summary>
    /// Uma página dos ids de pedido criados ou alterados desde <paramref name="since"/> (varredura de recuperação). <paramref name="cursor"/> nulo é a primeira página.
    /// </summary>
    Task<ConnectorResult<ChannelOrderPage>> ListOrdersAsync(ChannelCall call, DateTimeOffset since, string? cursor, CancellationToken cancellationToken = default) =>
        Task.FromResult(ConnectorResult<ChannelOrderPage>.Fail(ConnectorError.Rejected("orders_not_supported", "Este canal ainda não importa pedidos.")));

    /// <summary>
    /// Quantas chamadas ao canal um <see cref="GetOrderAsync"/> faz, no máximo (MKT-01e: o pedido, o carrinho, o envio e o faturamento do comprador). A releitura do
    /// pedido desconta isso do orçamento antes de executar. Padrão: uma.
    /// </summary>
    int GetOrderCalls => 1;

    /// <summary>
    /// Leitura leve de um membro do carrinho (MKT-01e, revisão M4): a base relê os outros pedidos do carrinho para juntar as linhas, e o membro só precisa do pedido
    /// (linhas, pagamento, situação e a chave do carrinho); envio e faturamento são os do pedido que puxou a leitura. <c>NotFound</c>: não existe ou é de outro
    /// vendedor (a base deixa o membro de fora). Padrão: a leitura completa.
    /// </summary>
    Task<ConnectorResult<ChannelOrderData>> GetCartMemberAsync(ChannelCall call, string orderId, CancellationToken cancellationToken = default) =>
        GetOrderAsync(call, orderId, cancellationToken);

    /// <summary>Quantas chamadas a leitura de um membro do carrinho faz (a fila cobra depois, pelo que foi lido). Padrão: o mesmo da leitura completa.</summary>
    int CartMemberCalls => GetOrderCalls;

    /// <summary>
    /// As ocorrências de <b>um</b> pedido do canal (MKT-01i): reclamação, devolução e mediação, em tipo neutro, com situação, resultado e motivo em código, datas e
    /// prazo de resposta. O texto do comprador, as mensagens e os anexos <b>nunca</b> saem do conector. Só lê: nada é respondido, aceito ou recusado no canal.
    /// O conector conta cada chamada em <paramref name="meter"/> (a fila cobra o que passar de <see cref="GetIncidentsCalls"/>). <c>NotFound</c>: o pedido não é
    /// da conta. Tipo ou situação desconhecidos entram como reclamação aberta com o motivo <c>other</c> e a observação <see cref="ChannelOrderNoteKinds.UnknownIncident"/>.
    /// Canal que não informa devolve a recusa abaixo (e declara <see cref="ConnectorLimits.IncidentWindow"/> zero).
    /// </summary>
    Task<ConnectorResult<ChannelIncidentPage>> GetIncidentsAsync(ChannelCall call, string orderId, ChannelCallMeter meter, CancellationToken cancellationToken = default) =>
        Task.FromResult(ConnectorResult<ChannelIncidentPage>.Fail(ConnectorError.Rejected("incidents_not_supported", "Este canal ainda não informa as ocorrências do pedido.")));

    /// <summary>Quantas chamadas a leitura de ocorrências de um pedido faz, no mínimo (a fila desconta antes; o que passar é cobrado depois). Padrão: uma.</summary>
    int GetIncidentsCalls => 1;

    /// <summary>MKT-01i CA 13: nome em português do motivo em código (<see cref="ChannelIncidentData.ReasonCode"/>). Nulo: a tela mostra o código.</summary>
    string? IncidentReasonName(string code) => null;

    /// <summary>MKT-01i CA 13: nome em português do resultado ou do andamento em código (<see cref="ChannelIncidentData.Outcome"/>). Nulo: a tela mostra o código.</summary>
    string? IncidentOutcomeName(string code) => null;

    /// <summary>Sigla curta do canal para o selo do pedido na tela ("ML 2000012345678", MKT-01e CA 23). Nula: a tela não mostra o selo.</summary>
    string? ShortName => null;

    /// <summary>
    /// O número do pedido como o lojista o vê no canal, a partir da chave do espelho (MKT-01e CA 10): no carrinho, a chave leva o tipo para não colidir com um pedido
    /// de mesmo número, e a tela mostra só o número. Padrão: a própria chave.
    /// </summary>
    string DisplayOrderNumber(string externalId) => externalId;

    /// <summary>Nome em português do modo de envio que o conector devolveu em <see cref="ChannelOrderData.ShipmentMode"/> (MKT-01e CA 23). Nulo: a tela não mostra.</summary>
    string? ShipmentModeName(string? mode) => null;

    /// <summary>
    /// As tarifas que o canal informa para um pedido da conta (MKT-00l CA 3), lidas no pedido e no envio. <c>NotFound</c>: o pedido não existe ou não é deste
    /// vendedor. Só lê. Canal que ainda não informa tarifas devolve a recusa abaixo: o pedido fica com "Tarifas a confirmar" e o título nasce com tarifa zero.
    /// </summary>
    Task<ConnectorResult<ChannelFeesData>> GetOrderFeesAsync(ChannelCall call, string orderId, CancellationToken cancellationToken = default) =>
        Task.FromResult(ConnectorResult<ChannelFeesData>.Fail(ConnectorError.Rejected("fees_not_supported", "Este canal ainda não informa as tarifas do pedido.")));

    /// <summary>
    /// Quantas chamadas uma leitura de tarifas de um pedido faz, no máximo (MKT-01h): a fila desconta antes; no carrinho, os pedidos além do primeiro são cobrados
    /// depois (<see cref="BemAqui.Marketplaces.Application.Queue.SyncExecution.CallsExtra"/>). Padrão: uma.
    /// </summary>
    int GetOrderFeesCalls => 1;

    // -- repasse (MKT-00m1)

    /// <summary>
    /// As liberações da conta no período (MKT-00m1 CA 4), para canais com <see cref="ConnectorCapabilities.PayoutReport"/>: o vendedor dono do relatório, a moeda, as
    /// linhas em tipo neutro e, quando houver, o total declarado. Nenhum campo do comprador entra no tipo neutro. Só lê. Canal que ainda não lê o relatório devolve a
    /// recusa abaixo (a pessoa envia o arquivo do canal).
    /// </summary>
    Task<ConnectorResult<PayoutReportRaw>> GetPayoutReportAsync(ChannelCall call, DateOnly from, DateOnly to, CancellationToken cancellationToken = default) =>
        Task.FromResult(ConnectorResult<PayoutReportRaw>.Fail(ConnectorError.Rejected("payouts_not_supported", "Este canal ainda não informa os repasses: envie o arquivo do canal.")));

    /// <summary>
    /// Lê o arquivo do relatório de repasses enviado por uma pessoa (MKT-00m1 CA 5), já triado pelo antivírus e pela lista de tipos: o mesmo tipo neutro, com o vendedor
    /// dono do relatório (a base confere com a conta). Função pura: não chama o canal, não grava, não loga. Nulo (ou exceção): ilegível ou de layout desconhecido.
    /// </summary>
    PayoutReportRaw? ParsePayoutFile(ReadOnlyMemory<byte> content) => null;

    /// <summary>
    /// Um passo da leitura do relatório pelo acesso da conta (MKT-01h CA 7): o canal que gera o relatório sob pedido devolve "ainda gerando" com a marca do passo
    /// (<see cref="PayoutReportStep.Pending"/>), e a fila volta depois, sem prender um worker esperando. <paramref name="pending"/> é a marca devolvida no passo
    /// anterior (nula no primeiro). Padrão: a leitura de uma vez (<see cref="GetPayoutReportAsync"/>).
    /// </summary>
    async Task<ConnectorResult<PayoutReportStep>> GetPayoutReportStepAsync(ChannelCall call, DateOnly from, DateOnly to, string? pending, CancellationToken cancellationToken = default)
    {
        var result = await GetPayoutReportAsync(call, from, to, cancellationToken);
        if (result is null)
        {
            return ConnectorResult<PayoutReportStep>.Fail(ConnectorError.Rejected(ConnectorGuard.InvalidValueCode, ConnectorGuard.InvalidValueMessage));
        }

        return result.IsSuccess ? ConnectorResult<PayoutReportStep>.Ok(PayoutReportStep.Ready(result.Value)) : ConnectorResult<PayoutReportStep>.Fail(result.Error!);
    }

    /// <summary>Quantas chamadas um passo da leitura do relatório faz, no máximo (a fila desconta antes e devolve o que não foi usado). Padrão: uma.</summary>
    int PayoutReportCalls => 1;

    /// <summary>
    /// Endereço da página do canal onde o lojista baixa o relatório de repasses (MKT-01h CA 20: "baixe de novo no {canal} (abre em outra aba)"). Só <c>https</c>;
    /// constante do conector, nunca valor devolvido pelo canal. Nulo: a tela não mostra o link.
    /// </summary>
    Uri? PayoutReportPageUrl => null;

    // -- estoque publicado (MKT-00g2)

    /// <summary>
    /// Grava no canal o estoque do anúncio (ou da variação) com o <b>valor absoluto</b> (MKT-00g2 CA 6): repetir não soma. A única escrita no canal desta etapa; só o
    /// executor da fila chama. <c>Rejected</c> com a mensagem segura quando o canal recusa o anúncio (pausado, encerrado, em revisão); <c>NotFound</c> quando o
    /// anúncio não existe mais. Canal que ainda não recebe estoque devolve a recusa abaixo (o anúncio fica "Erro" com o motivo, sem nova tentativa).
    /// </summary>
    Task<ConnectorResult<ChannelStockWrite>> SetStockAsync(ChannelCall call, string listingId, string? variationId, int quantity, CancellationToken cancellationToken = default) =>
        Task.FromResult(ConnectorResult<ChannelStockWrite>.Fail(ConnectorError.Rejected("stock_not_supported", "Este canal ainda não recebe estoque.")));

    /// <summary>
    /// A mesma gravação com o que a base sabe do anúncio e da conta (MKT-01d): o conector escolhe o caminho (anúncio, variação ou estoque por origem) pelos dados
    /// próprios guardados na importação e pelos parâmetros da conta. Padrão: a forma simples acima, contada como uma chamada.
    /// </summary>
    Task<ConnectorResult<ChannelStockWrite>> SetStockAsync(ChannelCall call, ChannelWriteTarget target, int quantity, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(target);
        target.Meter.Count();
        return SetStockAsync(call, target.ListingId, target.VariationId, quantity, cancellationToken);
    }

    /// <summary>Quantas chamadas uma gravação de estoque faz, no máximo (a fila desconta antes e devolve o que não foi usado). Padrão: uma.</summary>
    int SetStockCalls => 1;

    /// <summary>
    /// Lê o estoque que a gravação vai substituir, no anúncio com estoque por origem (MKT-01d, revisão M1): a quantidade da origem que recebe o envio. Conta as
    /// chamadas no medidor do alvo e cabe no <see cref="SetStockCalls"/> junto com a gravação. Nulo: o conector não lê antes (a base trata como alta).
    /// </summary>
    Task<ConnectorResult<ChannelStockRead>?> ReadStockAsync(ChannelCall call, ChannelWriteTarget target, CancellationToken cancellationToken = default) =>
        Task.FromResult<ConnectorResult<ChannelStockRead>?>(null);

    /// <summary>
    /// Limite próprio, por minuto e por aplicativo (todas as empresas), da leitura do estoque por origem (MKT-01d, revisão M3). Zero: sem limite próprio. A fila
    /// reserva uma leitura antes de chamar <see cref="ReadStockAsync"/>.
    /// </summary>
    int StockReadsPerMinutePerApp => 0;

    /// <summary>Confere a forma de um parâmetro do conector na conta (<see cref="ConnectorSettingKeys"/>) antes de gravar. Padrão: o canal não tem parâmetro.</summary>
    bool IsValidSetting(string key, string value) => false;

    // -- nota do pedido (MKT-00p)

    /// <summary>
    /// Entrega ao canal o XML da NF-e autorizada do pedido (MKT-00p CA 13), para canais com <see cref="ConnectorCapabilities.InvoiceUpload"/>. O XML chega só em memória
    /// e nunca vai a log nem a mensagem de erro. <c>Accepted</c> quando o canal já respondeu que aceitou; "nota já enviada" é <c>ConflictError("invoice_already_sent")</c>
    /// e conta como aceita. <c>Rejected</c> com a mensagem segura quando o canal recusa. O formato de cada canal é história própria (MKT-01f).
    /// </summary>
    Task<ConnectorResult<ChannelInvoiceReceipt>> SendInvoiceAsync(ChannelCall call, string orderId, ReadOnlyMemory<byte> xml, string accessKey,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(ConnectorResult<ChannelInvoiceReceipt>.Fail(ConnectorError.Rejected("invoice_not_supported", "Este canal ainda não recebe a nota.")));

    /// <summary>
    /// A mesma entrega contando as chamadas feitas de fato no medidor (MKT-01f): o conector que relê o pedido e o envio antes de mandar o XML conta cada uma; a fila
    /// devolve ao orçamento o que foi declarado em <see cref="SendInvoiceCalls"/> e não foi usado. Padrão: a forma simples acima, contada como uma chamada.
    /// </summary>
    Task<ConnectorResult<ChannelInvoiceReceipt>> SendInvoiceAsync(ChannelCall call, string orderId, ReadOnlyMemory<byte> xml, string accessKey, ChannelCallMeter meter,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(meter);
        meter.Count();
        return SendInvoiceAsync(call, orderId, xml, accessKey, cancellationToken);
    }

    /// <summary>Quantas chamadas uma entrega de nota faz, no máximo (a fila desconta antes e devolve o que não foi usado). Padrão: uma.</summary>
    int SendInvoiceCalls => 1;

    // -- preço publicado (MKT-00h)

    /// <summary>
    /// Grava no canal o preço do anúncio (ou da variação) com o <b>valor absoluto</b> em R$, 2 casas (MKT-00h CA 13). Só o executor da fila chama.
    /// <c>Rejected(code, safeMessage)</c> quando o canal não aceita a mudança por regra dele (preço automatizado, promoção do canal ativa, faixa da categoria): a base
    /// guarda como "Recusado pelo canal", sem nova tentativa (CA 18). <c>NotFound</c> quando o anúncio não existe mais. Canal que ainda não recebe preço devolve a
    /// recusa abaixo.
    /// </summary>
    Task<ConnectorResult<ChannelPriceWrite>> SetPriceAsync(ChannelCall call, string listingId, string? variationId, decimal price, CancellationToken cancellationToken = default) =>
        Task.FromResult(ConnectorResult<ChannelPriceWrite>.Fail(ConnectorError.Rejected("price_not_supported", "Este canal ainda não recebe preço.")));

    /// <summary>A mesma gravação com o que a base sabe do anúncio e da conta (MKT-01d). Padrão: a forma simples acima, contada como uma chamada.</summary>
    Task<ConnectorResult<ChannelPriceWrite>> SetPriceAsync(ChannelCall call, ChannelWriteTarget target, decimal price, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(target);
        target.Meter.Count();
        return SetPriceAsync(call, target.ListingId, target.VariationId, price, cancellationToken);
    }

    /// <summary>Quantas chamadas uma gravação de preço faz, no máximo. Padrão: uma.</summary>
    int SetPriceCalls => 1;

    // -- autorização, parte 2 (MKT-00b2)

    /// <summary>
    /// Renova o acesso com o token de renovação (MKT-00b2). Chamada sem conta autenticada: a credencial do aplicativo vem por <see cref="ChannelApp.Authenticator"/>
    /// e o token de renovação chega como <see cref="Secret"/>, só em memória. Com <see cref="ConnectorCapabilities.RefreshRotates"/>, a resposta traz o token de
    /// renovação novo e o antigo deixa de valer (o núcleo grava o par novo antes de qualquer uso). Erros neutros: <c>AppUnauthorized</c> para recusa da credencial
    /// do aplicativo e para todo código que a tabela do canal não diz ser da conta (<see cref="CredentialErrors"/>); <c>Unauthorized</c> só para erro da conta.
    /// </summary>
    Task<ConnectorResult<ChannelTokens>> RefreshAsync(ChannelApp app, Secret refreshToken, CancellationToken cancellationToken = default);

    /// <summary>
    /// O acesso do <b>dono do aplicativo</b> (MKT-01b2), para ler o que é do aplicativo inteiro (a lista de avisos perdidos). Chamada sem conta: a credencial do
    /// aplicativo vem por <see cref="ChannelApp.Authenticator"/>; o token volta como <see cref="Secret"/>, só em memória, nunca gravado. Não há token de
    /// renovação: cada conferência pede um acesso novo. Erros neutros como na renovação (<c>AppUnauthorized</c> para a credencial do aplicativo recusada).
    /// Canal sem esse acesso não implementa.
    /// </summary>
    Task<ConnectorResult<ChannelTokens>> RequestAppAccessAsync(ChannelApp app, CancellationToken cancellationToken = default) =>
        Task.FromResult(ConnectorResult<ChannelTokens>.Fail(ConnectorError.Rejected("app_access_not_supported", "Este canal não dá acesso ao dono do aplicativo.")));

    // -- usuário de teste (MKT-000b1)

    /// <summary>
    /// Cria um usuário de teste na conta do <b>dono do aplicativo</b> (MKT-000b1), para canais com <see cref="ConnectorCapabilities.TestUsers"/>. A chamada leva o
    /// autenticador com o acesso do dono, obtido na hora; o canal devolve o id, o apelido e a senha, uma única vez. A senha volta como <see cref="Secret"/> e
    /// nunca vai a log nem a mensagem de erro. Canal sem a capacidade devolve a recusa abaixo.
    /// </summary>
    Task<ConnectorResult<ChannelTestUser>> CreateTestUserAsync(ChannelCall call, CancellationToken cancellationToken = default) =>
        Task.FromResult(ConnectorResult<ChannelTestUser>.Fail(ConnectorError.Rejected("test_users_not_supported", "Este canal não cria usuário de teste pelo BemAqui.")));

    // -- avisos (MKT-00c2)

    /// <summary>
    /// Lê o aviso do canal (corpo cru, já limitado a 64 KiB) e devolve <b>só</b> vendedor, aplicativo, tópico neutro (<see cref="ChannelNoticeTopics"/>) e id do
    /// recurso; todo o resto do corpo é descartado aqui. Função pura: não chama o canal, não grava, não loga. Nulo (ou exceção) quando o corpo não é um aviso
    /// legível; o núcleo confere tudo de novo (<see cref="ChannelNoticeReader"/>). Canal que não avisa por HTTP não implementa (nulo).
    /// </summary>
    ChannelNotice? ParseNotification(ReadOnlyMemory<byte> body) => null;

    /// <summary>
    /// Formato do id do recurso por tópico neutro (CA 8): expressão ancorada (<c>^…$</c>), por exemplo só dígitos para pedido, prefixo e dígitos para anúncio.
    /// Tópico sem formato declarado torna o aviso ilegível. Conferido na subida pelo registro.
    /// </summary>
    IReadOnlyDictionary<string, string> NoticeResourceFormats => new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>
    /// Uma página dos avisos que o canal não conseguiu entregar (MKT-01b CA 9), para canais com <see cref="ConnectorCapabilities.MissedNotifications"/>. O
    /// <paramref name="appId"/> é o <c>client_id</c> público do nosso aplicativo; <paramref name="cursor"/> nulo é a primeira página e o <c>NextCursor</c> devolvido
    /// volta aqui (nulo: acabou). Cada aviso volta no mesmo formato do <see cref="ParseNotification"/>; o núcleo confere tudo de novo e descarta o que não é da
    /// conta. Só lê: nenhum dado nasce daqui, cada aviso só vira pedido de reconsulta.
    /// </summary>
    Task<ConnectorResult<MissedNoticePage>> ListMissedNoticesAsync(ChannelCall call, string appId, string? cursor, CancellationToken cancellationToken = default) =>
        Task.FromResult(ConnectorResult<MissedNoticePage>.Fail(ConnectorError.Rejected("missed_notices_not_supported", "Este canal não guarda avisos perdidos.")));

    // -- publicar anúncio (MKT-06a)

    /// <summary>
    /// O perfil de publicação da conta hoje (MKT-06a CA 9 e 10): variações num anúncio ou um anúncio por variação, se o canal monta o título e o teto do título.
    /// O formato muda por vendedor e sem aviso (08 §8): o núcleo lê pela fila (<c>listing.profile</c>), guarda com a hora e relê antes de publicar. Só lê. Canal
    /// sem <see cref="ConnectorCapabilities.ListingPublish"/> devolve a recusa abaixo.
    /// </summary>
    Task<ConnectorResult<PublishProfile>> GetPublishProfileAsync(ChannelCall call, CancellationToken cancellationToken = default) =>
        Task.FromResult(ConnectorResult<PublishProfile>.Fail(ConnectorError.Rejected(PublishSupport.NotSupportedCode, PublishSupport.NotSupportedMessage)));

    // -- categoria e ficha técnica (MKT-06b)

    /// <summary>
    /// As regras de ficha técnica do canal (MKT-06b CA 8, 11 e 15, R-18): o mapa atributo neutro → atributo do canal com as conversões, quantas sugestões
    /// pedir, a garantia mínima do recondicionado, a faixa do prazo de fabricação, o teto do título, o tamanho do valor e os ids das condições. Padrão: o canal
    /// não tem categoria (a ficha não ganha essas pendências).
    /// </summary>
    ListingSpecRules SpecRules => ListingSpecRules.None;

    /// <summary>O site do canal em que a árvore de categorias vale (ex.: o do país); vazio quando o canal tem uma árvore só.</summary>
    string CategorySite => string.Empty;

    /// <summary>
    /// As categorias de topo da árvore (MKT-06b). Chamada pelo job de plataforma com o acesso do aplicativo (<see cref="ChannelCall"/> sem conta), nunca com o
    /// token de uma conta de empresa (R-07). Só lê.
    /// </summary>
    Task<ConnectorResult<IReadOnlyList<ChannelCategoryNodeData>>> ListRootCategoriesAsync(ChannelCall call, CancellationToken cancellationToken = default) =>
        Task.FromResult(ConnectorResult<IReadOnlyList<ChannelCategoryNodeData>>.Fail(ConnectorError.Rejected(SpecSupport.NotSupportedCode, SpecSupport.NotSupportedMessage)));

    /// <summary>
    /// A categoria por inteiro (MKT-06b CA 1 e 3): caminho, filhos, se aceita anúncio, se é só de catálogo, situação (ativa, migrada para outra, desativada) e os
    /// ajustes do canal. Só pelo job de plataforma, com o acesso do aplicativo. Categoria que não existe: <see cref="ConnectorError.NotFoundError"/>.
    /// </summary>
    Task<ConnectorResult<ChannelCategoryData>> GetCategoryAsync(ChannelCall call, string categoryId, CancellationToken cancellationToken = default) =>
        Task.FromResult(ConnectorResult<ChannelCategoryData>.Fail(ConnectorError.Rejected(SpecSupport.NotSupportedCode, SpecSupport.NotSupportedMessage)));

    /// <summary>Os atributos da categoria (MKT-06b CA 1), com o tipo neutro e as etiquetas da lista fechada. Só pelo job de plataforma.</summary>
    Task<ConnectorResult<IReadOnlyList<ChannelAttributeData>>> GetCategoryAttributesAsync(ChannelCall call, string categoryId, CancellationToken cancellationToken = default) =>
        Task.FromResult(ConnectorResult<IReadOnlyList<ChannelAttributeData>>.Fail(ConnectorError.Rejected(SpecSupport.NotSupportedCode, SpecSupport.NotSupportedMessage)));

    /// <summary>
    /// Quantas chamadas um <see cref="GetCategoryAttributesAsync"/> faz (MKT-06h1: atributos e condições de venda são dois recursos no canal). O job de plataforma
    /// reserva isso da cota do aplicativo antes e devolve o que não usou. Padrão: uma.
    /// </summary>
    int CategoryAttributesCalls => 1;

    /// <summary>
    /// As leituras de categoria contando cada chamada que sai em <paramref name="meter"/> (MKT-06h1 B3): o job de plataforma devolve à cota do aplicativo o que
    /// reservou e não foi feito (recusa sem chamada, falha no meio). Padrão: a raiz e a categoria contam uma; os atributos, <see cref="CategoryAttributesCalls"/>.
    /// </summary>
    Task<ConnectorResult<IReadOnlyList<ChannelCategoryNodeData>>> ListRootCategoriesAsync(ChannelCall call, ChannelCallMeter meter, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(meter);
        meter.Count();
        return ListRootCategoriesAsync(call, cancellationToken);
    }

    /// <inheritdoc cref="ListRootCategoriesAsync(ChannelCall, ChannelCallMeter, CancellationToken)"/>
    Task<ConnectorResult<ChannelCategoryData>> GetCategoryAsync(ChannelCall call, string categoryId, ChannelCallMeter meter, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(meter);
        meter.Count();
        return GetCategoryAsync(call, categoryId, cancellationToken);
    }

    /// <inheritdoc cref="ListRootCategoriesAsync(ChannelCall, ChannelCallMeter, CancellationToken)"/>
    Task<ConnectorResult<IReadOnlyList<ChannelAttributeData>>> GetCategoryAttributesAsync(ChannelCall call, string categoryId, ChannelCallMeter meter, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(meter);
        for (var i = 0; i < Math.Max(1, CategoryAttributesCalls); i++)
        {
            meter.Count();
        }

        return GetCategoryAttributesAsync(call, categoryId, cancellationToken);
    }

    /// <summary>
    /// Sugestões de categoria pelo título (MKT-06b CA 4b, capability <see cref="ConnectorCapabilities.CategoryPredict"/>), com a conta: o resultado vale só para
    /// a ficha e nunca vai ao cache comum (R-07).
    /// </summary>
    Task<ConnectorResult<IReadOnlyList<CategoryPredictionData>>> PredictCategoryAsync(ChannelCall call, string title, int limit, CancellationToken cancellationToken = default) =>
        Task.FromResult(ConnectorResult<IReadOnlyList<CategoryPredictionData>>.Fail(ConnectorError.Rejected(SpecSupport.NotSupportedCode, SpecSupport.NotSupportedMessage)));

    /// <summary>Os tipos de anúncio disponíveis <b>para esta conta</b> na categoria (MKT-06b CA 11): nunca do cache comum.</summary>
    Task<ConnectorResult<IReadOnlyList<ListingTypeData>>> ListListingTypesAsync(ChannelCall call, string categoryId, CancellationToken cancellationToken = default) =>
        Task.FromResult(ConnectorResult<IReadOnlyList<ListingTypeData>>.Fail(ConnectorError.Rejected(SpecSupport.NotSupportedCode, SpecSupport.NotSupportedMessage)));

    /// <summary>
    /// Confere a ficha no canal <b>sem publicar</b> (MKT-06b CA 12, capability <see cref="ConnectorCapabilities.ListingValidate"/>): os obrigatórios condicionais
    /// e a ficha inteira. Lista vazia = certo; cada causa diz se bloqueia (erro) ou só avisa.
    /// </summary>
    Task<ConnectorResult<IReadOnlyList<ListingCheckCauseData>>> ValidateListingAsync(ChannelCall call, ListingDraftData draft, CancellationToken cancellationToken = default) =>
        Task.FromResult(ConnectorResult<IReadOnlyList<ListingCheckCauseData>>.Fail(ConnectorError.Rejected(SpecSupport.NotSupportedCode, SpecSupport.NotSupportedMessage)));

    // -- fotos e descrição (MKT-06c)

    /// <summary>
    /// As regras de fotos e descrição do canal (MKT-06c CA 2 e 8, R-18): quantidade, menor lado, tamanho do arquivo, formatos, tipos de anúncio que exigem foto,
    /// tamanho e obrigatoriedade da descrição e os termos proibidos no título. Padrão: nenhuma regra (a ficha não ganha essas pendências).
    /// </summary>
    ListingMediaRules MediaRules => ListingMediaRules.None;

    /// <summary>
    /// Envia uma foto <b>pelos bytes</b> (MKT-06c CA 4, capability <see cref="ConnectorCapabilities.PictureUpload"/>, R-02) e devolve o id da foto no canal. Não
    /// existe envio de foto por endereço: o núcleo nunca publica URL de arquivo da empresa nem baixa imagem de endereço vindo de pessoa ou do canal. O conteúdo
    /// chega só em memória e nunca vai a log. <see cref="ConnectorError.RejectedError"/> <b>só</b> para recusa do conteúdo da foto (formato, tamanho, imagem): o
    /// núcleo guarda a recusa por 7 dias. Falha de rede, de autorização ou do próprio canal vai pelos outros erros (nova tentativa da fila).
    /// </summary>
    Task<ConnectorResult<ChannelPictureData>> UploadPictureAsync(ChannelCall call, ReadOnlyMemory<byte> content, string contentType, CancellationToken cancellationToken = default) =>
        Task.FromResult(ConnectorResult<ChannelPictureData>.Fail(ConnectorError.Rejected(PublishSupport.NotSupportedCode, PublishSupport.NotSupportedMessage)));

    /// <summary>
    /// Grava a descrição (texto simples, P6-11) de um anúncio já criado (MKT-06c CA 10). O texto chega limpo e cortado no limite declarado em
    /// <see cref="MediaRules"/>. Recusa: <see cref="ConnectorError.RejectedError"/>.
    /// </summary>
    Task<ConnectorResult<ChannelDescriptionWrite>> SetDescriptionAsync(ChannelCall call, string listingId, string text, CancellationToken cancellationToken = default) =>
        Task.FromResult(ConnectorResult<ChannelDescriptionWrite>.Fail(ConnectorError.Rejected(PublishSupport.NotSupportedCode, PublishSupport.NotSupportedMessage)));

    /// <summary>Quantas chamadas a gravação da descrição faz, no máximo (MKT-06h1: criar e, se já existe, trocar). A fila desconta antes e devolve o que não usou.</summary>
    int SetDescriptionCalls => 1;

    /// <summary>
    /// A mesma gravação contando cada chamada que sai em <paramref name="meter"/> (MKT-06h1), para a fila devolver ao orçamento o que foi declarado em
    /// <see cref="SetDescriptionCalls"/> e não foi feito. Padrão: uma chamada, a do método sem medidor.
    /// </summary>
    Task<ConnectorResult<ChannelDescriptionWrite>> SetDescriptionAsync(ChannelCall call, string listingId, string text, ChannelCallMeter meter, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(meter);
        meter.Count();
        return SetDescriptionAsync(call, listingId, text, cancellationToken);
    }

    // -- publicar e acompanhar a moderação (MKT-06d)

    /// <summary>
    /// Cria o anúncio no canal (MKT-06d CA 4d, capability <see cref="ConnectorCapabilities.ListingPublish"/>) e devolve o anúncio criado, no mesmo tipo neutro da
    /// importação (id, vendedor, situação, link), conferido pelo núcleo. <paramref name="attemptKey"/> é a chave da tentativa: vai ao canal quando ele aceita uma
    /// referência do vendedor (a procura reconhece o anúncio por ela). <b>Erros neutros dizem se a chamada saiu</b> (R-05): <c>RateLimited</c>,
    /// <c>Unauthorized</c> e <c>AppUnauthorized</c> só quando o canal recusou <b>antes</b> de criar; <c>Transient</c> para tudo o que pode ter criado (tempo
    /// esgotado, conexão caída, erro do canal depois do envio): o núcleo procura antes de qualquer nova tentativa. <c>Rejected</c> é a recusa do canal (com a
    /// mensagem segura), sem nova tentativa.
    /// </summary>
    Task<ConnectorResult<ListingData>> CreateListingAsync(ChannelCall call, ListingDraftData draft, Guid attemptKey, CancellationToken cancellationToken = default) =>
        Task.FromResult(ConnectorResult<ListingData>.Fail(ConnectorError.Rejected(PublishSupport.NotSupportedCode, PublishSupport.NotSupportedMessage)));

    /// <summary>
    /// Procura os anúncios da conta com o SKU dado (MKT-06d CA 7), criados desde <paramref name="since"/>, para o "Conferindo no canal": cada achado traz o
    /// anúncio, quando foi criado, o tipo de anúncio e a chave da tentativa, quando o canal guarda. Só lê.
    /// </summary>
    Task<ConnectorResult<IReadOnlyList<ChannelListingMatch>>> FindListingsBySkuAsync(ChannelCall call, string sku, DateTimeOffset since, CancellationToken cancellationToken = default) =>
        Task.FromResult(ConnectorResult<IReadOnlyList<ChannelListingMatch>>.Fail(ConnectorError.Rejected(PublishSupport.NotSupportedCode, PublishSupport.NotSupportedMessage)));

    /// <summary>Quantas chamadas uma procura por SKU faz, no máximo (a fila desconta antes). Padrão: uma.</summary>
    int FindListingsCalls => 1;

    /// <summary>
    /// Quantas chamadas uma conferência da ficha no canal (<see cref="ValidateListingAsync"/>) faz, no máximo (MKT-06h2: obrigatórios condicionais e a ficha
    /// inteira). A fila desconta antes. Padrão: uma.
    /// </summary>
    int ValidateListingCalls => 1;

    /// <summary>Quantas chamadas uma leitura da revisão (<see cref="GetModerationAsync"/>) faz, no máximo (MKT-06h2: a situação e o motivo). Padrão: uma.</summary>
    int GetModerationCalls => 1;

    /// <summary>Quantas chamadas uma mudança de situação (<see cref="SetListingStatusAsync"/>) faz, no máximo (MKT-06h2: reativar relê antes). Padrão: uma.</summary>
    int SetListingStatusCalls => 1;

    /// <summary>
    /// Os números do canal para variações (MKT-06e, R-18): teto por anúncio, teto de anúncios por produto no formato família, se o anúncio com variações exige o
    /// mesmo preço e as fotos por variação. Só vale com <see cref="ConnectorCapabilities.Variations"/>. Padrão: o canal não diz.
    /// </summary>
    VariationPublishRules VariationRules => VariationPublishRules.None;

    /// <summary>
    /// A revisão do canal de um anúncio da conta (MKT-06d CA 10, R-20): a situação neutra (<see cref="ChannelModerationState"/>), o motivo, como corrigir e a parte da
    /// ficha apontada, quando o canal diz. Texto do canal: entrada não confiável (o núcleo limpa). <c>NotFound</c>: o anúncio não existe mais. Só lê.
    /// </summary>
    Task<ConnectorResult<ChannelModerationData>> GetModerationAsync(ChannelCall call, string listingId, CancellationToken cancellationToken = default) =>
        Task.FromResult(ConnectorResult<ChannelModerationData>.Fail(ConnectorError.Rejected(PublishSupport.NotSupportedCode, PublishSupport.NotSupportedMessage)));

    /// <summary>
    /// A tarifa que o canal cobraria por unidade vendida, por tipo de anúncio, para a categoria e o preço dados (MKT-06d CA 2, opcional): estimativa, nunca
    /// lançamento. Canal que não informa devolve a recusa padrão: a prévia mostra "Tarifa: o canal não informa antes da venda". Só lê.
    /// </summary>
    Task<ConnectorResult<IReadOnlyList<ChannelFeeEstimate>>> EstimateFeesAsync(
        ChannelCall call, string? categoryId, IReadOnlyList<string> listingTypes, decimal price, CancellationToken cancellationToken = default) =>
        Task.FromResult(ConnectorResult<IReadOnlyList<ChannelFeeEstimate>>.Fail(ConnectorError.Rejected(FeeEstimateSupport.NotSupportedCode, FeeEstimateSupport.NotSupportedMessage)));

    /// <summary>Quantas chamadas uma estimativa de tarifas faz, no máximo (todas as opções de uma vez). Padrão: uma.</summary>
    int EstimateFeesCalls => 1;

    // -- editar, pausar, reativar e encerrar (MKT-06f)

    /// <summary>
    /// Impressão digital do conteúdo do anúncio (MKT-06f CA 4, R-22), sobre os campos neutros. O padrão compara tudo; o conector deixa de fora o que o próprio
    /// canal monta (por exemplo, o título no modelo em que o canal dá o título), para que a mudança feita pelo canal não vire "Alterado no canal".
    /// </summary>
    string ContentHash(ListingContent content) => ListingContentRules.Hash(content);

    /// <summary>
    /// Envia ao canal <b>só os campos que mudaram</b> do anúncio publicado pelo sistema (MKT-06f CA 2, capability <see cref="ConnectorCapabilities.ListingEdit"/>);
    /// campo nulo em <paramref name="changes"/> não muda. Fotos chegam já enviadas (ids do canal). <c>Rejected</c> é a recusa do canal (com a mensagem segura),
    /// sem nova tentativa; o resto segue a fila. Devolve o anúncio como ficou, no tipo neutro da importação.
    /// </summary>
    Task<ConnectorResult<ListingData>> UpdateListingAsync(ChannelCall call, string listingId, ListingChanges changes, CancellationToken cancellationToken = default) =>
        Task.FromResult(ConnectorResult<ListingData>.Fail(ConnectorError.Rejected(PublishSupport.NotSupportedCode, PublishSupport.NotSupportedMessage)));

    /// <summary>Quantas chamadas um envio de alterações faz, no máximo (o anúncio e a descrição). A fila desconta antes e devolve o que não usou.</summary>
    int UpdateListingCalls => 2;

    /// <summary>
    /// O mesmo envio contando cada chamada que sai em <paramref name="meter"/>, para a fila devolver ao orçamento o que foi declarado em
    /// <see cref="UpdateListingCalls"/> e não foi feito. Padrão: uma chamada, a do método sem medidor.
    /// </summary>
    Task<ConnectorResult<ListingData>> UpdateListingAsync(ChannelCall call, string listingId, ListingChanges changes, ChannelCallMeter meter, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(meter);
        meter.Count();
        return UpdateListingAsync(call, listingId, changes, cancellationToken);
    }

    /// <summary>
    /// Pausa, reativa ou encerra um anúncio da conta (MKT-06f CA 7 a 9, capability <see cref="ConnectorCapabilities.ListingStatus"/>), publicado pelo sistema ou
    /// importado. Encerrar é definitivo no canal. Devolve a situação que o canal diz ter ficado. <c>Rejected</c>: a recusa do canal, sem nova tentativa.
    /// </summary>
    Task<ConnectorResult<ChannelStatusWrite>> SetListingStatusAsync(ChannelCall call, string listingId, ListingStatusChange status, CancellationToken cancellationToken = default) =>
        Task.FromResult(ConnectorResult<ChannelStatusWrite>.Fail(ConnectorError.Rejected(PublishSupport.NotSupportedCode, PublishSupport.NotSupportedMessage)));
}

/// <summary>
/// As travas do canal para editar um anúncio (MKT-06f CA 1, R-23), lidas junto com o anúncio: o título não muda (com vendas, por exemplo), a categoria não muda,
/// o tipo de anúncio já foi trocado (troca uma vez só) e os tipos que o canal oferece ao anúncio. Motivos são texto do conector (seguro); nulo = pode mudar.
/// </summary>
public sealed record ListingEditRules(string? TitleLockedReason, string? CategoryLockedReason, string? ListingTypeLockedReason, IReadOnlyList<string> ListingTypes)
{
    public static ListingEditRules None { get; } = new(null, null, null, []);
}

/// <summary>
/// A leitura do anúncio para a adoção (MKT-06i CA 3): o anúncio no tipo neutro (o conteúdo em <see cref="ListingData.Content"/>), a descrição em texto, a condição
/// do produto, se o título é montado pelo canal (vira "Nome do grupo") e os trechos secundários que o canal não deixou ler (<see cref="AdoptionParts"/>). Texto do
/// canal: entrada não confiável, limpa pelo núcleo. Nunca vai a log.
/// </summary>
public sealed record ListingContentRead(ListingData Listing, string? Description, ListingCondition? Condition, bool GroupTitle, IReadOnlyList<string> Unreadable)
{
    public override string ToString() => "ListingContentRead";
}

/// <summary>
/// O que muda no anúncio publicado (MKT-06f CA 2): só os campos preenchidos vão ao canal (nulo = igual). Título (ou nome do grupo), descrição em texto simples,
/// ids das fotos já no canal (na ordem), ficha técnica inteira e o tipo de anúncio. Nunca vai a log (R-17).
/// </summary>
public sealed record ListingChanges(
    string? Title, string? Description, IReadOnlyList<string>? PictureIds, IReadOnlyList<ListingDraftFeature>? Attributes, string? ListingType)
{
    public bool IsEmpty => Title is null && Description is null && PictureIds is null && Attributes is null && ListingType is null;

    public override string ToString() => "ListingChanges";
}

/// <summary>A situação que o canal diz ter ficado depois de pausar, reativar ou encerrar (MKT-06f).</summary>
public sealed record ChannelStatusWrite(ListingStatus Status);

/// <summary>Um anúncio achado na procura por SKU (MKT-06d CA 7): o anúncio, quando foi criado, o tipo de anúncio e a chave da tentativa (quando o canal guarda).</summary>
public sealed record ChannelListingMatch(ListingData Listing, DateTimeOffset? CreatedAt, string? ListingType, string? AttemptKey);

/// <summary>A revisão do canal em tipo neutro (MKT-06d CA 10): situação, motivo, como corrigir e a parte da ficha apontada.</summary>
public sealed record ChannelModerationData(ChannelModerationState State, string? Reason, string? Remedy, ListingModerationSection? Section);

/// <summary>A tarifa estimada para um tipo de anúncio (MKT-06d CA 2): o tipo, a tarifa por unidade e a moeda (só real é aceito).</summary>
public sealed record ChannelFeeEstimate(string ListingType, decimal Fee, string Currency);

/// <summary>A recusa padrão da estimativa de tarifas, para canal que não informa antes da venda.</summary>
public static class FeeEstimateSupport
{
    public const string NotSupportedCode = "fees_estimate_not_supported";

    public const string NotSupportedMessage = "O canal não informa a tarifa antes da venda.";
}

/// <summary>A foto enviada ao canal (MKT-06c CA 4): só o id que o canal devolveu (entrada não confiável, conferido pela forma).</summary>
public sealed record ChannelPictureData(string PictureId);

/// <summary>A descrição aceita pelo canal (MKT-06c CA 10).</summary>
public sealed record ChannelDescriptionWrite(bool Accepted);

/// <summary>A recusa padrão das operações de categoria e ficha técnica, para canal que não as tem.</summary>
public static class SpecSupport
{
    public const string NotSupportedCode = "specs_not_supported";

    public const string NotSupportedMessage = "Este canal não tem categorias pelo sistema.";
}

/// <summary>Um nó da árvore de categorias do canal (MKT-06b): id, nome e se é folha (nulo: o canal não disse).</summary>
public sealed record ChannelCategoryNodeData(string Id, string Name, bool? IsLeaf);

/// <summary>
/// A categoria do canal por inteiro (MKT-06b CA 1 e 3), em tipo neutro: o caminho da raiz até ela (inclusive), os filhos, se aceita anúncio, se é só de catálogo,
/// se está ativa, para qual migrou e os ajustes do canal (tamanho do título, fotos, variações, condições aceitas). <c>Site</c>: o site do canal a que a
/// categoria pertence, quando o canal diz (o job descarta a de outro site, revisão B1).
/// </summary>
public sealed record ChannelCategoryData(
    string Id, string Name, IReadOnlyList<ChannelCategoryNodeData> Path, IReadOnlyList<ChannelCategoryNodeData> Children, bool ListingAllowed, bool CatalogOnly, bool Enabled,
    string? MigratedTo, int? MaxTitleLength, int? MaxPictures, int? MaxPicturesPerVariation, int? MaxVariations, IReadOnlyList<ListingCondition> Conditions,
    string? Site = null);

/// <summary>Valor permitido de um atributo.</summary>
public sealed record ChannelAttributeValueData(string Id, string Name);

/// <summary>Atributo da categoria (MKT-06b CA 1): tipo neutro, unidades, tamanho máximo, etiquetas (<see cref="ChannelAttributeTags"/>) e valores permitidos.</summary>
public sealed record ChannelAttributeData(
    string Id, string Name, ChannelAttributeType Type, IReadOnlyList<string> Units, int? MaxLength, IReadOnlyList<string> Tags, IReadOnlyList<ChannelAttributeValueData> Values);

/// <summary>Uma sugestão de categoria do canal pelo título (MKT-06b CA 4b).</summary>
public sealed record CategoryPredictionData(string CategoryId, string Name, string? Path);

/// <summary>Um tipo de anúncio da conta (MKT-06b CA 11): id, nome do canal ("Clássico", "Premium") e a nota de exposição.</summary>
public sealed record ListingTypeData(string Id, string Name, string? Note);

/// <summary>Uma causa da conferência com o canal (MKT-06b CA 12): o atributo (quando o canal diz), o código, a mensagem e se bloqueia.</summary>
public sealed record ListingCheckCauseData(string? AttributeId, string Code, string Message, bool Blocking);

/// <summary>A recusa padrão das operações de publicar, para canal sem <see cref="ConnectorCapabilities.ListingPublish"/>.</summary>
public static class PublishSupport
{
    public const string NotSupportedCode = "publish_not_supported";

    public const string NotSupportedMessage = "Este canal ainda não publica anúncio pelo sistema.";

    /// <summary>
    /// MKT-06h2 CA 3 (R-19): <c>ConflictError</c> da criação quando o canal recusou porque o formato da conta mudou (variações num anúncio × um anúncio por
    /// variação). Nada foi criado: a publicação para com "O formato da sua conta no canal mudou: refaça a prévia".
    /// </summary>
    public const string ShapeChangedCode = "publish_shape_changed";
}

/// <summary>
/// O aviso como o conector o lê (MKT-00c2): só os campos que importam. <see cref="AppId"/> é o aplicativo que o canal diz ter avisado (nulo se o canal não o
/// informa no corpo); com ele presente e diferente do <c>client_id</c> do nosso aplicativo, o aviso é descartado. <see cref="SentAt"/> é o instante de envio
/// que o canal declara (MKT-01b CA 2), nulo se não vier: serve só para separar um aviso de outro, nunca como dado de negócio. <see cref="NoticeId"/> é o id do
/// aviso no canal, quando a lista de perdidos o traz (revisão de segurança B1), sempre no formato de id do canal; também só separa um aviso de outro.
/// Entrada não confiável.
/// </summary>
public sealed record ChannelNotice(string SellerId, string? AppId, string Topic, string ResourceId, DateTimeOffset? SentAt = null, string? NoticeId = null);

/// <summary>Uma página de avisos perdidos (MKT-01b): os avisos lidos e o cursor da próxima página (nulo ou vazio: a última).</summary>
public sealed record MissedNoticePage(IReadOnlyList<ChannelNotice> Notices, string? NextCursor);

/// <summary>De quem é uma recusa de credencial do canal (MKT-00b2, S-1): do aplicativo do ERP, da conta, ou ambígua (tratada como do aplicativo).</summary>
public enum CredentialErrorClass
{
    App,
    Account,
    Ambiguous,
}

/// <summary>
/// Classificação dos códigos de erro de credencial (MKT-00b2, regra da revisão da MKT-00d1): o conector decide se uma recusa 401/403 é do aplicativo ou da
/// conta, e o erro errado derruba todas as empresas (ou esconde um problema do aplicativo atrás de uma conta). Cada canal declara a sua tabela (CA 8 da
/// MKT-000b), com um teste por código; o que a tabela não cobre, e o que ela marca como ambíguo, é tratado como <b>do aplicativo</b> (na dúvida, o erro é do
/// aplicativo: pausa corroborada, nenhuma conta muda de situação). <see cref="OAuthTokenEndpoint"/> é a tabela genérica do ponto de token do OAuth 2.0
/// (RFC 6749 §5.2 e RFC 6750 §3.1), ponto de partida de cada conector.
/// </summary>
public static class CredentialErrors
{
    public static IReadOnlyDictionary<string, CredentialErrorClass> OAuthTokenEndpoint { get; } = new Dictionary<string, CredentialErrorClass>(StringComparer.Ordinal)
    {
        // Credencial do aplicativo: segredo ou client_id errado, aplicativo bloqueado ou sem permissão para o fluxo.
        ["invalid_client"] = CredentialErrorClass.App,
        ["unauthorized_client"] = CredentialErrorClass.App,
        ["unauthorized_application"] = CredentialErrorClass.App,
        ["unsupported_grant_type"] = CredentialErrorClass.App,
        ["invalid_request"] = CredentialErrorClass.App,
        ["invalid_scope"] = CredentialErrorClass.App,
        // Mistura causas da conta (revogado, vencido, já usado) e do aplicativo (redirect_uri, token de outro cliente): só a tabela do canal desfaz.
        ["invalid_grant"] = CredentialErrorClass.Ambiguous,
        // Token do portador vencido ou revogado (RFC 6750): da conta.
        ["invalid_token"] = CredentialErrorClass.Account,
    };

    /// <summary>A classe do código na tabela; código ausente ou vazio é ambíguo.</summary>
    public static CredentialErrorClass ClassOf(string? code, IReadOnlyDictionary<string, CredentialErrorClass>? table = null) =>
        code is { Length: > 0 } && (table ?? OAuthTokenEndpoint).TryGetValue(code, out var found) ? found : CredentialErrorClass.Ambiguous;

    /// <summary>O erro neutro do código: <c>Unauthorized</c> só quando a tabela diz "da conta"; todo o resto é <c>AppUnauthorized</c>.</summary>
    public static ConnectorError Classify(string? code, IReadOnlyDictionary<string, CredentialErrorClass>? table = null) =>
        ClassOf(code, table) == CredentialErrorClass.Account ? ConnectorError.Unauthorized() : ConnectorError.AppUnauthorized();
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
    public static ConnectorResult<ChannelTokens> CheckTokens(ConnectorResult<ChannelTokens>? result, TimeSpan maxAccessLifetime, TimeSpan maxRefreshLifetime) =>
        CheckTokens(result, maxAccessLifetime, maxRefreshLifetime, requireRefresh: true);

    /// <summary>
    /// A mesma conferência para a renovação (MKT-00b2): canal que não gira o token de renovação pode não devolver um novo (<paramref name="requireRefresh"/>
    /// falso), e aí o antigo continua; o que vier é conferido do mesmo jeito.
    /// </summary>
    public static ConnectorResult<ChannelTokens> CheckTokens(ConnectorResult<ChannelTokens>? result, TimeSpan maxAccessLifetime, TimeSpan maxRefreshLifetime, bool requireRefresh)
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
            && (refresh is { Length: > 0 and <= TokenMax } || (!requireRefresh && refresh is null))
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
