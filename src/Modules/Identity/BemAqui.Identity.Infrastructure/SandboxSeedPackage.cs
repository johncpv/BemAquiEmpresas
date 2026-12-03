using BemAqui.BuildingBlocks.Sandbox;
using BemAqui.Identity.Application;
using BemAqui.Identity.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Identity.Infrastructure;

/// <summary>Pacote de exemplo da empresa de teste na identidade da empresa (INT-12a CA 8): "Empresa de Teste Ltda", e-mail em <c>exemplo.invalid</c>, sem telefone.</summary>
public sealed class IdentitySandboxSeedPackage : ISandboxSeedPackage
{
    public const string LegalName = "Empresa de Teste Ltda";
    public const string Email = "contato@exemplo.invalid";

    public int Order => 10;

    public async Task<string> SeedAsync(IServiceProvider services, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(services);
        var db = services.GetRequiredService<IIdentityDb>();
        var profile = await db.CompanyProfiles.FirstOrDefaultAsync(cancellationToken);
        if (profile is null)
        {
            profile = new CompanyProfile();
            db.CompanyProfiles.Add(profile);
        }

        profile.LegalName = LegalName;
        profile.TradeName = null;
        profile.Email = Email;
        profile.Phone = null;
        profile.UpdatedAt = services.GetRequiredService<TimeProvider>().GetUtcNow();
        await db.SaveChangesAsync(cancellationToken);
        return "identidade de exemplo";
    }
}
