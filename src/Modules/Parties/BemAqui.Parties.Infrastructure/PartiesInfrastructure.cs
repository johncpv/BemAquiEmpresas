using BemAqui.BuildingBlocks.Attachments;
using BemAqui.BuildingBlocks.Persistence.Auditing;
using BemAqui.Parties.Application;
using BemAqui.Parties.Contracts;
using BemAqui.Parties.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace BemAqui.Parties.Infrastructure;

public static class PartiesInfrastructure
{
    /// <summary>Terceiros (CAD-01a): serviço, contrato para os outros módulos e entidades com histórico consultável.</summary>
    public static IServiceCollection AddPartiesInfrastructure(this IServiceCollection services)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddScoped<PartyAddressIbge>();
        services.TryAddScoped<PartyService>();
        services.TryAddScoped<IdentityChallengeService>();
        services.TryAddScoped<PartnerPartyService>(); // INT-07a
        services.TryAddScoped<IPartnerPartyLinks>(sp => sp.GetRequiredService<PartnerPartyService>()); // INT-07b
        services.TryAddSingleton<IdentityCodePepper>();
        services.TryAddScoped<PartiesContract>();
        services.TryAddScoped<IParties>(sp => sp.GetRequiredService<PartiesContract>());
        // CAD-07: logo do terceiro (dono PartyLogo, regras da UX-01) e o contrato para os PDFs de outros módulos.
        services.TryAddScoped<PartyLogoService>();
        services.TryAddScoped<IPartyLogos>(sp => sp.GetRequiredService<PartyLogoService>());
        services.AddAttachmentOwner(PartyLogoService.Owner, new AttachmentOwnerRules("parties", ["image/png", "image/jpeg", "image/webp"],
            AttachmentImageLimits.LogoMaxSize, AttachmentImageLimits.LogoMaxSide, PartyExists, CheckedOnly: true, StripImageMetadata: true,
            MaxImagePixels: AttachmentImageLimits.LogoMaxPixels));
        services.TryAddScoped<IPartyImport, PartyImport>();
        services.TryAddScoped<IChannelBuyers, ChannelBuyers>(); // MKT-00j1
        services.TryAddScoped<IQuickParties, QuickParties>(); // BNK-05a
        services.TryAddEnumerable(ServiceDescriptor.Scoped<BemAqui.BuildingBlocks.Tenancy.IProfileSeedPackage, PartiesRetailSeedPackage>()); // PERF-04
        services.TryAddEnumerable(ServiceDescriptor.Singleton<BemAqui.BuildingBlocks.Sandbox.ISandboxSeedPackage, PartiesSandboxSeedPackage>()); // INT-12a CA 8
        services.TryAddScoped<CnpjLookupService>();
        services.TryAddScoped<ICnpjLookup, BrasilApiCnpjLookup>();
        services.TryAddEnumerable(ServiceDescriptor.Scoped<BemAqui.Finance.Contracts.IPaymentTermUsageProvider, PartyPaymentTermUsage>());
        // LGPD-01a: titular terceiro PF e contato (identificação, seletor e exportação).
        services.TryAddEnumerable(ServiceDescriptor.Scoped<BemAqui.BuildingBlocks.Privacy.IPersonalDataProvider, PartiesPersonalDataProvider>());
        services.AddAuditableEntity<Party>("parties");
        services.AddAuditableEntity<PartyRole>("parties");
        services.AddAuditableEntity<PartyAddress>("parties");
        services.AddAuditableEntity<PartyContact>("parties");
        services.AddAuditableEntity<PartyExternalRef>("parties");
        return services;
    }

    // Terceiro excluído (soft delete, filtro global) não recebe logo.
    private static async Task<bool> PartyExists(IServiceProvider services, Guid id, CancellationToken cancellationToken) =>
        await services.GetRequiredService<IPartiesDb>().Parties.AnyAsync(p => p.Id == id, cancellationToken);
}
