using BemAqui.Assets.Application;
using BemAqui.Assets.Contracts;
using BemAqui.Assets.Domain;
using BemAqui.BuildingBlocks.Attachments;
using BemAqui.BuildingBlocks.Persistence.Auditing;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.HR.Contracts;
using BemAqui.Parties.Contracts;
using BemAqui.Production.Contracts;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace BemAqui.Assets.Infrastructure;

public static class AssetsInfrastructure
{
    /// <summary>
    /// Patrimônio (PAT-01a e PAT-01b): bens, etiquetas, locais com o seed, contrato <see cref="IAssets"/>, provedores de uso (terceiro, centro, funcionário),
    /// auditoria (o valor de aquisição no histórico só com <c>assets.edit</c>, CA 16) e os donos de anexo <c>AssetPhoto</c> e
    /// <c>Asset</c>, gravados só pela rota do bem (CA 8).
    /// </summary>
    public static IServiceCollection AddAssetsInfrastructure(this IServiceCollection services)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddScoped<AssetService>();
        services.TryAddScoped<AssetSiteService>();
        services.TryAddScoped<IAssets, AssetsContract>();
        services.TryAddScoped<AssetUsage>();
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IPartyUsageProvider, AssetUsage>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IWorkCenterUsageProvider, AssetUsage>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IEmployeeUsageProvider, AssetUsage>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<ITenantSeeder, AssetSiteSeeder>());
        services.AddAuditableEntity<Asset>(AssetService.Module, "view", new Dictionary<string, string> { ["acquisitionValue"] = "edit" });
        services.AddAuditableEntity<AssetSite>(AssetService.Module);

        // Movimentação e baixa (PAT-02): movimento imutável e auditado (quem, quando, IP; o valor da venda no histórico só com assets.edit);
        // o movimento dá histórico ao bem (sem exclusão, CA 12 da PAT-01a); o motivo, texto livre, entra no arquivo do titular (LGPD).
        services.TryAddScoped<AssetMovementService>();
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IAssetUsageProvider, AssetMovementUsage>());
        services.AddAuditableEntity<AssetMovement>(AssetService.Module, "view", new Dictionary<string, string> { ["disposalValue"] = "edit" });
        services.TryAddEnumerable(ServiceDescriptor.Scoped<BemAqui.BuildingBlocks.Privacy.IPersonalDataProvider, AssetsPersonalDataProvider>());
        services.AddAttachmentOwner(AssetService.PhotoOwner, new AttachmentOwnerRules(AssetService.Module, ["image/png", "image/jpeg", "image/webp"], 5 * 1024 * 1024,
            AttachmentImageLimits.PhotoMaxSide, OwnerExists: AssetExists, CanAttach: ByAssetOnly, StripImageMetadata: true, MaxImagePixels: AttachmentImageLimits.PhotoMaxPixels));
        services.AddAttachmentOwner(AssetService.DocumentOwner, new AttachmentOwnerRules(AssetService.Module, ["application/pdf", "image/png", "image/jpeg"], 10 * 1024 * 1024,
            OwnerExists: AssetExists, CanAttach: ByAssetOnly, StripImageMetadata: true));

        // Etiquetas (PAT-01b): o QR leva só a URL curta (TenantLinks, host primário do catálogo); o tamanho é o parâmetro assets.label_size
        // (auditado no dono settings); o PDF do lote é arquivo do sistema do dono AssetLabelBatch (o usuário que pediu), sem rota de envio.
        services.TryAddSingleton<BemAqui.BuildingBlocks.Pdf.IPdfRenderer, BemAqui.BuildingBlocks.Pdf.QuestPdfRenderer>();
        services.TryAddScoped<AssetParametersService>();
        services.TryAddScoped<AssetLabelService>();
        services.AddAuditableEntity<AssetParameter>("settings");

        // Manutenção (PAT-03a, ADR 0038 §1): planos, horímetro e OS auditados (antes e depois, CA 14); a OS dá histórico ao bem; o job diário
        // (MaintenanceDueRecurringJob) avisa e abre a preventiva; a Minha pauta pelo IAgendaSource; fotos e relatório do prestador no dono
        // MaintenanceOrder (PNG, JPG, PDF até 10 MB, foto sem EXIF/GPS), gravados só pela rota da OS (CA 13).
        services.TryAddScoped<MaintenanceService>();
        services.TryAddScoped<MaintenanceTermsHandler>(); // COM-10b
        // EXP-05 CA 8 e 17: PDF da OS de manutenção e a exportação de Bens, Manutenção e Custo pela mesma consulta das telas.
        services.TryAddScoped<MaintenanceOrderDocumentService>();
        services.TryAddScoped<AssetExportService>();
        services.TryAddScoped<MaintenanceDueNotifier>();
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IAssetUsageProvider, MaintenanceUsage>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<BemAqui.BuildingBlocks.Agenda.IAgendaSource, AssetsAgendaSource>());
        services.AddAuditableEntity<MaintenancePlan>(AssetService.Module);
        services.AddAuditableEntity<AssetMeterReading>(AssetService.Module);
        // PAT-03b CA 7 e 14: o valor combinado e o custo no histórico da OS só com assets.edit; o custo-hora e o executor da linha de custo também.
        services.AddAuditableEntity<MaintenanceOrder>(AssetService.Module, "view", new Dictionary<string, string> { ["contractValue"] = "edit", ["cost"] = "edit" });
        services.AddAuditableEntity<MaintenanceOrderChecklistItem>(AssetService.Module);

        // Custo, título do prestador e capacidade (PAT-03b, ADR 0038 §3 e §4): linhas de custo auditadas (valor, horas e custo-hora só com
        // assets.edit no histórico), relatório de custo e a fonte das paradas para o Production (IMaintenanceDowntimes).
        services.TryAddScoped<MaintenanceCostService>();
        services.TryAddScoped<IMaintenanceDowntimes, MaintenanceDowntimesContract>();
        services.AddAuditableEntity<MaintenanceOrderCost>(AssetService.Module, "edit");
        services.AddAttachmentOwner(MaintenanceService.AttachmentOwner, new AttachmentOwnerRules(AssetService.Module, ["application/pdf", "image/png", "image/jpeg"], 10 * 1024 * 1024,
            OwnerExists: MaintenanceOrderExists, CanAttach: ByOrderOnly, StripImageMetadata: true));
        services.AddAttachmentOwner(AssetLabelService.BatchOwner, new AttachmentOwnerRules(AssetService.Module, [AssetLabelService.PdfContentType],
            OwnerExists: (_, _, _) => Task.FromResult(false), CanAttach: SystemOnly));
        return services;
    }

    private static Task<Error?> SystemOnly(IServiceProvider services, Guid ownerId, CancellationToken cancellationToken) =>
        Task.FromResult<Error?>(Error.Validation("attachment.system_only", "Este arquivo é gerado pelo sistema."));

    private static async Task<bool> AssetExists(IServiceProvider services, Guid id, CancellationToken cancellationToken) =>
        await services.GetRequiredService<IAssetsDb>().Assets.AnyAsync(a => a.Id == id, cancellationToken);

    private static async Task<bool> MaintenanceOrderExists(IServiceProvider services, Guid id, CancellationToken cancellationToken) =>
        await services.GetRequiredService<IAssetsDb>().MaintenanceOrders.AnyAsync(o => o.Id == id, cancellationToken);

    private static Task<Error?> ByOrderOnly(IServiceProvider services, Guid ownerId, CancellationToken cancellationToken) =>
        Task.FromResult<Error?>(Error.Validation("attachment.by_maintenance_order_only", "Anexe a foto ou o relatório pela OS de manutenção."));

    // A rota genérica de anexos não grava foto nem documento do bem: o envio é pela rota do bem, autorizado pelo registro (CA 8).
    private static Task<Error?> ByAssetOnly(IServiceProvider services, Guid ownerId, CancellationToken cancellationToken) =>
        Task.FromResult<Error?>(Error.Validation("attachment.by_asset_only", "Anexe a foto ou o documento pela ficha do bem."));
}

/// <summary>Locais "Fábrica" e "Escritório" (CA 5), idempotente pela <c>seed_key</c>.</summary>
public sealed class AssetSiteSeeder : ITenantSeeder
{
    public int Order => 60;

    public async Task SeedAsync(IServiceProvider tenantScope, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(tenantScope);
        await tenantScope.GetRequiredService<AssetSiteService>().SeedAsync(cancellationToken);
    }
}
