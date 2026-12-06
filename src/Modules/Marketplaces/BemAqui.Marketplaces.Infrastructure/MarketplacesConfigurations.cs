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
            t.HasCheckConstraint("ck_channel_accounts_stock_needs_orders", "NOT publish_stock_enabled OR import_orders_enabled"));
        b.Property(e => e.Channel).HasMaxLength(32);
        b.Property(e => e.SellerId).HasMaxLength(ChannelValues.ExternalIdMax);
        b.Property(e => e.Nickname).HasMaxLength(ChannelValues.NicknameMax);
        b.Property(e => e.Label).HasMaxLength(ChannelValues.LabelMax);
        b.Property(e => e.Status).HasConversion<string>().HasMaxLength(16);
        b.Property(e => e.StatusReason).HasMaxLength(ChannelValues.StatusReasonMax);
        b.Property(e => e.OriginEnvironment).HasMaxLength(ChannelAccount.OriginEnvironmentMax);
        b.Property(e => e.EmailSoldWithoutStock).HasDefaultValue(true).HasSentinel(true);
        b.Property(e => e.EmailShippingDeadline).HasDefaultValue(true).HasSentinel(true);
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
