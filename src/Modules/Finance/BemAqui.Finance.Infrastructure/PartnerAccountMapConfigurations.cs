using BemAqui.Finance.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace BemAqui.Finance.Infrastructure;

/// <summary>Mapa de contas do aplicativo parceiro (INT-13): uma linha por aplicativo, caminho, tipo e categoria (vazia no mapa do tipo).</summary>
internal sealed class PartnerAccountRuleConfiguration : IEntityTypeConfiguration<PartnerAccountRule>
{
    public void Configure(EntityTypeBuilder<PartnerAccountRule> b)
    {
        b.ToTable("partner_account_rules", FinanceSchema.Name);
        b.Property(e => e.ClientId).HasMaxLength(40);
        b.Property(e => e.Path).HasConversion<string>().HasMaxLength(12);
        b.Property(e => e.LineType).HasMaxLength(40);
        b.Property(e => e.Category).HasMaxLength(40);
        b.HasIndex(e => new { e.ClientId, e.Path, e.LineType, e.Category }).IsUnique().HasDatabaseName("ix_partner_account_rules_key");
    }
}

/// <summary>Chave de conta do aplicativo → conta financeira (INT-13 CA 6b): uma conta por chave.</summary>
internal sealed class PartnerAccountKeyConfiguration : IEntityTypeConfiguration<PartnerAccountKey>
{
    public void Configure(EntityTypeBuilder<PartnerAccountKey> b)
    {
        b.ToTable("partner_account_keys", FinanceSchema.Name);
        b.Property(e => e.ClientId).HasMaxLength(40);
        b.Property(e => e.AccountKey).HasMaxLength(40);
        b.HasIndex(e => new { e.ClientId, e.AccountKey }).IsUnique().HasDatabaseName("ix_partner_account_keys_key");
    }
}

/// <summary>Centro de custo padrão e conferência do mapa, um por aplicativo (INT-13 CA 6 e 8).</summary>
internal sealed class PartnerAccountSettingsConfiguration : IEntityTypeConfiguration<PartnerAccountSettings>
{
    public void Configure(EntityTypeBuilder<PartnerAccountSettings> b)
    {
        b.ToTable("partner_account_settings", FinanceSchema.Name);
        b.Property(e => e.ClientId).HasMaxLength(40);
        b.HasIndex(e => e.ClientId).IsUnique().HasDatabaseName("ix_partner_account_settings_client");
        b.Property(e => e.LimitDailyAmount).HasPrecision(18, 2); // INT-18
        b.Property(e => e.LimitSingleAmount).HasPrecision(18, 2);
    }
}

/// <summary>Chaves que o aplicativo enviou sem mapa (INT-13 CA 3 e 6b): uma por aplicativo, tipo de pendência e chave.</summary>
internal sealed class PartnerAccountPendingConfiguration : IEntityTypeConfiguration<PartnerAccountPending>
{
    public void Configure(EntityTypeBuilder<PartnerAccountPending> b)
    {
        b.ToTable("partner_account_pending", FinanceSchema.Name);
        b.Property(e => e.ClientId).HasMaxLength(40);
        b.Property(e => e.Kind).HasMaxLength(12);
        b.Property(e => e.Path).HasMaxLength(12);
        b.Property(e => e.LineType).HasMaxLength(40);
        b.Property(e => e.Category).HasMaxLength(40);
        b.Property(e => e.AccountKey).HasMaxLength(40);
        b.HasIndex(e => new { e.ClientId, e.Kind, e.Path, e.LineType, e.Category, e.AccountKey }).IsUnique().HasDatabaseName("ix_partner_account_pending_key");
    }
}
