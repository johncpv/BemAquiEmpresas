namespace BemAqui.Marketplaces.Application;

/// <summary>
/// Uma linha da lista de contas (MKT-00a CA 19). <c>ChannelReleased</c> falso = o módulo do canal está desligado: a tela mostra "Canal não liberado" e a conta
/// fica somente leitura, <b>sem</b> mudar <c>Status</c> (a situação gravada).
/// </summary>
public sealed record ChannelAccountSummary(
    Guid Id,
    string Channel,
    string ChannelName,
    string Name,
    string SellerId,
    string Status,
    string? StatusReason,
    bool ChannelReleased,
    DateTimeOffset ConnectedAt,
    bool CanPublish = false);

/// <summary>
/// Detalhe da conta: cabeçalho, as três chaves (MKT-00g1: reserva de segurança em unidades, "Aguardando aprovação" e a resposta sobre o outro sistema), os parâmetros e a versão para a concorrência otimista. MKT-00b2:
/// <c>AccessEndsInDays</c> (o aviso "O acesso à conta vence em {N} dias", só dentro do prazo do aviso), <c>ChannelUnavailable</c> (o aplicativo do canal está
/// pausado pela plataforma: não é problema da conta) e <c>PausedByEnvironment</c> (pausada por cópia de ambiente: sai por "Reautorizar").
/// MKT-01d: <c>StockOriginSupported</c> (o canal tem estoque por origem), <c>HasStockByOrigin</c> (a conta tem anúncio assim: o campo "Origem do estoque" aparece) e
/// <c>StockOriginId</c> (a origem escolhida).
/// </summary>
public sealed record ChannelAccountDetail(
    Guid Id,
    string Channel,
    string ChannelName,
    string Name,
    string SellerId,
    string Nickname,
    string? Label,
    string Status,
    string? StatusReason,
    bool ChannelReleased,
    DateTimeOffset ConnectedAt,
    DateTimeOffset? PausedAt,
    bool ImportOrdersEnabled,
    bool PublishStockEnabled,
    bool PublishPriceEnabled,
    Guid? StoreId,
    string? StoreName,
    Guid? StockLocationId,
    string? StockLocationName,
    bool EmailSoldWithoutStock,
    bool EmailShippingDeadline,
    uint Version,
    int? AccessEndsInDays = null,
    bool ChannelUnavailable = false,
    bool PausedByEnvironment = false,
    decimal SafetyStockUnits = 0m,
    bool PublishStockAwaitingApproval = false,
    string? OtherSystemUpdatesStock = null,
    DateTimeOffset? PublishStockEnabledAt = null,
    bool StockOriginSupported = false,
    bool HasStockByOrigin = false,
    string? StockOriginId = null);

public sealed record NamedChoice(Guid Id, string Name);

/// <summary>
/// Opções do formulário de parâmetros: lojas do PDV e locais de estoque ativos; <c>SuggestedStockLocationId</c> é o local principal, pré-selecionado quando
/// a conta ainda não tem um (propositivo: formulário vem preenchido com o mais provável).
/// </summary>
public sealed record ChannelAccountOptions(IReadOnlyList<NamedChoice> Stores, IReadOnlyList<NamedChoice> StockLocations, Guid? SuggestedStockLocationId);

/// <summary>Parâmetros desta história (CA 15). <c>Label</c> vazio volta ao apelido do canal; <c>Version</c> é a da conta lida pela tela.</summary>
public sealed record ChannelAccountParametersInput(string? Label, Guid? StoreId, Guid? StockLocationId, uint Version);

/// <summary>"Avisos por e-mail" da conta (MKT-00d2 CA 11): liga ou desliga o e-mail de cada tipo de evento urgente. <c>Version</c> é a da conta lida pela tela.</summary>
public sealed record ChannelAccountEmailNoticesInput(bool SoldWithoutStock, bool ShippingDeadline, uint Version);

/// <summary>
/// MKT-01d: "Origem do estoque" no canal, para a conta com anúncio de estoque por origem. Vazio tira a escolha. <c>Version</c> é a da conta lida pela tela.
/// </summary>
public sealed record ChannelAccountStockOriginInput(string? StockOriginId, uint Version);

/// <summary>"Pausar" e "Retomar" (CA 16): a versão da conta lida pela tela.</summary>
public sealed record ChannelAccountVersionInput(uint Version);
