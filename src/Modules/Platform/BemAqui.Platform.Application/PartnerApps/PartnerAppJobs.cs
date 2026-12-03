using BemAqui.BuildingBlocks.Integration;
using BemAqui.BuildingBlocks.Jobs;
using BemAqui.BuildingBlocks.Tenancy;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace BemAqui.Platform.Application.PartnerApps;

/// <summary>Argumentos da retirada (CA 18): só o <c>clientId</c> e o instante. Nunca motivo, segredo ou hash.</summary>
public sealed record PartnerAppWithdrawnArgs(string ClientId, DateTimeOffset WithdrawnAt);

/// <summary>Argumentos do aviso aos Proprietários (CA 22): o <c>clientId</c>, o fato, o instante e, na troca de nome, o nome anterior (público). Nunca o motivo.</summary>
public sealed record PartnerAppNoticeArgs(string ClientId, PartnerAppNotice Notice, DateTimeOffset At, string? PreviousName);

/// <summary>
/// Segunda tentativa da retirada da liberação (INT-11 CA 18, T14), sempre enfileirada: revoga as conexões do aplicativo criadas até a retirada e confirma no
/// catálogo. Idempotente; o erro sobe para o Hangfire tentar de novo. O <see cref="TenantJob{TArgs}"/> pula tenant que não está Ativo: aqui o
/// <see cref="OnSkippedAsync"/> revoga do mesmo jeito (revogar só reduz acesso).
/// </summary>
public sealed class PartnerAppWithdrawnJob(ITenantDirectory directory, ITenantScopeFactory scopes, TimeProvider clock, ILogger<PartnerAppWithdrawnJob> logger)
    : TenantJob<PartnerAppWithdrawnArgs>(directory, scopes, logger)
{
    protected override Task RunAsync(IServiceProvider services, TenantInfo tenant, PartnerAppWithdrawnArgs args, CancellationToken cancellationToken) =>
        RevokeAsync(services, tenant, args, cancellationToken);

    protected override Task OnSkippedAsync(IServiceProvider services, TenantInfo tenant, PartnerAppWithdrawnArgs args, CancellationToken cancellationToken) =>
        RevokeAsync(services, tenant, args, cancellationToken);

    private async Task RevokeAsync(IServiceProvider services, TenantInfo tenant, PartnerAppWithdrawnArgs args, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(args);
        var count = await services.GetRequiredService<IPartnerAppTenantOps>().RevokeForWithdrawalAsync(args.ClientId, args.WithdrawnAt, cancellationToken);
        await PartnerAppWithdrawals.ConfirmAsync(services.GetRequiredService<IPartnerAppsDb>(), args.ClientId, tenant.Id, args.WithdrawnAt, count, "job", clock.GetUtcNow(),
            cancellationToken);
    }
}

/// <summary>
/// Aviso aos Proprietários de uma empresa liberada (INT-11 CA 22): suspensão, reativação, troca do endereço de avisos e troca de nome. Só aviso: a suspensão não
/// depende dele (quem corta é a foto); empresa que não está Ativa não recebe.
/// </summary>
public sealed class PartnerAppStatusNoticeJob(ITenantDirectory directory, ITenantScopeFactory scopes, ILogger<PartnerAppStatusNoticeJob> logger)
    : TenantJob<PartnerAppNoticeArgs>(directory, scopes, logger)
{
    protected override Task RunAsync(IServiceProvider services, TenantInfo tenant, PartnerAppNoticeArgs args, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(args);
        return services.GetRequiredService<IPartnerAppTenantOps>().NotifyOwnersAsync(args.ClientId, args.Notice, args.At, args.PreviousName, cancellationToken);
    }
}
