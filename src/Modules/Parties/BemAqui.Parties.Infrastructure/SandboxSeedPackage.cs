using BemAqui.BuildingBlocks.Sandbox;
using BemAqui.Parties.Application;
using BemAqui.Parties.Contracts;
using BemAqui.Parties.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Parties.Infrastructure;

/// <summary>
/// Pacote de exemplo da empresa de teste em Terceiros (INT-12a CA 8 e 9): dois clientes pessoa jurídica com CNPJ da lista sintética, e-mail em
/// <c>exemplo.invalid</c> (RFC 2606) e sem telefone. Nenhuma pessoa física.
/// </summary>
public sealed class PartiesSandboxSeedPackage : ISandboxSeedPackage
{
    public static readonly IReadOnlyList<(string Key, string Name, string Document, string Email)> Seeds =
    [
        ("sandbox-cliente-1", "Cliente Exemplo 1 Ltda", SandboxDocuments.CustomerCnpjs[0], "cliente1@exemplo.invalid"),
        ("sandbox-cliente-2", "Cliente Exemplo 2 Ltda", SandboxDocuments.CustomerCnpjs[1], "cliente2@exemplo.invalid"),
    ];

    public int Order => 30;

    public async Task<string> SeedAsync(IServiceProvider services, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(services);
        var db = services.GetRequiredService<IPartiesDb>();
        var now = services.GetRequiredService<TimeProvider>().GetUtcNow();
        var seeded = (await db.Parties.IgnoreQueryFilters().Where(p => p.SeedKey != null).Select(p => p.SeedKey!).ToListAsync(cancellationToken)).ToHashSet(StringComparer.Ordinal);
        var count = 0;
        foreach (var (key, name, document, email) in Seeds.Where(s => !seeded.Contains(s.Key)))
        {
            var party = new Party { SeedKey = key, Kind = PartyKind.PJ, LegalName = name, Document = document, Email = email, CreatedAt = now };
            party.Roles.Add(new PartyRole { PartyId = party.Id, Role = PartyRoleKind.Customer });
            db.Parties.Add(party);
            count++;
        }

        await db.SaveChangesAsync(cancellationToken);
        return count + " clientes de exemplo";
    }
}
