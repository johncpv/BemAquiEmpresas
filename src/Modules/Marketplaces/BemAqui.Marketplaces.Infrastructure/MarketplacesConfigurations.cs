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
