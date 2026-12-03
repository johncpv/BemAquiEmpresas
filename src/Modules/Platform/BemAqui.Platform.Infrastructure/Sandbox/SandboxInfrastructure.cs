using BemAqui.BuildingBlocks.Observability;
using BemAqui.BuildingBlocks.Sandbox;
using BemAqui.Platform.Infrastructure.Catalog;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BemAqui.Platform.Infrastructure.Sandbox;

/// <summary>
/// Leitura do catálogo para o convite em empresa de teste (INT-12a CA 14): e-mail do Proprietário, contatos técnicos dos aplicativos liberados para ela e os
/// endereços aprovados. Empresa real: null.
/// </summary>
public sealed class CatalogSandboxDirectory(IServiceScopeFactory scopes) : ISandboxDirectory
{
    public async Task<SandboxInvitePolicy?> InvitePolicyAsync(Guid tenantId, CancellationToken cancellationToken = default)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CatalogDbContext>();
        var tenant = await db.Tenants.AsNoTracking().Where(t => t.Id == tenantId && t.IsSandbox).Select(t => new { t.SandboxOwnerEmail }).FirstOrDefaultAsync(cancellationToken);
        if (tenant?.SandboxOwnerEmail is not { } owner)
        {
            return null;
        }

        var contacts = await (from r in db.TenantPartnerApps.AsNoTracking()
                              join a in db.PartnerApps.AsNoTracking() on r.PartnerAppId equals a.Id
                              where r.TenantId == tenantId && a.TechnicalContactEmail != string.Empty
                              select a.TechnicalContactEmail).ToListAsync(cancellationToken);
        var approved = await db.SandboxInviteAddresses.AsNoTracking().Where(a => a.TenantId == tenantId).Select(a => a.Email).ToListAsync(cancellationToken);
        return new SandboxInvitePolicy(owner, contacts, approved);
    }
}

/// <summary>
/// Conferência na subida (INT-12a CA 3): com <c>Platform:Sandbox:Enabled</c> desligado e empresa de teste no catálogo, ela já é tratada como suspensa pelo
/// resolvedor; aqui sai o alerta de plataforma. Falha de leitura (catálogo ainda sem a coluna) só vai para o log.
/// </summary>
public sealed partial class SandboxStartupCheck(IServiceScopeFactory scopes, IOptions<SandboxOptions> options, IAlertSink alerts, ILogger<SandboxStartupCheck> logger)
    : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        if (options.Value.Enabled)
        {
            return;
        }

        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var count = await scope.ServiceProvider.GetRequiredService<CatalogDbContext>().Tenants.AsNoTracking().CountAsync(t => t.IsSandbox, cancellationToken);
            if (count > 0)
            {
                await alerts.RaiseAsync(new Alert(AlertKinds.Sandbox, null,
                    count + " empresa(s) de teste no catálogo com o ambiente de teste desligado: tratadas como suspensas.",
                    "Ligue Platform:Sandbox:Enabled só no SaaS ou suspenda as empresas de teste."), cancellationToken);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogCheckFailed(logger, ex);
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    [LoggerMessage(Level = LogLevel.Warning, Message = "Não foi possível conferir as empresas de teste na subida.")]
    private static partial void LogCheckFailed(ILogger logger, Exception exception);
}
