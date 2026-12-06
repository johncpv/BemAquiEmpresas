using System.Globalization;
using BemAqui.BuildingBlocks.Email;
using BemAqui.BuildingBlocks.Identity;
using BemAqui.BuildingBlocks.Jobs;
using BemAqui.BuildingBlocks.Notifications;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Application.Queue;
using BemAqui.Marketplaces.Domain;
using BemAqui.Platform.Contracts;
using Hangfire;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BemAqui.Marketplaces.Application.Health;

/// <summary>
/// Avisos dos eventos urgentes da saúde (MKT-00d2 CA 9 e 10, U-13): "Vendido sem saldo" e "Prazo de despacho vencendo" não podem esperar a pessoa abrir o sistema.
/// Além do sino (um por evento, uma vez só), sai um <b>e-mail agrupado</b> para quem tem <c>marketplaces.edit</c>: no máximo um por conta e tipo dentro da janela
/// configurada ("3 pedidos vendidos sem saldo"); evento resolvido antes do envio sai da lista; o tipo desligado nos parâmetros da conta não envia. O e-mail leva o
/// número do pedido <b>no canal</b>, o que fazer e o link; nunca nome, documento, endereço nem telefone do comprador (o evento nem guarda isso). Quem produz os eventos
/// são as histórias dos pedidos (MKT-00j2 e MKT-01g); o mecanismo é este. Confere o módulo no início (nada com o módulo desligado).
/// </summary>
public sealed partial class UrgentEventNotifier(
    IMarketplacesDb db, ConnectorResolver connectors, IUserDirectory users, INotificationService notifications, IEmailSender email, TenantLinks links, TenantContextHolder tenant,
    IOptions<ChannelQueueOptions> options, TimeProvider clock, ILogger<UrgentEventNotifier> logger)
{
    public const string Template = "marketplace-urgent-notice";
    public const string NotificationType = "marketplaces.urgent_event";
    public const string RelatedType = "MarketplaceUrgentEvents";
    public const string HealthLink = "/app/canais/saude";
    public const int OrdersListedMax = 20;

    /// <summary>Quantos e-mails foram enfileirados (0 com o módulo desligado).</summary>
    public async Task<int> RunAsync(CancellationToken cancellationToken = default)
    {
        if (tenant.Resolved?.IsReleased(ConnectorResolver.BaseModule) != true)
        {
            return 0;
        }

        var urgent = HealthKinds.Urgent.ToList();
        var open = await db.HealthEvents.AsNoTracking().Where(h => h.ResolvedAt == null && urgent.Contains(h.Kind)).OrderBy(h => h.FirstAt).ToListAsync(cancellationToken);
        if (open.Count == 0)
        {
            return 0;
        }

        var ids = open.Select(h => h.AccountId).Distinct().ToList();
        var accounts = await db.ChannelAccounts.AsNoTracking().Where(a => ids.Contains(a.Id) && a.Status != ChannelAccountStatus.Disconnected).ToDictionaryAsync(a => a.Id, cancellationToken);
        var editors = await users.UsersWithPermissionAsync("marketplaces.edit", cancellationToken);
        var now = clock.GetUtcNow();
        var window = TimeSpan.FromMinutes(Math.Max(1, options.Value.UrgentMailWindowMinutes));
        var sent = 0;
        foreach (var group in open.GroupBy(h => (h.AccountId, h.Kind)))
        {
            if (!accounts.TryGetValue(group.Key.AccountId, out var account) || !connectors.IsChannelReleased(account.Channel))
            {
                continue;
            }

            foreach (var evt in group)
            {
                foreach (var user in editors)
                {
                    await notifications.NotifyOnceAsync(user, NotificationType, NoticeTitle(evt, account), HealthLink, "mkt-urgent:" + evt.Id, cancellationToken);
                }
            }

            if (!account.WantsEmailFor(group.Key.Kind) || editors.Count == 0)
            {
                continue;
            }

            var pending = group.Where(h => h.EmailedAt is null).ToList();
            if (pending.Count == 0)
            {
                continue;
            }

            // No máximo um e-mail por conta e tipo na janela: o último envio (de qualquer evento, aberto ou resolvido) segura os seguintes até a janela passar.
            var kind = group.Key.Kind;
            var lastSent = await db.HealthEvents.AsNoTracking().Where(h => h.AccountId == account.Id && h.Kind == kind && h.EmailedAt != null).MaxAsync(h => h.EmailedAt, cancellationToken);
            if (lastSent is { } last && now - last < window)
            {
                continue;
            }

            if (await TrySendAsync(account, kind, pending, editors, now, cancellationToken))
            {
                sent++;
            }
        }

        return sent;
    }

    private async Task<bool> TrySendAsync(ChannelAccount account, string kind, List<HealthEvent> pending, IReadOnlyList<Guid> editors, DateTimeOffset now, CancellationToken cancellationToken)
    {
        try
        {
            // Reivindica os eventos com um UPDATE condicional, na mesma transação dos e-mails: só os ainda abertos e sem e-mail. As linhas ficam travadas até o
            // commit, então uma execução simultânea do job não pega os mesmos eventos (sem e-mail em dobro); evento resolvido antes do envio sai da lista.
            // A marca é o instante desta execução, em microssegundos (a precisão do banco), para reler só os eventos que ela reivindicou.
            now = new DateTimeOffset(now.UtcTicks - (now.UtcTicks % 10), TimeSpan.Zero);
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            var ids = pending.Select(p => p.Id).ToList();
            var claimed = await db.HealthEvents.Where(h => ids.Contains(h.Id) && h.ResolvedAt == null && h.EmailedAt == null)
                .ExecuteUpdateAsync(u => u.SetProperty(h => h.EmailedAt, (DateTimeOffset?)now), cancellationToken);
            if (claimed == 0)
            {
                return false;
            }

            var live = await db.HealthEvents.AsNoTracking().Where(h => ids.Contains(h.Id) && h.ResolvedAt == null && h.EmailedAt == now).OrderBy(h => h.FirstAt)
                .ToListAsync(cancellationToken);
            if (live.Count == 0)
            {
                return false;
            }

            var model = Model(account, kind, live.Select(h => h.Reference).ToList());
            var enqueued = 0;
            foreach (var user in editors)
            {
                if (await users.EmailOfAsync(user, cancellationToken) is { } to)
                {
                    email.Enqueue(Template, to, model, RelatedType, live[0].Id);
                    enqueued++;
                }
            }

            if (enqueued == 0)
            {
                // Sem destinatário com e-mail: desfaz a marca (rollback ao sair sem commit) e a próxima rodada tenta de novo.
                return false;
            }

            // Os e-mails na fila e a marca de "enviado" gravam juntos; se falhar, nada fica pela metade e a próxima rodada tenta de novo.
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // O que ficou no rastreador (e-mails não gravados) não pode contaminar os grupos seguintes.
            (db as DbContext)?.ChangeTracker.Clear();
            LogMailFailed(logger, kind, ex.GetType().Name);
            return false;
        }
    }

    /// <summary>Modelo do e-mail: só valores simples; o assunto e o texto dizem o que houve e a conta, nunca dado do comprador.</summary>
    public Dictionary<string, object?> Model(ChannelAccount account, string kind, IReadOnlyList<string> references)
    {
        var distinct = references.Distinct(StringComparer.Ordinal).ToList();
        var listed = distinct.Take(OrdersListedMax).ToList();
        var count = distinct.Count;
        return new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["headline"] = Headline(kind, count, account.DisplayName),
            ["action"] = Action(kind),
            ["account"] = account.DisplayName,
            ["count"] = count,
            ["orders"] = string.Join(", ", listed),
            ["more"] = count - listed.Count,
            ["link"] = links.Absolute(HealthLink),
        };
    }

    public static string Headline(string kind, int count, string accountName)
    {
        var n = count.ToString(CultureInfo.InvariantCulture);
        return kind switch
        {
            HealthKinds.SoldWithoutStock => count == 1 ? $"1 pedido vendido sem saldo na conta {accountName}" : $"{n} pedidos vendidos sem saldo na conta {accountName}",
            HealthKinds.ShippingDeadline => count == 1 ? $"1 pedido com o prazo de despacho vencendo na conta {accountName}" : $"{n} pedidos com o prazo de despacho vencendo na conta {accountName}",
            _ => $"Aviso da integração na conta {accountName}",
        };
    }

    public static string Action(string kind) => kind switch
    {
        HealthKinds.SoldWithoutStock => "Confira o estoque e resolva o pedido no sistema antes que o canal cancele a venda.",
        HealthKinds.ShippingDeadline => "Separe e despache o pedido antes do prazo para não ser penalizado pelo canal.",
        _ => "Abra o sistema para ver o que fazer.",
    };

    private static string NoticeTitle(HealthEvent evt, ChannelAccount account) => evt.Kind switch
    {
        HealthKinds.SoldWithoutStock => $"Pedido {evt.Reference} vendido sem saldo na conta {account.DisplayName}.",
        HealthKinds.ShippingDeadline => $"Pedido {evt.Reference}: prazo de despacho vencendo na conta {account.DisplayName}.",
        _ => $"Aviso da integração na conta {account.DisplayName}.",
    };

    [LoggerMessage(Level = LogLevel.Warning, Message = "Não foi possível enfileirar o e-mail de evento urgente ({Kind}, {ExceptionType}); a próxima rodada tenta de novo.")]
    private static partial void LogMailFailed(ILogger logger, string kind, string exceptionType);
}

public sealed record UrgentNoticeArgs;

/// <summary>Execução por tenant do aviso dos eventos urgentes; argumentos só de ids (o tenant) e confere o módulo no início.</summary>
public sealed class UrgentEventJob(ITenantDirectory directory, ITenantScopeFactory scopes, ILogger<UrgentEventJob> logger) : TenantJob<UrgentNoticeArgs>(directory, scopes, logger)
{
    protected override async Task RunAsync(IServiceProvider services, TenantInfo tenant, UrgentNoticeArgs args, CancellationToken cancellationToken) =>
        await services.GetRequiredService<UrgentEventNotifier>().RunAsync(cancellationToken);
}

/// <summary>Recorrente global (a cada 5 minutos) que enfileira o <see cref="UrgentEventJob"/> por tenant ativo com o módulo <c>marketplaces</c> liberado.</summary>
public sealed class UrgentEventRecurringJob(ITenantDirectory directory, IBackgroundJobClient jobs, ITenantResolver resolver)
    : GlobalRecurringJob<UrgentEventJob, UrgentNoticeArgs>(directory, jobs)
{
    public const string Id = "marketplaces-urgent-events";
    public const string Cron = "*/5 * * * *";

    protected override string Queue => JobQueues.Maintenance;

    protected override UrgentNoticeArgs ArgsFor(TenantInfo tenant) => new();

    protected override async Task<bool> ShouldEnqueueAsync(TenantInfo tenant, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(tenant);
        return (await resolver.FindByIdAsync(tenant.Id, cancellationToken))?.IsReleased(ConnectorResolver.BaseModule) == true;
    }
}
