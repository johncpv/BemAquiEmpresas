using System.Text.Json;
using BemAqui.BuildingBlocks.Integration;
using BemAqui.BuildingBlocks.Jobs;
using BemAqui.BuildingBlocks.Persistence.Auditing;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Platform.Domain;
using Hangfire;
using Hangfire.States;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BemAqui.Platform.Application.Marketplaces;

/// <summary>Argumentos da varredura diária da saída (sem tenant: a varredura lê só o catálogo e enfileira um job por conta, com o <c>tenantId</c>).</summary>
public sealed record MarketplaceExitSweepArgs;

/// <summary>Argumentos da saída de uma conta: a entrada do índice e a conta, só ids (o <c>tenantId</c> é o primeiro argumento do <c>TenantJob</c>).</summary>
public sealed record MarketplaceSellerExitArgs(Guid EntryId, string Channel, string SellerId, Guid AccountId);

/// <summary>
/// Saída da empresa (MKT-00b2 CA 19, S-12): empresa suspensa ou com o módulo <c>marketplaces</c> desligado ganha um prazo (<c>ReleaseDueAt</c> no índice de
/// vendedores, padrão 30 dias). Antes do prazo nada é renovado (os jobs do módulo só rodam com o módulo liberado e a empresa ativa) e o token fica cifrado e
/// parado; voltou antes do prazo, o prazo some. Vencido, um job por conta (com o <c>tenantId</c>) tenta revogar o acesso no canal, apaga o token, leva a conta a
/// "Acesso vencido" e libera o vendedor no índice, com registro no catálogo. É a mesma exceção da eliminação de dado pessoal (revisão §7): apagar credencial
/// roda mesmo com o módulo desligado.
/// </summary>
public sealed class MarketplaceExitService(
    IMarketplaceCatalogDb db, ITenantResolver resolver, IBackgroundJobClient jobs, IOptions<MarketplacePlatformOptions> options, TimeProvider clock)
{
    public const string ModuleCode = "marketplaces";

    /// <summary>Varre o índice: marca o prazo de quem saiu, tira o de quem voltou e enfileira a saída de quem venceu. Devolve quantas saídas enfileirou.</summary>
    public async Task<int> SweepAsync(CancellationToken cancellationToken = default)
    {
        var now = clock.GetUtcNow();
        var entries = await db.MarketplaceSellerIndex.Where(s => s.Status == MarketplaceSellerStatus.Active).ToListAsync(cancellationToken);
        var due = new List<MarketplaceSellerIndexEntry>();
        foreach (var group in entries.GroupBy(e => e.TenantId))
        {
            var staying = await StayingAsync(group.Key, cancellationToken);
            foreach (var entry in group)
            {
                if (staying)
                {
                    if (entry.ReleaseDueAt is not null)
                    {
                        entry.ReleaseDueAt = null;
                        entry.UpdatedAt = now;
                    }

                    continue;
                }

                if (entry.ReleaseDueAt is null)
                {
                    entry.ReleaseDueAt = now + TimeSpan.FromDays(Math.Max(1, options.Value.ExitGraceDays));
                    entry.UpdatedAt = now;
                }

                if (entry.ReleaseDueAt <= now)
                {
                    due.Add(entry);
                }
            }
        }

        await db.SaveChangesAsync(cancellationToken);
        foreach (var entry in due)
        {
            var args = new MarketplaceSellerExitArgs(entry.Id, entry.Channel, entry.SellerId, entry.AccountId);
            var tenantId = entry.TenantId;
            jobs.Create<MarketplaceSellerExitJob>(j => j.ExecuteAsync(tenantId, args, CancellationToken.None), new EnqueuedState(JobQueues.Maintenance));
        }

        return due.Count;
    }

    /// <summary>A empresa segue: ativa e com o módulo liberado.</summary>
    public async Task<bool> StayingAsync(Guid tenantId, CancellationToken cancellationToken = default)
    {
        var status = await db.Tenants.AsNoTracking().Where(t => t.Id == tenantId).Select(t => (TenantLifecycle?)t.Status).FirstOrDefaultAsync(cancellationToken);
        return status == TenantLifecycle.Active && (await resolver.FindByIdAsync(tenantId, cancellationToken))?.IsReleased(ModuleCode) == true;
    }

    /// <summary>A entrada ainda está na saída (ativa, com o prazo vencido) e a empresa não voltou: o job confere de novo antes de apagar.</summary>
    public async Task<bool> StillDueAsync(Guid tenantId, MarketplaceSellerExitArgs args, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(args);
        var now = clock.GetUtcNow();
        var active = await db.MarketplaceSellerIndex.AsNoTracking()
            .AnyAsync(s => s.Id == args.EntryId && s.TenantId == tenantId && s.Status == MarketplaceSellerStatus.Active && s.ReleaseDueAt != null && s.ReleaseDueAt <= now, cancellationToken);
        return active && !await StayingAsync(tenantId, cancellationToken);
    }

    /// <summary>Libera o vendedor no índice e registra a saída no catálogo (sem pessoa: é a rotina da plataforma).</summary>
    public async Task CompleteAsync(Guid tenantId, MarketplaceSellerExitArgs args, bool accountChanged, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(args);
        var now = clock.GetUtcNow();
        var released = await db.MarketplaceSellerIndex.Where(s => s.Id == args.EntryId && s.TenantId == tenantId && s.Status == MarketplaceSellerStatus.Active)
            .ExecuteUpdateAsync(u => u.SetProperty(s => s.Status, MarketplaceSellerStatus.Inactive).SetProperty(s => s.UpdatedAt, now), cancellationToken);
        db.AuditEntries.Add(new AuditEntry
        {
            Entity = "MarketplaceSeller",
            EntityId = (args.Channel + ":" + args.SellerId) is { Length: > 64 } id ? id[..64] : args.Channel + ":" + args.SellerId,
            Action = "MarketplaceSellerExit",
            At = now,
            Origin = "Sistema",
            Changes = JsonSerializer.Serialize(new { channel = args.Channel, sellerId = args.SellerId, tenant = tenantId, account = args.AccountId, accountChanged, released = released == 1 }),
        });
        await db.SaveChangesAsync(cancellationToken);
    }
}

/// <summary>Recorrente diário da plataforma que varre a saída das empresas (CA 19). Não abre banco de tenant: só lê o catálogo e enfileira um job por conta.</summary>
public sealed class MarketplaceExitSweepJob(MarketplaceExitService service) : PlatformJob<MarketplaceExitSweepArgs>
{
    public const string Id = "marketplaces-exit-sweep";
    public const string Cron = "40 3 * * *";

    public override Task ExecuteAsync(MarketplaceExitSweepArgs args, CancellationToken cancellationToken) => service.SweepAsync(cancellationToken);
}

/// <summary>
/// A saída de uma conta no banco do tenant (CA 19), sempre com o <c>tenantId</c>. Roda também com a empresa suspensa (<see cref="TenantJob{TArgs}.OnSkippedAsync"/>):
/// apagar credencial só reduz acesso. Confere de novo o prazo e a volta da empresa antes de apagar.
/// </summary>
public sealed class MarketplaceSellerExitJob(ITenantDirectory directory, ITenantScopeFactory scopes, ILogger<MarketplaceSellerExitJob> logger)
    : TenantJob<MarketplaceSellerExitArgs>(directory, scopes, logger)
{
    protected override Task RunAsync(IServiceProvider services, TenantInfo tenant, MarketplaceSellerExitArgs args, CancellationToken cancellationToken) =>
        ExitAsync(services, tenant, args, cancellationToken);

    protected override Task OnSkippedAsync(IServiceProvider services, TenantInfo tenant, MarketplaceSellerExitArgs args, CancellationToken cancellationToken) =>
        ExitAsync(services, tenant, args, cancellationToken);

    private static async Task ExitAsync(IServiceProvider services, TenantInfo tenant, MarketplaceSellerExitArgs args, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(tenant);
        var service = services.GetRequiredService<MarketplaceExitService>();
        if (!await service.StillDueAsync(tenant.Id, args, cancellationToken))
        {
            return;
        }

        var changed = await services.GetRequiredService<IMarketplaceTenantExit>().ExitAccountAsync(args.AccountId, args.Channel, args.SellerId, cancellationToken);
        await service.CompleteAsync(tenant.Id, args, changed, cancellationToken);
    }
}
