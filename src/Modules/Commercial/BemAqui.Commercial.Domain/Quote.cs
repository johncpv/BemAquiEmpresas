using System.Text.Json.Serialization;
using BemAqui.SharedKernel;

namespace BemAqui.Commercial.Domain;

/// <summary>Situação do orçamento (04-fluxos §1). Nesta story: Draft e Sent; as demais entram na COM-01b, COM-02 e COM-04a.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<QuoteStatus>))]
public enum QuoteStatus
{
    Draft,
    Sent,

    /// <summary>Perdido (COM-01b CA 11), com motivo.</summary>
    Rejected,

    /// <summary>Vencido sem resposta (COM-02 CA 10).</summary>
    Expired,

    /// <summary>Trocado por uma revisão mais recente (COM-02 CA 1).</summary>
    Superseded,

    /// <summary>Aprovado: virou contrato e projeto (COM-04a).</summary>
    Approved,
}

/// <summary>Origem do orçamento (ATD-03b): feito no BemAqui Empresas ou pedido de orçamento aberto por um aplicativo conectado.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<QuoteOrigin>))]
public enum QuoteOrigin
{
    Backoffice,
    Conecta,
    Api,
}

/// <summary>Modo de preço gravado no orçamento (P-14): o que valia quando ele nasceu.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<QuotePricingMode>))]
public enum QuotePricingMode
{
    Markup,
    Margin,
}

/// <summary>Origem do preço da linha (PRC-03 CA 5): tabela, sugerido pelo motor ou digitado à mão. Nula = linha sem Precificação (como antes).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<QuotePriceSource>))]
public enum QuotePriceSource
{
    PriceList,
    Suggested,
    Manual,
}

/// <summary>Origem da composição copiada (PRC-03 CA 2 e 3): a ficha do item ou o custo do próprio item (sem ficha).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<QuoteCostOrigin>))]
public enum QuoteCostOrigin
{
    CostSheet,
    OwnItem,
}

[JsonConverter(typeof(JsonStringEnumConverter<QuoteItemKind>))]
public enum QuoteItemKind
{
    Equipment,
    Product,
    Service,
}

/// <summary>
/// Orçamento (<c>commercial.quotes</c>, COM-01a, PRD §5.4): pré-proposta sem efeito financeiro. Número com revisão
/// (ADR 0016 adendo M7): <c>(number, revision)</c> único e um só <c>is_current</c> por número.
/// </summary>
[DocumentName("O orçamento")]
public sealed class Quote : Entity, IAuditable, IConcurrencyVersioned, ISoftDeletable
{
    public string Number { get; set; } = string.Empty;

    public int Revision { get; set; }

    public bool IsCurrent { get; set; } = true;

    public QuoteStatus Status { get; set; } = QuoteStatus.Draft;

    public Guid PartyId { get; set; }

    public Guid? ContactId { get; set; }

    public Guid? SiteAddressId { get; set; }

    /// <summary>Prazo de entrega prometido, em dias corridos depois da aprovação.</summary>
    public int? DeliveryDays { get; set; }

    public string? Notes { get; set; }

    public QuotePricingMode PricingMode { get; set; }

    /// <summary>Sigilo comercial (D7): no histórico aparece só como alterado.</summary>
    [ProtectedSecret]
    public decimal TotalCost { get; set; }

    public decimal TotalPrice { get; set; }

    /// <summary>(preço − custo) ÷ preço, em %; nulo com preço zero. Sigilo comercial no histórico.</summary>
    [ProtectedSecret]
    public decimal? MarginPct { get; set; }

    public DateTimeOffset? SentAt { get; set; }

    /// <summary>Validade (COM-01b CA 8): hoje + <c>quotes.validity_days</c> ao nascer.</summary>
    public DateOnly? ValidUntil { get; set; }

    public QuoteLostReason? LostReason { get; set; }

    public string? LostDetail { get; set; }

    public DateTimeOffset? LostAt { get; set; }

    public Guid? LostBy { get; set; }

    /// <summary>Copiado de outro orçamento (CA 13); não é revisão.</summary>
    public Guid? CopiedFromQuoteId { get; set; }

    /// <summary>Revisão anterior (COM-02).</summary>
    public Guid? ParentQuoteId { get; set; }

    public DateTimeOffset? ExpiredAt { get; set; }

    public DateTimeOffset? ApprovedAt { get; set; }

    /// <summary>Logo do cliente congelado na aprovação (CAD-07 CA 7 e 8): id do anexo <c>PartyLogo</c>; null = sem logo (ou aprovado antes da CAD-07).</summary>
    public Guid? PartyLogoId { get; set; }

    public Guid? ApprovedBy { get; set; }

    /// <summary>
    /// Modelo de etapas escolhido no orçamento de serviço (EXE-05b CA 1): gravado ao trocar o modelo ou ao amarrar algo às letras dele (marco por
    /// etapa, mão de obra pelas etapas). Nulo = segue o sugerido pelos itens. A aprovação copia este modelo.
    /// </summary>
    public Guid? StageTemplateId { get; set; }

    /// <summary>Revisão do modelo no momento da escolha (EXE-05b CA 4): a aprovação confere se as letras dos marcos ainda existem.</summary>
    public int? StageTemplateRevision { get; set; }

    /// <summary>Modelo de termos do orçamento escolhido (COM-10a); nulo = texto sem modelo ou nenhum texto. O texto é a cópia do documento.</summary>
    public Guid? TermsTemplateId { get; set; }

    public int? TermsTemplateRevision { get; set; }

    /// <summary>Termos do orçamento na marcação do <c>TermsMarkup</c> (com os campos); vão no PDF do orçamento. Nulo = sem termos (como antes).</summary>
    public string? TermsText { get; set; }

    /// <summary>Modelo das cláusulas do contrato (COM-10a CA 12): o contrato nasce na aprovação, então as cláusulas são ajustadas aqui.</summary>
    public Guid? ContractTermsTemplateId { get; set; }

    public int? ContractTermsTemplateRevision { get; set; }

    public string? ContractTermsText { get; set; }

    /// <summary>Termos do orçamento montados e congelados na aprovação (JSON dos blocos, COM-10a CA 15); o PDF do aprovado usa este.</summary>
    [AuditOnCreateOnly]
    public string? TermsFrozen { get; set; }

    /// <summary>Origem (ATD-03b): <c>Backoffice</c> no orçamento comum; o pedido de orçamento de aplicativo grava a origem, o aplicativo e o id externo.</summary>
    [AuditOnCreateOnly]
    public QuoteOrigin Origin { get; set; } = QuoteOrigin.Backoffice;

    /// <summary>Aplicativo conectado que abriu o pedido de orçamento (dono = aplicativo + empresa, INT-04 CA 6); nulo no orçamento comum.</summary>
    [AuditOnCreateOnly]
    public Guid? SourceAppId { get; set; }

    [AuditOnCreateOnly]
    public string? SourceAppName { get; set; }

    /// <summary>Id externo do pedido de orçamento, único por origem e aplicativo (idempotência).</summary>
    [AuditOnCreateOnly]
    public string? ExternalId { get; set; }

    /// <summary>Hash do corpo do pedido de orçamento: o mesmo id externo com outro corpo é <c>external_id_conflict</c>.</summary>
    [AuditOnCreateOnly]
    public string? ExternalHash { get; set; }

    public DateTimeOffset CreatedAt { get; init; }

    /// <summary>Revisão de segurança da PRC-04 (B1): última mudança nas linhas; gravar aqui sobe a versão (<c>xmin</c>) do orçamento, e a aprovação do preço com a versão velha é recusada.</summary>
    public DateTimeOffset? UpdatedAt { get; set; }

    public Guid? CreatedBy { get; init; }

    /// <summary>PRC-04: alguma linha ficou abaixo do mínimo na última gravação.</summary>
    public bool BelowMinimum { get; set; }

    /// <summary>PRC-04 CA 8: quem por último gravou linhas abaixo do mínimo ou pediu a aprovação; não aprova (SoleOwnerRule).</summary>
    public Guid? PriceFloorRequestedBy { get; set; }

    /// <summary>PRC-04 CA 7: quando a aprovação foi pedida; nulo = não pedida.</summary>
    public DateTimeOffset? PriceFloorRequestedAt { get; set; }

    /// <summary>PRC-04: quem aprovou o preço abaixo do mínimo; mudar as linhas apaga (CA 9).</summary>
    public Guid? PriceFloorApprovedBy { get; set; }

    public DateTimeOffset? PriceFloorApprovedAt { get; set; }

    /// <summary>Aprovado por quem pediu, sem outro aprovador elegível ("Autoaprovado").</summary>
    public bool PriceFloorSelfApproved { get; set; }

    /// <summary>
    /// Revisão de segurança da PRC-04 (A1): todos os que gravaram linhas abaixo do mínimo ou pediram a aprovação no ciclo atual (desde a última aprovação).
    /// Nenhum deles aprova (salvo a <c>SoleOwnerRule</c>); um ciclo novo começa quando as linhas mudam depois de uma aprovação.
    /// </summary>
    public List<Guid> PriceFloorInvolved { get; set; } = [];

    public void ClearPriceFloorApproval()
    {
        PriceFloorApprovedBy = null;
        PriceFloorApprovedAt = null;
        PriceFloorSelfApproved = false;
        PriceFloorRequestedAt = null;
    }

    public uint Version { get; set; }

    public bool IsDeleted { get; private set; }

    public DateTimeOffset? DeletedAt { get; private set; }

    public void MarkDeleted(DateTimeOffset at)
    {
        IsDeleted = true;
        DeletedAt = at;
    }
}

/// <summary>Item do orçamento (<c>commercial.quote_items</c>): custo unitário = Σ linhas da composição para uma unidade.</summary>
public sealed class QuoteItem : Entity, IAuditable
{
    public Guid QuoteId { get; init; }

    public int Sequence { get; set; }

    public QuoteItemKind Kind { get; set; }

    public Guid? ItemId { get; set; }

    public string Description { get; set; } = string.Empty;

    public decimal Quantity { get; set; }

    [ProtectedSecret]
    public decimal UnitCost { get; set; }

    /// <summary>Markup ou margem do item, conforme o modo do orçamento; nulo usa o % padrão do tenant.</summary>
    [ProtectedSecret]
    public decimal? Pct { get; set; }

    public decimal UnitPrice { get; set; }

    public bool PriceOverridden { get; set; }

    /// <summary>Origem do preço (PRC-03); nula sem Precificação. Da tabela também grava <see cref="PriceOverridden"/> (não acompanha o custo).</summary>
    public QuotePriceSource? PriceSource { get; set; }

    /// <summary>Tabela de onde veio o preço (CAT-03a CA 8, pelo resolvedor do Catálogo); nula fora de "Da tabela".</summary>
    public Guid? PriceListId { get; set; }

    /// <summary>Versão da tabela quando o preço foi copiado (CAT-03a; a PRC-04 grava o mínimo junto).</summary>
    public long? PriceListVersion { get; set; }

    /// <summary>PRC-04: preço mínimo do item no momento (relido no envio e na aprovação); nulo = sem mínimo ou linha sem item.</summary>
    public decimal? MinimumPrice { get; set; }

    /// <summary>Nome da tabela no momento (snapshot para o chip "Da tabela X"); nulo na padrão (o chip continua "Da tabela").</summary>
    public string? PriceListName { get; set; }

    /// <summary>Composição copiada da ficha (com <see cref="CostSheetRevision"/>) ou do próprio item; nula = montada no orçamento.</summary>
    public QuoteCostOrigin? CostOrigin { get; set; }

    public int? CostSheetRevision { get; set; }

    /// <summary>Despesas "por dentro" do preço (PRC-03 CA 4), em pontos; nulas = nenhuma. Na aprovação viram orçado (impostos → Tax, demais → Other).</summary>
    [ProtectedSecret]
    public decimal? TaxPct { get; set; }

    [ProtectedSecret]
    public decimal? CommissionPct { get; set; }

    [ProtectedSecret]
    public decimal? ExpensesPct { get; set; }

    /// <summary>Roteiro de fabricação do item (PRD-01 CA 22): só a coluna nesta fase, sem tela; o item do projeto herda.</summary>
    public Guid? RoutingTemplateId { get; set; }

    /// <summary>Raiz do memorial de cálculo aplicado ao item (CFG-03b); nula = item comum. O outro lado é a origem gravada no memorial (sem FK entre módulos).</summary>
    public Guid? ConfigurationRootId { get; set; }

    /// <summary>Número legível do memorial (CFG-AAAA-NNNN), para a tela e o histórico.</summary>
    public string? ConfigurationNumber { get; set; }

    /// <summary>Revisão do memorial que está aplicada no item (a composição e o preço saíram dela).</summary>
    public int? AppliedConfigurationRevision { get; set; }

    /// <summary>Hash do cálculo (<c>result_hash</c>) do memorial aplicado.</summary>
    public string? AppliedResultHash { get; set; }

    /// <summary>Hash do conteúdo do memorial aplicado (respostas, linhas finais e ajustes): é o que muda quando a Engenharia ajusta depois de aplicado.</summary>
    public string? AppliedContentHash { get; set; }

    /// <summary>Marca do consumidor de <c>ConfigurationValidated</c>: o memorial validado difere do aplicado. Só marca; nada de custo ou preço muda (A-11).</summary>
    public DateTimeOffset? ConfigurationChangedAt { get; set; }

    /// <summary>O vendedor trocou o produto recomendado por outro acabado (CA 17): a lista e o custo continuam os do recomendado.</summary>
    public bool ConfiguredProductOverridden { get; set; }

    /// <summary>
    /// Cópia da especificação aplicada (CFG-03d, jsonb): rótulo, valor, unidade e "estimado", o aviso de responsabilidade e a revisão do configurador, sem custo,
    /// fórmula nem constante. É o que o PDF e o snapshot usam com o módulo Configurador desligado (falha fechada: a cópia nunca conta como validada).
    /// </summary>
    [NotAudited]
    public string? ConfigurationSpec { get; set; }
}

/// <summary>Quando o orçamento exige o memorial validado pela Engenharia (CFG-03b, parâmetro <c>quotes.configuration_gate</c>, E-8).</summary>
public enum ConfigurationGateMode
{
    BeforeSend,
    BeforeApprove,
    BeforeBom,
}

/// <summary>
/// Linha da composição de custo (<c>commercial.quote_item_costs</c>): snapshot do custo unitário (6 casas); cargo, centro,
/// item e instalador são só ids (ADR 0006). Total = round(quantidade × custo unitário, 2).
/// </summary>
public sealed class QuoteItemCost : Entity, IAuditable
{
    public Guid QuoteItemId { get; init; }

    public CostType CostType { get; init; }

    public string? Description { get; init; }

    public Guid? ItemId { get; init; }

    public Guid? WorkCenterId { get; init; }

    public Guid? PositionId { get; init; }

    public Guid? PartyId { get; init; }

    /// <summary>Quantidade (material) ou horas (mão de obra); 1 nas linhas de valor.</summary>
    public decimal Quantity { get; init; }

    public decimal UnitCost { get; set; }

    public decimal Total { get; set; }

    /// <summary>
    /// Origem do custo copiado da ficha (PRC-03): <c>AverageCost</c>, <c>LastPurchase</c>, <c>Sheet</c>, <c>HourlyCost</c>, <c>Fixed</c>, <c>Value</c>, <c>Manual</c>
    /// ou <c>None</c>; nula = digitada no orçamento. "Atualizar custos" só muda o material com origem viva e nunca o custo fixado.
    /// </summary>
    public string? CostSource { get; set; }

    /// <summary>
    /// De onde a linha veio (CFG-03b I-3): <see cref="ConfigurationOrigin"/> = composição aplicada pelo memorial de cálculo; nula = digitada ou copiada da ficha.
    /// No item configurado, as linhas do memorial só mudam pelo "Configurar" e pelo "Atualizar o item".
    /// </summary>
    public string? Origin { get; set; }

    public const string ConfigurationOrigin = "Configuration";
}

/// <summary>Parâmetro do Commercial (<c>commercial.parameters</c>, ADR 0016 adendo M6); vazio = não definido.</summary>
public sealed class CommercialParameter : Entity, IAuditable
{
    public string Key { get; init; } = string.Empty;

    public decimal? Value { get; set; }

    /// <summary>Valor de texto (CFG-03b: a opção da trava); nulo nos parâmetros numéricos.</summary>
    public string? TextValue { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }
}
