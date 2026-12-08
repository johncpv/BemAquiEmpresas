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
public sealed partial class MarketplaceDirectory(IMarketplaceCatalogDb db, IOptions<MarketplacePlatformOptions> options, TimeProvider clock, MarketplaceNoticeSourcePolicy sources)
    : IMarketplaceDirectory
{
    public async Task<MarketplaceAppInfo?> AppAsync(string channel, CancellationToken cancellationToken = default)
    {
        var app = await db.MarketplaceApps.AsNoTracking().FirstOrDefaultAsync(a => a.Channel == channel, cancellationToken);
        if (app is null || !Uri.TryCreate(app.RedirectUri, UriKind.Absolute, out var redirect))
        {
            return null;
        }

        return new MarketplaceAppInfo(app.Id, app.Channel, app.ClientId, redirect, app.Status.ToString(), app.PkceExceptionReason is not null,
            app.MaxAccessLifetimeSeconds, app.MaxRefreshLifetimeSeconds, app.PausedAt is null ? null : app.PauseReason ?? "pausado pela plataforma");
    }

    public async Task<bool> HoldAppAsync(string channel, string reason, CancellationToken cancellationToken = default)
    {
        var text = string.IsNullOrWhiteSpace(reason) ? "pausado pela plataforma" : reason.Trim();
        text = text.Length > 200 ? text[..200] : text;
        var now = clock.GetUtcNow();
        // Só quem pausou recebe verdadeiro: o motivo da primeira pausa fica, e o alerta não se repete por empresa.
        return await db.MarketplaceApps.Where(a => a.Channel == channel && a.PausedAt == null)
            .ExecuteUpdateAsync(u => u.SetProperty(a => a.PausedAt, now).SetProperty(a => a.PauseReason, text), cancellationToken) == 1;
    }

    public async Task<AccountFailureOutcome> RecordAccountFailureAsync(
        string channel, Guid tenantId, string sellerId, int appLimit, DateTimeOffset window, DateTimeOffset now, AccountFailurePolicy policy, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(policy);
        var from = now - policy.Window;
        var id = Guid.CreateVersion7();
        // Uma linha por vendedor na janela: o disjuntor conta vendedores diferentes, não repetições nem a mesma conta reconectada.
        await db.Database.ExecuteSqlAsync(
            $@"INSERT INTO catalog.marketplace_account_failures (id, channel, tenant_id, seller_id, occurred_at)
               SELECT {id}, {channel}, {tenantId}, {sellerId}, {now}
               WHERE NOT EXISTS (SELECT 1 FROM catalog.marketplace_account_failures WHERE channel = {channel} AND seller_id = {sellerId} AND occurred_at >= {from})", cancellationToken);
        var recent = await db.MarketplaceAccountFailures.AsNoTracking().Where(f => f.Channel == channel && f.OccurredAt >= from)
            .Select(f => new { f.TenantId, f.SellerId }).ToListAsync(cancellationToken);
        var sellers = recent.Select(r => r.SellerId).Distinct(StringComparer.Ordinal).Count();
        var tenants = recent.Select(r => r.TenantId).Distinct().Count();
        // Uma empresa sozinha nunca abre o disjuntor (revisão de segurança do PR #364): exige empresas distintas, como a corroboração da MKT-00d1.
        if (sellers <= Math.Max(1, policy.MaxSellers) || tenants < Math.Max(2, policy.MinTenants))
        {
            return new AccountFailureOutcome(false, null, sellers, tenants);
        }

        var (until, _) = await EscalatePauseAsync(channel, AccountBreakerReason, now, window, appLimit, policy.FirstPause, policy.MaxPause,
            $"DELETE FROM catalog.marketplace_account_failures WHERE channel = {channel}", cancellationToken);
        return new AccountFailureOutcome(true, until, sellers, tenants);
    }

    /// <summary>Motivo da pausa pelo disjuntor de contas (CA 11).</summary>
    public const string AccountBreakerReason = "accounts";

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
        // MKT-00c1 CA 6 (S-5): só host sob o domínio da plataforma pela regra única, e nunca o próprio host de integrações (um cadastro errado não vira destino
        // do roteador nem laço).
        var integrations = options.Value.IntegrationsHost?.Trim().TrimEnd('.').ToLowerInvariant();
        var hosts = await db.TenantDomains.AsNoTracking().Where(d => d.TenantId == tenantId).OrderByDescending(d => d.IsPrimary).ThenBy(d => d.Host)
            .Select(d => d.Host).ToListAsync(cancellationToken);
        return hosts.FirstOrDefault(h => MarketplaceAppRules.IsUnderPlatformDomain(h, options.Value.PlatformDomain) && !string.Equals(h, integrations, StringComparison.Ordinal));
    }
}

/// <summary>
/// O segredo do aplicativo do canal, decifrado (S-12): só o serviço de tokens do módulo Canais de venda usa (teste de arquitetura). Segredo que não decifra (key
/// ring trocado sem recifrar) conta como não configurado.
/// </summary>
public sealed class MarketplaceAppCredentialReader(IMarketplaceCatalogDb db, ISecretProtector secrets, TimeProvider clock) : IMarketplaceAppCredentials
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

    public async Task<Secret?> RevealPreviousSecretAsync(string channel, CancellationToken cancellationToken = default)
    {
        var now = clock.GetUtcNow();
        var app = await db.MarketplaceApps.AsNoTracking().Where(a => a.Channel == channel)
            .Select(a => new { a.Id, a.PreviousCredentialsCipher, a.PreviousCredentialsExpiresAt }).FirstOrDefaultAsync(cancellationToken);
        // Prazo vencido: o anterior não vale mais (o expurgo diário apaga a coluna).
        if (app?.PreviousCredentialsCipher is not { Length: > 0 } cipher || app.PreviousCredentialsExpiresAt is not { } until || until <= now)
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
