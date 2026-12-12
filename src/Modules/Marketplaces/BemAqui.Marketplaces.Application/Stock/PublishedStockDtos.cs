namespace BemAqui.Marketplaces.Application.Stock;

/// <summary>
/// Uma mudança simulada na prévia (CA 17): local de estoque, reserva de segurança da conta ou a exceção de um produto (<c>OverrideUnits</c> nulo com
/// <c>RemoveOverride</c> = tirar a exceção). Nulo = a configuração gravada.
/// </summary>
public sealed record StockScenarioInput(Guid? StockLocationId, decimal? SafetyStockUnits, Guid? OverrideProductId, decimal? OverrideUnits, bool RemoveOverride, Guid? EnableLinkId = null);

/// <summary>Pedido da prévia: o grupo aberto (paginado no servidor) e, opcionalmente, a mudança simulada.</summary>
public sealed record StockPreviewQuery(string? Group, int Page, int PageSize, StockScenarioInput? Change = null);

/// <summary>Um grupo da prévia com a contagem (CA 12): <c>ToZero</c>, <c>DropHalf</c>, <c>Drop</c>, <c>Rise</c>, <c>Same</c>, <c>Unread</c> e <c>Excluded</c>.</summary>
public sealed record StockPreviewGroupDto(string Key, string Label, int Count);

/// <summary>
/// Uma linha da prévia: anúncio, variação, produto, "No canal hoje" (nulo ou fora da forma = "Não lido") e "Seria publicado". <c>ExcludedReason</c> preenchido = não
/// entra no envio ("Sem vínculo", "Enviado pelo canal (Full)"…). Só ids, textos do anúncio e números: nenhum dado do comprador.
/// </summary>
public sealed record StockPreviewLineDto(
    Guid ListingId, Guid? VariationId, Guid? LinkId, string ExternalId, string Title, string? Variation, string? ProductCode, string? ProductName, bool IsKit,
    decimal? ChannelQuantity, bool ChannelQuantityRead, decimal? Target, string? ExcludedReason);

/// <summary>
/// A prévia completa e agrupada (CA 12 a 17). <c>PreviewId</c> é o identificador que a confirmação leva (CA 14). <c>ReadAt</c>: de quando é a leitura do canal.
/// <c>ToSend</c>: anúncios que entram no envio; acima de <c>BatchLimit</c>, quem não tem <c>marketplaces.approve</c> deixa a chave "Aguardando aprovação"
/// (<c>NeedsApproval</c>, CA 16). <c>Changed</c>: na mudança simulada, quantos anúncios mudam de estoque publicado (CA 17).
/// </summary>
public sealed record StockPreviewDto(
    string PreviewId, DateTimeOffset? ReadAt, IReadOnlyList<StockPreviewGroupDto> Groups, string Group, IReadOnlyList<StockPreviewLineDto> Items, int Page, int PageSize,
    int Total, int ToSend, int BatchLimit, bool NeedsApproval, int Changed, string? RequestedZeroDecision = null);

/// <summary>
/// "Ligar e enviar" ou desligar "Enviar estoque" (CA 9 a 16). Ligar leva o identificador da prévia vista, a escolha para os que vão a zero (<c>Zero</c> ou
/// <c>Hold</c>, obrigatória quando há algum), a resposta sobre o outro sistema (<c>No</c>, <c>YesDisabled</c> ou <c>Unknown</c>; com <c>Unknown</c>, o "Entendi"
/// marcado) e a versão da conta lida pela tela.
/// </summary>
public sealed record PublishStockInput(bool Enabled, string? PreviewId, string? ZeroDecision, string? OtherSystem, bool Understood, uint Version);

/// <summary>Aprovar o "Aguardando aprovação" (CA 16, <c>marketplaces.approve</c>): a prévia vista por quem aprova e a versão da conta.</summary>
public sealed record ApprovePublishStockInput(string? PreviewId, uint Version, string? ZeroDecision = null);

/// <summary>Local de estoque e reserva de segurança da conta (CA 3 e 17). Com "Enviar estoque" ligada, leva o identificador da prévia ("Aplicar e reenviar").</summary>
public sealed record StockParametersInput(Guid? StockLocationId, decimal SafetyStockUnits, string? PreviewId, uint Version, string? ZeroDecision = null);

/// <summary>Exceção de reserva por produto (CA 3): unidades inteiras, 0 ou mais. Com "Enviar estoque" ligada, leva o identificador da prévia.</summary>
public sealed record SafetyOverrideInput(decimal Units, string? PreviewId, string? ZeroDecision = null);

/// <summary>"Enviar estoque deste anúncio" ou tirar o anúncio do envio: liga ou desliga o envio do vínculo, com a versão do vínculo lida pela tela.</summary>
public sealed record LinkPublishStockInput(bool Enabled, uint Version, string? PreviewId = null, string? ZeroDecision = null);

/// <summary>Uma exceção de reserva por produto, como a tela mostra.</summary>
public sealed record SafetyOverrideDto(Guid ProductId, string ProductCode, string ProductName, decimal Units);

/// <summary>
/// O estoque publicado de um anúncio ou variação, como o bloco "O que o canal enxerga" mostra (CA 20): a conta feita (físico − reservado = disponível − reserva de
/// segurança = no canal, dividido pela quantidade por unidade), o componente que limita o kit e a situação. <c>State</c>: <c>Unlinked</c> (sem vínculo), <c>Off</c>
/// (fora do envio, com <c>Reason</c>), <c>WouldPublish</c> ("Seria publicado": a chave está desligada), <c>AwaitingApproval</c> ou <c>Pending</c> ("Aguardando
/// envio"); com a chave ligada, o envio (MKT-00g2) leva a <c>InSync</c> ("Em dia"), <c>Held</c> ("Retido: aguarda aprovação", com <c>HeldCause</c>), <c>Failed</c> e
/// <c>Rejected</c> ("Erro: motivo curto", com <c>Reason</c>). <c>Published</c> é o último aceito pelo canal; <c>FixedAt</c>, <c>FixedFrom</c> e <c>FixedTo</c>, a
/// última correção da conferência. <c>Exercised</c> falso = a chave está ligada, mas a conta está pausada, com acesso vencido ou com o canal não liberado: a decisão fica guardada (CA 11).
/// </summary>
public sealed record PublishedStockLineDto(
    Guid ListingId, Guid? VariationId, string? Variation, Guid? LinkId, uint? LinkVersion, Guid? ProductId, string? ProductCode, string? ProductName, bool IsKit,
    decimal? OnHand, decimal? Reserved, decimal? Available, decimal Safety, int UnitsPerSale, decimal? Target, decimal? ChannelQuantity, bool ChannelQuantityRead,
    string State, string? Reason, string? LimitingCode, string? LimitingName, decimal? LimitingAvailable, bool PublishStock, bool Exercised,
    decimal? Published = null, DateTimeOffset? PublishedAt = null, DateTimeOffset? FixedAt = null, decimal? FixedFrom = null, decimal? FixedTo = null, string? HeldCause = null,
    string? RejectCode = null);

/// <summary>
/// O alvo de um vínculo calculado agora (MKT-00g2), para o envio e a conferência: o anúncio e a variação no canal, o alvo (nulo sem local), o motivo de ficar fora
/// (nulo = entra no envio), a última leitura do canal e a impressão do anúncio (a recusa do canal vale até ele mudar).
/// </summary>
public sealed record StockTargetLine(
    Guid LinkId, Guid ListingId, Guid? VariationId, string ListingExternalId, string? VariationExternalId, decimal? Target, string? ExcludedReason,
    decimal? ChannelQuantity, string ListingHash, Guid ProductId, string Title, string? Variation, bool StockByOrigin = false);
