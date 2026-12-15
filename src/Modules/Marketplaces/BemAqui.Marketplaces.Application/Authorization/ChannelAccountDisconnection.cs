using System.Globalization;
using BemAqui.BuildingBlocks.Email;
using BemAqui.BuildingBlocks.Identity;
using BemAqui.BuildingBlocks.Integration;
using BemAqui.BuildingBlocks.Messaging;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.BuildingBlocks.Time;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Contracts;
using BemAqui.Marketplaces.Domain;
using BemAqui.Platform.Contracts;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BemAqui.Marketplaces.Application.Authorization;

/// <summary>"Desconectar" (MKT-00b2 CA 18): o nome da conta digitado na confirmação. O 2FA no ato vem na prova recente da sessão (rota).</summary>
public sealed record DisconnectAccountInput(string? Name)
{
    public override string ToString() => "DisconnectAccountInput";
}

/// <summary>
/// "Desconectar" (CA 18) e a saída da empresa no banco do tenant (CA 19). Desconectar: a conta vai a <c>Disconnected</c> (nunca é apagada), a linha de tokens
/// é apagada, a revogação no canal é tentada sem bloquear se falhar, o vendedor é liberado no índice, os Proprietários recebem e-mail e a auditoria registra.
/// A saída da empresa: revoga (melhor esforço), apaga o token e leva a conta a "Acesso vencido".
/// </summary>
public sealed partial class ChannelAccountDisconnection(
    IMarketplacesDb db,
    ChannelTokenStore tokens,
    ConnectorRegistry registry,
    IMarketplaceDirectory directory,
    IEventPublisher events,
    IEmailSender email,
    IUserDirectory users,
    ICurrentUser currentUser,
    TenantContextHolder tenant,
    IOptions<MarketplacesOptions> marketplaces,
    IHostEnvironment environment,
    ILogger<ChannelAccountDisconnection> logger,
    TimeProvider clock) : IMarketplaceTenantExit
{
    public const string DisconnectedTemplate = "marketplace-account-disconnected";

    /// <summary>Teto da revogação no canal: passou, segue sem ela.</summary>
    public static readonly TimeSpan RevokeLimit = TimeSpan.FromSeconds(10);

    public async Task<Result> DisconnectAsync(Guid accountId, DisconnectAccountInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (currentUser.UserId is not { } me)
        {
            return Error.Forbidden(Error.Codes.Forbidden, "Entre no sistema para desconectar a conta.");
        }

        var account = await db.ChannelAccounts.FirstOrDefaultAsync(a => a.Id == accountId, cancellationToken);
        if (account is null)
        {
            return Error.NotFound(Error.Codes.NotFound, "Conta do canal não encontrada.");
        }

        if (account.Status == ChannelAccountStatus.Disconnected)
        {
            return Error.Conflict("invalid_status_transition", "A conta já está desconectada.");
        }

        if (!string.Equals(input.Name?.Trim(), account.DisplayName, StringComparison.OrdinalIgnoreCase))
        {
            var message = "Digite o nome da conta exatamente como aparece: " + account.DisplayName + ".";
            return Error.Validation(Error.Codes.Validation, message, new Dictionary<string, string[]> { ["name"] = [message] });
        }

        await TryRevokeAsync(account);

        // Depois da revogação, nada cancela: a conta sai e o token some juntos.
        var ct = CancellationToken.None;
        var now = clock.GetUtcNow();
        if (account.Disconnect(me, now) is { IsFailure: true } refused)
        {
            return refused.Error!;
        }

        await tokens.DeleteAsync(account.Id, ct);
        events.Publish(new ChannelAccountStatusChanged(account.Id, account.Channel, account.Status.ToString()));
        await NotifyOwnersAsync(account, me, now, ct);
        if (!await tokens.SaveAsync(ct))
        {
            return Error.Conflict(ChannelTokenStore.TryAgainCode, ChannelTokenStore.TryAgainMessage);
        }

        try
        {
            await directory.ReleaseSellerAsync(account.Channel, account.SellerId, TenantId, account.Id, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // A conta já está desconectada; a entrada presa no índice sai por "Liberar vendedor" na plataforma.
            LogReleaseFailed(logger, account.Channel, ex.GetType().Name);
        }

        return Result.Success();
    }

    public async Task<bool> ExitAccountAsync(Guid accountId, string channel, string sellerId, CancellationToken cancellationToken = default)
    {
        var account = await db.ChannelAccounts.FirstOrDefaultAsync(a => a.Id == accountId && a.Channel == channel && a.SellerId == sellerId, cancellationToken);
        if (account is null)
        {
            return false;
        }

        await TryRevokeAsync(account);
        await tokens.DeleteAsync(account.Id, CancellationToken.None);
        var changed = account.EndAccessOnExit(clock.GetUtcNow());
        if (changed)
        {
            events.Publish(new ChannelAccountStatusChanged(account.Id, account.Channel, account.Status.ToString()));
        }

        if (!await tokens.SaveAsync(CancellationToken.None))
        {
            // Conflito com a linha da conta: o job repete (a saída é idempotente).
            throw new InvalidOperationException("Conflito ao gravar a saída da conta; o job tenta de novo.");
        }

        return changed;
    }

    private Guid TenantId => tenant.Resolved?.Tenant.Id ?? Guid.Empty;

    /// <summary>
    /// Revoga o acesso da própria conta no canal, melhor esforço e com teto de tempo: falhou, segue. Aqui a concessão é desta conta (o vendedor só fica ativo
    /// numa empresa), então revogar é o efeito desejado, ao contrário do token descartado na conexão (ADR 0060 §3.6).
    /// </summary>
    private async Task TryRevokeAsync(ChannelAccount account)
    {
        // Conta gravada em outro ambiente (cópia do banco, S-6): o token é do ambiente de origem; revogar daqui derrubaria a conexão real lá. Só apaga localmente.
        if (account.OriginEnvironment is { Length: > 0 } origin
            && !string.Equals(origin, MarketplacesOptions.EnvironmentOf(marketplaces.Value, environment), StringComparison.Ordinal))
        {
            LogOtherEnvironment(logger, account.Channel);
            return;
        }

        try
        {
            if (registry.Find(account.Channel) is not { } connector || await tokens.StateAsync(account.Id, CancellationToken.None) is null
                || await directory.AppAsync(account.Channel, CancellationToken.None) is not { } app || await tokens.AppAsync(app, CancellationToken.None) is not { } channelApp)
            {
                return;
            }

            using var limit = new CancellationTokenSource(RevokeLimit);
            await connector.RevokeAsync(channelApp, new ChannelCall(new ChannelAccountRef(account.Id, account.SellerId), tokens.ForAccount(account.Id), connector.Limits), limit.Token);
        }
#pragma warning disable CA1031 // melhor esforço: a revogação falhar nunca impede desconectar; só o tipo da exceção vai ao log
        catch (Exception ex)
#pragma warning restore CA1031
        {
            LogRevokeFailed(logger, account.Channel, ex.GetType().Name);
        }
    }

    private async Task NotifyOwnersAsync(ChannelAccount account, Guid by, DateTimeOffset at, CancellationToken cancellationToken)
    {
        var model = new Dictionary<string, object?>
        {
            ["channel_name"] = registry.Find(account.Channel)?.DisplayName ?? account.Channel,
            ["account_name"] = account.DisplayName,
            ["disconnected_by"] = await users.DisplayNameAsync(by, cancellationToken) ?? "Um usuário da empresa",
            ["disconnected_at"] = BusinessTime.ToBusiness(at).ToString("dd/MM/yyyy 'às' HH:mm", CultureInfo.GetCultureInfo("pt-BR")),
            ["tenant_name"] = tenant.Resolved?.TradeName ?? tenant.Resolved?.LegalName,
        };
        foreach (var owner in await users.OwnerIdsAsync(cancellationToken))
        {
            if (await users.EmailOfAsync(owner, cancellationToken) is { Length: > 0 } to)
            {
                email.Enqueue(DisconnectedTemplate, to, model, "ChannelAccount");
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Conta do canal {Channel} gravada em outro ambiente: sem revogação no canal, só a eliminação local.")]
    private static partial void LogOtherEnvironment(ILogger logger, string channel);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Revogação do acesso da conta no canal {Channel} falhou ({Error}); a conta segue a saída.")]
    private static partial void LogRevokeFailed(ILogger logger, string channel, string error);

    [LoggerMessage(Level = LogLevel.Error, Message = "Liberação do vendedor do canal {Channel} no índice falhou ({Error}); use \"Liberar vendedor\" na plataforma.")]
    private static partial void LogReleaseFailed(ILogger logger, string channel, string error);
}
