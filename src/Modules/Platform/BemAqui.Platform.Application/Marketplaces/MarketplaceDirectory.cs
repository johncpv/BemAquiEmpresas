using BemAqui.BuildingBlocks.Integration;
using BemAqui.BuildingBlocks.Jobs;
using BemAqui.BuildingBlocks.Security;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Platform.Contracts;
using BemAqui.Platform.Domain;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BemAqui.Platform.Application.Marketplaces;

/// <summary>
/// Catálogo de canais para o módulo Canais de venda (modelo §5.8): o aplicativo do canal sem o segredo e o índice de vendedores. A reserva é decidida pelo
/// índice único parcial <c>(channel, seller_id) WHERE status = 'Active'</c>: duas empresas ao mesmo tempo, uma vence.
/// </summary>
public sealed partial class MarketplaceDirectory(IMarketplaceCatalogDb db, IOptions<MarketplacePlatformOptions> options, TimeProvider clock) : IMarketplaceDirectory
{
    public async Task<MarketplaceAppInfo?> AppAsync(string channel, CancellationToken cancellationToken = default)
    {
        var app = await db.MarketplaceApps.AsNoTracking().FirstOrDefaultAsync(a => a.Channel == channel, cancellationToken);
        if (app is null || !Uri.TryCreate(app.RedirectUri, UriKind.Absolute, out var redirect))
        {
            return null;
        }

        return new MarketplaceAppInfo(app.Id, app.Channel, app.ClientId, redirect, app.Status.ToString(), app.PkceExceptionReason is not null,
            app.MaxAccessLifetimeSeconds, app.MaxRefreshLifetimeSeconds);
    }

    public async Task<SellerClaimOutcome> ClaimSellerAsync(string channel, string sellerId, Guid tenantId, Guid accountId, CancellationToken cancellationToken = default)
    {
        for (var attempt = 0; attempt < 3; attempt++)
        {
            var now = clock.GetUtcNow();
            var active = await db.MarketplaceSellerIndex.AsNoTracking()
                .FirstOrDefaultAsync(s => s.Channel == channel && s.SellerId == sellerId && s.Status == MarketplaceSellerStatus.Active, cancellationToken);
            if (active is not null)
            {
                if (active.TenantId != tenantId)
                {
                    return SellerClaimOutcome.OtherTenant;
                }

                if (active.AccountId == accountId)
                {
                    return SellerClaimOutcome.Claimed;
                }

                // Mesma empresa: a entrada sem conta (compensação que falhou) passa à conta nova. A conta ativa de verdade já foi recusada antes, no tenant.
                // Comparar e trocar: só troca se a entrada ainda aponta para a conta lida; senão alguém mexeu e a leitura recomeça.
                var observed = active.AccountId;
                var swapped = await db.MarketplaceSellerIndex
                    .Where(s => s.Id == active.Id && s.TenantId == tenantId && s.AccountId == observed && s.Status == MarketplaceSellerStatus.Active)
                    .ExecuteUpdateAsync(u => u.SetProperty(s => s.AccountId, accountId).SetProperty(s => s.UpdatedAt, now), cancellationToken);
                if (swapped == 1)
                {
                    return SellerClaimOutcome.Claimed;
                }

                continue;
            }

            db.MarketplaceSellerIndex.Add(new MarketplaceSellerIndexEntry { Channel = channel, SellerId = sellerId, TenantId = tenantId, AccountId = accountId, CreatedAt = now, UpdatedAt = now });
            try
            {
                await db.SaveChangesAsync(cancellationToken);
                return SellerClaimOutcome.Claimed;
            }
            catch (DbUpdateException ex) when (BemAqui.BuildingBlocks.Persistence.DbErrors.IsUniqueViolation(ex, MarketplaceSellerIndexEntry.ActiveIndex))
            {
                // Outra reserva venceu a corrida: a próxima leitura decide (mesma empresa troca por comparação; outra empresa recusa).
                foreach (var entry in ex.Entries)
                {
                    entry.State = EntityState.Detached;
                }
            }
        }

        return SellerClaimOutcome.Contended;
    }

    public async Task RepointSellerAsync(string channel, string sellerId, Guid tenantId, Guid accountId, CancellationToken cancellationToken = default) =>
        await db.MarketplaceSellerIndex
            .Where(s => s.Channel == channel && s.SellerId == sellerId && s.TenantId == tenantId && s.Status == MarketplaceSellerStatus.Active)
            .ExecuteUpdateAsync(u => u.SetProperty(s => s.AccountId, accountId).SetProperty(s => s.UpdatedAt, clock.GetUtcNow()), cancellationToken);

    public async Task ReleaseSellerAsync(string channel, string sellerId, Guid tenantId, Guid accountId, CancellationToken cancellationToken = default) =>
        await db.MarketplaceSellerIndex
            .Where(s => s.Channel == channel && s.SellerId == sellerId && s.TenantId == tenantId && s.AccountId == accountId && s.Status == MarketplaceSellerStatus.Active)
            .ExecuteUpdateAsync(u => u.SetProperty(s => s.Status, MarketplaceSellerStatus.Inactive).SetProperty(s => s.UpdatedAt, clock.GetUtcNow()), cancellationToken);

    public async Task<(Guid TenantId, Guid AccountId)?> ResolveSellerAsync(string channel, string sellerId, CancellationToken cancellationToken = default)
    {
        var found = await db.MarketplaceSellerIndex.AsNoTracking()
            .Where(s => s.Channel == channel && s.SellerId == sellerId && s.Status == MarketplaceSellerStatus.Active)
            .Select(s => new { s.TenantId, s.AccountId }).FirstOrDefaultAsync(cancellationToken);
        return found is null ? null : (found.TenantId, found.AccountId);
    }

    public async Task<string?> PlatformHostAsync(Guid tenantId, CancellationToken cancellationToken = default)
    {
        var suffix = "." + options.Value.PlatformDomain.Trim().TrimStart('.').ToLowerInvariant();
        var hosts = await db.TenantDomains.AsNoTracking().Where(d => d.TenantId == tenantId).OrderByDescending(d => d.IsPrimary).Select(d => d.Host).ToListAsync(cancellationToken);
        return hosts.FirstOrDefault(h => h.EndsWith(suffix, StringComparison.Ordinal));
    }
}

/// <summary>
/// O segredo do aplicativo do canal, decifrado (S-12): só o serviço de tokens do módulo Canais de venda usa (teste de arquitetura). Segredo que não decifra (key
/// ring trocado sem recifrar) conta como não configurado.
/// </summary>
public sealed class MarketplaceAppCredentialReader(IMarketplaceCatalogDb db, ISecretProtector secrets) : IMarketplaceAppCredentials
{
    public async Task<Secret?> RevealSecretAsync(string channel, CancellationToken cancellationToken = default)
    {
        var app = await db.MarketplaceApps.AsNoTracking().Where(a => a.Channel == channel).Select(a => new { a.Id, a.CredentialsCipher }).FirstOrDefaultAsync(cancellationToken);
        if (app?.CredentialsCipher is not { Length: > 0 } cipher)
        {
            return null;
        }

        try
        {
            return secrets.Unprotect(SecretScope.Platform, SecretKind.MarketplaceAppCredentials, app.Id, cipher);
        }
        catch (System.Security.Cryptography.CryptographicException)
        {
            return null;
        }
    }
}

/// <summary>
/// Segunda tentativa de "Liberar vendedor" no tenant (CA 19), sempre agendada: desconecta a conta antiga, apaga o token e avisa os Proprietários. Idempotente
/// (conta já desconectada não muda nem manda e-mail). Tenant fora de Ativo também é desconectado: liberar só reduz acesso.
/// </summary>
public sealed class MarketplaceSellerReleasedJob(ITenantDirectory directory, ITenantScopeFactory scopes, ILogger<MarketplaceSellerReleasedJob> logger)
    : TenantJob<MarketplaceSellerReleasedArgs>(directory, scopes, logger)
{
    protected override Task RunAsync(IServiceProvider services, TenantInfo tenant, MarketplaceSellerReleasedArgs args, CancellationToken cancellationToken) =>
        ReleaseAsync(services, args, cancellationToken);

    protected override Task OnSkippedAsync(IServiceProvider services, TenantInfo tenant, MarketplaceSellerReleasedArgs args, CancellationToken cancellationToken) =>
        ReleaseAsync(services, args, cancellationToken);

    private static async Task ReleaseAsync(IServiceProvider services, MarketplaceSellerReleasedArgs args, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(args);
        _ = await services.GetRequiredService<IMarketplaceTenantOps>().ReleaseAccountAsync(args.AccountId, args.Channel, args.SellerId, args.At, cancellationToken);
    }
}
