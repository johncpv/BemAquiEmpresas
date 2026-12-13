using System.Diagnostics;
using BemAqui.BuildingBlocks.Identity;
using BemAqui.BuildingBlocks.Messaging;
using BemAqui.BuildingBlocks.Notifications;
using BemAqui.BuildingBlocks.Observability;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Application.Queue;
using BemAqui.Marketplaces.Contracts;
using BemAqui.Marketplaces.Domain;
using BemAqui.Platform.Contracts;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BemAqui.Marketplaces.Application.Authorization;

/// <summary>Resultado interno de uma tentativa de renovação.</summary>
public enum RenewOutcome
{
    /// <summary>O acesso ainda vale além da margem: nada a fazer.</summary>
    NotNeeded,

    /// <summary>Renovado (por esta execução ou por outra, relido pela geração).</summary>
    Renewed,

    /// <summary>Erro da conta, relido: a conta foi a "Acesso vencido".</summary>
    Expired,

    /// <summary>Falha passageira, erro do aplicativo, disjuntor ou canal pausado: a conta não muda e o acesso atual segue enquanto valer.</summary>
    Failed,

    /// <summary>Outra execução tem a trava e quem pediu não espera (caminho da fila): o pedido é adiado.</summary>
    Busy,
}

/// <summary>
/// Porta de tokens da fila (MKT-00d1) e renovação do acesso às contas (MKT-00b2 CA 3 a 14). A renovação é atômica sem segurar transação: (1) a <b>trava com
/// dono</b> é tomada condicionada à geração lida; (2) a chamada ao canal acontece fora de transação, com tempo limite menor que a trava (validado na subida);
/// (3) o par novo é gravado num único <c>UPDATE</c> condicionado à geração e ao dono, <b>antes de qualquer uso</b>. Erro da conta só leva a "Acesso vencido"
/// depois de <b>reler</b> a linha (outra execução pode ter renovado) e de passar pelo disjuntor do canal; erro do aplicativo nunca muda conta (S-1). Conta
/// nascida em outro ambiente é pausada antes de qualquer chamada (S-6). Token e segredo nunca vão para log, evento, alerta ou resposta.
/// </summary>
public sealed partial class ChannelTokenRenewal(
    IMarketplacesDb db,
    ChannelTokenStore tokens,
    ConnectorRegistry registry,
    ConnectorResolver resolver,
    IMarketplaceDirectory directory,
    IEventPublisher events,
    INotificationService notifications,
    IUserDirectory users,
    IAlertSink alerts,
    TenantContextHolder tenant,
    IOptions<ChannelTokenOptions> options,
    IOptions<ChannelQueueOptions> queueOptions,
    IOptions<MarketplacesOptions> marketplaces,
    IHostEnvironment environment,
    ILogger<ChannelTokenRenewal> logger,
    TimeProvider clock) : IChannelTokens
{
    public const string AccessExpiredNotification = "marketplaces.access_expired";
    public const string AccessEndingNotification = "marketplaces.access_ending";
    public const string AccountErrorReason = "O canal recusou o acesso desta conta. Reautorize para voltar a usar.";
    public const string AppUnauthorizedCode = "app_unauthorized";
    public const string AppRefusedHoldReason = "credencial do aplicativo recusada pelo canal em várias empresas";

    private static readonly TimeSpan Poll = TimeSpan.FromMilliseconds(200);

    private static TimeSpan Max(TimeSpan a, TimeSpan b) => a > b ? a : b;

    private Guid TenantId => tenant.Resolved?.Tenant.Id ?? Guid.Empty;

    private string CurrentEnvironment => MarketplacesOptions.EnvironmentOf(marketplaces.Value, environment);

    /// <inheritdoc />
    public async Task<IChannelAuthenticator?> AuthenticatorAsync(Guid accountId, CancellationToken cancellationToken = default)
    {
        var account = await UsableAccountAsync(accountId, cancellationToken);
        if (account is null || await tokens.StateAsync(accountId, cancellationToken) is not { } state)
        {
            return null;
        }

        if (options.Value.NeedsRenewal(state.AccessExpiresAt, clock.GetUtcNow()))
        {
            // Caminho da fila: nunca espera a trava de outra execução (a reserva do pedido não pode ser excedida).
            await RenewCoreAsync(account, force: false, wait: false, cancellationToken);
            // Falhou? O acesso atual segue em uso enquanto valer (CA 6); vencido, a chamada espera.
            if (await tokens.StateAsync(accountId, cancellationToken) is not { } after || after.AccessExpiresAt <= clock.GetUtcNow())
            {
                return null;
            }
        }

        return tokens.ForAccount(accountId);
    }

    /// <inheritdoc />
    public async Task<TokenRenewal> RenewAsync(Guid accountId, CancellationToken cancellationToken = default)
    {
        var account = await UsableAccountAsync(accountId, cancellationToken);
        if (account is null)
        {
            return TokenRenewal.AccessExpired;
        }

        return await RenewCoreAsync(account, force: true, wait: false, cancellationToken) switch
        {
            RenewOutcome.Renewed or RenewOutcome.NotNeeded => TokenRenewal.Renewed,
            RenewOutcome.Expired => TokenRenewal.AccessExpired,
            RenewOutcome.Busy => TokenRenewal.Deferred,
            _ => TokenRenewal.Failed,
        };
    }

    /// <summary>
    /// Recorrente por tenant (CA 9 e 14): pausa as contas copiadas de outro ambiente, renova o que vence até a margem mais a antecedência (inclusive conta
    /// pausada por pessoa) e avisa quando a validade da renovação está perto do fim. Sem o módulo liberado, sai sem decifrar nada (CA 1).
    /// </summary>
    public async Task<int> RenewDueAsync(CancellationToken cancellationToken = default)
    {
        if (tenant.Resolved?.IsReleased(ConnectorResolver.BaseModule) != true)
        {
            return 0;
        }

        var settings = options.Value;
        var now = clock.GetUtcNow();
        var accounts = await db.ChannelAccounts.Where(a => a.Status != ChannelAccountStatus.Disconnected).ToListAsync(cancellationToken);
        foreach (var account in accounts)
        {
            await PauseIfCopiedAsync(account, cancellationToken);
        }

        var renewable = accounts.Where(Renewable).Where(a => resolver.IsChannelReleased(a.Channel)).ToDictionary(a => a.Id);
        var due = await tokens.DueAsync(now + settings.Margin + TimeSpan.FromMinutes(settings.SweepLookaheadMinutes), now, cancellationToken);
        var renewed = 0;
        foreach (var id in due)
        {
            if (renewable.TryGetValue(id, out var account) && await RenewCoreAsync(account, force: false, wait: true, cancellationToken) == RenewOutcome.Renewed)
            {
                renewed++;
            }
        }

        await WarnEndingAsync(renewable, now, cancellationToken);
        return renewed;
    }

    /// <summary>Conta que renova: conectada ou pausada por pessoa (a pausa longa não derruba a conexão). Vencida, desconectada e pausada por cópia não renovam.</summary>
    private static bool Renewable(ChannelAccount a) =>
        a.Status == ChannelAccountStatus.Connected || (a.Status == ChannelAccountStatus.Paused && !a.IsPausedByEnvironment);

    /// <summary>A conta rastreada, se pode usar o acesso agora: módulo e canal liberados, mesmo ambiente de origem e situação que renova.</summary>
    private async Task<ChannelAccount?> UsableAccountAsync(Guid accountId, CancellationToken cancellationToken)
    {
        if (tenant.Resolved?.IsReleased(ConnectorResolver.BaseModule) != true)
        {
            return null;
        }

        var account = await db.ChannelAccounts.FirstOrDefaultAsync(a => a.Id == accountId, cancellationToken);
        if (account is null || await PauseIfCopiedAsync(account, cancellationToken) || !Renewable(account) || !resolver.IsChannelReleased(account.Channel))
        {
            return null;
        }

        return account;
    }

    /// <summary>Conta de outro ambiente (S-6): pausada como do sistema, com o evento e a auditoria, antes de qualquer chamada. Devolve se pausou agora ou já estava.</summary>
    private async Task<bool> PauseIfCopiedAsync(ChannelAccount account, CancellationToken cancellationToken)
    {
        if (account.IsPausedByEnvironment)
        {
            return true;
        }

        if (!account.PauseIfFromOtherEnvironment(CurrentEnvironment, clock.GetUtcNow()))
        {
            return false;
        }

        events.Publish(new ChannelAccountStatusChanged(account.Id, account.Channel, account.Status.ToString()));
        await db.SaveChangesAsync(cancellationToken);
        LogCopiedAccount(logger, account.Channel);
        return true;
    }

    /// <summary>
    /// <paramref name="wait"/>: o recorrente espera a trava de outra execução, no total no máximo uma trava; a fila não espera (devolve <see cref="RenewOutcome.Busy"/>).
    /// </summary>
    private async Task<RenewOutcome> RenewCoreAsync(ChannelAccount account, bool force, bool wait, CancellationToken cancellationToken)
    {
        var settings = options.Value;
        var waited = Stopwatch.StartNew();
        if (registry.Find(account.Channel) is not { } connector)
        {
            return RenewOutcome.Failed;
        }

        // Aplicativo sem cadastro, pausado pela plataforma ou em pausa temporária: as renovações daquele canal param (CA 10 e 11); nenhuma conta muda.
        var app = await directory.AppAsync(account.Channel, cancellationToken);
        if (app is null || app.Paused || await directory.AppPausedUntilAsync(account.Channel, clock.GetUtcNow(), cancellationToken) is not null)
        {
            return RenewOutcome.Failed;
        }

        for (var attempt = 0; attempt < 3; attempt++)
        {
            if (await tokens.StateAsync(account.Id, cancellationToken) is not { } state)
            {
                return RenewOutcome.Failed;
            }

            var now = clock.GetUtcNow();
            if (!force && !settings.NeedsRenewal(state.AccessExpiresAt, now))
            {
                return RenewOutcome.NotNeeded;
            }

            if (force && state.LastRefreshedAt is { } last && last > now - TimeSpan.FromSeconds(settings.RecentRenewalSeconds))
            {
                // Outra execução acabou de renovar (CA 5): usa o acesso novo, sem gastar o token de renovação de novo.
                return RenewOutcome.Renewed;
            }

            if (state.NotBefore is { } notBefore && notBefore > now)
            {
                return RenewOutcome.Failed;
            }

            if (state.RefreshingUntil is { } until && until > now)
            {
                var left = settings.Lock - waited.Elapsed;
                if (!wait || left <= TimeSpan.Zero)
                {
                    return RenewOutcome.Busy;
                }

                // Outra execução tem a trava: espera a geração avançar (todas saem com o acesso novo) ou a trava soltar/vencer, e tenta de novo. Espera total: uma trava.
                if (await WaitOtherAsync(account.Id, state.Generation, left, cancellationToken))
                {
                    return RenewOutcome.Renewed;
                }

                continue;
            }

            var owner = Guid.NewGuid();
            var lockUntil = now + settings.Lock;
            if (!await tokens.TryLockAsync(account.Id, state.Generation, owner, lockUntil, now, cancellationToken))
            {
                if (!wait)
                {
                    return RenewOutcome.Busy;
                }

                continue;
            }

            return await RefreshLockedAsync(account, connector, app, state.Generation, owner, lockUntil);
        }

        return RenewOutcome.Failed;
    }

    /// <summary>Espera, em tempo real, no máximo <paramref name="limit"/>, até a trava de outra execução soltar: verdadeiro se a geração avançou (renovado).</summary>
    private async Task<bool> WaitOtherAsync(Guid accountId, int generation, TimeSpan limit, CancellationToken cancellationToken)
    {
        var watch = Stopwatch.StartNew();
        while (watch.Elapsed < limit)
        {
            await Task.Delay(Poll, cancellationToken);
            if (await tokens.StateAsync(accountId, cancellationToken) is not { } state)
            {
                return false;
            }

            if (state.Generation != generation)
            {
                return true;
            }

            if (state.RefreshingUntil is null || state.RefreshingUntil <= clock.GetUtcNow())
            {
                return false;
            }
        }

        return false;
    }

    /// <summary>
    /// Com a trava: decifra o token de renovação, chama o canal fora de transação (tempo limite menor que a trava), com o segredo atual e, diante de erro do
    /// aplicativo, uma vez com o anterior (CA 12), e trata o resultado. Depois da chamada nada cancela: o par novo precisa ser gravado.
    /// </summary>
    private async Task<RenewOutcome> RefreshLockedAsync(ChannelAccount account, IMarketplaceConnector connector, MarketplaceAppInfo app, int generation, Guid owner, DateTimeOffset lockUntil)
    {
        var settings = options.Value;
        var ct = CancellationToken.None;
        var slack = TimeSpan.FromSeconds(settings.MinLockSlackSeconds);
        var deadline = lockUntil - slack;
        // Um prazo só para as consultas ao catálogo e para o laço de candidatos: tudo acaba com a folga antes de a trava vencer (revisão de segurança, item 5).
        using var budget = new CancellationTokenSource(Max(deadline - clock.GetUtcNow(), TimeSpan.Zero), clock);
        Secret? refresh;
        IReadOnlyList<ChannelApp> candidates;
        try
        {
            refresh = await tokens.RevealRefreshAsync(account.Id, owner, budget.Token);
            if (refresh is null)
            {
                // Sem token de renovação utilizável: é da conta (não há como renovar sem reautorizar).
                await tokens.ReleaseLockAsync(account.Id, owner, "refresh_missing", null, ct);
                return await AccountErrorAsync(account, generation);
            }

            candidates = await tokens.AppCandidatesAsync(app, budget.Token);
        }
        catch (OperationCanceledException) when (budget.IsCancellationRequested)
        {
            await ReleaseWithBackoffAsync(account.Id, owner, "lock_budget");
            return RenewOutcome.Failed;
        }

        if (candidates.Count == 0)
        {
            await ReleaseWithBackoffAsync(account.Id, owner, "app_secret_missing");
            await AppRefusedAsync(connector, "segredo do aplicativo ausente ou que não decifra");
            return RenewOutcome.Failed;
        }

        var maxAccess = app.MaxAccessLifetimeSeconds is { } a ? TimeSpan.FromSeconds(a) : connector.Limits.MaxAccessLifetime;
        var maxRefresh = app.MaxRefreshLifetimeSeconds is { } r ? TimeSpan.FromSeconds(r) : connector.Limits.MaxRefreshLifetime;
        var rotates = connector.Capabilities.HasFlag(ConnectorCapabilities.RefreshRotates);
        ConnectorResult<ChannelTokens> result = ConnectorResult<ChannelTokens>.Fail(ConnectorError.Transient());
        for (var i = 0; i < candidates.Count; i++)
        {
            // O que sobra da trava não cabe numa chamada com a folga: solta a trava e falha como passageira, sem chamar o canal.
            if (deadline - clock.GetUtcNow() < settings.RefreshTimeout)
            {
                await ReleaseWithBackoffAsync(account.Id, owner, "lock_budget");
                return RenewOutcome.Failed;
            }

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(budget.Token);
            timeout.CancelAfter(settings.RefreshTimeout);
            try
            {
                result = await connector.RefreshAsync(candidates[i], refresh, timeout.Token);
            }
            catch (Exception ex) when (ex is HttpRequestException or System.IO.IOException or TimeoutException or OperationCanceledException)
            {
                LogRefreshTransport(logger, account.Channel, ex.GetType().Name);
                result = ConnectorResult<ChannelTokens>.Fail(ConnectorError.Transient());
            }

            result = ConnectorGuard.CheckTokens(result, maxAccess, maxRefresh, requireRefresh: rotates);
            if (result.Error is ConnectorError.AppUnauthorizedError && i + 1 < candidates.Count)
            {
                // Troca do segredo em andamento: repete uma vez com o anterior, sem pausar o aplicativo.
                continue;
            }

            break;
        }

        if (result.IsSuccess)
        {
            return await CommitAsync(account, generation, owner, result.Value);
        }

        switch (result.Error)
        {
            case ConnectorError.UnauthorizedError:
                await tokens.ReleaseLockAsync(account.Id, owner, "account_unauthorized", null, ct);
                return await AccountErrorAsync(account, generation);
            case ConnectorError.AppUnauthorizedError:
                // Quantas recusas seguidas esta conta já teve (lido antes de a falha ser somada): passado o limite, ela deixa de contar para a pausa do aplicativo.
                var priorRefusals = await tokens.StateAsync(account.Id, ct) is { LastErrorCode: AppUnauthorizedCode } before ? before.FailedRefreshes : 0;
                await ReleaseWithBackoffAsync(account.Id, owner, AppUnauthorizedCode);
                LogAppRefused(logger, account.Channel);
                await AppRefusedAsync(connector, "credencial do aplicativo recusada pelo canal na renovação", priorRefusals >= options.Value.AppRefusalsPerAccount);
                return RenewOutcome.Failed;
            default:
                await ReleaseWithBackoffAsync(account.Id, owner, result.Error is ConnectorError.RateLimitedError ? "rate_limited" : "transient");
                return RenewOutcome.Failed;
        }
    }

    /// <summary>
    /// Grava o par novo antes de qualquer uso. Falha de gravação é repetida (o canal já girou o token: perder a resposta é perder a conta); se ainda assim não
    /// gravar, relê: geração avançada é renovação de outra execução; senão a trava vence e a próxima tentativa recebe erro da conta, relê e marca "Acesso
    /// vencido" (CA 8, risco residual aceito na ADR 0060 §3.4).
    /// </summary>
    private async Task<RenewOutcome> CommitAsync(ChannelAccount account, int generation, Guid owner, ChannelTokens fresh)
    {
        var now = clock.GetUtcNow();
        for (var attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                if (await tokens.CommitRenewalAsync(account.Id, generation, owner, fresh, now, CancellationToken.None))
                {
                    return RenewOutcome.Renewed;
                }

                break;
            }
            catch (Exception ex) when (ex is DbUpdateException or InvalidOperationException or TimeoutException || ex.GetType().Name.Contains("Npgsql", StringComparison.Ordinal))
            {
                LogCommitFailed(logger, account.Channel, ex.GetType().Name, attempt + 1);
                await Task.Delay(TimeSpan.FromMilliseconds(250 * (attempt + 1)));
            }
        }

        // Perdeu a trava (gravação lenta) ou o banco não aceitou: o par novo só existiu em memória.
        LogNotCommitted(logger, account.Channel);
        return await tokens.StateAsync(account.Id, CancellationToken.None) is { } state && state.Generation != generation ? RenewOutcome.Renewed : RenewOutcome.Failed;
    }

    private async Task ReleaseWithBackoffAsync(Guid accountId, Guid owner, string code)
    {
        var failures = (await tokens.StateAsync(accountId, CancellationToken.None))?.FailedRefreshes ?? 0;
        await tokens.ReleaseLockAsync(accountId, owner, code, clock.GetUtcNow() + options.Value.Backoff(failures + 1), CancellationToken.None);
    }

    /// <summary>
    /// Erro da conta (CA 7, 8 e 11): relê a linha antes de marcar. Geração avançada = outra execução renovou, usa o token novo. Senão, o disjuntor do canal conta a
    /// conta; aberto, o aplicativo fica pausado e nenhuma conta é marcada. Fechado, a conta vai a "Acesso vencido", com o evento e o aviso a quem conecta contas.
    /// </summary>
    private async Task<RenewOutcome> AccountErrorAsync(ChannelAccount account, int generation)
    {
        var ct = CancellationToken.None;
        var state = await tokens.StateAsync(account.Id, ct);
        if (state is not null && state.Generation != generation)
        {
            return RenewOutcome.Renewed;
        }

        var now = clock.GetUtcNow();
        var limit = registry.Find(account.Channel)?.Limits.CallsPerMinutePerApp ?? 0;
        var breaker = await directory.RecordAccountFailureAsync(account.Channel, TenantId, account.SellerId, limit, SyncPolicy.WindowOf(now), now,
            options.Value.Breaker(queueOptions.Value.AppRefusal), ct);
        if (breaker.Tripped)
        {
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            await RaiseAsync(new Alert(AlertKinds.MarketplaceBreaker, "canal:" + account.Channel, "Disjuntor do canal " + account.Channel + " aberto: pausa temporária",
                "Vendedores diferentes com erro da conta na janela: " + breaker.DistinctSellers.ToString(inv) + ", de " + breaker.DistinctTenants.ToString(inv)
                + " empresas. As chamadas e renovações do canal param até " + (breaker.PausedUntil?.ToString("O", inv) ?? "?")
                + "; nenhuma conta foi marcada como acesso vencido nesta tentativa."));
            return RenewOutcome.Failed;
        }

        // Pausada por pessoa: fica como está (o acesso volta a ser conferido ao retomar); só a conectada vai a "Acesso vencido".
        await db.Entry(account).ReloadAsync(ct);
        if (account.Status != ChannelAccountStatus.Connected)
        {
            return RenewOutcome.Expired;
        }

        if (account.MarkAccessExpired(AccountErrorReason, clock.GetUtcNow()).IsFailure)
        {
            return RenewOutcome.Failed;
        }

        events.Publish(new ChannelAccountStatusChanged(account.Id, account.Channel, account.Status.ToString()));
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return RenewOutcome.Failed;
        }

        var name = resolver.NameOf(account.Channel) + " — " + account.DisplayName;
        foreach (var user in await users.UsersWithPermissionAsync("marketplaces.create", ct))
        {
            await notifications.NotifyOnceAsync(user, AccessExpiredNotification, "O acesso à conta " + name + " venceu. Reautorize para voltar a receber pedidos e enviar estoque.",
                "/app/canais/contas/" + account.Id, "mkt-expired:" + account.Id + ":" + generation, ct);
        }

        return RenewOutcome.Expired;
    }

    /// <summary>
    /// Erro do aplicativo (CA 10, S-1): nenhuma conta muda. A recusa entra na corroboração da MKT-00d1 (empresas distintas na janela); corroborada, o aplicativo
    /// fica pausado até a plataforma retomar. Sempre um alerta por canal, só com ids.
    /// </summary>
    private async Task AppRefusedAsync(IMarketplaceConnector connector, string reason, bool repeatedAccount = false)
    {
        if (repeatedAccount)
        {
            // Mesma conta que já recusou N vezes seguidas: não entra na corroboração nem na escalada (uma conta não derruba o aplicativo de todas as empresas).
            LogRepeatedRefusal(logger, connector.Channel);
            return;
        }

        var now = clock.GetUtcNow();
        var outcome = await directory.RecordAppRefusalAsync(connector.Channel, TenantId, connector.Limits.CallsPerMinutePerApp ?? 0, SyncPolicy.WindowOf(now), now,
            queueOptions.Value.AppRefusal, CancellationToken.None);
        // Só um degrau alto da escala (recusas corroboradas que se repetem) vira pausa até a plataforma retomar; abaixo dele vale a pausa temporária, e uma pausa
        // temporária existente nunca vira indeterminada por uma recusa só (revisão de segurança, item 2).
        var held = outcome.Paused && outcome.Level >= options.Value.HoldAppFromPauseLevel
            && await directory.HoldAppAsync(connector.Channel, AppRefusedHoldReason, CancellationToken.None);
        await RaiseAsync(new Alert(AlertKinds.MarketplaceApp, "canal:" + connector.Channel,
            held ? "O canal " + connector.Channel + " recusou o aplicativo do ERP em várias empresas, de novo: aplicativo pausado até a plataforma retomar"
                : outcome.Paused ? "O canal " + connector.Channel + " recusou o aplicativo do ERP em várias empresas: pausa temporária" : "O canal " + connector.Channel + " recusou o aplicativo do ERP",
            "Motivo: " + reason + ". Empresas distintas na janela: " + outcome.DistinctTenants.ToString(System.Globalization.CultureInfo.InvariantCulture)
            + ". Empresa (id): " + TenantId.ToString("D") + ". Nenhuma conta mudou de situação."));
    }

    private async Task RaiseAsync(Alert alert)
    {
        try
        {
            await alerts.RaiseAsync(alert, CancellationToken.None);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogAlertFailed(logger, alert.Kind, ex.GetType().Name);
        }
    }

    /// <summary>Aviso "O acesso à conta vence em {N} dias" (CA 9), uma vez por conta e validade, a quem pode reautorizar.</summary>
    private async Task WarnEndingAsync(Dictionary<Guid, ChannelAccount> accounts, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var ending = await tokens.RefreshEndingAsync(now + TimeSpan.FromDays(options.Value.ExpiryWarningDays), cancellationToken);
        if (ending.Count == 0)
        {
            return;
        }

        var recipients = await users.UsersWithPermissionAsync("marketplaces.create", cancellationToken);
        foreach (var (id, until) in ending)
        {
            if (!accounts.TryGetValue(id, out var account) || until <= now)
            {
                continue;
            }

            var days = DaysLeft(until, now);
            var name = resolver.NameOf(account.Channel) + " — " + account.DisplayName;
            foreach (var user in recipients)
            {
                await notifications.NotifyOnceAsync(user, AccessEndingNotification, EndingMessage(name, days), "/app/canais/contas/" + id,
                    "mkt-ending:" + id + ":" + until.ToString("yyyyMMdd", System.Globalization.CultureInfo.InvariantCulture), cancellationToken);
            }
        }
    }

    /// <summary>Dias inteiros que faltam (arredondado para cima; nunca abaixo de zero).</summary>
    public static int DaysLeft(DateTimeOffset until, DateTimeOffset now) => Math.Max(0, (int)Math.Ceiling((until - now).TotalDays));

    public static string EndingMessage(string name, int days) =>
        "O acesso à conta " + name + " vence em " + days.ToString(System.Globalization.CultureInfo.InvariantCulture) + (days == 1 ? " dia" : " dias") + ". Reautorize para não parar.";

    [LoggerMessage(Level = LogLevel.Warning, Message = "Conta do canal {Channel} copiada de outro ambiente: pausada antes de qualquer chamada.")]
    private static partial void LogCopiedAccount(ILogger logger, string channel);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Renovação no canal {Channel} falhou no transporte ({Error}).")]
    private static partial void LogRefreshTransport(ILogger logger, string channel, string error);

    [LoggerMessage(Level = LogLevel.Warning, Message = "O canal {Channel} recusou a credencial do aplicativo na renovação (erro do aplicativo, não da conta).")]
    private static partial void LogAppRefused(ILogger logger, string channel);

    [LoggerMessage(Level = LogLevel.Warning, Message = "O canal {Channel} recusou de novo a credencial do aplicativo numa conta que já recusou várias vezes seguidas: a recusa não conta para a pausa do aplicativo.")]
    private static partial void LogRepeatedRefusal(ILogger logger, string channel);

    [LoggerMessage(Level = LogLevel.Error, Message = "Gravação da renovação do canal {Channel} falhou ({Error}), tentativa {Attempt}.")]
    private static partial void LogCommitFailed(ILogger logger, string channel, string error, int attempt);

    [LoggerMessage(Level = LogLevel.Error, Message = "Renovação do canal {Channel} obtida mas não gravada: a próxima tentativa confere a conta.")]
    private static partial void LogNotCommitted(ILogger logger, string channel);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Não foi possível levantar o alerta {Kind} ({Error}).")]
    private static partial void LogAlertFailed(ILogger logger, string kind, string error);
}
