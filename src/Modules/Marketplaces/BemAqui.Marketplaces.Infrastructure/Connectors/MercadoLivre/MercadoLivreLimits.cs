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
    private const string Erp = "regra do ERP (não é número do canal)";

    /// <summary>Validade do acesso: 21600 segundos ("expirará após 6 horas"). O que vale é o <c>expires_in</c> da resposta.</summary>
    public static readonly TimeSpan AccessLifetime = TimeSpan.FromSeconds(21600);

    /// <summary>Validade da renovação: 6 meses. A resposta não a informa; 180 dias é o lado seguro (o aviso de vencimento chega antes).</summary>
    public static readonly TimeSpan RefreshLifetime = TimeSpan.FromDays(180);

    /// <summary>Teto aceito para a validade do acesso na resposta: o dobro do documentado (acima disso a resposta é recusada).</summary>
    public static readonly TimeSpan MaxAccessLifetime = TimeSpan.FromHours(12);

    /// <summary>Teto aceito para a validade da renovação: 6 meses com folga.</summary>
    public static readonly TimeSpan MaxRefreshLifetime = TimeSpan.FromDays(190);

    /// <summary>Prazo de resposta ao aviso: HTTP 200 em até 500 ms.</summary>
    public static readonly TimeSpan NoticeAnswerDeadline = TimeSpan.FromMilliseconds(500);

    /// <summary>Permanência dos avisos perdidos: 2 dias.</summary>
    public static readonly TimeSpan MissedNoticeWindow = TimeSpan.FromDays(2);

    /// <summary>Avisos perdidos por página (F2: padrão de 10, com <c>limit</c> e <c>offset</c>). O teto do <c>limit</c> não é publicado: fica no padrão.</summary>
    public const int MissedNoticePageSize = 10;

    /// <summary>Teto do deslocamento na lista de perdidos (regra do ERP: a lista guarda só 2 dias; acima disso a leitura passa para o próximo tópico).</summary>
    public const int MissedNoticeMaxOffset = 1000;

    /// <summary>
    /// Intervalo da conferência dos perdidos por conta (regra do ERP, bem dentro dos 2 dias de permanência). Recusa permanente do canal (4xx) conta como
    /// tentativa e também espera o intervalo (revisão de segurança M2).
    /// </summary>
    public static readonly TimeSpan MissedNoticeInterval = TimeSpan.FromMinutes(30);

    /// <summary>
    /// Teto de páginas por conferência (regra do ERP), sem gastar o orçamento da conta. Atingido, a posição fica guardada e a próxima conferência continua dali
    /// (revisão de segurança M1): todos os tópicos acabam lidos.
    /// </summary>
    public const int MissedNoticeMaxPages = 30;

    /// <summary>
    /// Quem pode ler <c>/missed_feeds</c> (a lista é do aplicativo inteiro): se o token do vendedor basta ou se é preciso o do dono do aplicativo. A confirmar na
    /// MKT-000b com usuário de teste; até lá a conferência fica desligada por padrão (<c>Marketplaces:Queue:MissedNoticesEnabled</c>) e a recusa 4xx conta como
    /// tentativa (revisão de segurança M1 e M2).
    /// </summary>
    public const string MissedFeedsAccessToConfirm = "a confirmar (MKT-000b)";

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

    /// <summary>A tabela de configuração: um item por número usado pelo conector, com a fonte e a data.</summary>
    public static IReadOnlyList<MercadoLivreLimit> Table { get; } =
    [
        new(nameof(ConnectorLimits.AccessLifetime), "21600 segundos (6 horas)", F1, ReadOn),
        new("RefreshLifetime", "6 meses (usado como 180 dias); renovação de uso único, só a última vale", F1, ReadOn),
        new(nameof(ConnectorLimits.MaxAccessLifetime), "12 horas (o dobro do documentado)", Erp + ", sobre " + F1, ReadOn),
        new(nameof(ConnectorLimits.MaxRefreshLifetime), "190 dias (6 meses com folga)", Erp + ", sobre " + F1, ReadOn),
        new(nameof(ConnectorLimits.NoticeAnswerDeadline), "500 milissegundos", F2, ReadOn),
        new(nameof(ConnectorLimits.MissedNoticeWindow), "2 dias", F2, ReadOn),
        new(nameof(ConnectorLimits.BatchSize), "20 por chamada", F5, ReadOn),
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
        new(nameof(ConnectorLimits.MissedNoticeInterval), "30 minutos por conta", Erp + ", sobre " + F2, ReadOn),
        new(nameof(ConnectorLimits.MissedNoticeMaxPages), "30 páginas por conferência; atingido, a próxima continua da posição guardada", Erp, ReadOn),
        new("MissedFeedsAccess", "lista do aplicativo inteiro; leitura com o token do vendedor " + MissedFeedsAccessToConfirm
            + "; recusa 4xx conta como tentativa e espera o intervalo; conferência desligada por padrão", F2 + "; " + MissedFeedsAccessToConfirm, ReadOn),
        new("NoticeTopics", "orders_v2 → pedido, items → anúncio, shipments → envio, payments → pagamento, questions → pergunta; os demais → outro (" + ToConfirm + ")", F2 + "; " + ToConfirm, ReadOn),
        new("NoticeResources", "/orders/{id}, /items/MLB{id}, /shipments/{id}, /collections/{id}, /questions/{id} (" + ToConfirm + ")", F2 + "; " + ToConfirm, ReadOn),
        new("NoticeRetries", "8 tentativas em 1 hora; depois o aviso vai para a lista de perdidos (" + ToConfirm + ")", F2 + "; " + ToConfirm, ReadOn),
        new("MissedTopics", "orders_v2, items (com site_id=MLB) e shipments, um por chamada (" + ToConfirm + ")", F2 + "; " + ToConfirm, ReadOn),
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
    };
}
