using BemAqui.Marketplaces.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace BemAqui.Marketplaces.Infrastructure;

internal static class MarketplacesSchema
{
    public const string Name = "marketplaces";
}

/// <summary>
/// <c>marketplaces.channel_accounts</c> (modelo §2.1, MKT-00a CA 14): único por (canal, vendedor) enquanto a conta não está <c>Disconnected</c> (índice único
/// parcial); duas contas do mesmo canal com vendedores diferentes convivem (D-16). Canal e situação são texto conferido no domínio, <b>sem</b> <c>CHECK</c>
/// fechado (A-10); loja e local de estoque são só ids, sem chave para outro módulo (ADR 0006). Ligar o estoque exige ligar os pedidos.
/// </summary>
internal sealed class ChannelAccountConfiguration : IEntityTypeConfiguration<ChannelAccount>
{
    public void Configure(EntityTypeBuilder<ChannelAccount> b)
    {
        b.ToTable("channel_accounts", MarketplacesSchema.Name, t =>
        {
            t.HasCheckConstraint("ck_channel_accounts_stock_needs_orders", "NOT publish_stock_enabled OR import_orders_enabled");
            // MKT-00g1 (U-12): reserva de segurança só em unidades, inteira e nunca negativa.
            t.HasCheckConstraint("ck_channel_accounts_safety_stock_units", "safety_stock_units >= 0 AND safety_stock_units = trunc(safety_stock_units)");
        });
        b.Property(e => e.SafetyStockUnits).HasPrecision(18, 4).HasDefaultValue(0m);
        // MKT-00g2: limites do disjuntor, com padrão (contas existentes ficam com 50 unidades, o dobro e 50 anúncios).
        b.Property(e => e.StockRiseLimitUnits).HasDefaultValue(PublishBreaker.DefaultRiseUnits).HasSentinel(PublishBreaker.DefaultRiseUnits);
        b.Property(e => e.StockRiseLimitFactor).HasPrecision(6, 2).HasDefaultValue(PublishBreaker.DefaultRiseFactor).HasSentinel(PublishBreaker.DefaultRiseFactor);
        b.Property(e => e.PublishBatchLimit).HasDefaultValue(PublishBreaker.DefaultBatchLimit).HasSentinel(PublishBreaker.DefaultBatchLimit);
        b.Property(e => e.OtherSystemUpdatesStock).HasMaxLength(OtherSystemAnswers.Max);
        b.Property(e => e.StockApprovalZeroDecision).HasMaxLength(8);
        b.Property(e => e.StockApprovalZeroKey).HasMaxLength(ChannelAccount.ZeroKeyMax);
        b.Property(e => e.Channel).HasMaxLength(32);
        b.Property(e => e.SellerId).HasMaxLength(ChannelValues.ExternalIdMax);
        b.Property(e => e.Nickname).HasMaxLength(ChannelValues.NicknameMax);
        b.Property(e => e.Label).HasMaxLength(ChannelValues.LabelMax);
        b.Property(e => e.Status).HasConversion<string>().HasMaxLength(16);
        b.Property(e => e.StatusReason).HasMaxLength(ChannelValues.StatusReasonMax);
        b.Property(e => e.OriginEnvironment).HasMaxLength(ChannelAccount.OriginEnvironmentMax);
        b.Property(e => e.EmailSoldWithoutStock).HasDefaultValue(true).HasSentinel(true);
        b.Property(e => e.EmailShippingDeadline).HasDefaultValue(true).HasSentinel(true);
        b.Property(e => e.EstimatedTaxPercent).HasPrecision(5, 2); // MKT-00n CA 11
        b.Property(e => e.PayoutTolerancePerOrder).HasPrecision(18, 2).HasDefaultValue(0m); // MKT-00m1 CA 10
        b.Property(e => e.ConnectorSettings).HasColumnType("jsonb"); // MKT-01d: parâmetros do conector (a origem do estoque no canal)
        // MKT-06a CA 10: o perfil de publicação lido do canal (jsonb pequeno, conferido no domínio) e a hora da leitura.
        b.Property(e => e.PublishProfileJson).HasColumnName("publish_profile").HasColumnType("jsonb");
        // MKT-00p CA 4: "Emitir a nota a partir de" (padrão pago no canal) e o CNPJ do intermediador.
        b.Property(e => e.InvoiceFrom).HasConversion<string>().HasMaxLength(16).HasDefaultValue(ChannelInvoiceFrom.Paid).HasSentinel(ChannelInvoiceFrom.Paid);
        b.Property(e => e.IntermediaryCnpj).HasMaxLength(14);
        // MKT-00p2: o consentimento da emissão sem clique (nasce desligado em toda conta), o texto aceito, os tetos do dia, as falhas seguidas e a pausa.
        b.Property(e => e.AutoInvoiceTerms).HasMaxLength(ChannelAutoInvoiceRules.TermsMax);
        b.Property(e => e.AutoInvoiceDailyAmount).HasPrecision(18, 2);
        b.Property(e => e.AutoInvoiceFailureLimit).HasDefaultValue(ChannelAutoInvoiceRules.DefaultFailureLimit).HasSentinel(ChannelAutoInvoiceRules.DefaultFailureLimit);
        b.Property(e => e.AutoInvoicePauseReason).HasMaxLength(ChannelAutoInvoiceRules.ReasonMax);
        b.Property(e => e.AutoInvoiceEndReason).HasMaxLength(ChannelAutoInvoiceRules.ReasonMax);
        // MKT-00h: a tabela da conta (só o id, ADR 0006) e o limite de queda do preço, com padrão para as contas existentes.
        b.Property(e => e.PriceDropLimitPercent).HasDefaultValue(PriceBreaker.DefaultDropPercent).HasSentinel(PriceBreaker.DefaultDropPercent);
        b.HasIndex(e => new { e.Channel, e.SellerId }).IsUnique().HasFilter("status <> 'Disconnected'").HasDatabaseName(ChannelAccount.SellerIndex);
    }
}

/// <summary><c>marketplaces.sync_cursors</c> (A-10): o cursor muda a cada varredura, então não faz parte da linha auditada da conta. Único por (conta, tipo).</summary>
internal sealed class SyncCursorConfiguration : IEntityTypeConfiguration<SyncCursor>
{
    public void Configure(EntityTypeBuilder<SyncCursor> b)
    {
        b.ToTable("sync_cursors", MarketplacesSchema.Name);
        b.Property(e => e.Kind).HasMaxLength(40);
        b.Property(e => e.Cursor).HasMaxLength(400);
        b.HasOne<ChannelAccount>().WithMany().HasForeignKey(e => e.AccountId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(e => new { e.AccountId, e.Kind }).IsUnique().HasDatabaseName(SyncCursor.AccountKindIndex);
    }
}

/// <summary>
/// <c>marketplaces.sync_requests</c> (modelo §2.3, MKT-00d1): único <c>Pending</c> por (conta, tipo, chave) (CA 4); tipo e situação são texto conferido no domínio,
/// <b>sem</b> <c>CHECK</c> fechado no tipo (A-10); prioridade em <c>smallint</c>. O índice de busca serve o <c>FOR UPDATE SKIP LOCKED</c> da fila.
/// </summary>
internal sealed class SyncRequestConfiguration : IEntityTypeConfiguration<SyncRequest>
{
    public void Configure(EntityTypeBuilder<SyncRequest> b)
    {
        b.ToTable("sync_requests", MarketplacesSchema.Name);
        b.Property(e => e.Kind).HasMaxLength(SyncKinds.KindMax);
        b.Property(e => e.Key).HasColumnName("key").HasMaxLength(SyncKinds.KeyMax);
        b.Property(e => e.Payload).HasMaxLength(SyncPayload.MaxLength);
        b.Property(e => e.Origin).HasConversion<string>().HasMaxLength(16);
        b.Property(e => e.Status).HasConversion<string>().HasMaxLength(16);
        b.Property(e => e.LastError).HasMaxLength(ChannelValues.SafeMessageMax);
        b.HasOne<ChannelAccount>().WithMany().HasForeignKey(e => e.AccountId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(e => new { e.AccountId, e.Kind, e.Key }).IsUnique().HasFilter("status = 'Pending'").HasDatabaseName(SyncRequest.PendingIndex);
        b.HasIndex(e => new { e.AccountId, e.Status, e.Priority, e.NotBefore }).HasDatabaseName("ix_sync_requests_queue");
        b.HasIndex(e => new { e.Status, e.CompletedAt }).HasDatabaseName("ix_sync_requests_purge");
    }
}

/// <summary><c>marketplaces.channel_throttle</c> (modelo §2.3): uma linha por conta; as contagens mudam por <c>UPDATE</c> atômico da fila.</summary>
internal sealed class ChannelThrottleConfiguration : IEntityTypeConfiguration<ChannelThrottle>
{
    public void Configure(EntityTypeBuilder<ChannelThrottle> b)
    {
        b.ToTable("channel_throttle", MarketplacesSchema.Name);
        b.HasOne<ChannelAccount>().WithMany().HasForeignKey(e => e.AccountId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(e => e.AccountId).IsUnique().HasDatabaseName("ux_channel_throttle_account");
    }
}

/// <summary><c>marketplaces.health_events</c> (modelo §2.6): uma linha aberta por (conta, tipo, referência); repetir soma <c>occurrences</c> (CA 19).</summary>
internal sealed class HealthEventConfiguration : IEntityTypeConfiguration<HealthEvent>
{
    public void Configure(EntityTypeBuilder<HealthEvent> b)
    {
        b.ToTable("health_events", MarketplacesSchema.Name);
        b.Property(e => e.Kind).HasMaxLength(40);
        b.Property(e => e.Reference).HasMaxLength(SyncKinds.KeyMax);
        b.Property(e => e.Severity).HasConversion<string>().HasMaxLength(16);
        b.Property(e => e.Message).HasMaxLength(HealthEvent.MessageMax);
        b.HasIndex(e => new { e.AccountId, e.Kind, e.EmailedAt }).HasDatabaseName("ix_health_events_emailed");
        b.HasOne<ChannelAccount>().WithMany().HasForeignKey(e => e.AccountId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(e => new { e.AccountId, e.Kind, e.Reference }).IsUnique().HasFilter("resolved_at IS NULL").HasDatabaseName(HealthEvent.OpenIndex);
    }
}

/// <summary>
/// <c>marketplaces.oauth_states</c> (modelo §2.1, MKT-00b1): só o SHA-256 do <c>state</c> (único) e do cookie de início, o verificador do PKCE cifrado (coluna
/// <c>_cipher</c>, registrada na recifragem) e a validade. Índice por criação para o expurgo de 24 horas.
/// </summary>
internal sealed class OAuthStateConfiguration : IEntityTypeConfiguration<OAuthState>
{
    public void Configure(EntityTypeBuilder<OAuthState> b)
    {
        b.ToTable("oauth_states", MarketplacesSchema.Name);
        b.Property(e => e.StateHash).HasMaxLength(64);
        b.HasIndex(e => e.StateHash).IsUnique().HasDatabaseName(OAuthState.StateHashIndex);
        b.Property(e => e.Channel).HasMaxLength(32);
        b.Property(e => e.PkceVerifierCipher).HasMaxLength(1024);
        b.Property(e => e.BrowserBindingHash).HasMaxLength(64);
        b.HasIndex(e => e.CreatedAt);
    }
}

/// <summary>
/// <c>marketplaces.channel_account_tokens</c> (modelo §2.1): uma linha por conta, com o id da conta (o item do propósito do segredo); os dois tokens só
/// cifrados (colunas <c>_cipher</c>, registradas na recifragem). Fora da auditoria. A linha some ao desconectar; a conta nunca é apagada.
/// </summary>
internal sealed class ChannelAccountTokenConfiguration : IEntityTypeConfiguration<ChannelAccountToken>
{
    public void Configure(EntityTypeBuilder<ChannelAccountToken> b)
    {
        b.ToTable("channel_account_tokens", MarketplacesSchema.Name);
        b.Property(e => e.AccessCipher).HasMaxLength(8192);
        b.Property(e => e.RefreshCipher).HasMaxLength(8192);
        b.Property(e => e.Scopes).HasMaxLength(ChannelAccountToken.ScopesMax);
        b.Property(e => e.LastErrorCode).HasMaxLength(ChannelValues.ErrorCodeMax);
        b.Property(e => e.Version).IsRowVersion();
        b.HasOne<ChannelAccount>().WithOne().HasForeignKey<ChannelAccountToken>(e => e.Id).OnDelete(DeleteBehavior.Restrict);
    }
}

/// <summary>
/// <c>marketplaces.listings</c> (modelo §2.2, MKT-00e1 CA 2): único por (conta, id no canal); situação e logística são texto conferido no domínio, <b>sem</b>
/// <c>CHECK</c> fechado (A-10); <b>sem coluna de imagem</b>. Preço e quantidade são os que o canal informou. Nunca apagado: <c>removed_at</c>.
/// </summary>
internal sealed class ListingConfiguration : IEntityTypeConfiguration<Listing>
{
    public void Configure(EntityTypeBuilder<Listing> b)
    {
        b.ToTable("listings", MarketplacesSchema.Name);
        b.Property(e => e.ExternalId).HasMaxLength(ChannelValues.ExternalIdMax);
        b.Property(e => e.Title).HasMaxLength(ListingLimits.TitleMax);
        b.Property(e => e.SellerSku).HasMaxLength(ListingLimits.SkuMax);
        b.Property(e => e.Barcode).HasMaxLength(ListingLimits.BarcodeMax);
        b.Property(e => e.Status).HasConversion<string>().HasMaxLength(16);
        b.Property(e => e.Fulfillment).HasConversion<string>().HasMaxLength(16);
        b.Property(e => e.ChannelPrice).HasPrecision(18, 2);
        b.Property(e => e.ChannelQuantity).HasPrecision(18, 4);
        b.Property(e => e.Permalink).HasMaxLength(ListingLimits.PermalinkMax);
        b.Property(e => e.ConnectorData).HasColumnType("jsonb");
        b.Property(e => e.RawHash).HasMaxLength(64);
        // MKT-06f: o conteúdo conhecido no canal, "Alterado no canal", "Pausado por você" e a mudança de situação pedida.
        b.Property(e => e.ChannelContentHash).HasMaxLength(64);
        b.Property(e => e.RequestedStatus).HasConversion<string>().HasMaxLength(16);
        b.Property(e => e.StatusNote).HasMaxLength(ListingStatusRules.NoteMax);
        // MKT-06a: a origem (todos os de hoje são importados) e a ficha que publicou.
        b.Property(e => e.Origin).HasConversion<string>().HasMaxLength(24).HasDefaultValue(ListingOrigin.Imported).HasSentinel(ListingOrigin.Imported);
        b.HasOne<ChannelAccount>().WithMany().HasForeignKey(e => e.AccountId).OnDelete(DeleteBehavior.Restrict);
        b.HasMany(e => e.Variations).WithOne().HasForeignKey(v => v.ListingId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(e => new { e.AccountId, e.ExternalId }).IsUnique().HasDatabaseName(Listing.AccountExternalIndex);
        b.HasIndex(e => new { e.AccountId, e.SellerSku }).HasDatabaseName("ix_listings_account_sku");
        b.HasIndex(e => new { e.AccountId, e.RemovedAt, e.Title }).HasDatabaseName("ix_listings_account_list");
    }
}

/// <summary><c>marketplaces.listing_variations</c> (modelo §2.2): única por (anúncio, id da variação no canal); atributos em <c>jsonb</c>, lidos sempre como texto.</summary>
internal sealed class ListingVariationConfiguration : IEntityTypeConfiguration<ListingVariation>
{
    public void Configure(EntityTypeBuilder<ListingVariation> b)
    {
        b.ToTable("listing_variations", MarketplacesSchema.Name);
        b.Property(e => e.ExternalId).HasMaxLength(ChannelValues.ExternalIdMax);
        b.Property(e => e.SellerSku).HasMaxLength(ListingLimits.SkuMax);
        b.Property(e => e.Barcode).HasMaxLength(ListingLimits.BarcodeMax);
        b.Property(e => e.Attributes).HasColumnType("jsonb");
        b.Property(e => e.ChannelPrice).HasPrecision(18, 2);
        b.Property(e => e.ChannelQuantity).HasPrecision(18, 4);
        b.Property(e => e.ConnectorData).HasColumnType("jsonb");
        b.HasIndex(e => new { e.ListingId, e.ExternalId }).IsUnique().HasDatabaseName(ListingVariation.ListingExternalIndex);
    }
}

/// <summary>
/// <c>marketplaces.listing_links</c> (modelo §2.2, MKT-00e2): único por (anúncio, variação) entre os não excluídos, com nulos iguais (o anúncio inteiro conta como
/// alvo); <b>quantidade por unidade inteira, com <c>CHECK units_per_sale &gt;= 1</c></b> (S-4). Situação e origem são texto conferido no domínio, sem <c>CHECK</c>
/// fechado (A-10). O produto é só um id, sem chave para o Catálogo (ADR 0006). Auditado; desvincular é exclusão lógica.
/// </summary>
internal sealed class ListingLinkConfiguration : IEntityTypeConfiguration<ListingLink>
{
    public void Configure(EntityTypeBuilder<ListingLink> b)
    {
        b.ToTable("listing_links", MarketplacesSchema.Name, t => t.HasCheckConstraint("ck_listing_links_units_per_sale", "units_per_sale >= 1"));
        b.Property(e => e.Source).HasConversion<string>().HasMaxLength(16);
        b.Property(e => e.Status).HasConversion<string>().HasMaxLength(16);
        b.Property(e => e.PreviousStatus).HasConversion<string>().HasMaxLength(16);
        b.Property(e => e.PreviousSource).HasConversion<string>().HasMaxLength(16);
        b.HasOne<ChannelAccount>().WithMany().HasForeignKey(e => e.AccountId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Listing>().WithMany().HasForeignKey(e => e.ListingId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<ListingVariation>().WithMany().HasForeignKey(e => e.VariationId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(e => new { e.ListingId, e.VariationId }).IsUnique().AreNullsDistinct(false).HasFilter("NOT is_deleted").HasDatabaseName(ListingLink.TargetIndex);
        b.HasIndex(e => new { e.AccountId, e.Status }).HasDatabaseName("ix_listing_links_account_status");
        b.HasIndex(e => e.ProductId).HasDatabaseName("ix_listing_links_product");
        b.HasIndex(e => new { e.AccountId, e.BatchId }).HasFilter("batch_id IS NOT NULL").HasDatabaseName("ix_listing_links_batch");
        // MKT-00g1: o envio de estoque do vínculo nasce ligado (modelo §2.2); "Deixar fora por enquanto" desliga com o motivo.
        b.Property(e => e.PublishStock).HasDefaultValue(true).HasSentinel(true);
        b.Property(e => e.PublishStockOffReason).HasMaxLength(ListingLink.PublishStockOffReasonMax);
    }
}

/// <summary>
/// <c>marketplaces.published_states</c> (modelo §2.3, MKT-00g1): uma linha por vínculo, com o alvo e a situação do estoque publicado; nunca guarda saldo. Situação e
/// motivo são texto conferido no domínio. Quantidades em <c>numeric(18,4)</c>.
/// </summary>
internal sealed class PublishedStateConfiguration : IEntityTypeConfiguration<PublishedState>
{
    public void Configure(EntityTypeBuilder<PublishedState> b)
    {
        b.ToTable("published_states", MarketplacesSchema.Name, t =>
            t.HasCheckConstraint("ck_published_states_stock_target", "stock_target IS NULL OR stock_target >= 0"));
        b.Property(e => e.StockTarget).HasPrecision(18, 4);
        b.Property(e => e.StockPublished).HasPrecision(18, 4);
        b.Property(e => e.StockStatus).HasConversion<string>().HasMaxLength(24);
        b.Property(e => e.StockSkipReason).HasConversion<string>().HasMaxLength(24);
        b.Property(e => e.StockHeldCause).HasMaxLength(StockCauses.Max);
        b.Property(e => e.StockMessage).HasMaxLength(PublishedState.MessageMax);
        b.Property(e => e.StockRejectedHash).HasMaxLength(128);
        b.Property(e => e.StockRejectCode).HasMaxLength(ChannelValues.ErrorCodeMax);
        b.Property(e => e.StockFixedFrom).HasPrecision(18, 4);
        b.Property(e => e.StockFixedTo).HasPrecision(18, 4);
        b.Property(e => e.StockApprovedTarget).HasPrecision(18, 4);
        // MKT-00h: colunas de preço (modelo §2.3), situação em texto conferido no domínio, sem CHECK fechado; dinheiro em numeric(18,2).
        b.Property(e => e.PriceTarget).HasPrecision(18, 2);
        b.Property(e => e.PricePublished).HasPrecision(18, 2);
        b.Property(e => e.PriceMinimum).HasPrecision(18, 2);
        b.Property(e => e.PriceApprovedTarget).HasPrecision(18, 2);
        b.Property(e => e.PricePeak).HasPrecision(18, 2);
        b.Property(e => e.PriceStatus).HasConversion<string>().HasMaxLength(24);
        b.Property(e => e.PriceSkipReason).HasMaxLength(PriceSkipReasons.Max);
        b.Property(e => e.PriceHeldCause).HasMaxLength(StockCauses.Max);
        b.Property(e => e.PriceRejectCode).HasMaxLength(ChannelValues.ErrorCodeMax);
        b.Property(e => e.PriceMessage).HasMaxLength(PublishedState.MessageMax);
        b.Property(e => e.PriceRejectedHash).HasMaxLength(128);
        b.Property(e => e.PriceHeldKind).HasMaxLength(PriceHeldKinds.Max);
        b.HasIndex(e => e.PriceStatus).HasFilter("price_status = 'Held'").HasDatabaseName("ix_published_states_price_held");
        b.HasIndex(e => e.StockStatus).HasFilter("stock_status = 'Held'").HasDatabaseName("ix_published_states_held");
        b.HasOne<ListingLink>().WithMany().HasForeignKey(e => e.LinkId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(e => e.LinkId).IsUnique().HasDatabaseName(PublishedState.LinkIndex);
    }
}

/// <summary>
/// <c>marketplaces.link_stock_items</c> (MKT-00g2): índice de item de estoque para vínculo, de apoio. Chave (vínculo, item); o item é só um id, sem chave para o
/// Estoque (ADR 0006). Busca pelo item (interesse e consumidor do aviso) e pela conta (recomposição).
/// </summary>
internal sealed class LinkStockItemConfiguration : IEntityTypeConfiguration<LinkStockItem>
{
    public void Configure(EntityTypeBuilder<LinkStockItem> b)
    {
        b.ToTable("link_stock_items", MarketplacesSchema.Name);
        b.HasKey(e => new { e.LinkId, e.ItemId });
        b.HasOne<ListingLink>().WithMany().HasForeignKey(e => e.LinkId).OnDelete(DeleteBehavior.Cascade);
        b.HasOne<ChannelAccount>().WithMany().HasForeignKey(e => e.AccountId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(e => e.ItemId).HasDatabaseName("ix_link_stock_items_item");
        b.HasIndex(e => e.AccountId).HasDatabaseName("ix_link_stock_items_account");
    }
}

/// <summary>
/// <c>marketplaces.stock_send_logs</c> (MKT-00g2 CA 21): histórico de envios de estoque por vínculo. Só ids e números; resultado e causa são texto conferido no
/// domínio, sem <c>CHECK</c> fechado (A-10). Não auditado (volume): aprovar e descartar gravam o evento de auditoria próprio.
/// </summary>
internal sealed class StockSendLogConfiguration : IEntityTypeConfiguration<StockSendLog>
{
    public void Configure(EntityTypeBuilder<StockSendLog> b)
    {
        b.ToTable("stock_send_logs", MarketplacesSchema.Name);
        b.Property(e => e.Outcome).HasMaxLength(StockSendOutcomes.Max);
        b.Property(e => e.Cause).HasMaxLength(StockCauses.Max);
        b.Property(e => e.FromQuantity).HasPrecision(18, 4);
        b.Property(e => e.ToQuantity).HasPrecision(18, 4);
        // MKT-00h: o mesmo histórico guarda o envio de preço; as linhas antigas são de estoque.
        b.Property(e => e.Kind).HasMaxLength(SendLogKinds.Max).HasDefaultValue(SendLogKinds.Stock).HasSentinel(SendLogKinds.Stock);
        b.HasOne<ChannelAccount>().WithMany().HasForeignKey(e => e.AccountId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(e => new { e.LinkId, e.At }).HasDatabaseName("ix_stock_send_logs_link_at");
        b.HasIndex(e => new { e.AccountId, e.At }).HasDatabaseName("ix_stock_send_logs_account_at");
    }
}

/// <summary>
/// <c>marketplaces.safety_stock_overrides</c> (modelo §2.1, MKT-00g1): a reserva de segurança por produto, em unidades inteiras e nunca negativa (U-12). Única por (conta,
/// produto); o produto é só um id (ADR 0006). Auditada.
/// </summary>
internal sealed class SafetyStockOverrideConfiguration : IEntityTypeConfiguration<SafetyStockOverride>
{
    public void Configure(EntityTypeBuilder<SafetyStockOverride> b)
    {
        b.ToTable("safety_stock_overrides", MarketplacesSchema.Name, t =>
            t.HasCheckConstraint("ck_safety_stock_overrides_units", "units >= 0 AND units = trunc(units)"));
        b.Property(e => e.Units).HasPrecision(18, 4);
        b.HasOne<ChannelAccount>().WithMany().HasForeignKey(e => e.AccountId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(e => new { e.AccountId, e.ProductId }).IsUnique().HasDatabaseName(SafetyStockOverride.AccountProductIndex);
    }
}

/// <summary>
/// <c>marketplaces.listing_link_issues</c> (MKT-00e2, A-10): a pendência do vínculo é linha de tabela, não coluna <c>jsonb</c>; o tipo é texto conferido no domínio.
/// Uma aberta por (vínculo, tipo) (índice único parcial).
/// </summary>
internal sealed class ListingLinkIssueConfiguration : IEntityTypeConfiguration<ListingLinkIssue>
{
    public void Configure(EntityTypeBuilder<ListingLinkIssue> b)
    {
        b.ToTable("listing_link_issues", MarketplacesSchema.Name);
        b.Property(e => e.Kind).HasMaxLength(ListingLinkIssueKinds.KindMax);
        b.HasOne<ListingLink>().WithMany().HasForeignKey(e => e.LinkId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(e => new { e.LinkId, e.Kind }).IsUnique().HasFilter("resolved_at IS NULL").HasDatabaseName(ListingLinkIssue.OpenIndex);
    }
}

/// <summary>
/// <c>marketplaces.channel_orders</c> (modelo §2.4, MKT-00j1): espelho do pedido do canal, único por (conta, id do pedido no canal) (CA 7). Situação, modo de envio e
/// estado da importação são texto conferido no domínio, sem <c>CHECK</c> fechado (A-10). Pedido e venda do Vendas são só ids, sem chave (ADR 0006). Auditado.
/// </summary>
internal sealed class ChannelOrderConfiguration : IEntityTypeConfiguration<ChannelOrder>
{
    public void Configure(EntityTypeBuilder<ChannelOrder> b)
    {
        b.ToTable("channel_orders", MarketplacesSchema.Name);
        b.Property(e => e.Channel).HasMaxLength(32);
        b.Property(e => e.ExternalId).HasMaxLength(ChannelOrder.ExternalIdMax);
        b.Property(e => e.Status).HasConversion<string>().HasMaxLength(16);
        b.Property(e => e.Fulfillment).HasConversion<string>().HasMaxLength(16);
        b.Property(e => e.ImportState).HasConversion<string>().HasMaxLength(16);
        // MKT-00p CA 13: a nota do pedido (só id e chave) e a entrega ao canal.
        b.Property(e => e.InvoiceAccessKey).HasMaxLength(44);
        b.Property(e => e.InvoiceSendStatus).HasConversion<string>().HasMaxLength(16);
        b.Property(e => e.InvoiceSendError).HasMaxLength(ChannelOrder.InvoiceErrorMax);
        // MKT-00p3: o XML da nota emitida por fora (anexo, hash, tributos lidos e o motivo da troca). A chave de fora é única entre os pedidos (a mesma nota não
        // vai a dois pedidos, nem por duas requisições ao mesmo tempo).
        b.Property(e => e.ExternalInvoiceSha256).HasMaxLength(64);
        b.Property(e => e.ExternalInvoiceTaxes).HasColumnType("jsonb");
        b.Property(e => e.ExternalInvoiceReason).HasMaxLength(ChannelOrder.ExternalInvoiceReasonMax);
        b.HasIndex(e => e.InvoiceAccessKey).IsUnique().HasFilter("external_invoice_at IS NOT NULL").HasDatabaseName(ChannelOrder.ExternalInvoiceKeyIndex);
        // MKT-00p2: a reserva da emissão sem clique (teto do dia por conta) e o último resultado.
        b.Property(e => e.AutoInvoiceAmount).HasPrecision(18, 2);
        b.Property(e => e.AutoInvoiceResult).HasMaxLength(ChannelOrder.AutoInvoiceResultMax);
        b.HasIndex(e => new { e.AccountId, e.AutoInvoiceClaimedAt }).HasFilter("auto_invoice_claimed_at IS NOT NULL").HasDatabaseName("ix_channel_orders_auto_invoice_claimed");
        b.Property(e => e.BuyerExternalId).HasMaxLength(ChannelValues.ExternalIdMax);
        b.Property(e => e.BuyerNickname).HasMaxLength(ChannelOrder.NicknameMax);
        b.Property(e => e.CartId).HasMaxLength(ChannelOrder.CartIdMax);
        b.Property(e => e.ItemsTotal).HasPrecision(18, 2);
        b.Property(e => e.ShippingAmount).HasPrecision(18, 2);
        b.Property(e => e.OrderDiscount).HasPrecision(18, 2);
        b.Property(e => e.Total).HasPrecision(18, 2);
        b.Property(e => e.RawHash).HasMaxLength(64);
        b.HasOne<ChannelAccount>().WithMany().HasForeignKey(e => e.AccountId).OnDelete(DeleteBehavior.Restrict);
        b.HasMany(e => e.Lines).WithOne().HasForeignKey(l => l.ChannelOrderId).OnDelete(DeleteBehavior.Cascade);
        b.HasMany(e => e.Pendings).WithOne().HasForeignKey(p => p.ChannelOrderId).OnDelete(DeleteBehavior.Restrict);
        b.HasMany(e => e.Members).WithOne().HasForeignKey(m => m.ChannelOrderId).OnDelete(DeleteBehavior.Restrict);
        // MKT-00j2 CA 4: o dado fiscal do comprador no pedido (dado pessoal, exceto cidade, UF e IBGE); todas as colunas aceitam nulo.
        b.Property(e => e.BuyerName).HasMaxLength(ChannelOrder.BuyerNameMax);
        b.Property(e => e.BuyerDocument).HasMaxLength(14);
        b.Property(e => e.BuyerAddressZip).HasMaxLength(8);
        b.Property(e => e.BuyerAddressStreet).HasMaxLength(200);
        b.Property(e => e.BuyerAddressNumber).HasMaxLength(20);
        b.Property(e => e.BuyerAddressComplement).HasMaxLength(100);
        b.Property(e => e.BuyerAddressDistrict).HasMaxLength(100);
        b.Property(e => e.BuyerAddressCity).HasMaxLength(100);
        b.Property(e => e.BuyerAddressState).HasMaxLength(2);
        b.Property(e => e.BuyerAddressIbge).HasMaxLength(7);
        b.HasMany(e => e.Shortages).WithOne().HasForeignKey(x => x.ChannelOrderId).OnDelete(DeleteBehavior.Cascade);
        b.HasOne(e => e.Shipment).WithOne().HasForeignKey<ChannelShipment>(s => s.ChannelOrderId).OnDelete(DeleteBehavior.Restrict);
        // MKT-00l: tarifas (as esperadas saem e entram a cada reconsulta), situação das tarifas, valores esperados, data do repasse e o id do título.
        b.HasMany(e => e.Fees).WithOne().HasForeignKey(f => f.ChannelOrderId).OnDelete(DeleteBehavior.Restrict);
        b.Property(e => e.FeesState).HasConversion<string>().HasMaxLength(16).HasDefaultValue(ChannelOrderFeesState.NotInformed).HasSentinel(ChannelOrderFeesState.NotInformed);
        b.Property(e => e.FeesExpected).HasPrecision(18, 2);
        b.Property(e => e.GrossExpected).HasPrecision(18, 2);
        b.Property(e => e.FeesFinal).HasPrecision(18, 2); // MKT-00m1 CA 11
        b.Ignore(e => e.NetExpected);
        // MKT-00n CA 13: o imposto da nota copiado do evento do Fiscal (colunas anuláveis).
        b.Property(e => e.TaxAmount).HasPrecision(18, 2);
        b.Property(e => e.TaxSource).HasConversion<string>().HasMaxLength(16);
        // MKT-00k1 CA 10: quando e quem cancelou no canal (colunas anuláveis).
        b.Property(e => e.CancelOrigin).HasConversion<string>().HasMaxLength(16);
        b.HasMany<ChannelOrderIncident>().WithOne().HasForeignKey(i => i.ChannelOrderId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(e => e.SaleId).HasFilter("sale_id IS NOT NULL").HasDatabaseName("ix_channel_orders_sale");
        b.HasIndex(e => new { e.AccountId, e.ExternalId }).IsUnique().HasDatabaseName(ChannelOrder.ExternalIndex);
        b.HasIndex(e => new { e.AccountId, e.ImportState, e.OrderedAt }).HasDatabaseName("ix_channel_orders_account_state");
        b.HasIndex(e => e.SalesOrderId).HasFilter("sales_order_id IS NOT NULL").HasDatabaseName("ix_channel_orders_sales_order");
        b.HasIndex(e => e.BuyerPartyId).HasFilter("buyer_party_id IS NOT NULL").HasDatabaseName("ix_channel_orders_buyer_party");
        b.HasIndex(e => new { e.AccountId, e.FeesState }).HasFilter("fees_state <> 'Informed'").HasDatabaseName("ix_channel_orders_fees_to_confirm");
        // MKT-00o CA 7 e 8: o dia da eliminação do dado do comprador; o job diário lê só os que ainda não foram eliminados.
        b.HasIndex(e => e.BuyerDataPurgeAfter).HasFilter("buyer_data_purged_at IS NULL AND buyer_data_purge_after IS NOT NULL").HasDatabaseName("ix_channel_orders_buyer_data_purge");
    }
}

/// <summary><c>marketplaces.channel_order_lines</c>: linhas relidas; produto é só id (ADR 0006). Guarda a cópia de <c>units_per_sale</c>, preço de tabela e mínimo.</summary>
internal sealed class ChannelOrderLineConfiguration : IEntityTypeConfiguration<ChannelOrderLine>
{
    public void Configure(EntityTypeBuilder<ChannelOrderLine> b)
    {
        b.ToTable("channel_order_lines", MarketplacesSchema.Name);
        // Filho criado com o id já preenchido e adicionado pela coleção do pedido gravado: sem isto o EF o trataria como existente (UPDATE de 0 linhas).
        b.Property(e => e.Id).ValueGeneratedNever();
        b.Property(e => e.ListingExternalId).HasMaxLength(ChannelValues.ExternalIdMax);
        b.Property(e => e.VariationExternalId).HasMaxLength(ChannelValues.ExternalIdMax);
        b.Property(e => e.Title).HasMaxLength(ChannelOrderLine.TitleMax);
        b.Property(e => e.Quantity).HasPrecision(18, 4);
        b.Property(e => e.UnitPrice).HasPrecision(18, 2);
        b.Property(e => e.LineTotal).HasPrecision(18, 2);
        b.Property(e => e.ListPrice).HasPrecision(18, 2);
        b.Property(e => e.MinimumPrice).HasPrecision(18, 2);
        b.HasIndex(e => new { e.ChannelOrderId, e.LineNumber }).IsUnique().HasDatabaseName("ux_channel_order_lines_number");
    }
}

/// <summary>
/// <c>marketplaces.channel_order_incidents</c> (MKT-00k1, modelo 02 §2.4): única por (pedido, tipo, id no canal); motivo e resultado em código; nunca o texto do
/// comprador. A conta vai junto para o filtro por conta (IDOR) sem passar pelo pedido.
/// </summary>
internal sealed class ChannelOrderIncidentConfiguration : IEntityTypeConfiguration<ChannelOrderIncident>
{
    public void Configure(EntityTypeBuilder<ChannelOrderIncident> b)
    {
        b.ToTable("channel_order_incidents", MarketplacesSchema.Name);
        b.Property(e => e.Id).ValueGeneratedNever();
        b.Property(e => e.Kind).HasMaxLength(ChannelIncidentKinds.KindMax);
        b.Property(e => e.ExternalId).HasMaxLength(ChannelValues.ExternalIdMax);
        b.Property(e => e.Status).HasConversion<string>().HasMaxLength(16);
        b.Property(e => e.Outcome).HasMaxLength(ChannelIncidentInput.OutcomeMax);
        b.Property(e => e.ReasonCode).HasMaxLength(ChannelIncidentInput.CodeMax);
        b.Property(e => e.Amount).HasPrecision(18, 2);
        b.Property(e => e.TaskKind).HasColumnName("task").HasConversion<string>().HasMaxLength(24);
        b.Property(e => e.Version).IsRowVersion();
        b.Ignore(e => e.AwaitingYou);
        b.HasOne<ChannelAccount>().WithMany().HasForeignKey(e => e.AccountId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(e => new { e.ChannelOrderId, e.Kind, e.ExternalId }).IsUnique().HasDatabaseName(ChannelOrderIncident.UniqueIndex);
        b.HasIndex(e => new { e.AccountId, e.Status }).HasDatabaseName("ix_channel_order_incidents_account_status");
        b.HasIndex(e => e.RespondBy).HasFilter("status = 'Open' AND respond_by IS NOT NULL").HasDatabaseName("ix_channel_order_incidents_respond_by");
    }
}

/// <summary><c>marketplaces.channel_order_pendings</c> (A-10): tabela, não <c>jsonb</c>; tipo conferido no domínio; uma aberta por (pedido, tipo).</summary>
internal sealed class ChannelOrderPendingConfiguration : IEntityTypeConfiguration<ChannelOrderPending>
{
    public void Configure(EntityTypeBuilder<ChannelOrderPending> b)
    {
        b.ToTable("channel_order_pendings", MarketplacesSchema.Name);
        // Filho criado com o id já preenchido e adicionado pela coleção do pedido gravado: sem isto o EF o trataria como existente (UPDATE de 0 linhas).
        b.Property(e => e.Id).ValueGeneratedNever();
        b.Property(e => e.Kind).HasMaxLength(ChannelOrderPendingKinds.KindMax);
        b.Property(e => e.Detail).HasMaxLength(ChannelOrderPending.DetailMax);
        b.Property(e => e.Amount).HasPrecision(18, 2);
        b.HasIndex(e => new { e.ChannelOrderId, e.Kind }).IsUnique().HasFilter("resolved_at IS NULL").HasDatabaseName(ChannelOrderPending.OpenIndex);
    }
}

/// <summary><c>marketplaces.channel_order_members</c> (A-10): membros de carrinho em tabela; único por (pedido, id do membro).</summary>
internal sealed class ChannelOrderMemberConfiguration : IEntityTypeConfiguration<ChannelOrderMember>
{
    public void Configure(EntityTypeBuilder<ChannelOrderMember> b)
    {
        b.ToTable("channel_order_members", MarketplacesSchema.Name);
        b.Property(e => e.Status).HasConversion<string>().HasMaxLength(16);
        // Filho criado com o id já preenchido e adicionado pela coleção do pedido gravado: sem isto o EF o trataria como existente (UPDATE de 0 linhas).
        b.Property(e => e.Id).ValueGeneratedNever();
        b.Property(e => e.ExternalId).HasMaxLength(ChannelValues.ExternalIdMax);
        b.HasIndex(e => new { e.ChannelOrderId, e.ExternalId }).IsUnique().HasDatabaseName("ux_channel_order_members_external");
    }
}

/// <summary><c>marketplaces.channel_shipments</c>: só modo, situação e prazo do envio no canal; um por pedido.</summary>
internal sealed class ChannelShipmentConfiguration : IEntityTypeConfiguration<ChannelShipment>
{
    public void Configure(EntityTypeBuilder<ChannelShipment> b)
    {
        b.ToTable("channel_shipments", MarketplacesSchema.Name);
        // Filho criado com o id já preenchido e adicionado pela coleção do pedido gravado: sem isto o EF o trataria como existente (UPDATE de 0 linhas).
        b.Property(e => e.Id).ValueGeneratedNever();
        b.Property(e => e.Mode).HasMaxLength(ChannelOrder.ModeMax);
        b.Property(e => e.Status).HasMaxLength(ChannelOrder.ModeMax);
        b.HasIndex(e => e.ChannelOrderId).IsUnique().HasDatabaseName("ux_channel_shipments_order");
    }
}

/// <summary><c>marketplaces.channel_order_shortages</c> (MKT-00j2 CA 11): faltas por item do "Vendido sem saldo", regravadas a cada conferência; sem dado pessoal.</summary>
internal sealed class ChannelOrderShortageConfiguration : IEntityTypeConfiguration<ChannelOrderShortage>
{
    public void Configure(EntityTypeBuilder<ChannelOrderShortage> b)
    {
        b.ToTable("channel_order_shortages", MarketplacesSchema.Name);
        // Filho criado com o id já preenchido e adicionado pela coleção do pedido gravado: sem isto o EF o trataria como existente (UPDATE de 0 linhas).
        b.Property(e => e.Id).ValueGeneratedNever();
        b.Property(e => e.Description).HasMaxLength(ChannelOrderShortage.DescriptionMax);
        b.Property(e => e.Requested).HasPrecision(18, 4);
        b.Property(e => e.Reserved).HasPrecision(18, 4);
        b.Ignore(e => e.Missing);
        b.HasIndex(e => new { e.ChannelOrderId, e.ItemId }).IsUnique().HasDatabaseName("ux_channel_order_shortages_item");
    }
}

/// <summary><c>marketplaces.order_settings</c> (MKT-00j2 CA 9 e 10): uma linha por empresa (chave fixa única); auditada.</summary>
internal sealed class ChannelOrderSettingsConfiguration : IEntityTypeConfiguration<ChannelOrderSettings>
{
    public void Configure(EntityTypeBuilder<ChannelOrderSettings> b)
    {
        b.ToTable("order_settings", MarketplacesSchema.Name);
        b.Property(e => e.Key).HasMaxLength(16);
        b.HasIndex(e => e.Key).IsUnique().HasDatabaseName("ux_order_settings_key");
        // MKT-00o CA 6: o prazo do dado do comprador, com o padrão de 90 dias também na linha que já existia.
        b.Property(e => e.BuyerDataRetentionDays).HasDefaultValue(BuyerDataRetention.DefaultDays).HasSentinel(0);
    }
}

/// <summary>
/// <c>marketplaces.channel_order_fees</c> (modelo §2.4, MKT-00l): tarifas do pedido, valor sempre positivo (<c>CHECK</c>) com o sentido à parte. Única por (pedido,
/// tipo, etapa, referência externa) com nulos iguais. Tipo, sentido, etapa e origem são texto conferido no domínio, sem <c>CHECK</c> fechado (A-10).
/// </summary>
internal sealed class ChannelOrderFeeConfiguration : IEntityTypeConfiguration<ChannelOrderFee>
{
    public void Configure(EntityTypeBuilder<ChannelOrderFee> b)
    {
        b.ToTable("channel_order_fees", MarketplacesSchema.Name, t => t.HasCheckConstraint("ck_channel_order_fees_amount", "amount >= 0"));
        // Filho criado com o id já preenchido e adicionado pela coleção do pedido gravado: sem isto o EF o trataria como existente (UPDATE de 0 linhas).
        b.Property(e => e.Id).ValueGeneratedNever();
        b.Property(e => e.Kind).HasMaxLength(ChannelFeeKinds.KindMax);
        b.Property(e => e.Amount).HasPrecision(18, 2);
        b.Property(e => e.Direction).HasConversion<string>().HasMaxLength(16);
        b.Property(e => e.Stage).HasConversion<string>().HasMaxLength(16);
        b.Property(e => e.Source).HasConversion<string>().HasMaxLength(24);
        b.Property(e => e.ExternalRef).HasMaxLength(ChannelOrderFee.ExternalRefMax);
        b.Ignore(e => e.SignedAmount);
        b.HasIndex(e => new { e.ChannelOrderId, e.Kind, e.Stage, e.ExternalRef }).IsUnique().AreNullsDistinct(false).HasDatabaseName(ChannelOrderFee.UniqueIndex);
    }
}

/// <summary><c>marketplaces.channel_fee_accounts</c> (modelo §2.1, MKT-00l): "Onde lançar cada tarifa"; única por (conta, tipo); a conta do plano é só id (ADR 0006).</summary>
internal sealed class ChannelFeeAccountConfiguration : IEntityTypeConfiguration<ChannelFeeAccount>
{
    public void Configure(EntityTypeBuilder<ChannelFeeAccount> b)
    {
        b.ToTable("channel_fee_accounts", MarketplacesSchema.Name);
        b.Property(e => e.FeeKind).HasMaxLength(ChannelFeeKinds.KindMax);
        b.HasOne<ChannelAccount>().WithMany().HasForeignKey(e => e.AccountId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(e => new { e.AccountId, e.FeeKind }).IsUnique().HasDatabaseName(ChannelFeeAccount.UniqueIndex);
    }
}

/// <summary>
/// <c>marketplaces.payout_imports</c> (modelo §2.5, MKT-00m1): um repasse por (conta, período) enquanto não recusado e no máximo um por (conta, SHA-256 do arquivo).
/// Origem, situação e valores conferidos no domínio, sem <c>CHECK</c> fechado (A-10); o anexo é só o id.
/// </summary>
internal sealed class PayoutImportConfiguration : IEntityTypeConfiguration<PayoutImport>
{
    public void Configure(EntityTypeBuilder<PayoutImport> b)
    {
        b.ToTable("payout_imports", MarketplacesSchema.Name);
        b.Property(e => e.Number).HasMaxLength(30);
        b.Property(e => e.Source).HasConversion<string>().HasMaxLength(8);
        b.Property(e => e.Status).HasConversion<string>().HasMaxLength(16);
        b.Property(e => e.FileSha256).HasMaxLength(64);
        b.Property(e => e.TotalIn).HasPrecision(18, 2);
        b.Property(e => e.TotalOut).HasPrecision(18, 2);
        b.Property(e => e.TotalNet).HasPrecision(18, 2);
        b.Property(e => e.TolerancePerOrder).HasPrecision(18, 2);
        b.Property(e => e.ConfirmJustification).HasMaxLength(500);
        b.Property(e => e.ConfirmDecisions).HasMaxLength(8000);
        b.Property(e => e.UndoReason).HasMaxLength(200);
        b.Ignore(e => e.RequiresStatement);
        b.Ignore(e => e.IsConfirmed);
        b.HasOne<ChannelAccount>().WithMany().HasForeignKey(e => e.AccountId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(e => new { e.AccountId, e.PeriodFrom, e.PeriodTo }).IsUnique().HasFilter("status <> 'Rejected'").HasDatabaseName(PayoutImport.PeriodIndex);
        b.HasIndex(e => new { e.AccountId, e.FileSha256 }).IsUnique().HasFilter("file_sha256 IS NOT NULL").HasDatabaseName(PayoutImport.FileIndex);
        b.HasIndex(e => e.PeriodTo).HasDatabaseName("ix_payout_imports_period_to");
        b.HasIndex(e => e.AttachmentPurgeAfter).HasFilter("attachment_purged_at IS NULL AND file_attachment_id IS NOT NULL").HasDatabaseName("ix_payout_imports_purge");
    }
}

/// <summary><c>marketplaces.payout_releases</c> (modelo §2.5): única por (conta, referência no canal), para reimportar sem duplicar. Pedido e título são só ids. Sem dado pessoal.</summary>
internal sealed class PayoutReleaseConfiguration : IEntityTypeConfiguration<PayoutRelease>
{
    public void Configure(EntityTypeBuilder<PayoutRelease> b)
    {
        b.ToTable("payout_releases", MarketplacesSchema.Name);
        b.Property(e => e.ExternalRef).HasMaxLength(PayoutInput.ExternalRefMax);
        b.Property(e => e.Kind).HasMaxLength(PayoutReleaseKinds.KindMax);
        b.Property(e => e.FeeKind).HasMaxLength(ChannelFeeKinds.KindMax);
        b.Property(e => e.ChannelOrderExternalId).HasMaxLength(ChannelValues.ExternalIdMax);
        b.Property(e => e.Match).HasConversion<string>().HasMaxLength(16);
        b.Property(e => e.GrossAmount).HasPrecision(18, 2);
        b.Property(e => e.FeeAmount).HasPrecision(18, 2);
        b.Property(e => e.NetAmount).HasPrecision(18, 2);
        b.Property(e => e.ExpectedNet).HasPrecision(18, 2);
        b.Property(e => e.Difference).HasPrecision(18, 2);
        b.HasOne<PayoutImport>().WithMany().HasForeignKey(e => e.ImportId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(e => new { e.AccountId, e.ExternalRef }).IsUnique().HasDatabaseName(PayoutRelease.ExternalIndex);
        b.HasIndex(e => e.ImportId).HasDatabaseName("ix_payout_releases_import");
        b.HasIndex(e => e.ChannelOrderId).HasFilter("channel_order_id IS NOT NULL").HasDatabaseName("ix_payout_releases_order");
    }
}

/// <summary>
/// <c>marketplaces.listing_drafts</c> (MKT-06a): a ficha do anúncio, uma por (conta, produto, tipo de anúncio) enquanto não encerrada e não excluída (P6-04).
/// Situação e condição são texto conferido no domínio, sem <c>CHECK</c> fechado (A-10). O produto e o item são só ids (ADR 0006). Auditada.
/// </summary>
internal sealed class ListingDraftConfiguration : IEntityTypeConfiguration<ListingDraft>
{
    public void Configure(EntityTypeBuilder<ListingDraft> b)
    {
        b.ToTable("listing_drafts", MarketplacesSchema.Name);
        b.Property(e => e.ListingType).HasMaxLength(ListingDraftLimits.ListingTypeMax);
        b.Property(e => e.Status).HasConversion<string>().HasMaxLength(24);
        b.Property(e => e.Condition).HasConversion<string>().HasMaxLength(16);
        b.Property(e => e.Title).HasMaxLength(ListingDraftLimits.TitleMax);
        b.Property(e => e.GroupName).HasMaxLength(ListingDraftLimits.TitleMax);
        b.Property(e => e.Sku).HasMaxLength(ListingDraftLimits.SkuMax);
        b.Property(e => e.Description).HasMaxLength(ListingDraftLimits.DescriptionMax);
        b.Property(e => e.DescriptionError).HasMaxLength(ListingMediaLimits.ReasonMax);
        b.Property(e => e.CategoryId).HasMaxLength(ListingDraftLimits.CategoryMax);
        b.Property(e => e.PreviewVersion).HasMaxLength(64);
        b.Property(e => e.PreviewPrice).HasPrecision(18, 2);
        b.Property(e => e.PublishedContentHash).HasMaxLength(64);
        // MKT-06f: "O produto mudou" e o envio das alterações.
        b.Property(e => e.ChangedFields).HasMaxLength(ListingDraftRules.MessageMax);
        b.Property(e => e.ChannelUpdateError).HasMaxLength(ListingDraftRules.MessageMax);
        // Revisão M2: o conteúdo confirmado no "Enviar alterações" (a fila só envia esse).
        b.Property(e => e.ChannelUpdateFingerprint).HasMaxLength(64);
        b.Property(e => e.ModerationReason).HasMaxLength(ListingModerationLimits.TextMax);
        b.Property(e => e.ModerationRemedy).HasMaxLength(ListingModerationLimits.TextMax);
        b.Property(e => e.ModerationSection).HasMaxLength(ListingModerationLimits.SectionMax);
        b.Property(e => e.PublishNote).HasMaxLength(ListingDraftRules.MessageMax);
        b.Property(e => e.PreviewShape).HasConversion<string>().HasMaxLength(24);
        // MKT-06g: o lote da ficha e o teto do dia (fichas com tentativa de publicar nas últimas 24 h, por conta).
        b.HasOne<ListingBatch>().WithMany().HasForeignKey(e => e.BatchId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(e => e.BatchId).HasFilter("batch_id IS NOT NULL").HasDatabaseName("ix_listing_drafts_batch");
        b.HasIndex(e => new { e.AccountId, e.PublishAttemptAt }).HasFilter("publish_attempt_at IS NOT NULL").HasDatabaseName("ix_listing_drafts_publish_window");
        b.HasIndex(e => new { e.Status, e.UpdatedAt }).HasFilter("NOT is_deleted AND status IN ('UnderReview', 'Checking', 'Publishing')").HasDatabaseName("ix_listing_drafts_follow_up");
        b.HasOne<ChannelAccount>().WithMany().HasForeignKey(e => e.AccountId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(e => new { e.AccountId, e.ProductId, e.ListingType }).IsUnique().AreNullsDistinct(false)
            .HasFilter("NOT is_deleted AND status <> 'Closed'").HasDatabaseName(ListingDraft.OpenIndex);
        b.HasIndex(e => new { e.AccountId, e.IsDeleted, e.UpdatedAt }).HasDatabaseName("ix_listing_drafts_account");
        b.HasIndex(e => e.ProductId).HasDatabaseName("ix_listing_drafts_product");
        b.HasIndex(e => e.ItemId).HasDatabaseName("ix_listing_drafts_item");
    }
}

/// <summary><c>marketplaces.listing_draft_issues</c> (MKT-06a CA 7): pendências calculadas da ficha, uma linha por pendência (A-10), trocadas a cada recálculo.</summary>
internal sealed class ListingDraftIssueConfiguration : IEntityTypeConfiguration<ListingDraftIssue>
{
    public void Configure(EntityTypeBuilder<ListingDraftIssue> b)
    {
        b.ToTable("listing_draft_issues", MarketplacesSchema.Name);
        b.Property(e => e.Field).HasMaxLength(ListingDraftRules.FieldMax);
        b.Property(e => e.Code).HasMaxLength(ListingDraftRules.CodeMax);
        b.Property(e => e.Message).HasMaxLength(ListingDraftRules.MessageMax);
        b.Property(e => e.Action).HasMaxLength(ListingDraftRules.ActionMax);
        b.Property(e => e.ActionLabel).HasMaxLength(ListingDraftRules.ActionLabelMax);
        b.HasOne<ListingDraft>().WithMany().HasForeignKey(e => e.DraftId).OnDelete(DeleteBehavior.Cascade);
        b.HasIndex(e => e.DraftId).HasDatabaseName("ix_listing_draft_issues_draft");
    }
}

/// <summary><c>marketplaces.listing_draft_attributes</c> (MKT-06b): valores gravados da ficha técnica, um por (ficha, atributo); "Do produto" não é gravado.</summary>
internal sealed class ListingDraftAttributeConfiguration : IEntityTypeConfiguration<ListingDraftSpecValue>
{
    public void Configure(EntityTypeBuilder<ListingDraftSpecValue> b)
    {
        b.ToTable("listing_draft_attributes", MarketplacesSchema.Name);
        b.Property(e => e.AttributeId).HasMaxLength(ChannelValues.ExternalIdMax);
        b.Property(e => e.ValueId).HasMaxLength(ChannelValues.ExternalIdMax);
        b.Property(e => e.Value).HasMaxLength(ListingSpecLimits.ValueMax);
        b.Property(e => e.Unit).HasMaxLength(ListingSpecLimits.UnitMax);
        b.Property(e => e.Origin).HasConversion<string>().HasMaxLength(16);
        b.HasOne<ListingDraft>().WithMany().HasForeignKey(e => e.DraftId).OnDelete(DeleteBehavior.Cascade);
        b.HasIndex(e => new { e.DraftId, e.AttributeId }).IsUnique().HasDatabaseName(ListingDraftSpecValue.DraftAttributeIndex);
    }
}

/// <summary><c>marketplaces.category_memory</c> (MKT-06b CA 6): por conta, a categoria do ERP → a última categoria do canal usada.</summary>
internal sealed class CategoryMemoryConfiguration : IEntityTypeConfiguration<CategoryMemory>
{
    public void Configure(EntityTypeBuilder<CategoryMemory> b)
    {
        b.ToTable("category_memory", MarketplacesSchema.Name);
        b.Property(e => e.ChannelCategoryId).HasMaxLength(ChannelValues.ExternalIdMax);
        b.HasOne<ChannelAccount>().WithMany().HasForeignKey(e => e.AccountId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(e => new { e.AccountId, e.ErpCategoryId }).IsUnique().HasDatabaseName(CategoryMemory.AccountCategoryIndex);
    }
}

/// <summary><c>marketplaces.listing_status_requests</c> (MKT-06f CA 10): pedidos de pausar, reativar e encerrar, um ou vários anúncios, com a retenção para aprovar.</summary>
internal sealed class ListingStatusRequestConfiguration : IEntityTypeConfiguration<ListingStatusRequest>
{
    public void Configure(EntityTypeBuilder<ListingStatusRequest> b)
    {
        b.ToTable("listing_status_requests", MarketplacesSchema.Name);
        b.Property(e => e.Action).HasConversion<string>().HasMaxLength(16);
        b.Property(e => e.State).HasConversion<string>().HasMaxLength(16);
        b.Property(e => e.Version).IsRowVersion();
        b.HasOne<ChannelAccount>().WithMany().HasForeignKey(e => e.AccountId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(e => new { e.AccountId, e.State, e.RequestedAt }).HasDatabaseName("ix_listing_status_requests_account_state");
    }
}

/// <summary><c>marketplaces.listing_adoptions</c> (MKT-06i): a adoção de um anúncio importado (a leitura saneada, o resultado e a ficha criada).</summary>
internal sealed class ListingAdoptionConfiguration : IEntityTypeConfiguration<ListingAdoption>
{
    public void Configure(EntityTypeBuilder<ListingAdoption> b)
    {
        b.ToTable("listing_adoptions", MarketplacesSchema.Name);
        b.Property(e => e.State).HasConversion<string>().HasMaxLength(16);
        b.Property(e => e.Reason).HasMaxLength(ListingAdoptionRules.ReasonMax);
        b.Property(e => e.Content).HasColumnType("jsonb");
        b.Property(e => e.ContentHash).HasMaxLength(64);
        b.Property(e => e.Version).IsRowVersion();
        b.HasOne<ChannelAccount>().WithMany().HasForeignKey(e => e.AccountId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Listing>().WithMany().HasForeignKey(e => e.ListingId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<ListingAdoptionBatch>().WithMany().HasForeignKey(e => e.BatchId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(e => new { e.AccountId, e.ListingId, e.CreatedAt }).HasDatabaseName("ix_listing_adoptions_account_listing");
        // Revisão M2: o teto do dia conta pela entrada na fila.
        b.HasIndex(e => new { e.AccountId, e.QueuedAt }).HasFilter("queued_at IS NOT NULL").HasDatabaseName("ix_listing_adoptions_account_window");
        // Revisão M4: uma adoção aberta por anúncio da conta (duplo clique e lotes simultâneos viram 409).
        b.HasIndex(e => new { e.AccountId, e.ListingId }).IsUnique().HasFilter("state IN ('Waiting', 'Reading', 'Ready')")
            .HasDatabaseName(ListingAdoption.OpenIndex);
        b.HasIndex(e => e.BatchId).HasFilter("batch_id IS NOT NULL").HasDatabaseName("ix_listing_adoptions_batch");
    }
}

/// <summary><c>marketplaces.adoption_batches</c> (MKT-06i CA 14): o lote de adoção, com a prévia vista, quem criou, quem aprovou e a retenção.</summary>
internal sealed class ListingAdoptionBatchConfiguration : IEntityTypeConfiguration<ListingAdoptionBatch>
{
    public void Configure(EntityTypeBuilder<ListingAdoptionBatch> b)
    {
        b.ToTable("adoption_batches", MarketplacesSchema.Name);
        b.Property(e => e.State).HasConversion<string>().HasMaxLength(16);
        b.Property(e => e.Preview).HasMaxLength(ListingAdoptionBatch.PreviewMax);
        b.Property(e => e.Version).IsRowVersion();
        b.HasOne<ChannelAccount>().WithMany().HasForeignKey(e => e.AccountId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(e => new { e.AccountId, e.State, e.RequestedAt }).HasDatabaseName("ix_adoption_batches_account_state");
    }
}

/// <summary><c>marketplaces.listing_batches</c> (MKT-06g): o lote de publicação (a seleção que virou fichas).</summary>
internal sealed class ListingBatchConfiguration : IEntityTypeConfiguration<ListingBatch>
{
    public void Configure(EntityTypeBuilder<ListingBatch> b)
    {
        b.ToTable("listing_batches", MarketplacesSchema.Name);
        b.Property(e => e.State).HasConversion<string>().HasMaxLength(16);
        b.Property(e => e.ListingType).HasMaxLength(ListingDraftLimits.ListingTypeMax);
        b.Property(e => e.Filters).HasMaxLength(ListingBatch.FiltersMaxLength);
        b.Property(e => e.Skipped).HasMaxLength(ListingBatch.SkippedMaxLength);
        b.Property(e => e.Version).IsRowVersion();
        b.HasOne<ChannelAccount>().WithMany().HasForeignKey(e => e.AccountId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(e => new { e.AccountId, e.CreatedAt }).HasDatabaseName("ix_listing_batches_account");
    }
}

/// <summary><c>marketplaces.listing_batch_sends</c> (MKT-06g CA 5, 6 e 10): os envios do lote, com a prévia vista e a retenção para aprovar.</summary>
internal sealed class ListingBatchSendConfiguration : IEntityTypeConfiguration<ListingBatchSend>
{
    public void Configure(EntityTypeBuilder<ListingBatchSend> b)
    {
        b.ToTable("listing_batch_sends", MarketplacesSchema.Name);
        b.Property(e => e.State).HasConversion<string>().HasMaxLength(16);
        b.Property(e => e.Preview).HasMaxLength(ListingBatchSend.PreviewMaxLength);
        b.Property(e => e.PreviewVersion).HasMaxLength(64);
        b.Property(e => e.Version).IsRowVersion();
        b.HasOne<ListingBatch>().WithMany().HasForeignKey(e => e.BatchId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<ChannelAccount>().WithMany().HasForeignKey(e => e.AccountId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(e => new { e.AccountId, e.State, e.RequestedAt }).HasDatabaseName("ix_listing_batch_sends_account_state");
        b.HasIndex(e => e.BatchId).HasDatabaseName("ix_listing_batch_sends_batch");
    }
}

/// <summary><c>marketplaces.listing_draft_channel_reads</c> (MKT-06b): leituras por conta do canal para a ficha, uma por (ficha, tipo); nunca no cache comum.</summary>
internal sealed class ListingDraftChannelReadConfiguration : IEntityTypeConfiguration<ListingDraftChannelRead>
{
    public void Configure(EntityTypeBuilder<ListingDraftChannelRead> b)
    {
        b.ToTable("listing_draft_channel_reads", MarketplacesSchema.Name);
        b.Property(e => e.Kind).HasConversion<string>().HasMaxLength(16);
        b.Property(e => e.InputKey).HasMaxLength(ListingDraftChannelRead.InputKeyMax);
        b.Property(e => e.Data).HasMaxLength(ListingDraftChannelRead.DataMax);
        b.HasOne<ListingDraft>().WithMany().HasForeignKey(e => e.DraftId).OnDelete(DeleteBehavior.Cascade);
        b.HasIndex(e => new { e.DraftId, e.Kind }).IsUnique().HasDatabaseName(ListingDraftChannelRead.DraftKindIndex);
    }
}

/// <summary><c>marketplaces.listing_draft_pictures</c> (MKT-06c CA 1): as fotos escolhidas na ficha, uma por (ficha, anexo), com o hash e a posição.</summary>
internal sealed class ListingDraftPictureConfiguration : IEntityTypeConfiguration<ListingDraftPicture>
{
    public void Configure(EntityTypeBuilder<ListingDraftPicture> b)
    {
        b.ToTable("listing_draft_pictures", MarketplacesSchema.Name);
        b.Property(e => e.Sha256).HasMaxLength(ListingMediaLimits.Sha256Length);
        b.HasOne<ListingDraft>().WithMany().HasForeignKey(e => e.DraftId).OnDelete(DeleteBehavior.Cascade);
        b.HasIndex(e => new { e.DraftId, e.AttachmentId }).IsUnique().HasDatabaseName(ListingDraftPicture.DraftAttachmentIndex);
    }
}

/// <summary>
/// <c>marketplaces.listing_draft_variations</c> (MKT-06e): uma linha por (ficha, produto da variação), com a marca, as ligações de valor (JSON fechado, lido em C#),
/// e a publicação por variação (chave, situação, id no canal). O produto é só um id (ADR 0006).
/// </summary>
internal sealed class ListingDraftVariationConfiguration : IEntityTypeConfiguration<ListingDraftVariation>
{
    public void Configure(EntityTypeBuilder<ListingDraftVariation> b)
    {
        b.ToTable("listing_draft_variations", MarketplacesSchema.Name);
        b.Property(e => e.Choices).HasMaxLength(ListingDraftVariation.ChoicesMax);
        b.Property(e => e.Status).HasConversion<string>().HasMaxLength(16);
        b.Property(e => e.ExternalId).HasMaxLength(ChannelValues.ExternalIdMax);
        b.Property(e => e.Note).HasMaxLength(ListingDraftRules.MessageMax);
        b.Property(e => e.PreviewPrice).HasPrecision(18, 2);
        b.HasOne<ListingDraft>().WithMany().HasForeignKey(e => e.DraftId).OnDelete(DeleteBehavior.Cascade);
        b.HasIndex(e => new { e.DraftId, e.ProductId }).IsUnique().HasDatabaseName(ListingDraftVariation.DraftProductIndex);
        b.HasIndex(e => e.ProductId).HasDatabaseName("ix_listing_draft_variations_product");
    }
}

/// <summary><c>marketplaces.variation_memory</c> (MKT-06e CA 2): por conta e categoria do canal, o atributo da grade (normalizado) → o atributo do canal.</summary>
internal sealed class VariationMemoryConfiguration : IEntityTypeConfiguration<VariationMemory>
{
    public void Configure(EntityTypeBuilder<VariationMemory> b)
    {
        b.ToTable("variation_memory", MarketplacesSchema.Name);
        b.Property(e => e.CategoryId).HasMaxLength(ListingDraftLimits.CategoryMax);
        b.Property(e => e.GradeName).HasMaxLength(ListingVariationRules.NameMax);
        b.Property(e => e.AttributeId).HasMaxLength(ChannelValues.ExternalIdMax);
        b.HasOne<ChannelAccount>().WithMany().HasForeignKey(e => e.AccountId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(e => new { e.AccountId, e.CategoryId, e.GradeName }).IsUnique().HasDatabaseName(VariationMemory.AccountCategoryNameIndex);
    }
}

/// <summary><c>marketplaces.channel_pictures</c> (MKT-06c CA 4 a 6): a foto no canal por (conta, hash): o id devolvido ou o motivo da recusa.</summary>
internal sealed class ChannelPictureConfiguration : IEntityTypeConfiguration<ChannelPicture>
{
    public void Configure(EntityTypeBuilder<ChannelPicture> b)
    {
        b.ToTable("channel_pictures", MarketplacesSchema.Name);
        b.Property(e => e.Sha256).HasMaxLength(ListingMediaLimits.Sha256Length);
        b.Property(e => e.ExternalId).HasMaxLength(ChannelValues.ExternalIdMax);
        b.Property(e => e.Status).HasConversion<string>().HasMaxLength(16);
        b.Property(e => e.Reason).HasMaxLength(ListingMediaLimits.ReasonMax);
        b.HasOne<ChannelAccount>().WithMany().HasForeignKey(e => e.AccountId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(e => new { e.AccountId, e.Sha256 }).IsUnique().HasDatabaseName(ChannelPicture.AccountHashIndex);
    }
}
