namespace BemAqui.Marketplaces.Domain;

/// <summary>
/// Tópicos neutros dos avisos do canal (MKT-00c2): o conector traduz o tópico do canal para um destes; o núcleo nunca vê o nome do tópico do canal. Na tela
/// cada um vira o assunto em português ("Pedido", "Anúncio", "Envio"...). Tópico fora da lista torna o aviso ilegível.
/// </summary>
public static class ChannelNoticeTopics
{
    public const string Order = "order";
    public const string Listing = "listing";
    public const string Shipment = "shipment";
    public const string Payment = "payment";
    public const string Claim = "claim";
    public const string Question = "question";

    /// <summary>
    /// Tópico que o conector reconhece como aviso do canal, mas que nenhum tópico neutro acima descreve (mensagens, preço, nota do canal, tópico novo): o aviso é
    /// registrado e fica "Ignorado" com "Tópico não usado" (MKT-01b CA 6). Tópico novo do canal não quebra nada.
    /// </summary>
    public const string Other = "other";

    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.Ordinal) { Order, Listing, Shipment, Payment, Claim, Question, Other };

    public static bool IsTopic(string? value) => value is not null && All.Contains(value);
}

/// <summary>
/// Tipos de pedido da fila nascidos de aviso do canal (MKT-01b CA 6 e 9). A releitura de anúncio é a <c>listings.fetch</c> (MKT-00e1); a de pedido e a de envio
/// chegam com os executores do marco M3: até lá, o aviso desses tópicos fica "Ignorado" com "Sem reconsulta para este tópico nesta versão".
/// </summary>
public static class NoticeSyncKinds
{
    public const string FetchOrder = "orders.fetch";
    public const string FetchShipment = "shipments.fetch";

    /// <summary>Conferência dos avisos perdidos de uma conta (uma página por execução). Chave única por conta.</summary>
    public const string Missed = "notices.missed";

    public const string MissedKey = "missed";

    /// <summary>Prefixo do id da entrega do aviso recuperado pela conferência em <c>shared.webhook_events</c>: é o que separa "recebido" de "recuperado".</summary>
    public const string MissedExternalIdPrefix = "missed:";
}

/// <summary>Marcas da conferência dos avisos perdidos em <c>sync_cursors</c> (MKT-01b CA 9 e 10), fora da linha auditada da conta (A-10).</summary>
public static class NoticeCursorKinds
{
    /// <summary>
    /// Última conferência fechada: <c>LastRunAt</c> é o início dela. Só anda depois de tudo enfileirado. <c>Cursor</c> é a posição do canal onde a próxima
    /// conferência continua quando esta fechou no teto de páginas (nulo: recomeça do início da lista).
    /// </summary>
    public const string Mark = "MissedNotices";

    /// <summary>Conferência em andamento: <c>LastRunAt</c> é o início e <c>Cursor</c> é "páginas|recuperados|cursor do canal". Sem linha, nada em andamento.</summary>
    public const string Run = "MissedNoticesRun";

    /// <summary>
    /// Última tentativa recusada pelo canal (revisão de segurança M2): <c>LastRunAt</c> é o instante da recusa. Conta como tentativa para o intervalo da
    /// conferência, sem mexer na marca (que é só da conferência fechada).
    /// </summary>
    public const string Attempt = "MissedNoticesAttempt";
}

/// <summary>
/// Regras de forma do id do recurso de um aviso (MKT-00c2 CA 8, S-2): além do formato que o conector declara por tópico, o núcleo exige no máximo
/// <see cref="ResourceIdMax"/> caracteres e só letras, dígitos, hífen e sublinhado. Endereço, <c>..</c>, barra, dois-pontos ou espaço tornam o aviso ilegível;
/// o recurso nunca é usado como endereço.
/// </summary>
public static class ChannelNoticeValues
{
    public const int ResourceIdMax = 64;

    public static bool IsResourceId(string? value) =>
        value is { Length: > 0 and <= ResourceIdMax } && value.All(c => c is (>= 'a' and <= 'z') or (>= 'A' and <= 'Z') or (>= '0' and <= '9') or '-' or '_');
}
