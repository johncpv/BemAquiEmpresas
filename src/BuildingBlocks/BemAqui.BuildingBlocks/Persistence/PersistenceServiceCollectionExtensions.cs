using BemAqui.BuildingBlocks.Attachments;
using BemAqui.BuildingBlocks.Authorization;
using BemAqui.BuildingBlocks.Identity;
using BemAqui.BuildingBlocks.Notifications;
using BemAqui.BuildingBlocks.Persistence.Auditing;
using BemAqui.BuildingBlocks.Persistence.Numbering;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace BemAqui.BuildingBlocks.Persistence;

public static class PersistenceServiceCollectionExtensions
{
    /// <summary>Serviços comuns de persistência (auditoria, numeração, usuário atual padrão).</summary>
    public static IServiceCollection AddBemAquiPersistenceCore(this IServiceCollection services)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddScoped<ICurrentUser, SystemCurrentUser>();
        services.TryAddScoped<AuditOrigin>();
        services.TryAddScoped<AuditSaveChangesInterceptor>();
        services.TryAddScoped<AfterCommitActions>();
        services.TryAddScoped<AfterCommitInterceptor>();
        services.TryAddScoped<IAfterCommit, AfterCommit>();
        services.TryAddScoped<BeforeCommitActions>(); // MKT-00f: publicação juntada da transação, logo antes do commit
        services.TryAddScoped<BeforeCommitInterceptor>();
        services.TryAddScoped<IBeforeCommit, BeforeCommit>();
        services.TryAddSingleton<IRealtimeConnections, NoRealtimeConnections>();
        services.TryAddScoped<INumberSequence, NumberSequenceService>();
        services.TryAddScoped<INumberFormatAdmin, NumberFormatAdmin>();
        services.TryAddSingleton(sp => new AuditableEntityRegistry(sp.GetServices<AuditableEntity>()));
        services.TryAddScoped<IPermissionChecker, DenyAllPermissionChecker>();
        services.TryAddScoped<BemAqui.BuildingBlocks.Privacy.IBuyerDataAccess, BemAqui.BuildingBlocks.Privacy.NoBuyerDataAccess>(); // MKT-00o
        services.TryAddScoped<AuditHistory>();
        services.TryAddScoped<IAuditWriter, AuditWriter>();
        services.TryAddScoped<IAuditReader, AuditReader>();
        // Donos de anexo inscritos pelos módulos (AddAttachmentOwner); testes ainda podem registrar direto no registry.
        services.TryAddSingleton(sp =>
        {
            var registry = new AttachmentOwnerRegistry();
            foreach (var owner in sp.GetServices<AttachmentOwnerRegistration>())
            {
                registry.Register(owner.OwnerType, owner.Rules);
            }

            return registry;
        });
        services.TryAddSingleton<IFileStorage, LocalFileStorage>();
        services.TryAddSingleton<IVirusScanner, ClamAvScanner>();
        services.TryAddScoped<AttachmentService>();
        services.TryAddScoped<NotificationService>();
        services.TryAddScoped<BemAqui.BuildingBlocks.Terms.TermsTemplateService>(); // COM-10a
        services.TryAddScoped<INotificationService>(sp => sp.GetRequiredService<NotificationService>());
        return services;
    }

    /// <summary>Opções padrão do DbContext de tenant: Npgsql, snake_case e os interceptores de auditoria e de avisos depois do commit.</summary>
    public static DbContextOptionsBuilder UseBemAquiDefaults(this DbContextOptionsBuilder builder, string connectionString, IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(builder);
        return builder
            .UseNpgsql(connectionString)
            .UseSnakeCaseNamingConvention()
            .AddInterceptors(services.GetRequiredService<BeforeCommitInterceptor>(), services.GetRequiredService<AuditSaveChangesInterceptor>(),
                services.GetRequiredService<AfterCommitInterceptor>());
    }
}
