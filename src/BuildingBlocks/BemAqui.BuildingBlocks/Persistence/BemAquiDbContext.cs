using System.Linq.Expressions;
using BemAqui.BuildingBlocks.Attachments;
using BemAqui.BuildingBlocks.Email;
using BemAqui.BuildingBlocks.Messaging;
using BemAqui.BuildingBlocks.Notifications;
using BemAqui.BuildingBlocks.Persistence.Auditing;
using BemAqui.BuildingBlocks.Persistence.Numbering;
using BemAqui.BuildingBlocks.Terms;
using BemAqui.BuildingBlocks.Webhooks;
using BemAqui.BuildingBlocks.WhatsApp;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.BuildingBlocks.Persistence;

/// <summary>
/// Base do DbContext de tenant: tabelas compartilhadas (<c>shared</c>, <c>audit</c>) e filtro global de
/// exclusão lógica. O <c>TenantDbContext</c> do Host deriva daqui e aplica as configurações dos módulos (ADR 0006).
/// </summary>
public abstract class BemAquiDbContext(DbContextOptions options) : DbContext(options)
{
    public const string SharedSchema = "shared";
    public const string AuditSchema = "audit";

    public DbSet<AuditEntry> AuditEntries => Set<AuditEntry>();

    public DbSet<NumberSequence> NumberSequences => Set<NumberSequence>();

    public DbSet<NumberFormatOverride> NumberFormatOverrides => Set<NumberFormatOverride>();

    public DbSet<OutboxMessage> OutboxMessages => Set<OutboxMessage>();

    public DbSet<InboxMessage> InboxMessages => Set<InboxMessage>();

    public DbSet<Attachment> Attachments => Set<Attachment>();

    public DbSet<Notification> Notifications => Set<Notification>();

    public DbSet<EmailLog> EmailLogs => Set<EmailLog>();

    public DbSet<IdempotencyRecord> IdempotencyRecords => Set<IdempotencyRecord>();

    /// <summary>Recusas da API dos aplicativos parceiros (INT-15 CA 4).</summary>
    public DbSet<Integration.PartnerApiRefusal> PartnerApiRefusals => Set<Integration.PartnerApiRefusal>();

    public DbSet<WebhookEvent> WebhookEvents => Set<WebhookEvent>();

    public DbSet<WebhookCredential> WebhookCredentials => Set<WebhookCredential>();

    public DbSet<OutboundSubscription> OutboundSubscriptions => Set<OutboundSubscription>();

    public DbSet<OutboundEvent> OutboundEvents => Set<OutboundEvent>();

    public DbSet<OutboundDelivery> OutboundDeliveries => Set<OutboundDelivery>();

    public DbSet<OutboundAttempt> OutboundAttempts => Set<OutboundAttempt>();

    public DbSet<WhatsAppLog> WhatsAppLogs => Set<WhatsAppLog>();

    public DbSet<WhatsAppOptOut> WhatsAppOptOuts => Set<WhatsAppOptOut>();

    public DbSet<WhatsAppSettings> WhatsAppSettingsRows => Set<WhatsAppSettings>();

    public DbSet<TermsTemplate> TermsTemplates => Set<TermsTemplate>();

    /// <summary>Todo <see cref="DateTimeOffset"/> vai ao banco em UTC, venha com o offset que vier (<see cref="UtcDateTimeOffsetConverter"/>).</summary>
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        UtcDateTimeOffsetConverter.Apply(configurationBuilder);
        base.ConfigureConventions(configurationBuilder);
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);

        modelBuilder.Entity<AuditEntry>(b =>
        {
            b.ToTable("audit_log", AuditSchema);
            b.HasKey(e => e.Id);
            b.Property(e => e.Entity).HasMaxLength(128);
            b.Property(e => e.EntityId).HasMaxLength(64);
            b.Property(e => e.Action).HasMaxLength(64);
            b.Property(e => e.Changes).HasColumnType("jsonb");
            b.Property(e => e.Ip).HasMaxLength(64);
            b.Property(e => e.Origin).HasMaxLength(300);
            b.HasIndex(e => new { e.Entity, e.EntityId, e.At });
        });

        modelBuilder.Entity<NumberSequence>(b =>
        {
            b.ToTable("number_sequences", SharedSchema);
            b.HasKey(e => e.Id);
            b.Property(e => e.DocType).HasMaxLength(16);
            b.HasIndex(e => new { e.DocType, e.Year }).IsUnique();
        });

        modelBuilder.Entity<NumberFormatOverride>(b =>
        {
            b.ToTable("number_formats", SharedSchema);
            b.HasKey(e => e.Id);
            b.Property(e => e.DocType).HasMaxLength(16);
            b.Property(e => e.Prefix).HasMaxLength(6);
            b.HasIndex(e => e.DocType).IsUnique();
        });

        modelBuilder.Entity<OutboxMessage>(b =>
        {
            b.ToTable("outbox_messages", SharedSchema);
            b.HasKey(e => e.Id);
            b.Property(e => e.Type).HasMaxLength(256);
            b.Property(e => e.Payload).HasColumnType("jsonb");
            b.HasIndex(e => new { e.ProcessedAt, e.DeadLetteredAt, e.NextAttemptAt, e.OccurredAt });
        });

        modelBuilder.Entity<InboxMessage>(b =>
        {
            b.ToTable("inbox_messages", SharedSchema);
            b.HasKey(e => new { e.MessageId, e.Handler });
            b.Property(e => e.Handler).HasMaxLength(256);
        });

        modelBuilder.Entity<Attachment>(b =>
        {
            b.ToTable("attachments", SharedSchema);
            b.HasKey(e => e.Id);
            b.Property(e => e.OwnerType).HasMaxLength(64);
            b.Property(e => e.FileName).HasMaxLength(200);
            b.Property(e => e.ContentType).HasMaxLength(128);
            b.Property(e => e.Sha256).HasMaxLength(64);
            b.Property(e => e.StoragePath).HasMaxLength(256);
            b.Property(e => e.ScanStatus).HasConversion<string>().HasMaxLength(16);
            b.HasIndex(e => new { e.OwnerType, e.OwnerId });
            b.HasIndex(e => e.ScanStatus);
        });

        modelBuilder.Entity<Notification>(b =>
        {
            b.ToTable("notifications", SharedSchema);
            b.HasKey(e => e.Id);
            b.Property(e => e.Type).HasMaxLength(64);
            b.Property(e => e.Title).HasMaxLength(200);
            b.Property(e => e.Link).HasMaxLength(512);
            b.HasIndex(e => new { e.UserId, e.ReadAt, e.CreatedAt });
            b.Property(e => e.DedupKey).HasMaxLength(200);
            b.HasIndex(e => new { e.UserId, e.DedupKey }).IsUnique().HasFilter("dedup_key IS NOT NULL").HasDatabaseName(NotificationService.DedupIndex);
        });

        modelBuilder.Entity<IdempotencyRecord>(b =>
        {
            b.ToTable("idempotency_records", SharedSchema);
            b.HasKey(e => e.Key);
            b.Property(e => e.Scope).HasMaxLength(256);
            b.Property(e => e.BodyHash).HasMaxLength(64);
            b.HasIndex(e => e.CreatedAt);
        });

        // INT-15 CA 4: recusas da API dos aplicativos parceiros, sem corpo e sem dado pessoal; lidas por aplicativo, da mais nova para a mais antiga.
        modelBuilder.Entity<Integration.PartnerApiRefusal>(b =>
        {
            b.ToTable("partner_api_refusals", SharedSchema);
            b.HasKey(e => e.Id);
            b.Property(e => e.ClientId).HasMaxLength(40);
            b.Property(e => e.Method).HasMaxLength(10);
            b.Property(e => e.Route).HasMaxLength(Integration.PartnerApiRefusalStore.MaxRouteLength);
            b.Property(e => e.Code).HasMaxLength(60);
            b.Property(e => e.Message).HasMaxLength(Integration.PartnerApiRefusalStore.MaxMessageLength);
            b.HasIndex(e => new { e.ClientId, e.OccurredAt }).HasDatabaseName("ix_partner_api_refusals_client_at");
            b.HasIndex(e => e.OccurredAt);
        });

        modelBuilder.Entity<EmailLog>(b =>
        {
            b.ToTable("email_logs", SharedSchema);
            b.HasKey(e => e.Id);
            b.Property(e => e.To).HasMaxLength(320);
            b.Property(e => e.Template).HasMaxLength(64);
            b.Property(e => e.Subject).HasMaxLength(300);
            b.Property(e => e.Model).HasColumnType("jsonb");
            b.Property(e => e.Status).HasConversion<string>().HasMaxLength(16);
            b.Property(e => e.Error).HasMaxLength(1000);
            b.Property(e => e.RelatedType).HasMaxLength(64);
            b.HasIndex(e => new { e.Status, e.CreatedAt });
            b.HasIndex(e => new { e.RelatedType, e.RelatedId });
            b.HasIndex(e => new { e.Template, e.CreatedAt });
        });

        // FND-16 (ADR 0031 §4): evento cru com deduplicação pelo id da entrega e pelo hash do corpo; credencial por provedor e escopo.
        modelBuilder.Entity<WebhookEvent>(b =>
        {
            b.ToTable("webhook_events", SharedSchema);
            b.HasKey(e => e.Id);
            b.Property(e => e.Provider).HasMaxLength(32);
            b.Property(e => e.ExternalId).HasMaxLength(WebhookReceiver.ExternalIdMaxLength + 8);
            b.Property(e => e.BodySha256).HasColumnType("bytea");
            b.Property(e => e.EventType).HasMaxLength(WebhookReceiver.EventTypeMaxLength);
            b.Property(e => e.Payload).HasColumnType("bytea");
            b.Property(e => e.Status).HasConversion<string>().HasMaxLength(16);
            b.Property(e => e.LastError).HasMaxLength(WebhookEvent.ErrorMaxLength);
            b.HasIndex(e => new { e.Provider, e.ExternalId }).IsUnique().HasDatabaseName(WebhookReceiver.UniqueExternalId);
            b.HasIndex(e => new { e.Provider, e.BodySha256 }).IsUnique().HasDatabaseName(WebhookReceiver.UniqueBodyHash);
            b.HasIndex(e => e.Status).HasFilter("status IN ('Received','Failed')").HasDatabaseName("ix_webhook_events_pending");
            b.HasIndex(e => e.ReceivedAt);
        });

        modelBuilder.Entity<WebhookCredential>(b =>
        {
            b.ToTable("webhook_tokens", SharedSchema);
            b.HasKey(e => e.Id);
            b.Property(e => e.Provider).HasMaxLength(32);
            b.Property(e => e.Kind).HasConversion<string>().HasMaxLength(16);
            b.Property(e => e.TokenHash).HasMaxLength(64);
            b.Property(e => e.PreviousTokenHash).HasMaxLength(64);
            b.Property(e => e.SecretCipher).HasMaxLength(1024);
            b.Property(e => e.PreviousSecretCipher).HasMaxLength(1024);
            b.HasIndex(e => new { e.Provider, e.ScopeId }).IsUnique();
        });

        // INT-02 (ADR 0053): avisos de saída para os aplicativos conectados (espelho da entrada).
        modelBuilder.Entity<OutboundSubscription>(b =>
        {
            b.ToTable("outbound_webhook_subscriptions", SharedSchema);
            b.HasKey(e => e.Id);
            b.Property(e => e.ClientId).HasMaxLength(40);
            b.Property(e => e.Url).HasMaxLength(OutboundSubscription.MaxUrlLength);
            b.Property(e => e.Events).HasColumnType("text[]");
            b.Property(e => e.Status).HasConversion<string>().HasMaxLength(16);
            b.Property(e => e.SecretCipher).HasMaxLength(1024);
            b.Property(e => e.PreviousSecretCipher).HasMaxLength(1024);
            b.HasIndex(e => e.ConnectionId).IsUnique();
            b.HasIndex(e => e.Status);
        });

        modelBuilder.Entity<OutboundEvent>(b =>
        {
            b.ToTable("outbound_webhook_events", SharedSchema);
            b.HasKey(e => e.Id);
            b.Property(e => e.Type).HasMaxLength(64);
            b.Property(e => e.Resource).HasMaxLength(200);
            b.Property(e => e.Data).HasColumnType("text");
            b.HasIndex(e => e.OccurredAt);
            // Releitura GET /integration/events (INT-10 CA 7): filtra data IS NOT NULL e pagina por (created_at, id).
            b.HasIndex(e => new { e.CreatedAt, e.Id }).HasFilter("data IS NOT NULL").HasDatabaseName(OutboundEventFeed.FeedIndex);
        });

        modelBuilder.Entity<OutboundDelivery>(b =>
        {
            b.ToTable("outbound_webhook_deliveries", SharedSchema);
            b.HasKey(e => e.Id);
            b.Property(e => e.Status).HasConversion<string>().HasMaxLength(16);
            b.Property(e => e.LastError).HasMaxLength(OutboundDelivery.ErrorMaxLength);
            b.HasIndex(e => new { e.EventId, e.SubscriptionId }).IsUnique();
            b.HasIndex(e => new { e.SubscriptionId, e.Status, e.CreatedAt });
            b.HasIndex(e => e.Status).HasFilter("status IN ('Pending','Retrying')").HasDatabaseName("ix_outbound_webhook_deliveries_open");
        });

        modelBuilder.Entity<OutboundAttempt>(b =>
        {
            b.ToTable("outbound_webhook_attempts", SharedSchema);
            b.HasKey(e => e.Id);
            b.Property(e => e.Error).HasMaxLength(OutboundDelivery.ErrorMaxLength);
            b.HasIndex(e => new { e.DeliveryId, e.Number });
        });

        // ATD-06a: WhatsApp do ERP pelo Conecta (mensagens, marca de saída por telefone e o "Enviar avisos pelo WhatsApp do Conecta").
        modelBuilder.Entity<WhatsAppLog>(b =>
        {
            b.ToTable("whatsapp_logs", SharedSchema);
            b.HasKey(e => e.Id);
            b.Property(e => e.To).HasMaxLength(20);
            b.Property(e => e.Template).HasMaxLength(64);
            b.Property(e => e.Variables).HasColumnType("jsonb");
            b.Property(e => e.RelatedType).HasMaxLength(64);
            b.Property(e => e.DedupKey).HasMaxLength(200);
            b.Property(e => e.Status).HasConversion<string>().HasMaxLength(16);
            b.Property(e => e.ProviderMessageId).HasMaxLength(128);
            b.Property(e => e.Error).HasMaxLength(WhatsAppLog.ErrorMaxLength);
            b.Property(e => e.OptInTextVersion).HasMaxLength(32);
            b.HasIndex(e => e.DedupKey).IsUnique();
            b.HasIndex(e => new { e.Status, e.ScheduledFor });
            b.HasIndex(e => new { e.To, e.ReleasedAt });
            b.HasIndex(e => new { e.ConnectionId, e.ReleasedAt });
            b.HasIndex(e => new { e.RelatedType, e.RelatedId });
        });

        modelBuilder.Entity<WhatsAppOptOut>(b =>
        {
            b.ToTable("whatsapp_opt_outs", SharedSchema);
            b.HasKey(e => e.Id);
            b.Property(e => e.Phone).HasMaxLength(20);
            b.Property(e => e.Source).HasMaxLength(16);
            b.Property(e => e.ResumeSource).HasMaxLength(16);
            b.HasIndex(e => e.Phone).IsUnique();
        });

        modelBuilder.Entity<WhatsAppSettings>(b =>
        {
            b.ToTable("whatsapp_settings", SharedSchema);
            b.HasKey(e => e.Id);
        });

        // COM-10a: modelos de termos e condições, usados pelos documentos de vários módulos (cada documento guarda a própria cópia do texto).
        modelBuilder.Entity<TermsTemplate>(b =>
        {
            b.ToTable("terms_templates", SharedSchema);
            b.HasKey(e => e.Id);
            b.Property(e => e.DocumentType).HasMaxLength(32);
            b.Property(e => e.Name).HasMaxLength(TermsTemplateService.NameMaxLength);
            b.Property(e => e.Profile).HasMaxLength(32);
            b.Property(e => e.Text).HasMaxLength(TermsMarkup.MaxLength);
            b.HasIndex(e => e.DocumentType).IsUnique().HasFilter("is_default AND NOT is_deleted").HasDatabaseName(TermsTemplateService.DefaultIndex);
            b.HasIndex(e => new { e.DocumentType, e.Name });
        });

        ConfigureModules(modelBuilder);
        ApplySoftDeleteFilter(modelBuilder);
        ApplyConcurrencyTokens(modelBuilder);
    }

    /// <summary>Configurações dos módulos (assemblies <c>*.Infrastructure</c>).</summary>
    protected virtual void ConfigureModules(ModelBuilder modelBuilder)
    {
    }

    /// <summary>Documento <see cref="IConcurrencyVersioned"/>: <c>Version</c> é o <c>xmin</c> do PostgreSQL (ADR 0019).</summary>
    private static void ApplyConcurrencyTokens(ModelBuilder modelBuilder)
    {
        foreach (var entityType in modelBuilder.Model.GetEntityTypes().Where(t => typeof(IConcurrencyVersioned).IsAssignableFrom(t.ClrType)))
        {
            modelBuilder.Entity(entityType.ClrType).Property(nameof(IConcurrencyVersioned.Version)).IsRowVersion();
        }
    }

    private static void ApplySoftDeleteFilter(ModelBuilder modelBuilder)
    {
        foreach (var entityType in modelBuilder.Model.GetEntityTypes().Where(t => typeof(ISoftDeletable).IsAssignableFrom(t.ClrType)))
        {
            var parameter = Expression.Parameter(entityType.ClrType, "e");
            var filter = Expression.Lambda(Expression.Not(Expression.Property(parameter, nameof(ISoftDeletable.IsDeleted))), parameter);
            modelBuilder.Entity(entityType.ClrType).HasQueryFilter(filter);
        }
    }
}
