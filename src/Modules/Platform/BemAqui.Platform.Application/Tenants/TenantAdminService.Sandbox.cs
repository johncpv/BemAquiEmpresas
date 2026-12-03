using BemAqui.BuildingBlocks.Sandbox;
using BemAqui.Platform.Domain;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Platform.Application.Tenants;

/// <summary>Endereço de convite aprovado numa empresa de teste (CA 14).</summary>
public sealed record SandboxInviteAddressRow(string Email, DateTimeOffset ApprovedAt);

/// <summary>Aplicativo liberado para a empresa de teste (só um, CA 25), com o contato técnico para o "Escrever para o contato técnico".</summary>
public sealed record SandboxAppRow(string ClientId, string Name, string Status, string TechnicalContactEmail);

/// <summary>Aba "Ambiente de teste" do tenant (INT-12a CA 7).</summary>
public sealed record SandboxView(
    string Key, string Name, string Status, DateTimeOffset CreatedAt, string OwnerEmail, string Host, SandboxAppRow? App, IReadOnlyList<SandboxInviteAddressRow> ApprovedAddresses,
    int MaxApprovedAddresses);

public sealed record ApproveSandboxInviteAddressRequest(string Email, string? TotpCode);

public sealed partial class TenantAdminService
{
    /// <summary>Ação do 2FA de novo ao criar empresa de teste (P14).</summary>
    public const string ActionSandboxProvision = "sandbox.provision";

    /// <summary>Ação do 2FA de novo ao aprovar endereço de convite (CA 14).</summary>
    public const string ActionSandboxInviteAddress = "sandbox.invite_address";

    private static Error SandboxNotFound => Error.NotFound(Error.Codes.NotFound, "Empresa de teste não encontrada.");

    /// <summary>
    /// Conferências do pedido de empresa de teste antes do 2FA (CA 3 e 6): sandbox ligado e teto. O teto é conferido de novo na mesma transação do INSERT, sob a
    /// trava consultiva (o pedido vai para o job).
    /// </summary>
    public async Task<Error?> SandboxPreflightAsync(CancellationToken cancellationToken = default)
    {
        var sandbox = sandboxOptions.Value;
        if (!sandbox.Enabled)
        {
            return SandboxErrors.Disabled;
        }

        return await db.Tenants.CountAsync(t => t.IsSandbox, cancellationToken) >= sandbox.MaxTenants
            ? SandboxErrors.LimitReached("O limite de " + sandbox.MaxTenants + " empresas de teste foi atingido. Suspenda uma antiga ou peça para aumentar o limite.")
            : null;
    }

    /// <summary>2FA de novo da plataforma (fora de transação, sem mudança pendente), como no INT-11 CA 14.</summary>
    public async Task<Error?> StepUpAsync(Guid adminId, string? totpCode, string action, string? ip, CancellationToken cancellationToken = default)
    {
        var result = await auth.VerifyStepUpAsync(adminId, totpCode, action, ip, cancellationToken);
        return result.IsFailure ? result.Error : null;
    }

    /// <summary>Aba "Ambiente de teste": só para empresa de teste (404 nas outras, inclusive com o sandbox desligado).</summary>
    public async Task<Result<SandboxView>> GetSandboxAsync(string key, CancellationToken cancellationToken = default)
    {
        var tenant = await db.Tenants.AsNoTracking().FirstOrDefaultAsync(t => t.Key == key && t.IsSandbox, cancellationToken);
        if (tenant is null || !sandboxOptions.Value.Enabled)
        {
            return SandboxNotFound;
        }

        var host = await db.TenantDomains.AsNoTracking().Where(d => d.TenantId == tenant.Id).OrderByDescending(d => d.IsPrimary).Select(d => d.Host).FirstOrDefaultAsync(cancellationToken);
        var app = await (from r in db.TenantPartnerApps.AsNoTracking()
                         join a in db.PartnerApps.AsNoTracking() on r.PartnerAppId equals a.Id
                         where r.TenantId == tenant.Id
                         select new SandboxAppRow(a.ClientId, a.Name, a.Status.ToString(), a.TechnicalContactEmail)).FirstOrDefaultAsync(cancellationToken);
        var approved = await db.SandboxInviteAddresses.AsNoTracking().Where(a => a.TenantId == tenant.Id).OrderBy(a => a.ApprovedAt)
            .Select(a => new SandboxInviteAddressRow(a.Email, a.ApprovedAt)).ToListAsync(cancellationToken);
        return new SandboxView(tenant.Key, tenant.TradeName ?? tenant.LegalName, tenant.Status.ToString(), tenant.CreatedAt, tenant.SandboxOwnerEmail ?? string.Empty,
            host ?? string.Empty, app, approved, SandboxOptions.MaxApprovedInviteAddresses);
    }

    /// <summary>
    /// Aprovar endereço de convite (CA 14): só empresa de teste (404 antes do 2FA nas outras); até 3 por empresa; 2FA de novo; auditado no catálogo
    /// (<c>SandboxInviteAddressApproved</c>, sem o código).
    /// </summary>
    public async Task<Result<SandboxView>> ApproveInviteAddressAsync(string key, string? email, string? totpCode, Guid adminId, string? ip, CancellationToken cancellationToken = default)
    {
        var tenant = await db.Tenants.AsNoTracking().FirstOrDefaultAsync(t => t.Key == key && t.IsSandbox, cancellationToken);
        if (tenant is null || !sandboxOptions.Value.Enabled)
        {
            return SandboxNotFound;
        }

        var normalized = SandboxInviteRules.Normalize(email);
        if (normalized is null)
        {
            return Error.Validation(Error.Codes.Validation, "Informe um e-mail válido.", new Dictionary<string, string[]> { ["email"] = ["Informe um e-mail válido."] });
        }

        if (await AddressRefusalAsync(tenant.Id, normalized, cancellationToken) is { } refused)
        {
            return refused;
        }

        if (await StepUpAsync(adminId, totpCode, ActionSandboxInviteAddress, ip, cancellationToken) is { } denied)
        {
            return denied;
        }

        await using (var transaction = await db.Database.BeginTransactionAsync(cancellationToken))
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT id FROM catalog.tenants WHERE id = {tenant.Id} FOR UPDATE", cancellationToken);
            if (await AddressRefusalAsync(tenant.Id, normalized, cancellationToken) is { } again)
            {
                return again;
            }

            db.SandboxInviteAddresses.Add(new SandboxInviteAddress { TenantId = tenant.Id, Email = normalized, ApprovedAt = clock.GetUtcNow(), ApprovedByAdminId = adminId });
            await AuditAsync(key, "SandboxInviteAddressApproved", adminId, ip, new { email = normalized }, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }

        return await GetSandboxAsync(key, cancellationToken);
    }

    private async Task<Error?> AddressRefusalAsync(Guid tenantId, string email, CancellationToken cancellationToken)
    {
        var current = await db.SandboxInviteAddresses.AsNoTracking().Where(a => a.TenantId == tenantId).Select(a => a.Email).ToListAsync(cancellationToken);
        if (current.Contains(email, StringComparer.Ordinal))
        {
            return Error.Conflict(Error.Codes.Conflict, "Este endereço já está aprovado.");
        }

        return current.Count >= SandboxOptions.MaxApprovedInviteAddresses
            ? SandboxErrors.LimitReached("Esta empresa de teste já tem " + SandboxOptions.MaxApprovedInviteAddresses + " endereços aprovados.")
            : null;
    }
}
