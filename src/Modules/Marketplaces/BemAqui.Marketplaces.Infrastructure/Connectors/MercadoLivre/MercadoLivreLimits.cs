using BemAqui.Marketplaces.Application.Connectors;

namespace BemAqui.Marketplaces.Infrastructure.Connectors.MercadoLivre;

/// <summary>Uma linha da tabela de configuração do conector: o número, a unidade, a fonte oficial e a data da leitura (MKT-000, 07-achados §1 a §3).</summary>
public sealed record MercadoLivreLimit(string Name, string Value, string Source, string ReadOn)
{
    /// <summary>Número que a documentação pública não traz: valor inicial prudente, a medir na MKT-000b com usuário de teste.</summary>
    public bool Documented => !Source.StartsWith(MercadoLivreLimits.NotDocumented, StringComparison.Ordinal);
}

/// <summary>
/// Todos os números do Mercado Livre (MKT-01a CA 8): cada um com a fonte e a data da tabela de configuração da MKT-000
/// (<c>docs/integracoes/marketplaces/07-achados-mercado-livre.md</c>). Número que a documentação não traz leva a marca <see cref="NotDocumented"/>.
/// Nenhum número do canal existe fora desta pasta. Os tetos de validade podem ser sobrescritos por aplicativo em <c>marketplace_apps</c>.
/// </summary>
public static class MercadoLivreLimits
{
    public const string NotDocumented = "não documentado — conferir na MKT-000b com usuário de teste";

    /// <summary>Marca dos nomes e formatos do aviso lidos só nos exemplos da página F2 (MKT-01b CA 11): a confirmar na documentação oficial.</summary>
    public const string ToConfirm = "a confirmar na documentação oficial";

    public const string ReadOn = "04/12/2026";

    private const string F1 = "F1 https://developers.mercadolivre.com.br/pt_br/autenticacao-e-autorizacao (atualizada em 29/12/2025)";
    private const string F2 = "F2 https://developers.mercadolivre.com.br/pt_br/produto-receba-notificacoes (atualizada em 03/11/2026)";
    private const string F5 = "F5 https://developers.mercadolivre.com.br/pt_br/itens-e-buscas (atualizada em 31/08/2026)";
    private const string F8 = "F8 https://developers.mercadolivre.com.br/pt_br/variacoes (atualizada em 29/12/2025)";
    private const string F9 = "F9 https://developers.mercadolivre.com.br/pt_br/produto-sincronizacao-de-publicacoes (página sem data)";
    private const string F10F11 = "F10 https://developers.mercadolivre.com.br/pt_br/estoque-distribuido e F11 https://developers.mercadolivre.com.br/pt_br/estoque-multi-origem";
    private const string F3 = "F3 https://developers.mercadolivre.com.br/pt_br/rate-limit-erro-429 (atualizada em 05/05/2026)";
    private const string F17 = "F17 https://developers.mercadolivre.com.br/pt_br/user-products (atualizada em 17/06/2026)";
    private const string Benchmark = "benchmark §4 (trecho de busca, sem página oficial lida)";
    private const string F13 = "F13 https://developers.mercadolivre.com.br/pt_br/mercado-envios-2 (atualizada em 06/07/2026)";
    private const string F6 = "F6 https://developers.mercadolivre.com.br/pt_br/realizacao-de-testes (atualizada em 30/12/2025)";
    private const string F16 = "F16 https://developers.mercadolivre.com.br/pt_br/elegibilidade-de-catalogo (página sem data)";
    private const string Erp = "regra do ERP (não é número do canal)";

    /// <summary>Validade do acesso: 21600 segundos ("expirará após 6 horas"). O que vale é o <c>expires_in</c> da resposta.</summary>
    public static readonly TimeSpan AccessLifetime = TimeSpan.FromSeconds(21600);

    /// <summary>Validade da renovação: 6 meses. A resposta não a informa; 180 dias é o lado seguro (o aviso de vencimento chega antes).</summary>
    public static readonly TimeSpan RefreshLifetime = TimeSpan.FromDays(180);

    /// <summary>Teto aceito para a validade do acesso na resposta: o dobro do documentado (acima disso a resposta é recusada).</summary>
    public static readonly TimeSpan MaxAccessLifetime = TimeSpan.FromHours(12);

    /// <summary>Teto aceito para a validade da renovação: 6 meses com folga.</summary>
    public static readonly TimeSpan MaxRefreshLifetime = TimeSpan.FromDays(190);

    /// <summary>
    /// Página com a tabela de IPs de origem dos avisos (F2, 92 endereços IPv4 em 04/12/2026), lida pelo "Sincronizar" da plataforma (MKT-00c3). Em 07/12/2026 a
    /// página recusava leitura automática (HTTP 403): o caminho principal é colar a lista à mão.
    /// </summary>
    public static readonly Uri NoticeSourcesUrl = new("https://developers.mercadolivre.com.br/pt_br/produto-receba-notificacoes");

    /// <summary>Prazo de resposta ao aviso: HTTP 200 em até 500 ms.</summary>
    public static readonly TimeSpan NoticeAnswerDeadline = TimeSpan.FromMilliseconds(500);

    /// <summary>Permanência dos avisos perdidos: 2 dias.</summary>
    public static readonly TimeSpan MissedNoticeWindow = TimeSpan.FromDays(2);

    /// <summary>Avisos perdidos por página (F2: padrão de 10, com <c>limit</c> e <c>offset</c>). O teto do <c>limit</c> não é publicado: fica no padrão.</summary>
    public const int MissedNoticePageSize = 10;

    /// <summary>Teto do deslocamento na lista de perdidos (regra do ERP: a lista guarda só 2 dias; acima disso a leitura passa para o próximo tópico).</summary>
    public const int MissedNoticeMaxOffset = 1000;

    /// <summary>
    /// Intervalo da conferência dos perdidos do aplicativo (regra do ERP, bem dentro dos 2 dias de permanência; MKT-01b2). Falha (token do aplicativo ou lista
    /// recusados, canal fora) conta como tentativa e também espera o intervalo.
    /// </summary>
    public static readonly TimeSpan MissedNoticeInterval = TimeSpan.FromMinutes(30);

    /// <summary>
    /// Teto de páginas por conferência (regra do ERP), dentro da cota do aplicativo. Atingido, a posição fica guardada e a próxima conferência continua dali
    /// (revisão de segurança M1): todos os tópicos acabam lidos.
    /// </summary>
    public const int MissedNoticeMaxPages = 30;

    /// <summary>
    /// Quem pode ler <c>/missed_feeds</c> (a lista é do aplicativo inteiro): o desenho da MKT-01b2 lê com o acesso do dono do aplicativo, uma vez por aplicativo.
    /// A confirmar na MKT-000b com usuário de teste; até lá a conferência fica desligada por padrão (<c>Marketplaces:Queue:MissedNoticesEnabled</c>).
    /// </summary>
    public const string MissedFeedsAccessToConfirm = "a confirmar (MKT-000b)";

    /// <summary>
    /// O acesso do dono do aplicativo (MKT-01b2): concessão <c>client_credentials</c> no <c>/oauth/token</c>, com a credencial do aplicativo, resposta com
    /// <c>access_token</c> e <c>expires_in</c>. A confirmar na MKT-000b; se o canal exigir o token de usuário do dono, a conferência fica desligada até a
    /// história que conecta a conta do dono.
    /// </summary>
    public const string AppAccessToConfirm = "a confirmar (MKT-000b)";

    /// <summary>Usuários de teste por conta (F6): até 10. A criação (<c>POST /users/test_user</c>) devolve a senha uma única vez e não há listagem depois.</summary>
    public const int TestUserLimit = 10;

    /// <summary>
    /// Qual token o <c>POST /users/test_user</c> aceita: a F6 só diz "você deve ter um token" e aponta para a autenticação (F1). O BemAqui usa o token de usuário
    /// do dono do aplicativo (autorização com PKCE, MKT-000b1). Se o acesso por <c>client_credentials</c> também serve, fica para a MKT-000b.
    /// </summary>
    public const string TestUserTokenToConfirm = "a confirmar (MKT-000b)";

    /// <summary>Consulta em lote: até 20 por chamada (o lote novo, <c>/items/bulk</c>, não tem tamanho publicado).</summary>
    public const int BatchSize = 20;

    /// <summary>Chamadas por minuto por conta: não publicado. Valor inicial prudente.</summary>
    public const int CallsPerMinutePerAccount = 60;

    /// <summary>Chamadas por minuto por aplicativo: não publicado ("principalmente por Client ID"). Valor inicial prudente.</summary>
    public const int CallsPerMinutePerApp = 600;

    /// <summary>
    /// Escopos pedidos: <c>offline_access</c> (renovar sem a pessoa), <c>read</c> (anúncios e pedidos) e <c>write</c> (estoque e preço, só depois de cada chave
    /// ligada). São os únicos que o canal aceita, e o mínimo menor não é documentado (decisão da MKT-01a, pendente de confirmação do PO).
    /// </summary>
    public const string Scopes = "offline_access read write";

    /// <summary>Site da operação brasileira: conta de outro site é recusada na conexão (MKT-01a CA 11).</summary>
    public const string BrazilSite = "MLB";

    /// <summary>
    /// Tempo limite de cada chamada do conector: menor que o tempo limite da renovação (<c>Marketplaces:Tokens:RefreshTimeoutSeconds</c>, 30 s) e, portanto,
    /// que a trava de renovação (120 s). Regra do ERP.
    /// </summary>
    public static readonly TimeSpan CallTimeout = TimeSpan.FromSeconds(20);

    /// <summary>Teto do corpo de resposta lido do canal (o resto é descartado e a resposta recusada).</summary>
    public const int MaxResponseBytes = 64 * 1024;

    // ---- anúncios (MKT-01c)

    /// <summary>
    /// Teto do corpo das leituras de anúncio (o lote traz até <see cref="BatchSize"/> anúncios inteiros, com variações). Regra do ERP: acima disso a resposta é
    /// recusada e a página tenta de novo.
    /// </summary>
    public const int MaxListingResponseBytes = 2 * 1024 * 1024;

    /// <summary>Profundidade máxima do JSON de anúncio (anúncio → variações → atributos, mais o envelope do lote). Regra do ERP, com folga.</summary>
    public const int ListingJsonDepth = 64;

    /// <summary>Teto do <c>limit</c> da busca de anúncios do vendedor (F5: padrão 50, máximo 100). O conector pede <see cref="BatchSize"/> por página.</summary>
    public const int SearchPageMax = 100;

    /// <summary>
    /// Acima de quantos anúncios a paginação comum não alcança e o conector usa a varredura (<c>search_type=scan</c> com <c>scroll_id</c>, F5). A confirmar.
    /// </summary>
    public const int ScanThreshold = 1000;

    /// <summary>Validade do <c>scroll_id</c> da varredura (F5: 5 minutos). Vencido, a varredura recomeça do início (repetir anúncio não duplica nada).</summary>
    public static readonly TimeSpan ScrollLifetime = TimeSpan.FromMinutes(5);

    /// <summary>
    /// Quantas vezes a varredura recomeça por <c>scroll_id</c> vencido numa mesma importação (revisão de segurança M3). Passou disso, a importação é abandonada com
    /// evento de saúde. Regra do ERP.
    /// </summary>
    public const int ScanMaxRestarts = 2;

    /// <summary>Chamadas por página da lista de anúncios: a busca de ids e o lote de detalhe (M4). Regra do ERP sobre F5.</summary>
    public const int ListPageCalls = 2;

    // ---- estoque e preço (MKT-01d)

    /// <summary>
    /// Teto de chamadas de uma gravação de estoque (regra do ERP): no anúncio comum, a escrita e a releitura quando o canal recusa; no estoque por origem, a releitura
    /// do anúncio importado sem o User Product, a leitura do estoque (com a versão) e a escrita. A fila desconta antes e devolve o que não foi usado.
    /// </summary>
    public const int SetStockCalls = 3;

    /// <summary>
    /// Leituras de <c>/user-products/{id}/stock</c> por minuto, somadas de todas as empresas (revisão M3): 90 das 100 do canal (F12), com folga. A fila reserva uma
    /// antes de cada leitura; 429 dessa leitura adia só o pedido (escopo do recurso), sem pausar o aplicativo.
    /// </summary>
    public const int StockReadsPerMinutePerApp = 90;

    // ---- pedidos (MKT-01e)

    /// <summary>Teto do corpo das leituras de pedido, carrinho, envio e faturamento (regra do ERP; um pedido de 200 linhas cabe com folga).</summary>
    public const int MaxOrderResponseBytes = 1024 * 1024;

    /// <summary>Profundidade máxima do JSON de pedido (regra do ERP, com folga).</summary>
    public const int OrderJsonDepth = 32;

    /// <summary>Pedidos por página da busca da varredura (F18: o exemplo usa 50; o máximo não é publicado).</summary>
    public const int OrderSearchPageSize = 50;

    /// <summary>Teto do deslocamento da busca de pedidos (regra do ERP, a confirmar): acima disso a varredura fecha e a próxima recomeça da marca.</summary>
    public const int OrderSearchMaxOffset = 10_000;

    /// <summary>Chamadas de uma releitura de pedido, no máximo: o pedido, o carrinho, o envio e o faturamento do comprador. Regra do ERP.</summary>
    public const int GetOrderCalls = 4;

    /// <summary>MKT-01h: chamadas de uma leitura de tarifas de um pedido, no máximo: o pedido e os custos do envio. Regra do ERP.</summary>
    public const int GetOrderFeesCalls = 2;

    /// <summary>MKT-01h: chamadas de um passo do relatório de repasses, no máximo: a lista e o pedido de geração, ou a lista e o download. Regra do ERP.</summary>
    public const int PayoutReportCalls = 2;

    /// <summary>Pendência registrada na história: tudo que depende da resposta da MKT-000b sobre o acesso ao Mercado Pago.</summary>
    public const string PayoutToConfirm = "a confirmar na MKT-000b";

    /// <summary>
    /// MKT-01i: janela da varredura de ocorrências, contada do pagamento. O canal aceita reclamação até cerca de 30 dias depois da entrega (a confirmar); 60 dias
    /// do pagamento cobrem a entrega e o prazo com folga. Regra do ERP.
    /// </summary>
    public static readonly TimeSpan IncidentWindow = TimeSpan.FromDays(60);

    /// <summary>MKT-01i: intervalo entre as voltas da varredura de ocorrências por conta (o prazo de resposta do canal é de dias; regra do ERP).</summary>
    public static readonly TimeSpan IncidentSweepInterval = TimeSpan.FromHours(4);

    // ---- nota do pedido (MKT-01f)

    /// <summary>Marca do que a nota do pedido usa sem fonte lida com login: a confirmar na MKT-000b com usuário de teste.</summary>
    public const string InvoiceToConfirm = "A confirmar na MKT-000b";

    /// <summary>Recurso de dados fiscais do envio (F14): o XML vai no corpo, como <c>application/xml</c>; o GET do mesmo caminho devolve a nota que o envio tem.</summary>
    public const string InvoicePathTemplate = "/shipments/{shipment}/invoice_data/?siteId=" + BrazilSite;

    /// <summary>
    /// Teto do XML enviado (regra do ERP, o mesmo do XML que o lojista envia, 2 MiB): acima disso a chamada nem sai. O teto do canal não é documentado.
    /// </summary>
    public const int MaxInvoiceXmlBytes = 2 * 1024 * 1024;

    /// <summary>Teto do corpo da resposta do envio do XML e da conferência da nota (regra do ERP).</summary>
    public const int MaxInvoiceResponseBytes = 64 * 1024;

    /// <summary>Pedidos do carrinho lidos para achar o envio (regra do ERP); carrinho maior sem o envio do carrinho informado vai para "envie a nota no canal".</summary>
    public const int InvoicePackOrderReads = 3;

    /// <summary>Chamadas de uma entrega, no máximo: o carrinho, os pedidos lidos, o envio, o envio do XML e a conferência da nota depois de "já existe" (revisão M1). Regra do ERP.</summary>
    public const int SendInvoiceCalls = 4 + InvoicePackOrderReads;

    /// <summary>Espera entre as tentativas com o envio ainda em preparação (regra do ERP).</summary>
    public static readonly TimeSpan InvoiceNotReadyWait = TimeSpan.FromHours(1);

    /// <summary>Quantas esperas antes de "Nota não entregue ao canal" (regra do ERP: 48 horas de espera, a 1 hora cada).</summary>
    public const int InvoiceNotReadyMaxWaits = 48;

    /// <summary>
    /// Prazo para o canal aceitar a nota entregue antes do alerta (regra do ERP). O prazo do canal para a NF-e não é documentado (F14 só traz o da DC-e, 3 dias):
    /// o que governa é o "Despachar até" do envio.
    /// </summary>
    public static readonly TimeSpan InvoiceAcceptanceWait = TimeSpan.FromHours(2);

    private const string F14 = "F14 https://developers.mercadolivre.com.br/pt_br/importar-nota-fiscal (página sem data)";

    private const string PostSale = "documentação pública de pós-venda (reclamações e devoluções) e benchmark §4, sem página oficial lida com login";

    private const string F15 = "F15 https://developers.mercadolivre.com.br/pt_br/gestao-packs (atualizada em 29/12/2025)";

    private const string F18 = "F18 https://developers.mercadolivre.com.br/pt_br/gerenciamento-de-vendas (atualizada em 21/09/2026)";

    // ---- publicar anúncio: leitura e preparo (MKT-06h1). Fontes P1 a P13 do 08-achados (leitura pública de 12/12/2026); a MKT-06z confere com usuário de teste.

    /// <summary>Data da leitura pública de publicação (08-achados).</summary>
    public const string PublishReadOn = "12/12/2026";

    /// <summary>Marca do que a leitura pública de publicação não traz: a MKT-06z confere com usuário de teste.</summary>
    public const string PublishToConfirm = "a confirmar na MKT-06z com usuário de teste";

    private const string P1 = "P1 https://developers.mercadolivre.com.br/pt_br/publicacao-de-produtos (atualizada em 09/01/2026)";
    private const string P2 = "P2 https://developers.mercadolivre.com.br/pt_br/categorizacao-de-produtos (atualizada em 29/12/2025)";
    private const string P3 = "P3 https://developers.mercadolivre.com.br/pt_br/atributos (atualizada em 08/06/2026)";
    private const string P4 = "P4 https://developers.mercadolivre.com.br/pt_br/trabalhar-com-imagens (atualizada em 24/03/2026)";
    private const string P5 = "P5 https://developers.mercadolivre.com.br/pt_br/descricao-de-produtos (atualizada em 13/03/2026)";
    private const string P6 = "P6 https://developers.mercadolivre.com.br/pt_br/validacoes (atualizada em 29/12/2025)";
    private const string P10 = "P10 https://developers.mercadolivre.com.br/pt_br/tutorial-tipos-de-publicacao-y-atualizacao-de-artigos (atualizada em 01/06/2026)";
    private const string P12 = "P12 https://developers.mercadolivre.com.br/pt_br/preco-variacao (atualizada em 17/09/2026)";
    private const string P13 = "P13 https://developers.mercadolivre.com.br/pt_br/itens-atributos-de-envio-e-dimensoes (atualizada em 14/08/2026)";

    /// <summary>Formatos de foto aceitos (P4: JPG, JPEG e PNG; WebP não aparece).</summary>
    public static IReadOnlyList<string> PictureContentTypes { get; } = ["image/jpeg", "image/png"];

    /// <summary>Tamanho máximo do arquivo da foto (P4: 10 MB).</summary>
    public const long PictureMaxBytes = 10L * 1024 * 1024;

    /// <summary>Menor lado mínimo da foto (P4: 500 × 500 px; menor fica como está).</summary>
    public const int PictureMinSidePx = 500;

    /// <summary>Lado recomendado da foto (P4: 1200 × 1200).</summary>
    public const int PictureRecommendedSidePx = 1200;

    /// <summary>Fotos por anúncio quando a categoria não diz (regra do ERP, o mesmo padrão da MKT-06c); a categoria traz <c>max_pictures_per_item</c>.</summary>
    public const int DefaultMaxPictures = 6;

    /// <summary>Tipos de anúncio que exigem foto (P6: <c>gold_special</c>, validação 173); o Premium não é dito: a confirmar.</summary>
    public static IReadOnlyList<string> PictureRequiredListingTypes { get; } = ["gold_special"];

    /// <summary>Sugestões pedidas ao preditor (P2: <c>limit</c> de 1 a 8, padrão 4; o canal recomenda 3).</summary>
    public const int PredictSuggestions = 3;

    /// <summary>Teto do <c>limit</c> do preditor (P2).</summary>
    public const int PredictLimitMax = 8;

    /// <summary>Tamanho do título mandado ao preditor (regra do ERP: o título vai cortado e sem caractere de controle).</summary>
    public const int PredictTitleMax = 200;

    /// <summary>Prazo de fabricação máximo, em dias (P13: de 0 a 60).</summary>
    public const int ManufacturingDaysMax = 60;

    /// <summary>Garantia mínima do recondicionado, em dias (P1: 90 dias ou mais).</summary>
    public const int RefurbishedMinWarrantyDays = 90;

    /// <summary>Tamanho do valor de atributo (P3 e P6: <c>value_max_length</c>, 255 nos casos citados).</summary>
    public const int AttributeValueMax = 255;

    /// <summary>Termos que fazem o anúncio ser moderado quando estão no título (P1: "estoque").</summary>
    public static IReadOnlyList<string> TitleForbiddenTerms { get; } = ["estoque"];

    /// <summary>Tamanho máximo da descrição: não documentado (P5). Valor inicial prudente.</summary>
    public const int DescriptionMax = 5000;

    /// <summary>Publicações por dia e por conta: não encontrado na leitura pública. Vale o teto da MKT-06g (padrão 200 por dia por conta, parâmetro da conta).</summary>
    public const int PublicationsPerDay = 200;

    /// <summary>Etiqueta do vendedor no modelo novo (P12: em <c>GET /users/{id}</c>).</summary>
    public const string UserProductSellerTag = "user_product_seller";

    /// <summary>Teto de texto de mensagem do canal (regra do ERP; o núcleo corta de novo).</summary>
    public const int MessageMax = 500;

    /// <summary>Teto do corpo das leituras de categoria e atributos (regra do ERP: uma categoria com centenas de atributos e valores cabe com folga).</summary>
    public const int MaxCategoryResponseBytes = 2 * 1024 * 1024;

    /// <summary>Profundidade máxima do JSON de categoria e atributos (regra do ERP, com folga).</summary>
    public const int CategoryJsonDepth = 32;

    /// <summary>Nós lidos de uma lista da árvore (raiz, filhos, caminho), no máximo (regra do ERP).</summary>
    public const int MaxTreeNodes = 500;

    /// <summary>Atributos lidos de uma resposta, no máximo (regra do ERP: o núcleo grava até 400 e registra o corte).</summary>
    public const int MaxAttributesRead = 1000;

    /// <summary>Chamadas da leitura de atributos de uma categoria: os atributos e as condições de venda (regra do ERP sobre P1 e P3).</summary>
    public const int CategoryAttributesCalls = 2;

    /// <summary>Chamadas da gravação da descrição, no máximo: o <c>POST</c> e, se a descrição já existe, o <c>PUT</c> (P5).</summary>
    public const int SetDescriptionCalls = 2;

    /// <summary>A tabela de configuração: um item por número usado pelo conector, com a fonte e a data.</summary>
    public static IReadOnlyList<MercadoLivreLimit> Table { get; } =
    [
        new(nameof(ConnectorLimits.AccessLifetime), "21600 segundos (6 horas)", F1, ReadOn),
        new("RefreshLifetime", "6 meses (usado como 180 dias); renovação de uso único, só a última vale", F1, ReadOn),
        new(nameof(ConnectorLimits.MaxAccessLifetime), "12 horas (o dobro do documentado)", Erp + ", sobre " + F1, ReadOn),
        new(nameof(ConnectorLimits.MaxRefreshLifetime), "190 dias (6 meses com folga)", Erp + ", sobre " + F1, ReadOn),
        new(nameof(ConnectorLimits.NoticeAnswerDeadline), "500 milissegundos", F2, ReadOn),
        new(nameof(ConnectorLimits.MissedNoticeWindow), "2 dias", F2, ReadOn),
        new(nameof(ConnectorLimits.BatchSize), "20 por chamada (formato antigo, /items?ids=); o lote novo, /items/bulk?ids=, sem tamanho publicado: usa os mesmos 20 (" + ToConfirm + "); também é o tamanho da página da busca", F5 + "; " + ToConfirm, ReadOn),
        new(nameof(ConnectorLimits.CallsPerMinutePerAccount), "60 por minuto (valor inicial prudente)", NotDocumented, ReadOn),
        new(nameof(ConnectorLimits.CallsPerMinutePerApp), "600 por minuto (valor inicial prudente)", NotDocumented, ReadOn),
        new(nameof(Scopes), Scopes, F1, ReadOn),
        new("Pkce", "S256; obrigatório depois de ativado no cadastro do aplicativo (D-23)", F1, ReadOn),
        new("RenewalMargin", "o canal sugere renovar só quando vencer; a margem é Marketplaces:Tokens:RenewalMarginMinutes", Erp + ", sobre " + F1, ReadOn),
        new("ExpiryWarning", "aviso de vencimento em Marketplaces:Tokens:ExpiryWarningDays, contado da validade da renovação", Erp + ", sobre " + F1, ReadOn),
        new(nameof(CallTimeout), "20 segundos (menor que o tempo limite da renovação, 30 s, e que a trava, 120 s)", Erp, ReadOn),
        new(nameof(BrazilSite), BrazilSite, F1, ReadOn),
        new(nameof(ConnectorLimits.MissedNoticePageSize), "10 por página (limit e offset)", F2, ReadOn),
        new(nameof(MissedNoticeMaxOffset), "1000 (a lista guarda só 2 dias)", Erp + ", sobre " + F2, ReadOn),
        new(nameof(ConnectorLimits.MissedNoticeInterval), "30 minutos por aplicativo", Erp + ", sobre " + F2, ReadOn),
        new(nameof(ConnectorLimits.MissedNoticeMaxPages), "30 páginas por conferência; atingido, a próxima continua da posição guardada", Erp, ReadOn),
        new("MissedFeedsAccess", "lista do aplicativo inteiro; uma conferência por aplicativo, com o acesso do dono do aplicativo " + MissedFeedsAccessToConfirm
            + "; falha conta como tentativa e espera o intervalo; conferência desligada por padrão", F2 + "; " + MissedFeedsAccessToConfirm, ReadOn),
        new("AppAccess", "client_credentials no /oauth/token, sem token de renovação, só em memória", AppAccessToConfirm, ReadOn),
        new(nameof(TestUserLimit), "10 usuários de teste por conta; sem atividade por 60 dias, o canal remove; sem listagem depois da criação", F6, ReadOn),
        new("TestUserCreation", "POST /users/test_user com site_id MLB; resposta id, nickname, password e site_status; token de usuário do dono do aplicativo (autorização com PKCE), client_credentials "
            + TestUserTokenToConfirm, F6 + "; " + TestUserTokenToConfirm, ReadOn),
        new("NoticeTopics", "orders_v2 → pedido, items → anúncio, shipments → envio, payments → pagamento, questions → pergunta; os demais → outro (" + ToConfirm + ")", F2 + "; " + ToConfirm, ReadOn),
        new("NoticeResources", "/orders/{id}, /items/MLB{id}, /shipments/{id}, /collections/{id}, /questions/{id} (" + ToConfirm + ")", F2 + "; " + ToConfirm, ReadOn),
        new(nameof(NoticeSourcesUrl), "página da tabela de IPs de origem dos avisos (92 IPv4 em 04/12/2026); em 07/12/2026 recusava leitura automática (403): lista colada à mão na plataforma", F2, ReadOn),
        new("NoticeRetries","8 tentativas em 1 hora; depois o aviso vai para a lista de perdidos (" + ToConfirm + ")", F2 + "; " + ToConfirm, ReadOn),
        new("MissedTopics", "orders_v2, items (com site_id=MLB) e shipments, um por chamada (" + ToConfirm + ")", F2 + "; " + ToConfirm, ReadOn),

        // MKT-01c: anúncios. Formatos e códigos lidos na documentação pública, a confirmar na MKT-000b com usuário de teste.
        new("ListingSearch", "GET /users/{vendedor}/items/search?limit=…&offset=… (results, paging.total) (" + ToConfirm + ")", F5 + "; " + ToConfirm, ReadOn),
        new(nameof(SearchPageMax), "100 por página (padrão 50); o conector pede BatchSize", F5, ReadOn),
        new(nameof(ScanThreshold), "1000 anúncios: acima disso, search_type=scan com scroll_id (" + ToConfirm + ")", F5 + "; " + ToConfirm, ReadOn),
        new(nameof(ScrollLifetime), "5 minutos; vencido, a varredura recomeça do início", F5, ReadOn),
        new("ScrollRequest", "com scroll_id não se manda limit nem offset (só search_type=scan e scroll_id); o tamanho da página fica o da primeira chamada da varredura ("
            + ToConfirm + "); scroll_id vencido = 404 (" + ToConfirm + "); 400 e 403 não recomeçam", F5 + "; " + ToConfirm, ReadOn),
        new(nameof(ScanMaxRestarts), "2 recomeços por importação; passou disso, a importação é abandonada com evento de saúde", Erp + ", sobre " + F5, ReadOn),
        new(nameof(ListPageCalls), "2 chamadas por página (busca e lote), descontadas do orçamento da conta e do aplicativo antes de executar", Erp + ", sobre " + F5, ReadOn),
        new("ListingSearchOrder", "a ordem da busca por deslocamento não é documentada (" + ToConfirm
            + "): se o total muda no meio da importação, nada é marcado como removido nessa rodada", F5 + "; " + ToConfirm, ReadOn),
        new("ListingDetail", "GET /items/bulk?ids=… ({ id, status_code, body }) e GET /items/{id} na releitura (" + ToConfirm + ")", F5 + "; " + ToConfirm, ReadOn),
        new("ListingSku", "atributo SELLER_SKU e, na falta dele, seller_custom_field (" + ToConfirm + ")", F8 + "; " + ToConfirm, ReadOn),
        new("ListingStatuses", "active → ativo; paused → pausado; closed → encerrado; under_review, inactive e payment_required → em revisão; outro → em revisão com aviso na saúde (" + ToConfirm + ")", F9 + "; " + ToConfirm, ReadOn),
        new("ListingCatalog", "catalog_listing = true marca o anúncio de catálogo (" + ToConfirm + ")", F16 + "; " + ToConfirm, ReadOn),
        new("ListingChannelFulfillment", "shipping.logistic_type = fulfillment (Full) → enviado pelo canal (" + ToConfirm + ")", F13 + "; " + ToConfirm, ReadOn),
        new("ListingStockByOrigin", "etiquetas warehouse_management ou multiwarehouse → estoque por origem (" + ToConfirm + ")", F10F11 + "; " + ToConfirm, ReadOn),
        new("ListingMaxVariations", "100 por categoria (250 em Moda e outras); o teto de leitura é o da base (Marketplaces:Listings)", F8, ReadOn),
        new(nameof(MaxListingResponseBytes), "2 MiB por resposta de anúncio", Erp, ReadOn),
        new(nameof(ListingJsonDepth), "64 níveis", Erp, ReadOn),

        // MKT-01d: estoque e preço. Caminhos, campos e códigos a confirmar na documentação logada (D-01) e na homologação (MKT-01z).
        new("StockItem", "PUT /items/{id} com available_quantity (valor absoluto) no anúncio sem variação (" + ToConfirm + ")", F5 + "; " + ToConfirm, ReadOn),
        new("StockVariation", "PUT /items/{id}/variations/{variação} com available_quantity: só a variação muda; a lista inteira de variações nunca é enviada (as que faltam seriam apagadas) (" + ToConfirm + ")", F8 + "; " + ToConfirm, ReadOn),
        new("StockByOriginPath", "GET /user-products/{id}/stock devolve as localizações e o cabeçalho x-version; PUT /user-products/{id}/stock/type/seller_warehouse (locations: store_id e quantity) ou /type/selling_address (quantity), com x-version; 400 sem a versão, 409 com a versão defasada (passageiro); meli_facility (Full) não é editável (" + ToConfirm + ")", F10F11 + "; " + F17 + "; " + ToConfirm, ReadOn),
        new("StockOriginId", "store_id numérico do depósito do vendedor, escolhido na conta quando há mais de um (" + ToConfirm + ")", F10F11 + "; " + ToConfirm, ReadOn),
        new("StockByOriginReadLimit", "100 leituras por minuto de /user-products/{id}/stock", "F12 https://developers.mercadolivre.com.br/pt_br/convivencia-full-e-flex (atualizada em 15/05/2026)", ReadOn),
        new(nameof(SetStockCalls), "3 chamadas por gravação de estoque, no máximo; as não usadas voltam ao orçamento (também na falha)", Erp, ReadOn),
        new(nameof(StockReadsPerMinutePerApp), "90 leituras do estoque por origem por minuto, somadas de todas as empresas (folga sobre as 100 do canal); 429 dessa leitura adia só o pedido", Erp + " sobre F12", ReadOn),
        new("PriceItem", "PUT /items/{id} ou /items/{id}/variations/{variação} com price em reais, 2 casas (caminho padrão, Marketplaces:MercadoLivre:PricePath = item) (" + ToConfirm + ")", Benchmark + "; " + ToConfirm, ReadOn),
        new("PricesApi", "POST /items/{id}/prices/standard com amount e currency_id (Marketplaces:MercadoLivre:PricePath = prices_api); o canal anunciou a troca do campo de preço por esta API (" + ToConfirm + ")", Benchmark + "; " + ToConfirm, ReadOn),
        new("PriceRefusal", "anúncio com automatização de preço recusa a edição por API: 400/403/422 com código de causa; automat → automatização, promotion/deal/campaign → promoção, price.range/min/max → faixa, status/closed/under_review → anúncio sem edição; o resto, recusa genérica (todos estado, nunca nova tentativa) (" + ToConfirm + ")", Benchmark + "; " + ToConfirm, ReadOn),
        // MKT-01e: pedidos. Caminhos, campos e situações a confirmar na documentação logada (D-01) e na homologação (MKT-01z).
        new("OrderRead", "GET /orders/{id}: id, status, date_created, date_closed, currency_id, total_amount (só as linhas), order_items[] (item.id, item.variation_id, item.title, quantity, unit_price, full_unit_price), payments[] (status, transaction_amount, shipping_cost, total_paid_amount, coupon_amount, date_approved), shipping.id, pack_id, buyer.id, buyer.nickname, seller.id, cancel_detail (" + ToConfirm + ")", F18 + "; " + ToConfirm, ReadOn),
        new("OrderStatuses", "paid, partially_refunded e pending_cancel → pago só com os aprovados cobrindo o total (partially_refunded: o pagamento refunded conta e transaction_amount_refunded vira cancelamento parcial; pending_cancel: aviso na saúde); payment charged_back → estorno; confirmed, payment_required, payment_in_process e partially_paid → aguardando pagamento; cancelled e invalid → cancelado; outro → aguardando pagamento com aviso na saúde (" + ToConfirm + ")", F18 + "; " + ToConfirm, ReadOn),
        new("OrderDiscounts", "full_unit_price − unit_price é desconto do vendedor (vira desconto do pedido); payments[].coupon_amount: quem financia não é informado, então reduz a receita como desconto do pedido, com aviso na saúde (o repasse corrige se for do canal); campanha com subsídio do canal no unit_price: " + ToConfirm, Benchmark + "; " + ToConfirm, ReadOn),
        new("OrderPayments", "só payments[] approved e com currency_id BRL pagam; frete = o maior shipping_cost entre os aprovados (sem aprovado, shipment.shipping_option.cost), nunca a soma; rateio do frete no pacote: " + ToConfirm, F18 + "; " + ToConfirm, ReadOn),
        new("OrderPack", "GET /packs/{pack_id}: orders[].id (1 a N pedidos, 0 ou 1 envio); pack_id nulo ou só um pedido = pedido avulso; chave do espelho pack-{id}", F15 + "; " + ToConfirm, ReadOn),
        new("OrderShipment", "GET /shipments/{id}: status (ready_to_ship, shipped, not_delivered, delivered), logistic_type ou logistic.type (drop_off, xd_drop_off, cross_docking, xd_same_day, self_service, fulfillment) ou mode (me1, custom, not_specified), shipping_option.estimated_handling_limit.date ou lead_time.estimated_handling_limit.date (" + ToConfirm + ")", F13 + "; " + ToConfirm, ReadOn),
        new("OrderBilling", "GET /orders/{id}/billing_info: billing_info.doc_type, doc_number e additional_info[] (FIRST_NAME, LAST_NAME, BUSINESS_NAME, STREET_NAME, STREET_NUMBER, COMMENT, NEIGHBORHOOD, CITY_NAME, STATE_CODE ou STATE_NAME, ZIP_CODE); telefone, e-mail e o resto nunca são lidos; máscara e retenção: " + NotDocumented + " (" + ToConfirm + ")", Benchmark + "; " + ToConfirm, ReadOn),
        new("OrderSearch", "GET /orders/search?seller={vendedor}&order.date_last_updated.from={desde}[&order.date_created.from={piso}]&sort=date_asc&limit=…&offset=… (results[].id, results[].date_created, paging.total); no teto de deslocamento, o piso de criação vai para o último lido (" + ToConfirm + ")", F18 + "; " + ToConfirm, ReadOn),
        new(nameof(OrderSearchPageSize), "50 pedidos por página (exemplo da página; o máximo não é publicado)", F18, ReadOn),
        new(nameof(OrderSearchMaxOffset), "10000 (" + NotDocumented + ")", Erp, ReadOn),
        new(nameof(GetOrderCalls), "4 chamadas por releitura (pedido, carrinho, envio e faturamento), descontadas antes; cada membro do carrinho é 1 chamada (só o pedido), cobrada depois", Erp, ReadOn),
        new(nameof(MaxOrderResponseBytes), "1 MiB por resposta de pedido", Erp, ReadOn),
        new("OrderPanel", "https://www.mercadolivre.com.br/vendas/{order}/detalhe (" + ToConfirm + ")", Benchmark + "; " + ToConfirm, ReadOn),
        // MKT-01h: tarifas do pedido e relatório de liberações do Mercado Pago. Caminhos, campos, tipos e layouts lidos na documentação pública, a confirmar na MKT-000b.
        new("OrderFees", "GET /orders/{id}: order_items[].sale_fee = tarifa de venda POR UNIDADE (× quantity), ligada à linha (anúncio e variação) → Comissão; a parte fixa vem dentro dela (o pedido não a separa); payments[].money_release_date (aprovados, BRL) = data prevista do repasse, só quando todos a informam (" + PayoutToConfirm + ")", F18 + "; " + PayoutToConfirm, ReadOn),
        new("ShipmentCosts", "GET /shipments/{id}/costs: senders[] do vendedor (user_id), cost = custo do vendedor DEPOIS dos descontos; discounts[].type (loyal, mandatory, promotion) e promoted_amount = crédito do frete; tipo fora da lista → Outras tarifas com alerta; no carrinho o envio é um só e entra uma vez (" + PayoutToConfirm + ")", F13 + "; " + PayoutToConfirm, ReadOn),
        new(nameof(GetOrderFeesCalls), "2 chamadas por leitura de tarifas (pedido e custos do envio), descontadas antes; cada pedido a mais do carrinho é cobrado depois", Erp, ReadOn),
        new("PayoutAccess", "o acesso (token) da conta do Mercado Livre alcança a API de relatórios do Mercado Pago? Desligado por padrão (Marketplaces:MercadoLivre:PayoutReportByApi = false): sem ele vale o arquivo enviado por pessoa; o host api.mercadopago.com só entra na lista com ele ligado (" + PayoutToConfirm + ")", PayoutToConfirm, ReadOn),
        new("PayoutReportApi", "POST /v1/account/release_report {begin_date, end_date} gera; GET /v1/account/release_report/list (begin_date, end_date, file_name) acompanha; GET /v1/account/release_report/{file_name} baixa o CSV; 403 = o acesso não alcança o relatório; 404 no download = ainda gerando (" + PayoutToConfirm + ")", Benchmark + "; " + PayoutToConfirm, ReadOn),
        new(nameof(PayoutReportCalls), "2 chamadas por passo do relatório (lista + pedido ou lista + download); o passo seguinte volta pela fila depois de Marketplaces:Payouts:ReportPollMinutes, até ReportMaxPolls voltas", Erp, ReadOn),
        new("PayoutReportLayout", "CSV com cabeçalho, vírgula ou ponto e vírgula, UTF-8; obrigatórias DATE, SOURCE_ID, RECORD_TYPE, DESCRIPTION, NET_CREDIT_AMOUNT, NET_DEBIT_AMOUNT, GROSS_AMOUNT; opcionais MP_FEE_AMOUNT, FINANCING_FEE_AMOUNT, SHIPPING_FEE_AMOUNT, TAXES_AMOUNT, COUPON_AMOUNT, ORDER_ID, PACK_ID, CURRENCY; colunas do comprador (PAYER_*) nunca lidas; sem coluna do vendedor (a conta é conferida pelos pedidos) (" + PayoutToConfirm + ")", Benchmark + "; " + PayoutToConfirm, ReadOn),
        new("PayoutReportRows", "RECORD_TYPE initial_available_balance pulado, total = total declarado; DESCRIPTION payment → liberação do pedido (MP_FEE = comissão; FINANCING_FEE = antecipação/parcelamento, SHIPPING_FEE = frete do vendedor, TAXES = impostos retidos e COUPON = outras tarifas, cada uma à parte), refund → estorno, chargeback → contestação, payout/withdrawal → saque, shipping, fee_release_in_advance, installment_fee e tax_withholding → tarifa à parte; o resto → ajuste com sinal; DATE = data de disponibilidade do dinheiro, sem fuso = UTC−3 (" + PayoutToConfirm + ")", Benchmark + "; " + PayoutToConfirm, ReadOn),
        new("PayoutReportPage", "https://www.mercadopago.com.br/balance/reports/release (" + PayoutToConfirm + ")", Benchmark + "; " + PayoutToConfirm, ReadOn),

        // MKT-01i: reclamações e devoluções. Caminhos, campos, tipos, situações e motivos a confirmar na MKT-000b (D-01) e na homologação (MKT-01z).
        new(nameof(ConnectorLimits.IncidentWindow), "60 dias depois do pagamento; pedido com ocorrência aberta segue sendo relido (" + ToConfirm + ")", Erp + ", sobre " + PostSale, ReadOn),
        new(nameof(ConnectorLimits.IncidentSweepInterval), "4 horas entre as voltas da varredura de ocorrências; até 100 pedidos por conta a cada 30 minutos", Erp, ReadOn),
        new("IncidentSearch", "GET /post-purchase/v1/claims/search?resource=order&resource_id={pedido}&limit=30: data[] (id, resource_id, type, stage, status, reason_id, date_created, last_updated, resolution.reason, resolution.date_created, related_entities[], players[].role, players[].user_id, players[].available_actions[].due_date e mandatory); 403 = pedido de outra conta (" + ToConfirm + ")", PostSale + "; " + ToConfirm, ReadOn),
        new("IncidentTypes", "mediations, fulfillment, ml_case, change, service, cancel_purchase e cancel_sale → reclamação; return(s) ou related_entities com return → devolução; stage dispute → mediação; opened → aberta, closed → fechada; tipo ou situação desconhecidos → reclamação aberta com motivo other e aviso na Saúde (" + ToConfirm + ")", PostSale + "; " + ToConfirm, ReadOn),
        new("IncidentReturn", "GET /post-purchase/v2/claims/{id}/returns: status (pending, label_generated, shipped, delivered, not_delivered, cancelled, expired, failed, closed) e shipments[].destination.name (warehouse = depósito do canal); até 5 leituras por pedido, cobradas depois (" + ToConfirm + ")", PostSale + "; " + ToConfirm, ReadOn),
        new("IncidentReasons", "reason_id pelo prefixo: PNR → produto não recebido, PDD → produto diferente ou com defeito, CS → cancelamento da compra; o resto, o código (" + ToConfirm + ")", PostSale + "; " + ToConfirm, ReadOn),
        new("IncidentAmount", "a reclamação não traz o valor em disputa: a ocorrência entra sem valor e o dinheiro aparece no repasse (" + ToConfirm + ")", PostSale + "; " + ToConfirm, ReadOn),
        new("IncidentNotice", "tópico de aviso de reclamações sem fonte (benchmark §6): não assinado; a varredura é o caminho (" + ToConfirm + ")", Benchmark + "; " + ToConfirm, ReadOn),
        // MKT-01f: nota do pedido. Caminho, situações, campos e códigos A confirmar na MKT-000b (D-01) e na homologação (MKT-01z); entrega desligada por padrão.
        new("InvoicePath", "POST " + InvoicePathTemplate + " com o XML no corpo (application/xml); GET no mesmo caminho devolve a nota do envio (fiscal_key) (" + InvoiceToConfirm + ")", F14 + "; " + InvoiceToConfirm, ReadOn),
        new("InvoiceShipment", "ready_to_ship com substatus invoice_pending espera o XML; nas logísticas drop_off, xd_drop_off, cross_docking e xd_same_day; fulfillment (Full), self_service, custom e not_specified não recebem nota pelo sistema; outra logística ou nenhuma é desconhecida; pending e handling ainda não aceitam; shipped, delivered, not_delivered e cancelled: não precisa", F14 + "; " + InvoiceToConfirm, ReadOn),
        new("InvoiceAcceptance", "sem sinal documentado de aceitação: resposta 2xx do envio conta como aceita (status pending ou processing, aguardando); na releitura, envio que saiu de invoice_pending conta como aceito e invoice_rejected como recusado (o envio recusado recebe a nota corrigida, e a conferência nunca o dá por aceito); logística ou situação fora das conhecidas avisa na Saúde e espera (" + InvoiceToConfirm + ")", InvoiceToConfirm, ReadOn),
        new("InvoiceErrors", "error e cause[].code: invalid_xml/invalid_file/invalid_invoice/invalid_fiscal_document → arquivo inválido; invalid_issuer/issuer_mismatch/invalid_seller_document → emitente; invalid_amount/amount_mismatch → valor; invalid_receiver/receiver_mismatch/invalid_buyer_document → destinatário; 409 ou invoice_already_exists/already_exists/duplicated_invoice → já existe, conferido pela chave da nota do envio (a tabela de recusas vem antes do 409); invalid_shipment_status/shipment_not_ready/invoice_not_allowed → envio ainda não aceita; o resto, \"O canal recusou a nota\" com o código na Saúde (" + InvoiceToConfirm + ")", InvoiceToConfirm, ReadOn),
        new("InvoicePack", "carrinho: GET /packs/{id} (orders[], shipment.id) e até " + InvoicePackOrderReads + " pedidos; um envio só recebe uma nota; mais de um envio: a pessoa envia no canal", F15 + "; " + InvoiceToConfirm, ReadOn),
        new(nameof(MaxInvoiceXmlBytes), "2 MiB por XML (o mesmo teto do XML do lojista)", Erp, ReadOn),
        new(nameof(SendInvoiceCalls), SendInvoiceCalls + " chamadas por entrega, no máximo; as não usadas voltam ao orçamento", Erp, ReadOn),
        new(nameof(ConnectorLimits.InvoiceNotReadyWait), "1 hora entre as tentativas com o envio em preparação; " + InvoiceNotReadyMaxWaits + " esperas, depois \"Nota não entregue ao canal\"", Erp, ReadOn),
        new(nameof(ConnectorLimits.InvoiceNotReadyMaxWaits), InvoiceNotReadyMaxWaits + " esperas com o envio em preparação (48 horas, a 1 hora cada)", Erp, ReadOn),
        new(nameof(ConnectorLimits.InvoiceAcceptanceWait), "2 horas para o canal aceitar a nota entregue antes do alerta; prazo da NF-e no canal " + NotDocumented + " (DC-e: 3 dias corridos)", Erp + ", sobre " + F14, ReadOn),
        new("RateLimitScope", "429 é principalmente por aplicativo (Client ID): a fila pausa o aplicativo; sem cabeçalho de espera documentado. Exceção: 429 de /user-products/*/stock tem limite próprio e adia só o pedido", F3, ReadOn),

        // MKT-06h1: publicar anúncio, leitura e preparo. Números da leitura pública de 12/12/2026 (08-achados, P1 a P13); caminhos e campos a confirmar na MKT-06z.
        new(nameof(PictureContentTypes), "image/jpeg e image/png (JPG, JPEG e PNG; WebP não aparece); outro tipo é recusado antes da chamada", P4, PublishReadOn),
        new(nameof(PictureMaxBytes), "10 MB por foto", P4, PublishReadOn),
        new(nameof(PictureMinSidePx), "500 px no menor lado (menor fica como está, não é ampliada)", P4, PublishReadOn),
        new(nameof(PictureRecommendedSidePx), "1200 px (acima de 1920 é reduzida)", P4, PublishReadOn),
        new(nameof(DefaultMaxPictures), "6 fotos quando a categoria não diz; a categoria traz max_pictures_per_item e max_pictures_per_item_var", Erp + ", sobre " + P4, PublishReadOn),
        new(nameof(PictureRequiredListingTypes), "gold_special exige foto (validação 173); gold_pro " + PublishToConfirm, P6 + "; " + PublishToConfirm, PublishReadOn),
        new(nameof(PredictSuggestions), "3 sugestões (limit de 1 a 8, padrão 4; o canal recomenda 3)", P2, PublishReadOn),
        new(nameof(PredictTitleMax), "200 caracteres, sem caractere de controle", Erp, PublishReadOn),
        new(nameof(ManufacturingDaysMax), "de 0 a 60 dias (MANUFACTURING_TIME, inteiro); 0 = pronto para despachar; ausente bloqueia a publicação no ME2", P13, PublishReadOn),
        new(nameof(RefurbishedMinWarrantyDays), "90 dias ou mais de garantia para recondicionado", P1, PublishReadOn),
        new(nameof(AttributeValueMax), "255 caracteres (value_max_length nos casos citados)", P3 + "; " + P6, PublishReadOn),
        new("PackageUnits", "SELLER_PACKAGE_HEIGHT, _WIDTH e _LENGTH em cm e SELLER_PACKAGE_WEIGHT em gramas inteiros, como texto numérico sem unidade; exigidos no ME2 mesmo sem a etiqueta required", P3 + "; " + P13, PublishReadOn),
        new(nameof(TitleForbiddenTerms), "\"estoque\" no título faz o anúncio ser moderado", P1, PublishReadOn),
        new(nameof(DescriptionMax), "5000 caracteres (valor inicial prudente); só texto simples (plain_text), quebra com \\n", NotDocumented + "; " + P5, PublishReadOn),
        new(nameof(PublicationsPerDay), "200 por dia por conta, o teto da MKT-06g (parâmetro da conta); o canal não publica o seu", NotDocumented, PublishReadOn),
        new("PublishProfileTag", "user_product_seller em GET /users/{id}: modelo novo (um anúncio por variação, título do canal); sem a etiqueta ou sem a lista, modelo antigo (" + PublishToConfirm + ")", P12 + "; " + PublishToConfirm, PublishReadOn),
        new("CategoryRead", "GET /sites/MLB/categories (raiz), GET /categories/{id} (path_from_root, children_categories, settings: listing_allowed, status, max_title_length, max_pictures_per_item, max_pictures_per_item_var, max_variations_allowed, item_conditions) com o acesso do aplicativo; só de catálogo pelas etiquetas catalog_only_restricted e opt_obey; migração sem campo documentado (" + PublishToConfirm + ")", P1 + "; " + P2 + "; " + PublishToConfirm, PublishReadOn),
        new("CategoryAttributesRead", "GET /categories/{id}/attributes e GET /categories/{id}/sale_terms (WARRANTY_TYPE, WARRANTY_TIME, MANUFACTURING_TIME), duas chamadas reservadas da cota do aplicativo; value_type string, number, number_unit, list e boolean; read_only fica fora (" + PublishToConfirm + ")", P1 + "; " + P3 + "; " + PublishToConfirm, PublishReadOn),
        new("CategoryIdForms", "categoria ^MLB[0-9]{1,12}$ e atributo ^[A-Z0-9_]{1,40}$; fora da forma, descartado e contado", Erp, PublishReadOn),
        new("ConditionValues", "ITEM_CONDITION: 2230284 novo, 2230581 usado, 2230582 recondicionado (" + PublishToConfirm + "; sem casamento, a pessoa escolhe na lista)", P1 + "; " + PublishToConfirm, PublishReadOn),
        new("SaleTermUnits", "WARRANTY_TIME em meses e MANUFACTURING_TIME em dias (" + PublishToConfirm + ")", P1 + "; " + P13 + "; " + PublishToConfirm, PublishReadOn),
        new("PredictRead", "GET /sites/MLB/domain_discovery/search?limit=3&q={título} com o token da conta: category_id e category_name; o caminho vem do cache", P2, PublishReadOn),
        new("AvailableListingTypes", "GET /users/{id}/available_listing_types?category_id= com o token da conta, nunca pelo cache comum: gold_special = Clássico, gold_pro = Premium, free = Grátis; outro tipo não é oferecido", P10, PublishReadOn),
        new("ConditionalRead", "POST /categories/{id}/attributes/conditional com os atributos da ficha; required_attributes não preenchidos viram pendência (" + PublishToConfirm + ")", P3 + "; " + PublishToConfirm, PublishReadOn),
        new("PictureUpload", "POST /pictures/items/upload (multipart, campo file, só bytes): só o id; as URLs devolvidas são descartadas; nunca por source (" + PublishToConfirm + " a forma do id)", P4 + "; " + PublishToConfirm, PublishReadOn),
        new("DescriptionWrite", "POST /items/{id}/description com plain_text; PUT quando já existe (recusa com código de \"já existe\", " + PublishToConfirm + ")", P5 + "; " + PublishToConfirm, PublishReadOn),
        new(nameof(CategoryAttributesCalls), "2 chamadas por leitura de atributos (atributos e condições de venda), reservadas da cota do aplicativo; o que não é usado volta", Erp, PublishReadOn),
        new(nameof(SetDescriptionCalls), "2 chamadas por gravação da descrição, no máximo (POST e, se já existe, PUT); o que não é usado volta ao orçamento", Erp + ", sobre " + P5, PublishReadOn),
        new(nameof(MaxCategoryResponseBytes), "2 MiB por resposta de categoria ou atributos", Erp, PublishReadOn),
    ];

    // ---- publicar anúncio: escrita (MKT-06h2). Fontes P1 a P13 do 08-achados e P14 ("Custos por vender", lida em 17/12/2026); a MKT-06z confere.

    /// <summary>Data da transcrição da escrita da publicação (e da leitura da página "Custos por vender").</summary>
    public const string PublishWriteReadOn = "17/12/2026";

    private const string P7 = "P7 https://developers.mercadolivre.com.br/pt_br/validador-de-publicacoes (atualizada em 30/12/2025)";
    private const string P8 = "P8 https://developers.mercadolivre.com.br/pt_br/produto-sincronizacao-de-publicacoes (atualizada em 21/10/2026)";
    private const string P9 = "P9 https://developers.mercadolivre.com.br/pt_br/gerenciar-moderacoes (atualizada em 30/12/2025)";
    private const string P11 = "P11 https://developers.mercadolivre.com.br/pt_br/user-products (atualizada em 17/06/2026)";
    private const string P14 = "P14 https://developers.mercadolivre.com.br/pt_br/comissao-por-vender (Custos por vender, atualizada em 03/09/2026)";
    private const string F5Search = "F5 (07-achados §5)";

    /// <summary>Conferência da ficha: os obrigatórios condicionais e <c>POST /items/validate</c> (duas chamadas).</summary>
    public const int ValidateListingCalls = 2;

    /// <summary>Procura por SKU: <c>seller_sku=</c>, <c>sku=</c> (anúncios antigos) e o lote dos achados.</summary>
    public const int FindListingsCalls = 3;

    /// <summary>Revisão: a situação do anúncio e, quando o canal pede correção, esconde ou encerra, o motivo.</summary>
    public const int GetModerationCalls = 2;

    /// <summary>Edição: a leitura do anúncio, o <c>PUT /items</c>, a troca do tipo e a descrição (<c>PUT</c> e, se não existe, <c>POST</c>).</summary>
    public const int UpdateListingCalls = 5;

    /// <summary>Situação: reativar relê antes (encerrado não volta); pausar e encerrar fazem só o <c>PUT</c>.</summary>
    public const int SetListingStatusCalls = 2;

    /// <summary>Variações por anúncio no modelo antigo (100; 250 em algumas categorias, lidas de <c>max_variations_allowed</c>).</summary>
    public const int MaxVariationsPerListing = 100;

    /// <summary>Custo de vender: uma chamada para todos os tipos.</summary>
    public const int EstimateFeesCalls = 1;

    /// <summary>Tolerância de relógio entre o ERP e o canal na data de criação dos achados (a mesma do núcleo).</summary>
    public static readonly TimeSpan SearchClockSkew = TimeSpan.FromMinutes(2);

    /// <summary>Teto de anúncios lidos no lote dos achados (o lote do canal aceita 20 ids).</summary>
    public const int SearchMatchesMax = 20;

    /// <summary>Tamanho da página da procura por SKU.</summary>
    public const int SearchSkuLimit = 50;

    /// <summary>As linhas da escrita da publicação (MKT-06h2), à parte da tabela da 06h1.</summary>
    public static IReadOnlyList<MercadoLivreLimit> PublishWriteTable { get; } =
    [
        new("ListingValidate", "POST /items/validate com o corpo da criação: 204 sem causa; 400 com cause[] (cause_id, type error → pendência, warning → atenção, code, references, message); causas 101, 109, 126, 129, 147, 154, 173, 201, 204, 369, 372, 382 e 394 com mensagem do ERP em PT-BR (" + PublishToConfirm + " se consome a mesma cota)", P6 + "; " + P7, PublishWriteReadOn),
        new("ListingCreate", "POST /items: title (modelo antigo) ou family_name (modelo novo, sem title nem variations[]), category_id, price com 2 casas, currency_id BRL, available_quantity, buying_mode buy_it_now, listing_type_id, pictures [{id}], attributes (SELLER_SKU, ITEM_CONDITION, embalagem), sale_terms (WARRANTY_TIME, MANUFACTURING_TIME) e variations[] (attribute_combinations, price, available_quantity, picture_ids, SELLER_SKU); a descrição vai depois", P1 + "; " + P11 + "; " + P12, PublishWriteReadOn),
        new("ListingCreateUncertain", "sem resposta certa (tempo esgotado, conexão caída, 5xx, 409, resposta fora da forma ou de outro vendedor) a criação é incerta: o conector devolve passageira e nunca repete; o núcleo procura pelo SKU", Erp + ", sobre " + P13, PublishWriteReadOn),
        new("ListingShapeRefusal", "vendedor com user_product_seller recebe 400 no modelo antigo: só as causas com código de formato (item.user_product.not_allowed, item.user_product.required, item.family_name.required, item.family_name.missing, item.family_name.not_allowed) → formato da conta mudou; outra causa que cite family_name ou user_product segue a mensagem dela (" + PublishToConfirm + ")", P12 + "; " + PublishToConfirm, PublishWriteReadOn),
        new("ListingSearchSku", "GET /users/{vendedor}/items/search?seller_sku=…&limit=50 e ?sku=… (anúncios antigos), e GET /items/bulk?ids=… (até 20, do mais novo ao mais antigo pelo número do anúncio antes do corte): só do vendedor, com date_created desde o início da tentativa (2 minutos de tolerância); anúncio com variações sem SELLER_SKU no pai vale pelo SKU da variação (" + PublishToConfirm + " a ordenação da busca e o SKU no pai)", F5Search + "; " + P1, PublishWriteReadOn),
        new("ListingSubStatus", "under_review: warning → ativo com correção pendente; waiting_for_patch e held → em revisão; pending_documentation → em revisão com documentação pedida; forbidden → encerrado sem volta; paused com picture_downloading_pending → em revisão; moderation_penalty mantém a situação; closed com moderation_penalty → encerrado pelo canal", P8 + "; " + P9, PublishWriteReadOn),
        new("ListingModeration", "GET /moderations/last_moderation/{id}-ITM: lista com wordings (REASON, REMEDY) e evidences[].section_name (pictures, category, title, ...); removido sem volta traz só REASON; 404 = sem revisão ativa", P9, PublishWriteReadOn),
        new("ListingQualityTags", "poor_quality_picture e poor_quality_thumbnail → fotos de baixa qualidade; incomplete_technical_specs → ficha técnica incompleta (atenção, sem mudar a situação)", P1 + "; " + P3 + "; " + P9, PublishWriteReadOn),
        new("ListingFees", "GET /sites/MLB/listing_prices?price=…&currency_id=BRL&category_id=… com o token da conta: lista por listing_type_id com sale_fee_amount (custo por vender, por unidade) e currency_id; sem logistic_type e shipping_mode a parte fixa pode não coincidir com a cobrada (estimativa, nunca lançamento)", P14, PublishWriteReadOn),
        new("ListingEdit", "PUT /items/{id} só com o que mudou (title, ou family_name no modelo novo; pictures [{id}] na ordem nova; attributes e sale_terms), nunca price (vai pela API de preços); POST /items/{id}/listing_type troca o tipo uma vez; PUT /items/{id}/description (POST se ainda não existe); 200 com aviso de campo ignorado → recusa daquele campo (" + PublishToConfirm + " o formato do aviso)", P5 + "; " + P8 + "; " + P10 + "; " + PublishToConfirm, PublishWriteReadOn),
        new("ListingEditLocks", "título não muda com vendas (sold_quantity > 0); tipo de anúncio troca uma vez (a leitura não diz se já trocou: a recusa do canal vem com o motivo); no modelo novo o título é do canal e o editável é o family_name; a edição é replicada a todos os anúncios do mesmo User Product", P8 + "; " + P11 + "; " + P12, PublishWriteReadOn),
        new("ListingStatusWrite", "PUT /items/{id} com status paused, active ou closed; reativar sem estoque fica pausado (out_of_stock) sem erro; closed é definitivo (reativar encerrado é recusado antes da chamada); 403 numa escrita (edição ou situação) é recusa, nunca anúncio removido; 200 com resposta fora da forma é passageira (a fila repete)", P8, PublishWriteReadOn),
        new(nameof(ValidateListingCalls), "2 chamadas: obrigatórios condicionais e validação", Erp, PublishWriteReadOn),
        new(nameof(FindListingsCalls), "3 chamadas: as duas buscas e o lote", Erp, PublishWriteReadOn),
        new(nameof(GetModerationCalls), "2 chamadas: o anúncio e o motivo", Erp, PublishWriteReadOn),
        new(nameof(UpdateListingCalls), "5 chamadas no máximo: leitura, PUT, tipo e descrição (PUT e POST)", Erp, PublishWriteReadOn),
        new(nameof(SetListingStatusCalls), "2 chamadas no máximo (reativar relê)", Erp, PublishWriteReadOn),
    ];

    /// <summary>Os limites que o núcleo lê (<see cref="IMarketplaceConnector.Limits"/>).</summary>
    public static ConnectorLimits Defaults { get; } = new(
        CallsPerMinutePerAccount,
        CallsPerMinutePerApp,
        AccessLifetime,
        NoticeAnswerDeadline,
        MissedNoticeWindow,
        BatchSize,
        "Tabela de configuração da MKT-000 (docs/integracoes/marketplaces/07-achados-mercado-livre.md), lida em " + ReadOn + "; fonte de cada número em MercadoLivreLimits.Table")
    {
        MaxAccessLifetime = MaxAccessLifetime,
        MaxRefreshLifetime = MaxRefreshLifetime,
        MissedNoticePageSize = MissedNoticePageSize,
        MissedNoticeInterval = MissedNoticeInterval,
        MissedNoticeMaxPages = MissedNoticeMaxPages,
        NoticeSourcesUrl = NoticeSourcesUrl,
        TestUserLimit = TestUserLimit,
        IncidentWindow = IncidentWindow,
        IncidentSweepInterval = IncidentSweepInterval,
        InvoiceNotReadyWait = InvoiceNotReadyWait,
        InvoiceNotReadyMaxWaits = InvoiceNotReadyMaxWaits,
        InvoiceAcceptanceWait = InvoiceAcceptanceWait,
    };
}
