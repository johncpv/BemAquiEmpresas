using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Identity.Domain;
using BemAqui.SharedKernel;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Identity.Application;

/// <summary>Usuário de um ambiente de demonstração (DEMO-03): e-mail no domínio que não entrega, nome e a chave de seed dos grupos do papel.</summary>
public sealed record DemoUserSpec(string Email, string Name, IReadOnlyList<string> GroupSeedKeys);

/// <summary>
/// Usuários dos ambientes de demonstração (decisão do PO de 15/12/2026): nascem ativos, já com a senha, sem convite e sem link; a senha é a mesma em todas as
/// demos e vem do provisionamento (variável de ambiente ou arquivo fora do git), nunca do repositório. Só em tenant de demonstração: em qualquer outro, recusa
/// antes de tocar no banco. Grupos pela chave de seed, para o papel ter as permissões reais do grupo.
/// </summary>
public sealed class DemoUsers(IIdentityDb db, ITenantContext tenant)
{
    public const int MinPasswordLength = 12;

    /// <summary>Hash da senha comum, feito onde a senha foi lida (CLI); o mesmo formato do login.</summary>
    public static string HashPassword(IPasswordHasher<User> hasher, string password)
    {
        ArgumentNullException.ThrowIfNull(hasher);
        if (string.IsNullOrEmpty(password) || password.Length < MinPasswordLength)
        {
            throw new ArgumentException($"A senha das demonstrações precisa de ao menos {MinPasswordLength} caracteres.", nameof(password));
        }

        return hasher.HashPassword(User.Invite(DemoTenants.OwnerEmail), password);
    }

    /// <summary>Hash atual do dono (para refazer o modelo do zero sem pedir a senha de novo, CA 8); null fora de demonstração.</summary>
    public async Task<string?> OwnerPasswordHashAsync(CancellationToken cancellationToken = default)
    {
        if (!IsDemo)
        {
            return null;
        }

        var normalized = User.Normalize(DemoTenants.OwnerEmail);
        return await db.Users.AsNoTracking().Where(u => u.NormalizedEmail == normalized).Select(u => u.PasswordHash).FirstOrDefaultAsync(cancellationToken);
    }

    /// <summary>Ids dos usuários do roteiro pelo e-mail (só os ativos).</summary>
    public async Task<IReadOnlyDictionary<string, Guid>> MapAsync(IEnumerable<string> emails, CancellationToken cancellationToken = default)
    {
        if (!IsDemo)
        {
            return new Dictionary<string, Guid>();
        }

        var normalized = emails.Select(User.Normalize).ToList();
        var found = await db.Users.AsNoTracking().Where(u => normalized.Contains(u.NormalizedEmail) && u.Status == UserStatus.Active)
            .Select(u => new { u.Email, u.Id }).ToListAsync(cancellationToken);
        return found.ToDictionary(u => u.Email.ToLowerInvariant(), u => u.Id);
    }

    /// <summary>Fumaça da restauração (CA 10): o dono existe, está ativo, tem senha e está no Proprietário.</summary>
    public async Task<bool> OwnerReadyAsync(CancellationToken cancellationToken = default)
    {
        if (!IsDemo)
        {
            return false;
        }

        var normalized = User.Normalize(DemoTenants.OwnerEmail);
        return await db.Users.AsNoTracking().AnyAsync(u => u.NormalizedEmail == normalized && u.Status == UserStatus.Active && u.PasswordHash != null
            && db.UserGroups.Any(m => m.UserId == u.Id && db.Groups.Any(g => g.Id == m.GroupId && g.IsSystem && g.SeedKey == Group.OwnerSeedKey)), cancellationToken);
    }

    private bool IsDemo => tenant is TenantContextHolder { Resolved.IsDemo: true };

    /// <summary>Cria ou alinha o usuário com o hash da senha comum (o CLI faz o hash; a senha nunca passa pela fila nem pelo log).</summary>
    public async Task<Result<Guid>> EnsureAsync(DemoUserSpec spec, string passwordHash, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(spec);
        if (!IsDemo)
        {
            return Error.Forbidden("demo_only", "Só ambiente de demonstração cria usuário pronto.");
        }

        if (string.IsNullOrEmpty(passwordHash))
        {
            return Error.Validation("demo_password", "Informe a senha das demonstrações.");
        }

        if (!spec.Email.EndsWith("@" + DemoTenants.UserDomain, StringComparison.OrdinalIgnoreCase))
        {
            return Error.Validation("demo_email", "O e-mail do usuário de demonstração fica no domínio " + DemoTenants.UserDomain + ".");
        }

        var normalized = User.Normalize(spec.Email);
        var user = await db.Users.FirstOrDefaultAsync(u => u.NormalizedEmail == normalized, cancellationToken);
        if (user is null)
        {
            user = User.Invite(spec.Email, spec.Name);
            db.Users.Add(user);
        }

        user.Name = spec.Name;
        if (user.PasswordHash != passwordHash)
        {
            user.SetPassword(passwordHash);
        }

        user.Activate();
        db.UserInvites.RemoveRange(await db.UserInvites.Where(i => i.UserId == user.Id).ToListAsync(cancellationToken));

        var groups = await db.Groups.Where(g => g.SeedKey != null && spec.GroupSeedKeys.Contains(g.SeedKey)).Select(g => new { g.Id, g.SeedKey }).ToListAsync(cancellationToken);
        var missing = spec.GroupSeedKeys.Except(groups.Select(g => g.SeedKey!)).ToList();
        if (missing.Count > 0)
        {
            return Error.Conflict("demo_group_missing", "Grupo não encontrado no tenant: " + string.Join(", ", missing) + ".");
        }

        var current = await db.UserGroups.Where(m => m.UserId == user.Id).Select(m => m.GroupId).ToListAsync(cancellationToken);
        foreach (var group in groups.Where(g => !current.Contains(g.Id)))
        {
            db.UserGroups.Add(new UserGroup { UserId = user.Id, GroupId = group.Id });
        }

        await db.SaveChangesAsync(cancellationToken);
        return user.Id;
    }
}
