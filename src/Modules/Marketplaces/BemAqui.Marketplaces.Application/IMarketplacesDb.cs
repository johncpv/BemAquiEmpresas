using BemAqui.Marketplaces.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace BemAqui.Marketplaces.Application;

/// <summary>Dados do módulo Marketplaces (ADR 0006): os casos de uso só enxergam estas tabelas (schema <c>marketplaces</c>).</summary>
public interface IMarketplacesDb
{
    DbSet<ChannelAccount> ChannelAccounts { get; }

    /// <summary>Cursor de varredura por conta e tipo, fora da linha auditada da conta (A-10).</summary>
    DbSet<SyncCursor> SyncCursors { get; }

    /// <summary>Pedidos de chamada ao canal (MKT-00d1).</summary>
    DbSet<SyncRequest> SyncRequests { get; }

    /// <summary>Orçamento da conta na janela e pausa por "muitas chamadas" (MKT-00d1).</summary>
    DbSet<ChannelThrottle> ChannelThrottles { get; }

    /// <summary>Eventos de saúde da integração (MKT-00d1; a tela é da MKT-00d2).</summary>
    DbSet<HealthEvent> HealthEvents { get; }

    /// <summary>Anúncios importados da conta (MKT-00e1): cópia do que o canal informa; nunca apagados.</summary>
    DbSet<Listing> Listings { get; }

    DbSet<ListingVariation> ListingVariations { get; }

    /// <summary>Vínculos de anúncio (ou variação) a produto vendável (MKT-00e2): auditados; só o confirmado e sem pendência vale.</summary>
    DbSet<ListingLink> ListingLinks { get; }

    /// <summary>Pendências do vínculo (MKT-00e2, A-10): uma linha por pendência, não coluna jsonb.</summary>
    DbSet<ListingLinkIssue> ListingLinkIssues { get; }

    /// <summary>Fichas do anúncio (MKT-06a): o que o ERP quer publicar numa conta; auditadas; exclusão lógica só antes de publicar.</summary>
    DbSet<ListingDraft> ListingDrafts { get; }

    /// <summary>Pendências calculadas da ficha (MKT-06a CA 7): trocadas a cada recálculo.</summary>
    DbSet<ListingDraftIssue> ListingDraftIssues { get; }

    /// <summary>Valores gravados da ficha técnica (MKT-06b): só "Lembrado" e "Digitado"; auditados.</summary>
    DbSet<ListingDraftSpecValue> ListingDraftAttributes { get; }

    /// <summary>Memória de categoria por conta (MKT-06b CA 6): categoria do ERP → categoria do canal; auditada.</summary>
    DbSet<CategoryMemory> CategoryMemories { get; }

    /// <summary>Leituras por conta do canal para a ficha (MKT-06b): sugestões, tipos de anúncio e conferência; nunca no cache comum.</summary>
    DbSet<ListingDraftChannelRead> ListingDraftChannelReads { get; }

    /// <summary>MKT-06f: pedidos de pausar, reativar e encerrar anúncio (um ou vários), com a retenção para aprovar.</summary>
    DbSet<ListingStatusRequest> ListingStatusRequests { get; }

    /// <summary>MKT-06g: lotes de publicação (a seleção que virou fichas) e os envios de cada lote, com a retenção para aprovar.</summary>
    DbSet<ListingBatch> ListingBatches { get; }

    DbSet<ListingBatchSend> ListingBatchSends { get; }

    /// <summary>MKT-06i: a adoção de anúncio importado (a leitura do canal e o resultado) e os lotes de adoção, com a retenção para aprovar.</summary>
    DbSet<ListingAdoption> ListingAdoptions { get; }

    DbSet<ListingAdoptionBatch> ListingAdoptionBatches { get; }

    /// <summary>Fotos escolhidas na ficha (MKT-06c CA 1): anexo, hash e posição; auditadas.</summary>
    DbSet<ListingDraftPicture> ListingDraftPictures { get; }

    /// <summary>Fotos no canal por conta e hash (MKT-06c CA 4 a 6): id do canal ou motivo da recusa.</summary>
    DbSet<ChannelPicture> ChannelPictures { get; }

    /// <summary>Variações da ficha (MKT-06e): marcada, ligações de valor e, na publicação, a chave, a situação e o id no canal de cada uma; auditadas.</summary>
    DbSet<ListingDraftVariation> ListingDraftVariations { get; }

    /// <summary>Memória de variação por conta e categoria do canal (MKT-06e CA 2): atributo da grade → atributo do canal; auditada.</summary>
    DbSet<VariationMemory> VariationMemories { get; }

    /// <summary>Espelho dos pedidos do canal (MKT-00j1): único por (conta, id no canal); auditado; nunca apagado.</summary>
    DbSet<ChannelOrder> ChannelOrders { get; }

    DbSet<ChannelOrderLine> ChannelOrderLines { get; }

    /// <summary>Pendências do pedido do canal (A-10): uma linha por pendência, não coluna jsonb.</summary>
    DbSet<ChannelOrderPending> ChannelOrderPendings { get; }

    DbSet<ChannelOrderMember> ChannelOrderMembers { get; }

    /// <summary>Ocorrências do pedido do canal (MKT-00k1): reclamação, devolução, mediação, estorno e cancelamento parcial.</summary>
    DbSet<ChannelOrderIncident> ChannelOrderIncidents { get; }

    DbSet<ChannelShipment> ChannelShipments { get; }

    /// <summary>Faltas por produto do "Vendido sem saldo" (MKT-00j2 CA 11).</summary>
    DbSet<ChannelOrderShortage> ChannelOrderShortages { get; }

    /// <summary>Parâmetros dos pedidos dos canais, uma linha por empresa (MKT-00j2 CA 9 e 10).</summary>
    DbSet<ChannelOrderSettings> ChannelOrderSettings { get; }

    /// <summary>O que o ERP calculou e o que o canal aceitou, por vínculo (MKT-00g1): alvo e situação, nunca saldo.</summary>
    DbSet<PublishedState> PublishedStates { get; }

    /// <summary>Reserva de segurança por produto (MKT-00g1, U-12): só unidades; vence a da conta.</summary>
    DbSet<SafetyStockOverride> SafetyStockOverrides { get; }

    /// <summary>Índice de item de estoque para vínculo (MKT-00g2): o item do produto ou os componentes do kit.</summary>
    DbSet<LinkStockItem> LinkStockItems { get; }

    /// <summary>Histórico de envios de estoque por vínculo (MKT-00g2 CA 21).</summary>
    DbSet<StockSendLog> StockSendLogs { get; }

    /// <summary>Tarifas do pedido do canal (MKT-00l): as esperadas são regravadas a cada reconsulta; as finais vêm do repasse.</summary>
    DbSet<ChannelOrderFee> ChannelOrderFees { get; }

    /// <summary>"Onde lançar cada tarifa" (MKT-00l): por conta do canal e tipo; auditada.</summary>
    DbSet<ChannelFeeAccount> ChannelFeeAccounts { get; }

    /// <summary>Repasses importados (MKT-00m1): um por conta e período; auditados.</summary>
    DbSet<PayoutImport> PayoutImports { get; }

    /// <summary>Liberações do repasse (MKT-00m1): únicas por (conta, referência no canal); sem dado pessoal.</summary>
    DbSet<PayoutRelease> PayoutReleases { get; }

    /// <summary>Acesso ao banco do tenant para as escritas atômicas da fila (<c>ON CONFLICT</c>, <c>FOR UPDATE SKIP LOCKED</c>).</summary>
    DatabaseFacade Database { get; }

    /// <summary>Inícios de autorização (MKT-00b1): só o hash do <c>state</c>, o verificador do PKCE cifrado e o hash do cookie de início.</summary>
    DbSet<OAuthState> OAuthStates { get; }

    /// <summary>Tokens das contas, cifrados. Só o <see cref="ChannelTokenStore"/> usa (teste de arquitetura).</summary>
    DbSet<ChannelAccountToken> ChannelAccountTokens { get; }

    Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);

    /// <summary>Entidades rastreadas; a prévia da planilha limpa depois de montar, para o que mudou só na memória nunca ser gravado.</summary>
    ChangeTracker ChangeTracker { get; }

    EntityEntry<TEntity> Entry<TEntity>(TEntity entity)
        where TEntity : class;
}
