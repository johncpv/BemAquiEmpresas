using System.Globalization;
using BemAqui.BuildingBlocks.Email;
using BemAqui.BuildingBlocks.Identity;
using BemAqui.BuildingBlocks.Integration;
using BemAqui.BuildingBlocks.Messaging;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.BuildingBlocks.Time;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Contracts;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Marketplaces.Application.Authorization;

/// <summary>
/// "Liberar vendedor" dentro do tenant (MKT-00b1 CA 19), chamado pela plataforma num escopo do tenant: a conta antiga vai a <c>Disconnected</c>, o token é
/// apagado, o outbox recebe a mudança de situação e os Proprietários são avisados por e-mail, numa transação. Idempotente.
/// </summary>
public sealed class MarketplaceTenantOps(
    IMarketplacesDb db, ChannelTokenStore tokens, ConnectorRegistry registry, IEventPublisher events, IEmailSender email, IUserDirectory users, TenantContextHolder tenant)
    : IMarketplaceTenantOps
{
    public async Task<bool> ReleaseAccountAsync(Guid accountId, string channel, string sellerId, DateTimeOffset at, CancellationToken cancellationToken = default)
    {
        var account = await db.ChannelAccounts.FirstOrDefaultAsync(a => a.Id == accountId && a.Channel == channel && a.SellerId == sellerId, cancellationToken);
        if (account is null || !account.ReleaseByPlatform(at))
        {
            return false;
        }

        await tokens.DeleteAsync(account.Id, cancellationToken);
        events.Publish(new ChannelAccountStatusChanged(account.Id, account.Channel, account.Status.ToString()));
        var model = new Dictionary<string, object?>
        {
            ["channel_name"] = registry.Find(channel)?.DisplayName ?? channel,
            ["account_name"] = account.DisplayName,
            ["released_at"] = BusinessTime.ToBusiness(at).ToString("dd/MM/yyyy 'às' HH:mm", CultureInfo.GetCultureInfo("pt-BR")),
            ["tenant_name"] = tenant.Resolved?.TradeName ?? tenant.Resolved?.LegalName,
        };
        foreach (var owner in await users.OwnerIdsAsync(cancellationToken))
        {
            if (await users.EmailOfAsync(owner, cancellationToken) is { Length: > 0 } to)
            {
                email.Enqueue(ChannelAuthorizationService.ReleasedTemplate, to, model, "ChannelAccount");
            }
        }

        if (!await tokens.SaveAsync(cancellationToken))
        {
            // Conflito com a linha da conta: a liberação da plataforma trata como "a desconexão termina em instantes" e o job agendado repete (idempotente).
            throw new InvalidOperationException("Conflito ao gravar a liberação da conta; o job tenta de novo.");
        }

        return true;
    }
}

/// <summary>O que a plataforma sabe dos conectores (CA 10), a partir do registro: canal registrado, PKCE declarado e o nome para a tela.</summary>
public sealed class ConnectorChannelInfo(ConnectorRegistry registry) : IMarketplaceChannelInfo
{
    public bool IsRegistered(string channel) => registry.Find(channel) is not null;

    public bool SupportsPkce(string channel) => registry.Find(channel)?.Capabilities.HasFlag(ConnectorCapabilities.Pkce) == true;

    public string NameOf(string channel) => registry.Find(channel)?.DisplayName ?? channel;

    public IReadOnlyList<string> Channels => registry.Connectors.Select(c => c.Channel).Order(StringComparer.Ordinal).ToList();

    public Uri? NoticeSourcesUrl(string channel) => registry.Find(channel)?.Limits?.NoticeSourcesUrl;
}
