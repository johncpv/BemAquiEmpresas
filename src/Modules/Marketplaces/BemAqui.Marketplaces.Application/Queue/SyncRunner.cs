using BemAqui.BuildingBlocks.Identity;
using BemAqui.BuildingBlocks.Notifications;
using BemAqui.BuildingBlocks.Observability;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Domain;
using BemAqui.Platform.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BemAqui.Marketplaces.Application.Queue;

/// <summary>Por que uma execução do job da conta terminou: o rodízio só volta à fila quando ainda há trabalho que cabe agora (lote ou tempo), nunca quando parou por pausa, orçamento ou falta de acesso.</summary>
public enum RunEnd
{
    /// <summary>Nada a fazer agora (fila vazia, conta pausada, orçamento esgotado, sem acesso, módulo desligado).</summary>
    Idle,

    /// <summary>Atingiu o lote ou o tempo: há trabalho que cabe agora, a conta volta ao fim da vez.</summary>
    LimitReached,
}

public sealed record RunSummary(int Executed, RunEnd End);

/// <summary>
/// Executor da fila de uma conta (MKT-00d1): pega pedidos pendentes por prioridade, um por vez, <b>nunca dois da mesma conta, tipo e chave ao mesmo tempo</b>
/// (<c>FOR UPDATE SKIP LOCKED</c> mais a exclusão do que já está em execução), respeita o orçamento da conta, a cota do aplicativo e a fatia de aviso, e aplica as
/// regras de erro dos CAs 12 e 16 a 18. Executa no máximo o lote e o tempo configurados e termina (rodízio entre contas, S-9). É o único lugar, com o fluxo de
/// autorização, que chama o conector (CA 22). Token só em memória, pela porta de tokens; a mensagem de erro é sempre código e texto seguro, nunca o corpo do canal.
/// </summary>
public sealed partial class SyncRunner(
    IMarketplacesDb db, ConnectorRegistry registry, ConnectorResolver resolver, TenantContextHolder tenant, SyncKindCatalog kinds, ChannelBudget budget, IChannelTokens tokens,
    IMarketplaceDirectory directory, IChannelHealth health, IDeniedResourceMemory denied, INotificationService notifications, IUserDirectory users, IAlertSink alerts,
    IOptions<ChannelQueueOptions> options, TimeProvider clock, ILogger<SyncRunner> logger)
{
    public const string DeadLetterNotificationType = "marketplaces.call_dead_lettered";
    public const string ResendLink = "/app/canais/saude";

    public async Task<RunSummary> RunAsync(Guid accountId, CancellationToken cancellationToken = default)
    {
        var hold = new QuotaHold();
        try
        {
            return await RunCoreAsync(accountId, hold, cancellationToken);
        }
        finally
        {
            // Devolve a sobra não usada do bloco (a cota do aplicativo é de todas as empresas): nada de reserva que ninguém gastou.
            if (hold.Left > 0 && hold.Channel is { } channel)
            {
                await directory.ReleaseQuotaAsync(channel, hold.Left, hold.Window, clock.GetUtcNow(), CancellationToken.None);
            }
        }
    }

    private async Task<RunSummary> RunCoreAsync(Guid accountId, QuotaHold hold, CancellationToken cancellationToken)
    {
        var settings = options.Value;
        // Confere de novo no início (o módulo pode ter sido desligado entre o enfileiramento e a execução): sem módulo, não chama o canal nem reserva cota.
        if (tenant.Resolved?.IsReleased(ConnectorResolver.BaseModule) != true)
        {
            return new RunSummary(0, RunEnd.Idle);
        }

        var account = await db.ChannelAccounts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == accountId, cancellationToken);
        if (account is null || account.Status != ChannelAccountStatus.Connected || !resolver.IsChannelReleased(account.Channel) || registry.Find(account.Channel) is not { } connector)
        {
            return new RunSummary(0, RunEnd.Idle);
        }

        var limits = connector.Limits;
        var kindNames = kinds.ExecutorKinds.ToArray();
        var started = clock.GetUtcNow();
        var deadline = started + TimeSpan.FromSeconds(settings.MaxRunSeconds);
        await RecoverLostAsync(accountId, started, cancellationToken);

        var executed = 0;
        hold.Channel = account.Channel;
        while (!cancellationToken.IsCancellationRequested)
        {
            var now = clock.GetUtcNow();
            if (executed >= settings.BatchSize || now >= deadline)
            {
                return new RunSummary(executed, RunEnd.LimitReached);
            }

            var window = SyncPolicy.WindowOf(now);
            var snapshot = await budget.ReadAsync(accountId, window, cancellationToken);
            if (snapshot.PausedUntil is { } paused && paused > now)
            {
                break;
            }

            if (hold.Left <= 0 && await directory.AppPausedUntilAsync(account.Channel, now, cancellationToken) is not null)
            {
                break;
            }

            if (snapshot.CallsUsed >= limits.CallsPerMinutePerAccount)
            {
                await DeferDueAsync(accountId, SyncPolicy.NextWindow(now), null, now, cancellationToken);
                break;
            }

            if (limits.CallsPerMinutePerApp is { } appLimit && hold.Left <= 0)
            {
                // Conta sem pendência não segura cota (CA 11): só reserva o bloco quando há pedido vencido que cabe agora.
                var due = await db.SyncRequests.CountAsync(r => r.AccountId == accountId && r.Status == SyncRequestStatus.Pending && r.NotBefore <= now && kindNames.Contains(r.Kind), cancellationToken);
                if (due == 0)
                {
                    break;
                }

                // Bloco = o menor entre o bloco configurado, o saldo da conta na janela e os pedidos vencidos: nunca se reserva mais do que a conta pode gastar agora.
                var block = Math.Min(settings.QuotaBlock, Math.Min(limits.CallsPerMinutePerAccount - snapshot.CallsUsed, due));
                hold.Window = window;
                hold.Left = await directory.ReserveQuotaAsync(account.Channel, appLimit, block, window, now, cancellationToken);
                if (hold.Left <= 0)
                {
                    // Limite do aplicativo esgotado (ou aplicativo pausado): todas as empresas esperam a janela virar, sem fração fixa por conta.
                    if (await directory.AppPausedUntilAsync(account.Channel, now, cancellationToken) is null)
                    {
                        await DeferDueAsync(accountId, SyncPolicy.NextWindow(now), null, now, cancellationToken);
                    }

                    break;
                }
            }

            var noticeAllowance = SyncPolicy.NoticeAllowance(limits.CallsPerMinutePerAccount, settings.NoticeSlice);
            var noticeAllowed = snapshot.NoticeCallsUsed < noticeAllowance;
            var request = await ClaimNextAsync(accountId, kindNames, noticeAllowed, now, cancellationToken);
            if (request is null)
            {
                if (!noticeAllowed)
                {
                    // A fatia de aviso acabou: os pedidos nascidos de aviso esperam a próxima janela; os demais já seguiram (CA 14).
                    await DeferDueAsync(accountId, SyncPolicy.NextWindow(now), SyncRequestOrigin.Webhook, now, cancellationToken);
                }

                break;
            }

            // Custo real da execução (M4): o executor declara quantas chamadas ela faz; a cota do aplicativo segurada tem de cobrir tudo antes de executar.
            var cost = CostOf(request, connector, limits);
            if (limits.CallsPerMinutePerApp is { } appCap && hold.Left < cost)
            {
                if (hold.Left > 0 && hold.Window != window)
                {
                    await directory.ReleaseQuotaAsync(account.Channel, hold.Left, hold.Window, now, CancellationToken.None);
                    hold.Left = 0;
                }

                hold.Window = window;
                hold.Left += await directory.ReserveQuotaAsync(account.Channel, appCap, cost - hold.Left, window, now, cancellationToken);
                if (hold.Left < cost)
                {
                    // O aplicativo não tem cota para a execução inteira nesta janela: o pedido espera a próxima, sem contar tentativa.
                    await DeferAsync(request, SyncPolicy.NextWindow(now), false, null, cancellationToken);
                    break;
                }
            }

            var step = await ExecuteOneAsync(request, account, connector, limits, window, noticeAllowance, cost, cancellationToken);
            if (step.Consumed)
            {
                executed++;
                if (limits.CallsPerMinutePerApp is not null)
                {
                    hold.Left = Math.Max(0, hold.Left - step.Calls);
                }
            }

            if (step.Stop)
            {
                break;
            }

            if (step.ZeroQuota)
            {
                hold.Left = 0;
            }
        }

        return new RunSummary(executed, RunEnd.Idle);
    }

    /// <summary>Bloco de cota do aplicativo que a execução segura: o que sobrar no fim volta ao catálogo.</summary>
    private sealed class QuotaHold
    {
        public string? Channel { get; set; }

        public int Left { get; set; }

        public DateTimeOffset Window { get; set; }
    }

    /// <summary>
    /// Retira o próximo pedido da conta (CA 5 e 7): o de menor prioridade, depois o mais antigo, que não tenha outro da mesma conta, tipo e chave em execução, sem
    /// pegar o que outro trabalhador já travou. Dois trabalhadores nunca recebem o mesmo pedido, nem dois da mesma chave.
    /// </summary>
    public async Task<SyncRequest?> ClaimNextAsync(Guid accountId, IReadOnlyCollection<string> kindNames, bool noticeAllowed, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        var lockedUntil = now + TimeSpan.FromSeconds(options.Value.LeaseSeconds);
        var names = kindNames.ToArray();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var next = (await db.SyncRequests.FromSql(
            $@"SELECT r.* FROM marketplaces.sync_requests r
               WHERE r.account_id = {accountId} AND r.status = 'Pending' AND r.not_before <= {now} AND r.kind = ANY({names})
                 AND ({noticeAllowed} OR r.origin <> 'Webhook')
                 AND NOT EXISTS (SELECT 1 FROM marketplaces.sync_requests x
                                 WHERE x.account_id = r.account_id AND x.kind = r.kind AND x.""key"" = r.""key"" AND x.status = 'Running' AND x.locked_until > {now})
               ORDER BY r.priority, r.not_before, r.created_at, r.id
               LIMIT 1 FOR UPDATE SKIP LOCKED").ToListAsync(cancellationToken)).FirstOrDefault();
        if (next is null)
        {
            await transaction.CommitAsync(cancellationToken);
            return null;
        }

        next.StartRunning(lockedUntil, now);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return next;
    }

    /// <summary>Pedido "em execução" cujo trabalhador sumiu (a reserva venceu) volta a pendente; se já existe outro igual esperando, o antigo é descartado como superado.</summary>
    private async Task RecoverLostAsync(Guid accountId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await db.Database.ExecuteSqlAsync(
            $@"UPDATE marketplaces.sync_requests x SET status = 'Done', locked_until = NULL, completed_at = {now}, updated_at = {now}
               WHERE x.account_id = {accountId} AND x.status = 'Running' AND x.locked_until <= {now}
                 AND EXISTS (SELECT 1 FROM marketplaces.sync_requests p WHERE p.account_id = x.account_id AND p.kind = x.kind AND p.""key"" = x.""key"" AND p.status = 'Pending')", cancellationToken);
        await db.Database.ExecuteSqlAsync(
            $"UPDATE marketplaces.sync_requests SET status = 'Pending', locked_until = NULL, updated_at = {now} WHERE account_id = {accountId} AND status = 'Running' AND locked_until <= {now}", cancellationToken);
    }

    /// <summary>Orçamento esgotado (CA 10): o que está pendente e já vencido ganha <c>not_before</c> no início da próxima janela. Com <paramref name="origin"/>, só esse tipo de origem.</summary>
    private async Task DeferDueAsync(Guid accountId, DateTimeOffset until, SyncRequestOrigin? origin, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var query = db.SyncRequests.Where(r => r.AccountId == accountId && r.Status == SyncRequestStatus.Pending && r.NotBefore <= now);
        if (origin is { } only)
        {
            query = query.Where(r => r.Origin == only);
        }

        await query.ExecuteUpdateAsync(s => s.SetProperty(r => r.NotBefore, until).SetProperty(r => r.UpdatedAt, now), cancellationToken);
    }

    private sealed record Step(bool Consumed, bool Stop, int Calls = 0, bool ZeroQuota = false);

    /// <summary>Tira do contexto tudo o que o executor deixou (gravado ou não), menos o pedido em execução, que o runner ainda atualiza.</summary>
    private void ForgetAllBut(SyncRequest request)
    {
        foreach (var entry in db.ChangeTracker.Entries().Where(e => !ReferenceEquals(e.Entity, request)).ToList())
        {
            entry.State = EntityState.Detached;
        }
    }

    private async Task<Step> ExecuteOneAsync(
        SyncRequest request, ChannelAccount account, IMarketplaceConnector connector, ConnectorLimits limits, DateTimeOffset window, int noticeAllowance, int cost,
        CancellationToken cancellationToken)
    {
        var settings = options.Value;
        var executor = kinds.Executor(request.Kind);
        var now = clock.GetUtcNow();
        if (executor is null)
        {
            await DeferAsync(request, now + TimeSpan.FromSeconds(settings.NotReadyDelaySeconds), false, null, cancellationToken);
            return new Step(false, false);
        }

        var isNotice = request.Origin == SyncRequestOrigin.Webhook;
        var calls = 0;
        var renewed = false;
        var payload = SyncPayload.Read(request.Payload);
        while (true)
        {
            var authenticator = await tokens.AuthenticatorAsync(account.Id, cancellationToken);
            if (authenticator is null)
            {
                // Conta sem acesso utilizável: o pedido espera, sem contar tentativa e sem gastar chamada.
                await DeferAsync(request, clock.GetUtcNow() + TimeSpan.FromSeconds(settings.NotReadyDelaySeconds), false, null, cancellationToken);
                return new Step(calls > 0, true, calls);
            }

            if (!await budget.TryConsumeAsync(account.Id, window, limits.CallsPerMinutePerAccount, noticeAllowance, isNotice, cost, cancellationToken))
            {
                await DeferAsync(request, SyncPolicy.NextWindow(clock.GetUtcNow()), false, null, cancellationToken);
                return new Step(calls > 0, true, calls);
            }

            calls += cost;
            var call = new ChannelCall(new ChannelAccountRef(account.Id, account.SellerId), authenticator, limits);
            var context = new SyncContext(request.Id, request.Kind, request.Key, payload, request.Origin, call, connector);
            SyncExecution result;
            // A chamada tem tempo máximo (bem abaixo da reserva do pedido, M-3): estourou, é falha passageira como qualquer outra, nunca um pedido pendurado.
            using var callTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            callTimeout.CancelAfter(settings.EffectiveCallTimeout);
            try
            {
                result = await executor.ExecuteAsync(context, callTimeout.Token);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                await DeferAsync(request, clock.GetUtcNow(), false, null, CancellationToken.None);
                throw;
            }
#pragma warning disable CA1031 // falha inesperada do executor: vira falha passageira com mensagem neutra; só o tipo da exceção vai ao log (nunca a mensagem, que pode ter dado do canal)
            catch (Exception ex)
#pragma warning restore CA1031
            {
                LogExecutorFailed(logger, request.Kind, ex.GetType().Name);
                // MKT-06f (revisão M4): o que o executor deixou no contexto (a entidade de uma gravação que perdeu a corrida pelo xmin, por exemplo) sai, para o
                // próximo SaveChanges do runner gravar só o pedido; senão relançaria, prendendo o pedido até a reserva vencer e as outras chamadas da conta.
                ForgetAllBut(request);
                result = SyncExecution.Fail(ConnectorError.Transient());
            }

            // MKT-01e (revisão M4): o que a execução leu além do declarado (membros do carrinho) é cobrado agora, com teto.
            var extra = Math.Clamp(result.CallsExtra, 0, MaxExtraCalls);
            if (extra > 0)
            {
                await budget.ChargeAsync(account.Id, window, extra, isNotice, cancellationToken);
                calls += extra;
            }

            // Sem chamada (ou com menos chamadas que o custo declarado): o que não foi usado volta ao orçamento da conta (revisão M3 da MKT-00g2).
            var unused = Math.Clamp(result.CallsUnused, 0, cost);
            if (unused > 0)
            {
                await budget.RefundAsync(account.Id, window, unused, isNotice, cancellationToken);
                calls -= unused;
            }

            // O tempo pedido pelo canal (inclusive negativo ou absurdo) é tratado pela fila, com piso e teto (CA 12); os demais erros passam pela conferência do conector.
            var error = result.Error is null or ConnectorError.RateLimitedError ? result.Error : ConnectorGuard.CheckError(result.Error);
            if (error is ConnectorError.UnauthorizedError)
            {
                if (renewed)
                {
                    // Repetiu uma vez e o canal ainda recusa a conta: espera com contagem de tentativa (o registro morto é o fim da linha).
                    return await ApplyAsync(request, account, ConnectorError.Transient(), window, calls, cancellationToken);
                }

                renewed = true;
                switch (await tokens.RenewAsync(account.Id, cancellationToken))
                {
                    case TokenRenewal.Renewed:
                        continue;
                    case TokenRenewal.AccessExpired:
                    case TokenRenewal.Deferred:
                        await DeferAsync(request, clock.GetUtcNow() + TimeSpan.FromSeconds(settings.NotReadyDelaySeconds), false, null, cancellationToken);
                        return new Step(true, true, calls);
                    default:
                        return await ApplyAsync(request, account, ConnectorError.Transient(), window, calls, cancellationToken);
                }
            }

            return await ApplyAsync(request, account, error, window, calls, cancellationToken);
        }
    }

    private async Task<Step> ApplyAsync(SyncRequest request, ChannelAccount account, ConnectorError? error, DateTimeOffset window, int calls, CancellationToken cancellationToken)
    {
        var settings = options.Value;
        var now = clock.GetUtcNow();
        switch (error)
        {
            case null:
                request.Complete(now);
                await db.SaveChangesAsync(cancellationToken);
                await health.ResolveAsync(account.Id, HealthKinds.CallFailed, request.Kind, cancellationToken);
                await health.ResolveAsync(account.Id, HealthKinds.CallRejected, request.Kind, cancellationToken);
                await health.ResolveAsync(account.Id, HealthKinds.AppRefused, request.Kind, cancellationToken);
                return new Step(true, false, calls);

            case ConnectorError.RateLimitedError limited:
            {
                var fallback = SyncPolicy.Backoff(request.Attempts + 1, TimeSpan.FromSeconds(settings.BackoffBaseSeconds), TimeSpan.FromSeconds(settings.BackoffMaxSeconds), Random.Shared.NextDouble());
                var wait = SyncPolicy.ClampRetryAfter(
                    limited.RetryAfter, TimeSpan.FromSeconds(settings.RetryAfterFloorSeconds), TimeSpan.FromSeconds(settings.RetryAfterCeilingSeconds), fallback);
                var until = now + wait;
                await DeferAsync(request, until, false, null, cancellationToken);
                if (limited.Scope == ConnectorScope.Resource)
                {
                    // Limite de um recurso do canal (MKT-01d, revisão M3): só este pedido espera; a conta e o aplicativo seguem.
                    return new Step(true, false, calls);
                }

                if (limited.Scope == ConnectorScope.Account)
                {
                    await budget.PauseAsync(account.Id, window, until, cancellationToken);
                    return new Step(true, true, calls);
                }

                await directory.PauseAppAsync(account.Channel, until, "rate_limited", window, AppLimitOf(account.Channel), cancellationToken);
                return new Step(true, true, calls, ZeroQuota: true);
            }

            case ConnectorError.AppUnauthorizedError:
            {
                // Uma resposta de uma conta não pausa o aplicativo de todas (I-2): só a recusa corroborada por empresas distintas dentro da janela pausa, e a pausa é escalonada.
                var tenantId = tenant.Tenant?.Id ?? Guid.Empty;
                var outcome = await directory.RecordAppRefusalAsync(account.Channel, tenantId, AppLimitOf(account.Channel), window, now, settings.AppRefusal, cancellationToken);
                if (outcome.Paused && outcome.PausedUntil is { } pausedUntil)
                {
                    await DeferAsync(request, pausedUntil, false, null, cancellationToken);
                    await alerts.RaiseAsync(
                        new Alert("marketplace_app_unauthorized", tenantId.ToString(), "O canal recusou o acesso do aplicativo do ERP em várias empresas: o aplicativo foi pausado para todas.",
                            $"tenantId={tenantId}; accountId={account.Id}; empresas={outcome.DistinctTenants}; degrau={outcome.Level}; ate={pausedUntil:O}"), cancellationToken);
                    return new Step(true, true, calls, ZeroQuota: true);
                }

                // Recusa isolada: trata como erro desta conta (espera com tentativa, aviso na saúde) e alerta; as outras empresas seguem.
                await health.RecordAsync(account.Id, HealthKinds.AppRefused, request.Kind, HealthSeverity.Warning, "O canal recusou o acesso do aplicativo para esta conta; nova tentativa programada.", cancellationToken);
                await alerts.RaiseAsync(
                    new Alert("marketplace_app_refused_isolated", tenantId.ToString(), "O canal recusou a credencial do aplicativo do ERP numa única empresa (sem corroboração; o aplicativo segue ativo).",
                        $"tenantId={tenantId}; accountId={account.Id}; empresas={outcome.DistinctTenants}"), cancellationToken);
                return await ApplyAsync(request, account, ConnectorError.Transient(), window, calls, cancellationToken);
            }

            case ConnectorError.NotFoundError when request.Origin == SyncRequestOrigin.Webhook:
                // Reconsulta de aviso de algo que não existe (mais): concluída sem efeito e lembrada como recurso negado.
                request.Complete(now);
                await db.SaveChangesAsync(cancellationToken);
                await denied.RememberAsync(account.Id, request.Kind, request.Key, cancellationToken);
                return new Step(true, false, calls);

            case ConnectorError.NotFoundError:
                return await FailAsync(request, account, "not_found", "O canal não encontrou o recurso pedido.", calls, cancellationToken);

            case ConnectorError.ConflictError conflict:
                return await FailAsync(request, account, conflict.Code, "O canal recusou por conflito com o estado dele.", calls, cancellationToken);

            case ConnectorError.RejectedError rejected:
                return await FailAsync(request, account, rejected.Code, rejected.SafeMessage, calls, cancellationToken);

            default:
            {
                // Transient (e o que mais vier): nova tentativa com espera crescente e variação; esgotadas, registro morto.
                var attempt = request.Attempts + 1;
                if (attempt >= settings.MaxAttempts)
                {
                    request.DeadLetter("transient: O canal não respondeu depois de várias tentativas.", now);
                    await db.SaveChangesAsync(cancellationToken);
                    await health.RecordAsync(account.Id, HealthKinds.CallFailed, request.Kind, HealthSeverity.Critical, "Uma chamada ao canal não foi concluída depois de várias tentativas.", cancellationToken);
                    await NotifyDeadLetterAsync(account, cancellationToken);
                    if (kinds.Executor(request.Kind) is { } owner)
                    {
                        await owner.OnDeadLetteredAsync(account.Id, request.Key, cancellationToken);
                    }

                    return new Step(true, false, calls);
                }

                var delay = SyncPolicy.Backoff(attempt, TimeSpan.FromSeconds(settings.BackoffBaseSeconds), TimeSpan.FromSeconds(settings.BackoffMaxSeconds), Random.Shared.NextDouble());
                await DeferAsync(request, now + delay, true, "transient: O canal não respondeu; nova tentativa programada.", cancellationToken);
                return new Step(true, false, calls);
            }
        }
    }

    /// <summary>Teto das chamadas extras cobradas de uma execução (o carrinho maior relê até 49 membros).</summary>
    private const int MaxExtraCalls = 200;

    /// <summary>Chamadas que a execução do pedido gasta (o executor declara; de 1 até o limite da conta por janela, senão nunca caberia).</summary>
    private int CostOf(SyncRequest request, IMarketplaceConnector connector, ConnectorLimits limits) =>
        Math.Clamp(kinds.Executor(request.Kind)?.CallCost(connector) ?? 1, 1, Math.Max(1, limits.CallsPerMinutePerAccount));

    private int AppLimitOf(string channel) => registry.Find(channel)?.Limits.CallsPerMinutePerApp ?? 0;

    private async Task<Step> FailAsync(SyncRequest request, ChannelAccount account, string code, string safeMessage, int calls, CancellationToken cancellationToken)
    {
        request.Fail($"{code}: {safeMessage}", clock.GetUtcNow());
        await db.SaveChangesAsync(cancellationToken);
        await health.RecordAsync(account.Id, HealthKinds.CallRejected, request.Kind, HealthSeverity.Warning, "O canal recusou uma chamada; confira o pedido e reenvie.", cancellationToken);
        return new Step(true, false, calls);
    }

    /// <summary>
    /// Devolve o pedido à fila. Se, durante a execução, nasceu outro pendente igual (mesma conta, tipo e chave: um aviso que chegou enquanto este rodava), os dois
    /// viram um: o pendente novo recebe a espera e as tentativas deste, e este termina como superado. Um pendente por chave (<see cref="SyncRequest.PendingIndex"/>).
    /// </summary>
    private async Task DeferAsync(SyncRequest request, DateTimeOffset notBefore, bool countAttempt, string? error, CancellationToken cancellationToken)
    {
        var attempts = request.Attempts + (countAttempt ? 1 : 0);
        for (var round = 0; ; round++)
        {
            var now = clock.GetUtcNow();
            var twin = await db.SyncRequests.FirstOrDefaultAsync(r => r.AccountId == request.AccountId && r.Kind == request.Kind && r.Key == request.Key
                && r.Status == SyncRequestStatus.Pending && r.Id != request.Id, cancellationToken);
            if (twin is null)
            {
                request.Defer(notBefore, now, countAttempt, error);
            }
            else
            {
                twin.Absorb(notBefore, attempts, error, now);
                request.Complete(now);
            }

            try
            {
                await db.SaveChangesAsync(cancellationToken);
                return;
            }
            catch (DbUpdateException ex) when (round == 0 && twin is null && BemAqui.BuildingBlocks.Persistence.DbErrors.IsUniqueViolation(ex, SyncRequest.PendingIndex))
            {
                // O gêmeo nasceu entre a leitura e a gravação: desfaz a volta à fila e junta na segunda passada.
                var entry = db.Entry(request);
                entry.CurrentValues.SetValues(entry.OriginalValues);
                entry.State = EntityState.Unchanged;
            }
        }
    }

    /// <summary>
    /// Aviso de rotina <b>agrupado</b> (MKT-00d2 CA 8): "12 chamadas falharam na conta X", nunca um por chamada. Um aviso por conta e por hora (a chave); quem não tem
    /// <c>marketplaces.edit</c> não recebe; leva direto à Saúde da integração.
    /// </summary>
    private async Task NotifyDeadLetterAsync(ChannelAccount account, CancellationToken cancellationToken)
    {
        // A janela do grupo é a hora cheia: conta as chamadas que pararam nela e o aviso não lido da mesma hora ganha o número novo (nunca um aviso por chamada).
        var now = clock.GetUtcNow();
        var hourStart = new DateTimeOffset(now.UtcDateTime.Year, now.UtcDateTime.Month, now.UtcDateTime.Day, now.UtcDateTime.Hour, 0, 0, TimeSpan.Zero);
        var stopped = await db.SyncRequests.CountAsync(r => r.AccountId == account.Id && r.Status == SyncRequestStatus.DeadLettered && r.UpdatedAt >= hourStart, cancellationToken);
        var title = FailureTitle(Math.Max(1, stopped), account.DisplayName);
        var key = $"mkt-dead:{account.Id}:{now.UtcDateTime:yyyyMMddHH}";
        foreach (var user in await users.UsersWithPermissionAsync("marketplaces.edit", cancellationToken))
        {
            await notifications.NotifyGroupedAsync(user, DeadLetterNotificationType, title, ResendLink, key, cancellationToken);
        }
    }

    public static string FailureTitle(int count, string accountName) =>
        count == 1 ? $"1 chamada falhou na conta {accountName}. Veja a Saúde da integração." : $"{count} chamadas falharam na conta {accountName}. Veja a Saúde da integração.";

    [LoggerMessage(Level = LogLevel.Warning, Message = "Executor do pedido {Kind} falhou ({ExceptionType}).")]
    private static partial void LogExecutorFailed(ILogger logger, string kind, string exceptionType);
}
