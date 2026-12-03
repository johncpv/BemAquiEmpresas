using BemAqui.BuildingBlocks.Sandbox;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Identity.Domain;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace BemAqui.Identity.Application;

/// <summary>
/// Travas do convite na empresa de teste (INT-12a CA 14, I8): só para o domínio do Proprietário ou do contato técnico do aplicativo liberado (webmail: só o
/// endereço exato) ou para endereço aprovado pelo super admin; até 5 usuários e 10 convites por dia. Empresa real não passa por aqui.
/// </summary>
public sealed class SandboxInviteGate(IIdentityDb db, ITenantContext tenant, IServiceProvider services, IOptions<SandboxOptions> options, TimeProvider clock)
{
    /// <summary>Recusa do convite (null = segue). <paramref name="newUser"/>: conta para o teto de usuários.</summary>
    public async Task<Error?> RefusalAsync(string email, bool newUser, CancellationToken cancellationToken = default)
    {
        if (SandboxEffects.Of(tenant) is not { IsSandbox: true } sandbox)
        {
            return null;
        }

        var directory = services.GetService<ISandboxDirectory>();
        var policy = directory is null ? null : await directory.InvitePolicyAsync(sandbox.Tenant.Id, cancellationToken);
        if (policy is null || !SandboxInviteRules.IsAllowed(email, policy))
        {
            return SandboxErrors.InviteNeedsApproval; // sem a política (catálogo fora): recusa (falha fechada)
        }

        var limits = options.Value;
        if (newUser && await db.Users.CountAsync(u => !u.IsOperationUser && u.Status != UserStatus.Inactive, cancellationToken) >= limits.MaxUsers)
        {
            return SandboxErrors.LimitReached("A empresa de teste já tem " + limits.MaxUsers + " usuários. Desative um para convidar outro.");
        }

        var since = clock.GetUtcNow().UtcDateTime.Date;
        var sinceOffset = new DateTimeOffset(since, TimeSpan.Zero);
        return await db.UserInvites.CountAsync(i => i.CreatedAt >= sinceOffset, cancellationToken) >= limits.MaxInvitesPerDay
            ? SandboxErrors.LimitReached("A empresa de teste já mandou " + limits.MaxInvitesPerDay + " convites hoje. Tente de novo amanhã.")
            : null;
    }
}

/// <summary>
/// Destinatário de e-mail de conta na empresa de teste (INT-12a CA 10): só quem tem cadastro de usuário (convidado ou ativo) com esse e-mail. Usado pela guarda
/// do e-mail no <c>SendEmailJob</c>; o convite em si já passou pelo <see cref="SandboxInviteGate"/>.
/// </summary>
public sealed class SandboxAccountRecipients(IIdentityDb db) : ISandboxAccountRecipients
{
    public Task<bool> IsAccountRecipientAsync(string email, CancellationToken cancellationToken = default)
    {
        var normalized = User.Normalize(email ?? string.Empty);
        return db.Users.AsNoTracking().AnyAsync(u => u.NormalizedEmail == normalized && !u.IsOperationUser && u.Status != UserStatus.Inactive, cancellationToken);
    }
}
