using BemAqui.BuildingBlocks.Persistence.Auditing;
using BemAqui.Platform.Application.Auth;
using BemAqui.Platform.Application.Conecta;
using BemAqui.Platform.Application.Modules;
using BemAqui.Platform.Application.Tenants;
using BemAqui.Platform.Domain;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Platform.Infrastructure.Catalog;

/// <summary>Banco de catálogo (schema <c>catalog</c>): tenants, domínios e planos (ADRs 0001 e 0004).</summary>
public sealed class CatalogDbContext(DbContextOptions<CatalogDbContext> options)
    : DbContext(options), IPlatformAuthDb, ITenantModulesDb, IPlatformTenantsDb, IConectaRegistrationDb, Application.PartnerApps.IPartnerAppsDb, Application.Marketplaces.IMarketplaceCatalogDb,
      Application.Releases.IProductionReleasesDb
{
    public const string Schema = "catalog";
    public const string ChangeChannel = "tenant_changed";

    public DbSet<Tenant> Tenants => Set<Tenant>();

    public DbSet<TenantDomain> TenantDomains => Set<TenantDomain>();

    /// <summary>Endereços de convite aprovados nas empresas de teste (INT-12a CA 14).</summary>
    public DbSet<SandboxInviteAddress> SandboxInviteAddresses => Set<SandboxInviteAddress>();

    public DbSet<Plan> Plans => Set<Plan>();

    public DbSet<ProvisioningLog> ProvisioningLogs => Set<ProvisioningLog>();

    public DbSet<PlatformAlert> PlatformAlerts => Set<PlatformAlert>();

    public DbSet<DemoModel> DemoModels => Set<DemoModel>();

    public DbSet<DemoRun> DemoRuns => Set<DemoRun>();

    public DbSet<PlanModule> PlanModules => Set<PlanModule>();

    public DbSet<TenantModule> TenantModules => Set<TenantModule>();

    public DbSet<TenantProfile> TenantProfiles => Set<TenantProfile>();

    public DbSet<PlatformAdmin> PlatformAdmins => Set<PlatformAdmin>();

    public DbSet<PlatformAdminToken> PlatformAdminTokens => Set<PlatformAdminToken>();

    public DbSet<PlatformRecoveryCode> PlatformRecoveryCodes => Set<PlatformRecoveryCode>();

    public DbSet<PlatformSession> PlatformSessions => Set<PlatformSession>();

    /// <summary>Registro deste ambiente no Conecta (INT-05): só o SHA-256 do segredo.</summary>
    public DbSet<ConectaRegistration> ConectaRegistrations => Set<ConectaRegistration>();

    public DbSet<ConectaRegistrationProof> ConectaRegistrationProofs => Set<ConectaRegistrationProof>();

    /// <summary>Aplicativos parceiros (INT-06a-2, ADR 0058 §3): cadastro, hashes dos segredos por ambiente e liberação por empresa.</summary>
    public DbSet<PartnerApp> PartnerApps => Set<PartnerApp>();

    public DbSet<PartnerAppSecret> PartnerAppSecrets => Set<PartnerAppSecret>();

    public DbSet<TenantPartnerApp> TenantPartnerApps => Set<TenantPartnerApp>();

    /// <summary>Retiradas da liberação ainda não confirmadas no tenant (INT-11 CA 18, T12).</summary>
    public DbSet<PartnerAppWithdrawal> PartnerAppWithdrawals => Set<PartnerAppWithdrawal>();

    /// <summary>Itens manuais do checklist de homologação marcados pelo super admin (INT-17 CA 3).</summary>
    public DbSet<PartnerAppChecklistMark> PartnerAppChecklistMarks => Set<PartnerAppChecklistMark>();

    /// <summary>Cotas do aplicativo do ERP nos canais de venda e a pausa do aplicativo (MKT-00d1 CA 11).</summary>
    public DbSet<MarketplaceAppQuota> MarketplaceAppQuotas => Set<MarketplaceAppQuota>();

    /// <summary>Recusas da credencial do aplicativo por empresa, para corroborar antes de pausar o aplicativo (MKT-00d1 I-2).</summary>
    public DbSet<MarketplaceAppRefusal> MarketplaceAppRefusals => Set<MarketplaceAppRefusal>();

    /// <summary>Erros da conta na renovação, por conta e empresa, para o disjuntor do canal (MKT-00b2 CA 11).</summary>
    public DbSet<MarketplaceAccountFailure> MarketplaceAccountFailures => Set<MarketplaceAccountFailure>();

    /// <summary>Caixa de entrada dos avisos dos canais (MKT-00c2): só canal, vendedor, tópico e recurso; nunca o corpo.</summary>
    public DbSet<MarketplaceNoticeInboxEntry> MarketplaceNoticeInbox => Set<MarketplaceNoticeInboxEntry>();

    /// <summary>Conferência dos avisos perdidos, uma linha por aplicativo (MKT-01b2).</summary>
    public DbSet<MarketplaceMissedNoticeRun> MarketplaceMissedNoticeRuns => Set<MarketplaceMissedNoticeRun>();

    /// <summary>Aplicativo do ERP em cada canal de venda (MKT-00b1, modelo §3): o segredo só cifrado.</summary>
    public DbSet<MarketplaceApp> MarketplaceApps => Set<MarketplaceApp>();

    /// <summary>Origens confiáveis dos avisos por canal (MKT-00c3): IPs e faixas, sem dado pessoal.</summary>
    public DbSet<MarketplaceNoticeSourceList> MarketplaceNoticeSources => Set<MarketplaceNoticeSourceList>();

    /// <summary>Usuários de teste criados na conta do dono do aplicativo (MKT-000b1): id, apelido e tipo; a senha nunca.</summary>
    public DbSet<MarketplaceTestUser> MarketplaceTestUsers => Set<MarketplaceTestUser>();

    /// <summary>Cache de categorias dos canais (MKT-06b, R-07): sem dado de empresa; escrito só pelo job de plataforma.</summary>
    public DbSet<ChannelCategory> ChannelCategories => Set<ChannelCategory>();

    public DbSet<ChannelCategoryFeature> ChannelCategoryAttributes => Set<ChannelCategoryFeature>();

    public DbSet<ChannelCategoryRequest> ChannelCategoryRequests => Set<ChannelCategoryRequest>();

    /// <summary>Índice de vendedores de canal: em qual empresa cada conta de vendedor está ativa, sem dado pessoal (MKT-00b1).</summary>
    public DbSet<MarketplaceSellerIndexEntry> MarketplaceSellerIndex => Set<MarketplaceSellerIndexEntry>();

    /// <summary>Pedidos de liberação da cobrança real e da emissão fiscal (LIB-01, ADR 0064): evidência sem segredo e decisão do super admin.</summary>
    public DbSet<ProductionReleaseRequest> ProductionReleaseRequests => Set<ProductionReleaseRequest>();

    public DbSet<ProductionReleaseDocument> ProductionReleaseDocuments => Set<ProductionReleaseDocument>();

    /// <summary>Auditoria das alterações do catálogo (ex.: suspensão de tenant), imutável como a dos tenants.</summary>
    public DbSet<AuditEntry> AuditEntries => Set<AuditEntry>();

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        BuildingBlocks.Persistence.UtcDateTimeOffsetConverter.Apply(configurationBuilder);
        base.ConfigureConventions(configurationBuilder);
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        modelBuilder.HasDefaultSchema(Schema);

        modelBuilder.Entity<Plan>(b =>
        {
            b.ToTable("plans");
            b.Property(e => e.Name).HasMaxLength(100);
            b.Property(e => e.Limits).HasColumnType("jsonb");
            b.Property(e => e.Price).HasPrecision(18, 2);
        });

        modelBuilder.Entity<Tenant>(b =>
        {
            b.ToTable("tenants");
            b.Property(e => e.Key).HasMaxLength(63);
            b.HasIndex(e => e.Key).IsUnique();
            b.Property(e => e.LegalName).HasMaxLength(200);
            b.Property(e => e.TradeName).HasMaxLength(200);
            b.Property(e => e.Document).HasMaxLength(18);
            b.Property(e => e.Status).HasConversion<string>().HasMaxLength(16);
            b.Property(e => e.DbName).HasMaxLength(63);
            b.Property(e => e.SchemaVersion).HasMaxLength(150);
            b.Property(e => e.WebhookKey).HasMaxLength(32);
            b.HasIndex(e => e.WebhookKey).IsUnique();
            b.Property(e => e.FiscalEnvironmentAllowed).HasConversion<string>().HasMaxLength(16);
            // INT-12a CA 1: marca da empresa de teste e o e-mail do Proprietário (as garantias fortes são gatilho e CHECK, na migration).
            b.Property(e => e.SandboxOwnerEmail).HasMaxLength(320);
            // DEMO-02 (ADR 0063 §1 e §4): tipo, papel, ramo e modo do 2FA; as garantias fortes (imutável, CHECKs) estão na migration (DemoCatalogSql).
            b.Property(e => e.Kind).HasConversion<string>().HasMaxLength(16).HasDefaultValue(BemAqui.SharedKernel.TenantKind.Live).HasSentinel(BemAqui.SharedKernel.TenantKind.Live);
            b.Property(e => e.DemoRole).HasConversion<string>().HasMaxLength(16);
            b.Property(e => e.DemoBranch).HasMaxLength(32);
            b.Property(e => e.TwoFactorMode).HasConversion<string>().HasMaxLength(8).HasDefaultValue(BemAqui.SharedKernel.TwoFactorMode.Rules).HasSentinel(BemAqui.SharedKernel.TwoFactorMode.Rules);
            b.Property(e => e.TwoFactorModeReason).HasMaxLength(500);
            b.Ignore(e => e.IsDemo);
            b.HasOne<Plan>().WithMany().HasForeignKey(e => e.PlanId).OnDelete(DeleteBehavior.Restrict);
            b.HasMany(e => e.Domains).WithOne().HasForeignKey(d => d.TenantId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<AuditEntry>(b =>
        {
            b.ToTable("audit_log", "audit");
            b.HasKey(e => e.Id);
            b.Property(e => e.Entity).HasMaxLength(128);
            b.Property(e => e.EntityId).HasMaxLength(64);
            b.Property(e => e.Action).HasMaxLength(64);
            b.Property(e => e.Changes).HasColumnType("jsonb");
            b.Property(e => e.Ip).HasMaxLength(64);
            b.Property(e => e.Origin).HasMaxLength(300);
            b.HasIndex(e => new { e.Entity, e.EntityId, e.At });
        });

        modelBuilder.Entity<PlatformAlert>(b =>
        {
            b.ToTable("platform_alerts");
            b.Property(e => e.Key).HasMaxLength(200);
            b.HasIndex(e => e.Key).IsUnique();
            b.Property(e => e.LastSummary).HasMaxLength(500);
        });

        // DEMO-03: estado dos modelos e execuções do motor de demonstração.
        modelBuilder.Entity<DemoModel>(b =>
        {
            b.ToTable("demo_models");
            b.HasKey(e => e.TenantId);
            b.Property(e => e.Branch).HasMaxLength(32);
            b.HasIndex(e => e.Branch).IsUnique();
            b.HasOne<Tenant>().WithMany().HasForeignKey(e => e.TenantId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<DemoRun>(b =>
        {
            b.ToTable("demo_runs");
            b.Property(e => e.Kind).HasConversion<string>().HasMaxLength(24);
            b.Property(e => e.Status).HasConversion<string>().HasMaxLength(16);
            b.Property(e => e.RequestedBy).HasMaxLength(320);
            b.Property(e => e.Steps).HasMaxLength(DemoRun.MaxSteps);
            b.Property(e => e.Error).HasMaxLength(2000);
            b.HasIndex(e => new { e.TenantId, e.StartedAt });
            b.HasOne<Tenant>().WithMany().HasForeignKey(e => e.TenantId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<ProvisioningLog>(b =>
        {
            b.ToTable("provisioning_logs");
            b.Property(e => e.Step).HasMaxLength(32);
            b.Property(e => e.Status).HasConversion<string>().HasMaxLength(16);
            b.Property(e => e.Message).HasMaxLength(2000);
            b.HasIndex(e => new { e.TenantId, e.At });
            b.HasOne<Tenant>().WithMany().HasForeignKey(e => e.TenantId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<PlanModule>(b =>
        {
            b.ToTable("plan_modules");
            b.Property(e => e.ModuleCode).HasMaxLength(32);
            b.HasIndex(e => new { e.PlanId, e.ModuleCode }).IsUnique();
            b.HasOne<Plan>().WithMany().HasForeignKey(e => e.PlanId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<TenantModule>(b =>
        {
            b.ToTable("tenant_modules");
            b.Property(e => e.ModuleCode).HasMaxLength(32);
            b.HasIndex(e => new { e.TenantId, e.ModuleCode }).IsUnique();
            b.HasOne<Tenant>().WithMany().HasForeignKey(e => e.TenantId).OnDelete(DeleteBehavior.Cascade);
        });

        // PERF-01 (ADR 0046): um perfil ativo por (tenant, perfil, segmento); segmento nulo conta como valor (NULLS NOT DISTINCT).
        modelBuilder.Entity<TenantProfile>(b =>
        {
            b.ToTable("tenant_profiles");
            b.Property(e => e.ProfileCode).HasMaxLength(32);
            b.Property(e => e.Segment).HasMaxLength(32);
            b.HasIndex(e => new { e.TenantId, e.ProfileCode, e.Segment }).IsUnique().AreNullsDistinct(false).HasFilter("removed_at IS NULL")
                .HasDatabaseName("ux_tenant_profiles_active");
            b.HasOne<Tenant>().WithMany().HasForeignKey(e => e.TenantId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<PlatformAdmin>(b =>
        {
            b.ToTable("platform_admins");
            b.Property(e => e.Email).HasMaxLength(320);
            b.Property(e => e.NormalizedEmail).HasMaxLength(320);
            b.HasIndex(e => e.NormalizedEmail).IsUnique();
            b.Property(e => e.PasswordHash).HasMaxLength(512);
            b.Property(e => e.SecurityStamp).HasMaxLength(64);
            b.Property(e => e.Status).HasConversion<string>().HasMaxLength(16);
            b.Property(e => e.TotpSecretCipher).HasMaxLength(1024);
        });

        modelBuilder.Entity<PlatformAdminToken>(b =>
        {
            b.ToTable("platform_admin_tokens");
            b.Property(e => e.TokenHash).HasMaxLength(64);
            b.HasIndex(e => e.TokenHash).IsUnique();
            b.Property(e => e.Purpose).HasConversion<string>().HasMaxLength(16);
            b.HasIndex(e => e.AdminId);
            b.HasOne<PlatformAdmin>().WithMany().HasForeignKey(e => e.AdminId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<PlatformRecoveryCode>(b =>
        {
            b.ToTable("platform_recovery_codes");
            b.Property(e => e.CodeHash).HasMaxLength(64);
            b.HasIndex(e => new { e.AdminId, e.CodeHash });
            b.HasOne<PlatformAdmin>().WithMany().HasForeignKey(e => e.AdminId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<PlatformSession>(b =>
        {
            b.ToTable("platform_sessions");
            b.Property(e => e.TokenHash).HasMaxLength(64);
            b.HasIndex(e => e.TokenHash).IsUnique();
            b.Property(e => e.Host).HasMaxLength(253);
            b.Property(e => e.CreatedByIp).HasMaxLength(64);
            b.HasIndex(e => e.AdminId);
            b.HasOne<PlatformAdmin>().WithMany().HasForeignKey(e => e.AdminId).OnDelete(DeleteBehavior.Restrict);
        });

        // INT-05: registro no Conecta e prova de domínio.
        modelBuilder.Entity<ConectaRegistration>(b =>
        {
            b.ToTable("conecta_registrations");
            b.HasIndex(e => e.ConectaEnvironmentId).IsUnique();
            b.Property(e => e.Host).HasMaxLength(253);
            b.Property(e => e.Status).HasConversion<string>().HasMaxLength(16);
            b.Property(e => e.SecretHash).HasMaxLength(64);
            b.Property(e => e.PendingSecretHash).HasMaxLength(64);
            b.Property(e => e.PreviousSecretHash).HasMaxLength(64);
            b.Property(e => e.ConfirmTokenCipher).HasMaxLength(1024);
            b.Property(e => e.StartUrl).HasMaxLength(500);
            b.Property(e => e.RedirectUri).HasMaxLength(500);
            b.Property(e => e.WebhookUrl).HasMaxLength(500);
        });

        modelBuilder.Entity<ConectaRegistrationProof>(b =>
        {
            b.ToTable("conecta_registration_proofs");
            b.Property(e => e.ProofHash).HasMaxLength(64);
            b.HasIndex(e => e.ProofHash).IsUnique();
            b.Property(e => e.Host).HasMaxLength(253);
            b.Property(e => e.Binding).HasMaxLength(64);
            b.HasIndex(e => e.ExpiresAt);
        });

        // INT-06a-2 (ADR 0058 §3): aplicativos parceiros. Só o SHA-256 dos segredos; liberação única por (tenant, aplicativo).
        modelBuilder.Entity<PartnerApp>(b =>
        {
            b.ToTable("partner_apps");
            b.Property(e => e.ClientId).HasMaxLength(64);
            b.HasIndex(e => e.ClientId).IsUnique();
            b.Property(e => e.Name).HasMaxLength(100);
            b.Property(e => e.Description).HasMaxLength(500);
            b.Property(e => e.LogoContentType).HasMaxLength(64);
            b.Property(e => e.TechnicalContactName).HasMaxLength(120);
            b.Property(e => e.TechnicalContactEmail).HasMaxLength(320);
            b.Property(e => e.TechnicalContactPhone).HasMaxLength(32);
            b.Property(e => e.StartUrl).HasMaxLength(500);
            b.Property(e => e.WebhookUrl).HasMaxLength(500);
            b.Property(e => e.Status).HasConversion<string>().HasMaxLength(16);
            b.Property(e => e.StatusReason).HasMaxLength(300);
            // INT-11 CA 11: o xmin (coluna de sistema) é a versão da linha; nada muda no esquema.
            b.Property(e => e.Version).IsRowVersion();
        });

        modelBuilder.Entity<PartnerAppSecret>(b =>
        {
            b.ToTable("partner_app_secrets");
            b.Property(e => e.Environment).HasConversion<string>().HasMaxLength(16);
            b.Property(e => e.SecretHash).HasMaxLength(64);
            b.HasIndex(e => e.SecretHash).IsUnique();
            b.HasIndex(e => new { e.PartnerAppId, e.Environment });
            b.HasOne<PartnerApp>().WithMany().HasForeignKey(e => e.PartnerAppId).OnDelete(DeleteBehavior.Restrict);
        });

        // INT-17 CA 3: item manual do checklist de homologação, um por aplicativo e item.
        modelBuilder.Entity<PartnerAppChecklistMark>(b =>
        {
            b.ToTable("partner_app_checklist_marks");
            b.Property(e => e.Item).HasMaxLength(PartnerAppChecklistMark.MaxItemLength);
            b.Property(e => e.Note).HasMaxLength(PartnerAppChecklistMark.MaxNoteLength);
            b.HasIndex(e => new { e.PartnerAppId, e.Item }).IsUnique();
            b.HasOne<PartnerApp>().WithMany().HasForeignKey(e => e.PartnerAppId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<MarketplaceAppQuota>(b =>
        {
            b.ToTable("marketplace_app_quotas");
            b.Property(e => e.Channel).HasMaxLength(32);
            b.Property(e => e.PauseReason).HasMaxLength(40);
            b.HasIndex(e => new { e.Channel, e.WindowStart }).IsUnique();
        });

        modelBuilder.Entity<MarketplaceAppRefusal>(b =>
        {
            b.ToTable("marketplace_app_refusals");
            b.Property(e => e.Channel).HasMaxLength(32);
            b.HasIndex(e => new { e.Channel, e.OccurredAt });
        });

        modelBuilder.Entity<MarketplaceAccountFailure>(b =>
        {
            b.ToTable("marketplace_account_failures");
            b.Property(e => e.Channel).HasMaxLength(32);
            b.Property(e => e.SellerId).HasMaxLength(64);
            b.HasIndex(e => new { e.Channel, e.OccurredAt });
        });

        // MKT-00c2: caixa de entrada dos avisos dos canais. Sem coluna para o corpo (S-2); o índice parcial junta o mesmo aviso reentregue antes da entrega.
        modelBuilder.Entity<MarketplaceNoticeInboxEntry>(b =>
        {
            b.ToTable("marketplace_notice_inbox");
            b.Property(e => e.Channel).HasMaxLength(MarketplaceNoticeInboxEntry.ChannelMax);
            b.Property(e => e.SellerId).HasMaxLength(MarketplaceNoticeInboxEntry.SellerIdMax);
            b.Property(e => e.Topic).HasMaxLength(MarketplaceNoticeInboxEntry.TopicMax);
            b.Property(e => e.ResourceId).HasMaxLength(MarketplaceNoticeInboxEntry.ResourceIdMax);
            b.Property(e => e.Status).HasConversion<string>().HasMaxLength(16);
            b.Property(e => e.Reason).HasMaxLength(MarketplaceNoticeInboxEntry.ReasonMax);
            b.HasIndex(e => new { e.Channel, e.SellerId, e.Topic, e.ResourceId }).IsUnique().HasFilter("status = 'Pending'")
                .HasDatabaseName(MarketplaceNoticeInboxEntry.PendingIndex);
            b.HasIndex(e => new { e.Status, e.NextAttemptAt });
            b.HasIndex(e => new { e.Status, e.ProcessedAt });
            // MKT-01b2: o aviso recuperado pela conferência dos perdidos do aplicativo.
            b.Property(e => e.MissedKey).HasMaxLength(MarketplaceNoticeInboxEntry.MissedKeyMax);
            b.HasIndex(e => new { e.Channel, e.MissedKey }).IsUnique().HasFilter("missed_key IS NOT NULL").HasDatabaseName(MarketplaceNoticeInboxEntry.MissedIndex);
            b.HasIndex(e => new { e.Channel, e.SellerId, e.ResourceId }).HasDatabaseName(MarketplaceNoticeInboxEntry.ResourceIndex);
        });

        // MKT-01b2: a conferência dos avisos perdidos, uma linha por aplicativo (canal).
        modelBuilder.Entity<MarketplaceMissedNoticeRun>(b =>
        {
            b.ToTable("marketplace_missed_notice_runs");
            b.Property(e => e.Channel).HasMaxLength(MarketplaceNoticeInboxEntry.ChannelMax);
            b.HasIndex(e => e.Channel).IsUnique().HasDatabaseName(MarketplaceMissedNoticeRun.ChannelIndex);
            b.Property(e => e.Cursor).HasMaxLength(MarketplaceMissedNoticeRun.CursorMax);
            b.Property(e => e.LastError).HasMaxLength(MarketplaceMissedNoticeRun.ErrorMax);
        });

        // LIB-01 (ADR 0064 §1): um pedido pendente por tipo e tenant (índice único parcial); número legível pela identidade.
        modelBuilder.Entity<ProductionReleaseRequest>(b =>
        {
            b.ToTable("production_release_requests");
            b.Property(e => e.Kind).HasMaxLength(16);
            b.Property(e => e.Number).UseIdentityByDefaultColumn();
            b.HasIndex(e => e.Number).IsUnique();
            b.Property(e => e.Status).HasConversion<string>().HasMaxLength(16);
            b.Property(e => e.SubjectName).HasMaxLength(200);
            b.Property(e => e.Evidence).HasColumnType("jsonb");
            b.Property(e => e.Fingerprint).HasMaxLength(64);
            b.Property(e => e.RequestedByName).HasMaxLength(200);
            b.Property(e => e.DecisionReason).HasMaxLength(300);
            b.Property(e => e.SuspensionReason).HasMaxLength(300);
            b.Property(e => e.PreviousValue).HasMaxLength(16);
            b.HasIndex(e => new { e.TenantId, e.Kind }).IsUnique().HasFilter("status = 'Pending'").HasDatabaseName("ux_production_release_requests_pending");
            b.HasIndex(e => new { e.TenantId, e.Kind, e.RequestedAt });
            b.HasOne<Tenant>().WithMany().HasForeignKey(e => e.TenantId).OnDelete(DeleteBehavior.Restrict); // o histórico de liberação não some com o tenant
        });

        // LIB-02 CA 3: o PDF da contadora do momento do pedido, um por pedido, fora da tabela do pedido (a fila não carrega o arquivo).
        modelBuilder.Entity<ProductionReleaseDocument>(b =>
        {
            b.ToTable("production_release_documents");
            b.Property(e => e.FileName).HasMaxLength(120);
            b.HasIndex(e => e.RequestId).IsUnique();
            b.HasOne<ProductionReleaseRequest>().WithMany().HasForeignKey(e => e.RequestId).OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_production_release_documents_request_id");
        });

        modelBuilder.Entity<SandboxInviteAddress>(b =>
        {
            b.ToTable("sandbox_invite_addresses");
            b.Property(e => e.Email).HasMaxLength(320);
            b.HasIndex(e => new { e.TenantId, e.Email }).IsUnique();
            b.HasOne<Tenant>().WithMany().HasForeignKey(e => e.TenantId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<TenantPartnerApp>(b =>
        {
            b.ToTable("tenant_partner_apps");
            b.HasIndex(e => new { e.TenantId, e.PartnerAppId }).IsUnique();
            b.HasIndex(e => e.PartnerAppId);
            b.HasOne<Tenant>().WithMany().HasForeignKey(e => e.TenantId).OnDelete(DeleteBehavior.Cascade);
            b.HasOne<PartnerApp>().WithMany().HasForeignKey(e => e.PartnerAppId).OnDelete(DeleteBehavior.Restrict);
        });

        // INT-11 CA 18 (T12): retirada pendente por (aplicativo, empresa); a aberta trava liberar de novo.
        modelBuilder.Entity<PartnerAppWithdrawal>(b =>
        {
            b.ToTable("partner_app_withdrawals");
            b.HasIndex(e => new { e.PartnerAppId, e.TenantId });
            b.HasIndex(e => e.ConfirmedAt);
            b.HasOne<PartnerApp>().WithMany().HasForeignKey(e => e.PartnerAppId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Tenant>().WithMany().HasForeignKey(e => e.TenantId).OnDelete(DeleteBehavior.Cascade);
        });

        // MKT-00b1 (modelo §3): aplicativo do canal (segredo só cifrado) e índice de vendedores, sem dado pessoal.
        modelBuilder.Entity<MarketplaceApp>(b =>
        {
            b.ToTable("marketplace_apps");
            b.Property(e => e.Channel).HasMaxLength(32);
            b.HasIndex(e => e.Channel).IsUnique();
            b.Property(e => e.ClientId).HasMaxLength(80);
            b.Property(e => e.OwnerSellerId).HasMaxLength(MarketplaceTestUser.ExternalIdMax);
            b.Property(e => e.CredentialsCipher).HasMaxLength(2048);
            b.Property(e => e.PreviousCredentialsCipher).HasMaxLength(2048);
            b.Property(e => e.PauseReason).HasMaxLength(200);
            b.Property(e => e.RedirectUri).HasMaxLength(500);
            b.Property(e => e.Status).HasConversion<string>().HasMaxLength(16);
            b.Property(e => e.PkceExceptionReason).HasMaxLength(300);
            b.Property(e => e.Version).IsRowVersion();
        });

        // MKT-00c3: origens confiáveis dos avisos, uma linha por canal (vale para todas as empresas do canal).
        modelBuilder.Entity<MarketplaceNoticeSourceList>(b =>
        {
            b.ToTable("marketplace_notice_sources");
            b.Property(e => e.Channel).HasMaxLength(32);
            b.HasIndex(e => e.Channel).IsUnique();
            b.Property(e => e.Entries).HasColumnType("text[]");
            b.Property(e => e.Method).HasMaxLength(16);
            b.Property(e => e.Version).IsRowVersion();
        });

        // MKT-000b1: usuários de teste criados pela plataforma, para a lista e o limite do canal. A senha não tem coluna.
        modelBuilder.Entity<MarketplaceTestUser>(b =>
        {
            b.ToTable("marketplace_test_users");
            b.Property(e => e.Channel).HasMaxLength(32);
            b.Property(e => e.ExternalUserId).HasMaxLength(MarketplaceTestUser.ExternalIdMax);
            b.Property(e => e.Nickname).HasMaxLength(MarketplaceTestUser.NicknameMax);
            b.Property(e => e.OwnerId).HasMaxLength(MarketplaceTestUser.ExternalIdMax);
            b.Property(e => e.Kind).HasMaxLength(16);
            b.HasIndex(e => new { e.Channel, e.OwnerId });
            b.HasIndex(e => new { e.Channel, e.ExternalUserId }).IsUnique().HasDatabaseName(MarketplaceTestUser.ChannelUserIndex);
            b.Property(e => e.StartHash).HasMaxLength(64);
            b.HasIndex(e => e.StartHash).IsUnique().HasDatabaseName(MarketplaceTestUser.StartIndex);
        });

        modelBuilder.Entity<MarketplaceSellerIndexEntry>(b =>
        {
            b.ToTable("marketplace_seller_index");
            b.Property(e => e.Channel).HasMaxLength(32);
            b.Property(e => e.SellerId).HasMaxLength(40);
            b.Property(e => e.Status).HasConversion<string>().HasMaxLength(16);
            b.HasIndex(e => new { e.Channel, e.SellerId }).IsUnique().HasFilter("status = 'Active'").HasDatabaseName(MarketplaceSellerIndexEntry.ActiveIndex);
            b.HasIndex(e => new { e.TenantId, e.AccountId });
            b.HasOne<Tenant>().WithMany().HasForeignKey(e => e.TenantId).OnDelete(DeleteBehavior.Cascade);
        });

        // MKT-06b (R-07): cache de categorias e atributos dos canais, sem dado de empresa, e os pedidos de leitura (um por canal e categoria).
        modelBuilder.Entity<ChannelCategory>(b =>
        {
            b.ToTable("channel_categories");
            b.Property(e => e.Channel).HasMaxLength(ChannelCategory.ChannelMax);
            b.Property(e => e.CategoryId).HasMaxLength(ChannelCategory.IdMax);
            b.Property(e => e.Site).HasMaxLength(ChannelCategory.SiteMax);
            b.Property(e => e.ParentId).HasMaxLength(ChannelCategory.IdMax);
            b.Property(e => e.Name).HasMaxLength(ChannelCategory.NameMax);
            b.Property(e => e.Path).HasMaxLength(ChannelCategory.PathMax);
            b.Property(e => e.State).HasMaxLength(ChannelCategory.StateMax);
            b.Property(e => e.MigratedTo).HasMaxLength(ChannelCategory.IdMax);
            b.Property(e => e.Conditions).HasColumnType("text[]");
            b.HasIndex(e => new { e.Channel, e.CategoryId }).IsUnique().HasDatabaseName(ChannelCategory.KeyIndex);
            b.HasIndex(e => new { e.Channel, e.ParentId });
        });

        modelBuilder.Entity<ChannelCategoryFeature>(b =>
        {
            b.ToTable("channel_category_attributes");
            b.Property(e => e.Channel).HasMaxLength(ChannelCategory.ChannelMax);
            b.Property(e => e.CategoryId).HasMaxLength(ChannelCategory.IdMax);
            b.Property(e => e.AttributeId).HasMaxLength(ChannelCategory.IdMax);
            b.Property(e => e.Name).HasMaxLength(ChannelCategory.NameMax);
            b.Property(e => e.ValueType).HasMaxLength(ChannelCategoryFeature.TypeMax);
            b.Property(e => e.Units).HasColumnType("text[]");
            b.Property(e => e.Tags).HasColumnType("text[]");
            b.Property(e => e.ValueIds).HasColumnType("text[]");
            b.Property(e => e.ValueNames).HasColumnType("text[]");
            b.HasIndex(e => new { e.Channel, e.CategoryId, e.AttributeId }).IsUnique().HasDatabaseName(ChannelCategoryFeature.KeyIndex);
        });

        modelBuilder.Entity<ChannelCategoryRequest>(b =>
        {
            b.ToTable("channel_category_requests");
            b.Property(e => e.Channel).HasMaxLength(ChannelCategory.ChannelMax);
            b.Property(e => e.CategoryId).HasMaxLength(ChannelCategory.IdMax);
            b.Property(e => e.LastError).HasMaxLength(ChannelCategoryRequest.ErrorMax);
            b.HasIndex(e => new { e.Channel, e.CategoryId }).IsUnique().HasDatabaseName(ChannelCategoryRequest.KeyIndex);
            b.HasIndex(e => new { e.Channel, e.NextAttemptAt });
            b.HasIndex(e => e.TenantId);
        });

        modelBuilder.Entity<TenantDomain>(b =>
        {
            b.ToTable("tenant_domains");
            b.Property(e => e.Host).HasMaxLength(253);
            b.HasIndex(e => e.Host).IsUnique();
        });
    }
}
