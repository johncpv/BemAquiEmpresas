using System.Net;
using System.Text.Json;
using BemAqui.Integration.Tests.Tenancy;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Application.Queue;
using BemAqui.Marketplaces.Domain;
using BemAqui.Platform.Domain;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Integration.Tests.Marketplaces;

/// <summary>
/// MKT-00d1: a fila de chamadas ao canal com PostgreSQL real, o conector e os executores de teste e o relógio controlado. Cada cenário usa o seu canal (isola o orçamento
/// e a pausa do aplicativo, que moram no catálogo) e contas novas. A classe roda um teste por vez: o observador das chamadas é compartilhado.
/// </summary>
public class ChannelQueueTests(TenancyFixture tenancy) : IClassFixture<TenancyFixture>
{
    private readonly QueueHarness _h = new(tenancy);

    private Tenant A => tenancy.TenantA;

    private Tenant B => tenancy.TenantB;

    private async Task<Guid> ReadyAccountAsync(Tenant tenant, string channel, Action<ChannelAccount>? change = null)
    {
        Probe.Reset();
        return await _h.AccountAsync(tenant, channel, change);
    }

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response, HttpStatusCode status)
    {
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(status, body);
        return body.Length == 0 ? default : JsonDocument.Parse(body).RootElement.Clone();
    }

    // ---- CA 4: junção
    [Fact]
    public async Task Dez_pedidos_iguais_enquanto_o_primeiro_espera_viram_uma_linha_pendente()
    {
        var account = await ReadyAccountAsync(A, QueueHarness.Basic);
        var outcomes = new List<SyncEnqueueOutcome?>();
        for (var i = 0; i < 10; i++)
        {
            outcomes.Add((await _h.EnqueueAsync(A, account, QueueHarness.Stock, "item-1")).Outcome);
        }

        outcomes.Count(o => o == SyncEnqueueOutcome.Created).Should().Be(1);
        outcomes.Count(o => o == SyncEnqueueOutcome.Merged).Should().Be(9);
        (await _h.EnqueueAsync(A, account, QueueHarness.Stock, "item-2")).Outcome.Should().Be(SyncEnqueueOutcome.Created, "outra chave é outro pedido");
        (await _h.EnqueueAsync(A, account, QueueHarness.Price, "item-1")).Outcome.Should().Be(SyncEnqueueOutcome.Created, "outro tipo é outro pedido");
        (await _h.RequestsAsync(A, account)).Should().HaveCount(3).And.OnlyContain(r => r.Status == SyncRequestStatus.Pending);
    }

    // ---- CA 2 e 6: tipo desconhecido e esquema do payload
    [Fact]
    public async Task Tipo_desconhecido_chave_invalida_e_payload_fora_do_esquema_sao_recusados()
    {
        var account = await ReadyAccountAsync(A, QueueHarness.Basic);
        (await _h.EnqueueAsync(A, account, "nao.existe", "k1")).IsSuccess.Should().BeFalse();
        (await _h.EnqueueAsync(A, account, QueueHarness.Stock, "chave com espaco")).IsSuccess.Should().BeFalse();
        await using var scope = await _h.ScopeAsync(A);
        var queue = scope.ServiceProvider.GetRequiredService<ISyncQueue>();
        (await queue.EnqueueAsync(new SyncEnqueueRequest(account, QueueHarness.Stock, "k1", Payload: new Dictionary<string, string> { ["buyer_email"] = "x" }))).IsFailure.Should().BeTrue();
        (await queue.EnqueueAsync(new SyncEnqueueRequest(account, QueueHarness.Stock, "k1", Payload: new Dictionary<string, string> { ["ref"] = "Maria da Silva" }))).IsFailure.Should().BeTrue();
        (await queue.EnqueueAsync(new SyncEnqueueRequest(account, QueueHarness.Stock, "k1", Payload: new Dictionary<string, string> { ["ref"] = "A-1" }))).Value.Should().Be(SyncEnqueueOutcome.Created);
        (await _h.RequestsAsync(A, account)).Should().ContainSingle().Which.Payload.Should().Be("{\"ref\":\"A-1\"}");
        (await queue.EnqueueAsync(new SyncEnqueueRequest(Guid.NewGuid(), QueueHarness.Stock, "k1"))).Error!.Code.Should().Be("not_found", "conta que não existe neste tenant");
    }

    // ---- CA 5: serialização por chave
    [Fact]
    public async Task Pedido_da_mesma_chave_espera_o_que_esta_rodando_e_nunca_roda_junto()
    {
        var account = await ReadyAccountAsync(A, QueueHarness.Basic);
        Probe.DelayMs = 400;
        (await _h.EnqueueAsync(A, account, QueueHarness.Stock, "item-1")).Outcome.Should().Be(SyncEnqueueOutcome.Created);
        var first = Task.Run(() => _h.RunAsync(A, account));
        await WaitAsync(async () => (await _h.RequestsAsync(A, account)).Any(r => r.Status == SyncRequestStatus.Running));

        // O mesmo pedido chega com o primeiro em execução: entra pendente, mas não sai enquanto o anterior roda.
        (await _h.EnqueueAsync(A, account, QueueHarness.Stock, "item-1")).Outcome.Should().Be(SyncEnqueueOutcome.Created);
        var second = await _h.RunAsync(A, account);
        second.Executed.Should().Be(0, "o pendente espera o que está rodando");
        var firstRun = await first;

        // O primeiro trabalhador ainda está no laço e pega o pendente logo que o anterior termina; se não pegar, o terceiro pega. Nos dois casos sai um depois do outro.
        var third = await _h.RunAsync(A, account);
        (firstRun.Executed + third.Executed).Should().Be(2, "o pendente sai depois do anterior e lê o valor do momento");
        Probe.Calls.Should().HaveCount(2);
        Probe.Overlapped.Should().BeFalse();
        var calls = Probe.Calls.OrderBy(c => c.Sequence).ToList();
        calls[1].Start.Should().BeGreaterThanOrEqualTo(calls[0].End);
        (await _h.RequestsAsync(A, account)).Should().OnlyContain(r => r.Status == SyncRequestStatus.Done);
    }

    // ---- CA 7: prioridade e SKIP LOCKED
    [Fact]
    public async Task Pedido_do_canal_sai_antes_de_estoque_estoque_antes_de_preco_e_importacao_por_ultimo()
    {
        var account = await ReadyAccountAsync(A, QueueHarness.Basic);
        await _h.EnqueueAsync(A, account, QueueHarness.Import, "i1");
        await _h.EnqueueAsync(A, account, QueueHarness.Price, "p1");
        await _h.EnqueueAsync(A, account, QueueHarness.Stock, "s1");
        await _h.EnqueueAsync(A, account, QueueHarness.Order, "o1");
        (await _h.RunAsync(A, account)).Executed.Should().Be(4);
        Probe.Calls.OrderBy(c => c.Sequence).Select(c => c.Kind).Should().Equal(QueueHarness.Order, QueueHarness.Stock, QueueHarness.Price, QueueHarness.Import);
    }

    [Fact]
    public async Task Dois_trabalhadores_da_mesma_conta_nunca_pegam_o_mesmo_pedido()
    {
        var account = await ReadyAccountAsync(A, QueueHarness.Basic);
        for (var i = 0; i < 12; i++)
        {
            await _h.EnqueueAsync(A, account, QueueHarness.Stock, "k" + i);
        }

        var claimed = new System.Collections.Concurrent.ConcurrentBag<Guid>();

        async Task WorkerAsync()
        {
            await using var scope = await _h.ScopeAsync(A);
            var runner = scope.ServiceProvider.GetRequiredService<SyncRunner>();
            while (await runner.ClaimNextAsync(account, [QueueHarness.Stock], true, _h.Clock.GetUtcNow()) is { } request)
            {
                claimed.Add(request.Id);
            }
        }

        await Task.WhenAll(WorkerAsync(), WorkerAsync(), WorkerAsync());
        claimed.Should().HaveCount(12);
        claimed.Distinct().Should().HaveCount(12, "cada pedido sai para um trabalhador só");
    }

    // ---- CA 8: situação da conta e acesso
    [Theory]
    [InlineData("Paused")]
    [InlineData("AccessExpired")]
    [InlineData("Disconnected")]
    public async Task Conta_pausada_com_acesso_vencido_ou_desconectada_deixa_o_pedido_pendente_sem_contar_tentativa(string status)
    {
        var account = await ReadyAccountAsync(A, QueueHarness.Basic);
        await _h.EnqueueAsync(A, account, QueueHarness.Stock, "item-1");
        await _h.WithDbAsync(A, async db =>
        {
            var entity = await db.ChannelAccounts.SingleAsync(a => a.Id == account);
            _ = status switch
            {
                "Paused" => entity.Pause(Guid.NewGuid(), _h.Clock.GetUtcNow()),
                "AccessExpired" => entity.MarkAccessExpired("revogado"),
                _ => entity.Disconnect(Guid.NewGuid(), _h.Clock.GetUtcNow()),
            };
            await db.SaveChangesAsync();
            return 0;
        });

        (await _h.RunAsync(A, account)).Executed.Should().Be(0);
        Probe.Calls.Should().BeEmpty();
        var request = (await _h.RequestsAsync(A, account)).Single();
        request.Status.Should().Be(SyncRequestStatus.Pending);
        request.Attempts.Should().Be(0);
    }

    [Fact]
    public async Task Conta_sem_acesso_utilizavel_espera_sem_gastar_chamada_nem_tentativa()
    {
        var account = await ReadyAccountAsync(A, QueueHarness.Basic);
        QueueTokens.Blocked[account] = true;
        await _h.EnqueueAsync(A, account, QueueHarness.Stock, "item-1");
        (await _h.RunAsync(A, account)).Executed.Should().Be(0);
        var request = (await _h.RequestsAsync(A, account)).Single();
        request.Status.Should().Be(SyncRequestStatus.Pending);
        request.Attempts.Should().Be(0);
        request.NotBefore.Should().BeAfter(_h.Clock.GetUtcNow());
        Probe.Calls.Should().BeEmpty();
    }

    // ---- CA 9: lote, tempo e rodízio
    [Fact]
    public async Task Conta_cheia_executa_so_o_lote_e_volta_ao_fim_da_vez_enquanto_as_outras_contas_sao_atendidas()
    {
        Probe.Reset();
        var big = await _h.AccountAsync(A, QueueHarness.Fair);
        var small1 = await _h.AccountAsync(A, QueueHarness.Fair);
        var small2 = await _h.AccountAsync(B, QueueHarness.Fair);
        var small3 = await _h.AccountAsync(B, QueueHarness.Fair);
        for (var i = 0; i < 10; i++)
        {
            await _h.EnqueueAsync(A, big, QueueHarness.Stock, "k" + i);
        }

        await _h.EnqueueAsync(A, small1, QueueHarness.Stock, "k1");
        await _h.EnqueueAsync(B, small2, QueueHarness.Stock, "k1");
        await _h.EnqueueAsync(B, small3, QueueHarness.Stock, "k1");
        while (_h.Dispatcher.Jobs.TryDequeue(out _))
        {
        }

        foreach (var tenant in new[] { A, B })
        {
            await using var scope = await _h.ScopeAsync(tenant);
            await scope.ServiceProvider.GetRequiredService<ChannelQueueScheduler>().WakeAsync(tenant.Id);
        }

        // Um job por conta com pedido vencido (a reserva do lugar impede duplicar); eles rodam na ordem da fila de jobs (FIFO).
        var mine = new HashSet<Guid> { big, small1, small2, small3 };
        _h.Dispatcher.Jobs.Select(j => j.AccountId).Where(mine.Contains).Should().BeEquivalentTo([big, small1, small2, small3]);
        var executions = 0;
        while (_h.Dispatcher.Jobs.TryDequeue(out var job) && executions < 20)
        {
            if (!mine.Contains(job.AccountId))
            {
                continue; // sobra de outros cenários da classe: fora desta medição
            }

            executions++;
            await ActivatorUtilities.CreateInstance<ChannelQueueJob>(_h.Factory.Services).ExecuteAsync(job.TenantId, new ChannelQueueArgs(job.AccountId, job.ReservedUntil), CancellationToken.None);
        }

        var order = Probe.Calls.OrderBy(c => c.Sequence).Select(c => c.AccountId).ToList();
        order.Should().HaveCount(13);
        var bigCalls = order.Select((id, index) => (id, index)).Where(x => x.id == big).Select(x => x.index).ToList();
        bigCalls.Should().HaveCount(10);
        // Nenhuma conta espera mais que uma execução (um lote) de cada conta com pendência: as pequenas saem antes da segunda fatia da conta cheia.
        foreach (var small in new[] { small1, small2, small3 })
        {
            order.IndexOf(small).Should().BeLessThan(bigCalls[QueueHarness.BatchSize], "as outras contas são atendidas em rodízio, antes da segunda fatia da conta cheia");
        }

        bigCalls.Take(QueueHarness.BatchSize).Should().Equal(Enumerable.Range(0, QueueHarness.BatchSize), "a primeira execução da conta cheia faz só o lote");
    }

    // ---- CA 10: orçamento da conta
    [Fact]
    public async Task Orcamento_da_conta_esgotado_adia_para_o_inicio_da_proxima_janela()
    {
        var account = await ReadyAccountAsync(A, QueueHarness.PerAccount);
        for (var i = 0; i < 5; i++)
        {
            await _h.EnqueueAsync(A, account, QueueHarness.Stock, "k" + i);
        }

        (await _h.RunAsync(A, account)).Executed.Should().Be(3, "o conector declara 3 chamadas por minuto por conta");
        var pending = (await _h.RequestsAsync(A, account)).Where(r => r.Status == SyncRequestStatus.Pending).ToList();
        pending.Should().HaveCount(2);
        pending.Should().OnlyContain(r => r.NotBefore == SyncPolicy.NextWindow(_h.Clock.GetUtcNow()));
        (await _h.RunAsync(A, account)).Executed.Should().Be(0);
        Probe.Calls.Should().HaveCount(3);

        _h.Clock.Advance(TimeSpan.FromSeconds(61));
        (await _h.RunAsync(A, account)).Executed.Should().Be(2);
        Probe.Calls.Should().HaveCount(5);
    }

    // ---- CA 11: cotas do aplicativo
    [Fact]
    public async Task Cotas_do_aplicativo_reservadas_por_bloco_nunca_passam_do_limite_somando_as_empresas()
    {
        var accountA = await ReadyAccountAsync(A, QueueHarness.PerApp);
        var accountB = await _h.AccountAsync(B, QueueHarness.PerApp);
        var idle = await _h.AccountAsync(B, QueueHarness.PerApp);
        for (var i = 0; i < 6; i++)
        {
            await _h.EnqueueAsync(A, accountA, QueueHarness.Stock, "k" + i);
            await _h.EnqueueAsync(B, accountB, QueueHarness.Stock, "k" + i);
        }

        (await _h.RunAsync(B, idle)).Executed.Should().Be(0);
        (await _h.WithCatalogAsync(c => c.MarketplaceAppQuotas.CountAsync(q => q.Channel == QueueHarness.PerApp))).Should().Be(0, "conta sem pendência não segura cota");

        var done = 0;
        for (var round = 0; round < 6; round++)
        {
            done += (await _h.RunAsync(A, accountA)).Executed + (await _h.RunAsync(B, accountB)).Executed;
        }

        done.Should().Be(5, "o limite do aplicativo é de 5 chamadas por minuto, somando as duas empresas");
        Probe.Calls.Should().HaveCount(5);
        var window = SyncPolicy.WindowOf(_h.Clock.GetUtcNow());
        (await _h.WithCatalogAsync(c => c.MarketplaceAppQuotas.Where(q => q.Channel == QueueHarness.PerApp && q.WindowStart == window).Select(q => q.Reserved).SingleAsync())).Should().Be(5);

        _h.Clock.Advance(TimeSpan.FromSeconds(61));
        var next = 0;
        for (var round = 0; round < 6; round++)
        {
            next += (await _h.RunAsync(A, accountA)).Executed + (await _h.RunAsync(B, accountB)).Executed;
        }

        next.Should().Be(5, "a janela virou: mais 5 chamadas");
        (await _h.WithCatalogAsync(c => c.MarketplaceAppQuotas.Where(q => q.Channel == QueueHarness.PerApp).MaxAsync(q => q.Reserved))).Should().BeLessThanOrEqualTo(5);
    }

    // ---- CA 12: pausa por conta e por aplicativo
    [Theory]
    [InlineData(30, 30)]
    [InlineData(-10, 0)]
    [InlineData(0, 0)]
    [InlineData(1, 5)]
    [InlineData(10_000_000, 3600)]
    public async Task Muitas_chamadas_da_conta_pausa_so_a_conta_com_o_tempo_conferido(int requestedSeconds, int expectedSeconds)
    {
        var limited = await ReadyAccountAsync(A, QueueHarness.Pause);
        var other = await _h.AccountAsync(A, QueueHarness.Pause);
        await _h.EnqueueAsync(A, limited, QueueHarness.Stock, "k1");
        await _h.EnqueueAsync(A, other, QueueHarness.Stock, "k1");
        Probe.Behavior = ctx => ctx.Call.Account.AccountId == limited ? ConnectorError.RateLimited(ConnectorScope.Account, TimeSpan.FromSeconds(requestedSeconds)) : null;

        (await _h.RunAsync(A, limited)).Executed.Should().Be(1);
        (await _h.RunAsync(A, other)).Executed.Should().Be(1, "a pausa é só da conta");
        var until = await _h.WithDbAsync(A, db => db.ChannelThrottles.AsNoTracking().Where(t => t.AccountId == limited).Select(t => t.PausedUntil).SingleAsync());
        var wait = (until!.Value - _h.Clock.GetUtcNow()).TotalSeconds;
        if (expectedSeconds == 0)
        {
            // Sem tempo válido (zero ou negativo) vale a espera crescente: base de 30 s com até 20% de variação.
            wait.Should().BeInRange(30, 36.01);
        }
        else
        {
            wait.Should().BeApproximately(expectedSeconds, 0.5);
        }

        var request = (await _h.RequestsAsync(A, limited)).Single();
        request.Status.Should().Be(SyncRequestStatus.Pending);
        request.Attempts.Should().Be(0, "limite de taxa não é falha");
        (await _h.RunAsync(A, limited)).Executed.Should().Be(0, "pausada");
        await using var scope = await _h.ScopeAsync(A);
        while (_h.Dispatcher.Jobs.TryDequeue(out _))
        {
        }

        await scope.ServiceProvider.GetRequiredService<ChannelQueueScheduler>().WakeAsync(A.Id);
        _h.Dispatcher.Jobs.Select(j => j.AccountId).Should().NotContain(limited);
    }

    [Fact]
    public async Task Muitas_chamadas_do_aplicativo_pausa_todas_as_empresas_do_canal_e_zera_as_cotas()
    {
        await _h.ReadyAsync();
        await _h.WithCatalogAsync(async c =>
        {
            await c.MarketplaceAppQuotas.Where(q => q.Channel == QueueHarness.AppPause).ExecuteDeleteAsync();
            return 0;
        });
        var accountA = await ReadyAccountAsync(A, QueueHarness.AppPause);
        var accountB = await _h.AccountAsync(B, QueueHarness.AppPause);
        await _h.EnqueueAsync(A, accountA, QueueHarness.Stock, "k1");
        await _h.EnqueueAsync(B, accountB, QueueHarness.Stock, "k1");
        Probe.Behavior = _ => ConnectorError.RateLimited(ConnectorScope.App, TimeSpan.FromMinutes(10));

        (await _h.RunAsync(A, accountA)).Executed.Should().Be(1);
        Probe.Behavior = null;
        (await _h.RunAsync(B, accountB)).Executed.Should().Be(0, "o aplicativo está pausado para todas as empresas");
        Probe.Calls.Should().HaveCount(1);
        await using (var scope = await _h.ScopeAsync(B))
        {
            (await scope.ServiceProvider.GetRequiredService<BemAqui.Platform.Contracts.IMarketplaceDirectory>().AppPausedUntilAsync(QueueHarness.AppPause, _h.Clock.GetUtcNow())).Should().NotBeNull();
        }

        var window = SyncPolicy.WindowOf(_h.Clock.GetUtcNow());
        (await _h.WithCatalogAsync(c => c.MarketplaceAppQuotas.Where(q => q.Channel == QueueHarness.AppPause && q.WindowStart == window).Select(q => q.Reserved).SingleAsync()))
            .Should().Be(1000, "a cota da janela fica saturada (M-1): o fim da pausa na mesma janela não libera o limite inteiro");
        (await _h.RequestsAsync(A, accountA)).Single().Attempts.Should().Be(0);

        _h.Clock.Advance(TimeSpan.FromMinutes(11));
        (await _h.RunAsync(B, accountB)).Executed.Should().Be(1, "passada a pausa, a fila volta");
    }

    // ---- CA 14 e 15: avisos
    [Fact]
    public async Task Avisos_gastam_no_maximo_a_fatia_do_orcamento_e_o_resto_segue_com_as_outras_origens()
    {
        var account = await ReadyAccountAsync(A, QueueHarness.Notices);
        // O teto de pendentes de aviso é 3; para a rajada passar da fatia sem virar varredura, os pedidos entram direto pela linha (a porta da MKT-00c2 faz o mesmo em lotes pequenos).
        await _h.WithDbAsync(A, async db =>
        {
            var now = _h.Clock.GetUtcNow();
            for (var i = 1; i <= 5; i++)
            {
                db.SyncRequests.Add(SyncRequest.Create(account, QueueHarness.Order, "w" + i, "{}", SyncPriority.ChannelOrder, SyncRequestOrigin.Webhook, now, now).Value);
            }

            await db.SaveChangesAsync();
            return 0;
        });
        for (var i = 1; i <= 3; i++)
        {
            await _h.EnqueueAsync(A, account, QueueHarness.Stock, "s" + i);
        }

        var executed = (await _h.RunAsync(A, account)).Executed + (await _h.RunAsync(A, account)).Executed;
        executed.Should().Be(5, "o limite da conta é 8 por minuto e a fatia de aviso é 2: 3 de estoque e 2 de aviso");
        Probe.Calls.Count(c => c.Origin == SyncRequestOrigin.Webhook).Should().Be(2);
        Probe.Calls.Count(c => c.Origin == SyncRequestOrigin.System).Should().Be(3);
        var waiting = (await _h.RequestsAsync(A, account)).Where(r => r.Status == SyncRequestStatus.Pending).ToList();
        waiting.Should().HaveCount(3).And.OnlyContain(r => r.Origin == SyncRequestOrigin.Webhook && r.NotBefore == SyncPolicy.NextWindow(_h.Clock.GetUtcNow()));

        _h.Clock.Advance(TimeSpan.FromSeconds(61));
        (await _h.RunAsync(A, account)).Executed.Should().Be(2, "na janela seguinte a fatia libera dois avisos e o terceiro espera de novo");
    }

    [Fact]
    public async Task Teto_de_pendentes_de_aviso_vira_um_pedido_de_varredura_e_nenhum_aviso_se_perde()
    {
        var account = await ReadyAccountAsync(A, QueueHarness.Notices);
        var outcomes = new List<SyncEnqueueOutcome?>();
        for (var i = 1; i <= 8; i++)
        {
            outcomes.Add((await _h.EnqueueAsync(A, account, QueueHarness.Order, "n" + i, SyncRequestOrigin.Webhook, subject: "orders")).Outcome);
        }

        outcomes.Take(3).Should().OnlyContain(o => o == SyncEnqueueOutcome.Created);
        outcomes.Skip(3).Should().OnlyContain(o => o == SyncEnqueueOutcome.SweepInstead, "acima do teto o aviso vira varredura, não é descartado");
        var requests = await _h.RequestsAsync(A, account);
        requests.Where(r => r.Kind == SyncKinds.Sweep).Should().ContainSingle().Which.Key.Should().Be("orders");
        requests.Where(r => r.Kind == QueueHarness.Order).Should().HaveCount(3);
        var health = await _h.WithDbAsync(A, db => db.HealthEvents.AsNoTracking().Where(h => h.AccountId == account && h.ResolvedAt == null).ToListAsync());
        var only = health.Should().ContainSingle().Subject;
        only.Kind.Should().Be(HealthKinds.TooManyNotices);
        only.Occurrences.Should().Be(5);
        only.Message.Should().Be("Muitos avisos do canal: conferindo tudo de uma vez.");
    }

    // ---- CA 16: falha passageira até o registro morto
    [Fact]
    public async Task Falha_passageira_espera_cada_vez_mais_e_no_fim_vira_registro_morto_com_aviso()
    {
        var (owner, _) = await _h.OwnerAsync(A);
        var account = await ReadyAccountAsync(A, QueueHarness.Dead);
        await _h.EnqueueAsync(A, account, QueueHarness.Stock, "k1");
        Probe.Behavior = _ => ConnectorError.Transient();

        (await _h.RunAsync(A, account)).Executed.Should().Be(1);
        var first = (await _h.RequestsAsync(A, account)).Single();
        first.Status.Should().Be(SyncRequestStatus.Pending);
        first.Attempts.Should().Be(1);
        var firstWait = first.NotBefore - _h.Clock.GetUtcNow();
        firstWait.TotalSeconds.Should().BeInRange(30, 36.5);
        (await _h.RunAsync(A, account)).Executed.Should().Be(0, "ainda não venceu a espera");

        _h.Clock.Advance(TimeSpan.FromMinutes(2));
        (await _h.RunAsync(A, account)).Executed.Should().Be(1);
        var second = (await _h.RequestsAsync(A, account)).Single();
        second.Attempts.Should().Be(2);
        (second.NotBefore - _h.Clock.GetUtcNow()).Should().BeGreaterThan(firstWait, "a espera cresce");

        _h.Clock.Advance(TimeSpan.FromMinutes(5));
        (await _h.RunAsync(A, account)).Executed.Should().Be(1);
        var dead = (await _h.RequestsAsync(A, account)).Single();
        dead.Status.Should().Be(SyncRequestStatus.DeadLettered);
        dead.Attempts.Should().Be(3);
        var health = await _h.WithDbAsync(A, db => db.HealthEvents.AsNoTracking().Where(h => h.AccountId == account && h.Kind == HealthKinds.CallFailed && h.ResolvedAt == null).ToListAsync());
        health.Should().ContainSingle();
        var notified = await _h.WithDbAsync(A, db => db.Notifications.AsNoTracking().Where(n => n.UserId == owner && n.Type == SyncRunner.DeadLetterNotificationType).ToListAsync());
        notified.Should().HaveCount(1);
        notified[0].Link.Should().StartWith("/app/");
        notified[0].Title.Should().NotContainAny("rate limit", "429", "dead letter", "token");
    }

    // ---- CA 17: erro da conta e erro do aplicativo
    [Fact]
    public async Task Credencial_da_conta_recusada_pede_renovacao_e_repete_uma_vez()
    {
        var account = await ReadyAccountAsync(A, QueueHarness.Errors);
        await _h.EnqueueAsync(A, account, QueueHarness.Stock, "k1");
        var calls = 0;
        Probe.Behavior = _ => ++calls == 1 ? ConnectorError.Unauthorized() : null;
        (await _h.RunAsync(A, account)).Executed.Should().Be(1);
        QueueTokens.Renewals.Should().Be(1);
        Probe.Calls.Should().HaveCount(2, "repetiu uma vez depois de renovar");
        (await _h.RequestsAsync(A, account)).Single().Status.Should().Be(SyncRequestStatus.Done);
    }

    [Fact]
    public async Task Credencial_da_conta_que_nao_renova_deixa_o_pedido_pendente_sem_contar_tentativa()
    {
        var account = await ReadyAccountAsync(A, QueueHarness.Errors);
        await _h.EnqueueAsync(A, account, QueueHarness.Stock, "k1");
        QueueTokens.Renewal = TokenRenewal.AccessExpired;
        Probe.Behavior = _ => ConnectorError.Unauthorized();
        await _h.RunAsync(A, account);
        var request = (await _h.RequestsAsync(A, account)).Single();
        request.Status.Should().Be(SyncRequestStatus.Pending);
        request.Attempts.Should().Be(0);
        Probe.Calls.Should().HaveCount(1, "sem renovação não repete");
    }

    [Fact]
    public async Task Uma_recusa_isolada_do_aplicativo_nao_pausa_ninguem_e_trata_so_a_conta_afetada_com_alerta()
    {
        await _h.ReadyAsync();
        await _h.WithCatalogAsync(async c =>
        {
            await c.MarketplaceAppQuotas.Where(q => q.Channel == QueueHarness.AppAuth).ExecuteDeleteAsync();
            await c.MarketplaceAppRefusals.Where(q => q.Channel == QueueHarness.AppAuth).ExecuteDeleteAsync();
            return 0;
        });
        var accountA = await ReadyAccountAsync(A, QueueHarness.AppAuth);
        var accountB = await _h.AccountAsync(B, QueueHarness.AppAuth);
        await _h.EnqueueAsync(A, accountA, QueueHarness.Stock, "k1");
        await _h.EnqueueAsync(B, accountB, QueueHarness.Stock, "k1");
        Probe.Behavior = ctx => ctx.Call.Account.AccountId == accountA ? ConnectorError.AppUnauthorized() : null;

        (await _h.RunAsync(A, accountA)).Executed.Should().Be(1);
        await using (var scope = await _h.ScopeAsync(A))
        {
            (await scope.ServiceProvider.GetRequiredService<BemAqui.Platform.Contracts.IMarketplaceDirectory>().AppPausedUntilAsync(QueueHarness.AppAuth, _h.Clock.GetUtcNow()))
                .Should().BeNull("uma recusa de uma empresa só não pausa o aplicativo de todas");
        }

        (await _h.RequestsAsync(A, accountA)).Single().Attempts.Should().Be(1, "tratada como erro da conta: espera com tentativa");
        (await _h.WithDbAsync(A, db => db.HealthEvents.CountAsync(h => h.AccountId == accountA && h.Kind == HealthKinds.AppRefused))).Should().Be(1);
        (await _h.RunAsync(B, accountB)).Executed.Should().Be(1, "a outra empresa segue normalmente");
        (await _h.RequestsAsync(B, accountB)).Single().Status.Should().Be(SyncRequestStatus.Done);
    }

    [Fact]
    public async Task Recusa_do_aplicativo_so_pausa_com_empresas_distintas_e_a_pausa_escalona()
    {
        await _h.ReadyAsync();
        await _h.WithCatalogAsync(async c =>
        {
            await c.MarketplaceAppQuotas.Where(q => q.Channel == QueueHarness.AppEscalation).ExecuteDeleteAsync();
            await c.MarketplaceAppRefusals.Where(q => q.Channel == QueueHarness.AppEscalation).ExecuteDeleteAsync();
            return 0;
        });
        var accountA = await ReadyAccountAsync(A, QueueHarness.AppEscalation);
        var accountB = await _h.AccountAsync(B, QueueHarness.AppEscalation);
        Probe.Behavior = _ => ConnectorError.AppUnauthorized();
        var expected = new[] { 15, 30, 60 };
        for (var level = 0; level < expected.Length; level++)
        {
            await _h.EnqueueAsync(A, accountA, QueueHarness.Stock, "k" + level);
            await _h.EnqueueAsync(B, accountB, QueueHarness.Stock, "k" + level);
            await _h.RunAsync(A, accountA);
            await using (var scope = await _h.ScopeAsync(A))
            {
                (await scope.ServiceProvider.GetRequiredService<BemAqui.Platform.Contracts.IMarketplaceDirectory>().AppPausedUntilAsync(QueueHarness.AppEscalation, _h.Clock.GetUtcNow()))
                    .Should().BeNull("a primeira empresa sozinha não corrobora");
            }

            await _h.RunAsync(B, accountB);
            var control = await _h.WithCatalogAsync(c => c.MarketplaceAppQuotas.AsNoTracking().SingleAsync(q => q.Channel == QueueHarness.AppEscalation && q.WindowStart == MarketplaceAppQuota.ControlWindow));
            control.PauseLevel.Should().Be(level);
            (control.PausedUntil!.Value - _h.Clock.GetUtcNow()).Should().Be(TimeSpan.FromMinutes(expected[level]), "a pausa dobra a cada repetição");
            _h.Clock.Advance(TimeSpan.FromMinutes(expected[level] + 1));
        }
    }

    [Fact]
    public async Task Pausa_escalonada_respeita_o_teto_e_recusas_fora_da_janela_nao_corroboram()
    {
        await _h.ReadyAsync();
        var now = DateTimeOffset.UtcNow;
        var policy = new BemAqui.Platform.Contracts.AppRefusalPolicy(2, TimeSpan.FromMinutes(15), TimeSpan.FromMinutes(15), TimeSpan.FromMinutes(60));
        var one = Guid.NewGuid();
        var two = Guid.NewGuid();
        var window = SyncPolicy.WindowOf(now);
        var lengths = new List<TimeSpan>();
        await _h.WithCatalogAsync(async c => { await c.MarketplaceAppQuotas.Where(q => q.Channel == QueueHarness.Capped).ExecuteDeleteAsync(); return 0; });
        await using var scope = _h.Factory.Services.CreateAsyncScope();
        var directory = scope.ServiceProvider.GetRequiredService<BemAqui.Platform.Contracts.IMarketplaceDirectory>();

        // Fora da janela: a recusa de 16 minutos atrás não conta junto com a de agora.
        (await directory.RecordAppRefusalAsync(QueueHarness.Capped, one, 100, window, now - TimeSpan.FromMinutes(16), policy)).Paused.Should().BeFalse();
        (await directory.RecordAppRefusalAsync(QueueHarness.Capped, two, 100, window, now, policy)).Paused.Should().BeFalse();

        // Empresas repetidas não somam como distintas.
        (await directory.RecordAppRefusalAsync(QueueHarness.Capped, two, 100, window, now + TimeSpan.FromMinutes(2), policy)).DistinctTenants.Should().Be(1);

        var at = now + TimeSpan.FromMinutes(3);
        for (var i = 0; i < 5; i++)
        {
            // Na primeira volta a recusa antiga de "two" ainda vale e a de "one" já corrobora; nas outras, a corroboração vem da segunda empresa.
            var first = await directory.RecordAppRefusalAsync(QueueHarness.Capped, one, 100, window, at, policy);
            var outcome = first.Paused ? first : await directory.RecordAppRefusalAsync(QueueHarness.Capped, two, 100, window, at, policy);
            outcome.Paused.Should().BeTrue("iteração {0}", i);
            lengths.Add(outcome.PausedUntil!.Value - at);
            at = outcome.PausedUntil.Value + TimeSpan.FromMinutes(1);
        }

        lengths.Should().Equal(TimeSpan.FromMinutes(15), TimeSpan.FromMinutes(30), TimeSpan.FromMinutes(60), TimeSpan.FromMinutes(60), TimeSpan.FromMinutes(60));
        await _h.WithCatalogAsync(async c => { await c.MarketplaceAppRefusals.Where(q => q.Channel == QueueHarness.Capped).ExecuteDeleteAsync(); return 0; });
    }

    [Fact]
    public async Task Credencial_do_aplicativo_recusada_por_empresas_distintas_pausa_o_aplicativo_para_todas_e_nenhuma_conta_muda_de_situacao()
    {
        await _h.ReadyAsync();
        await _h.WithCatalogAsync(async c =>
        {
            await c.MarketplaceAppQuotas.Where(q => q.Channel == QueueHarness.AppAuth).ExecuteDeleteAsync();
            return 0;
        });
        var accountA = await ReadyAccountAsync(A, QueueHarness.AppAuth);
        var accountB = await _h.AccountAsync(B, QueueHarness.AppAuth);
        await _h.EnqueueAsync(A, accountA, QueueHarness.Stock, "k1");
        await _h.EnqueueAsync(B, accountB, QueueHarness.Stock, "k1");
        Probe.Behavior = _ => ConnectorError.AppUnauthorized();

        (await _h.RunAsync(A, accountA)).Executed.Should().Be(1);
        (await _h.RunAsync(B, accountB)).Executed.Should().Be(1, "a segunda empresa distinta corrobora e pausa o aplicativo");
        Probe.Behavior = null;
        (await _h.RunAsync(A, accountA)).Executed.Should().Be(0, "o aplicativo está pausado para todas as empresas");
        foreach (var (tenant, id) in new[] { (A, accountA), (B, accountB) })
        {
            var request = (await _h.RequestsAsync(tenant, id)).Single();
            request.Status.Should().Be(SyncRequestStatus.Pending);
            (await _h.WithDbAsync(tenant, db => db.ChannelAccounts.AsNoTracking().Where(a => a.Id == id).Select(a => a.Status).SingleAsync())).Should().Be(ChannelAccountStatus.Connected);
        }

        QueueTokens.Renewals.Should().Be(0, "erro do aplicativo não pede renovação do acesso da conta");
    }

    // ---- CA 18: recusado, recurso negado
    [Fact]
    public async Task Recusado_vira_falha_sem_nova_tentativa_e_a_mensagem_guardada_e_segura_e_cortada()
    {
        var account = await ReadyAccountAsync(A, QueueHarness.Errors);
        await _h.EnqueueAsync(A, account, QueueHarness.Stock, "k1");
        await _h.EnqueueAsync(A, account, QueueHarness.Stock, "k2");
        await _h.EnqueueAsync(A, account, QueueHarness.Stock, "k3");
        Probe.Behavior = ctx => ctx.Key switch
        {
            "k1" => ConnectorError.Rejected("rej_code", new string('x', 300)),
            "k2" => ConnectorError.Rejected("bad code!", "<html>\n<body>corpo da resposta</body></html>"),
            _ => ConnectorError.Rejected("rej_code", "<b>texto</b> " + new string('y', 500)),
        };
        (await _h.RunAsync(A, account)).Executed.Should().Be(3);
        var byKey = (await _h.RequestsAsync(A, account)).ToDictionary(r => r.Key);
        byKey.Values.Should().OnlyContain(r => r.Status == SyncRequestStatus.Failed && r.Attempts == 0);
        byKey["k1"].LastError!.Length.Should().Be(300);
        byKey["k2"].LastError.Should().StartWith("connector_value_invalid").And.NotContain("html").And.NotContain("corpo");
        byKey["k3"].LastError!.Length.Should().BeLessThanOrEqualTo(300);
        (await _h.RunAsync(A, account)).Executed.Should().Be(0, "sem nova tentativa até mudar");
    }

    [Fact]
    public async Task Nao_encontrado_numa_reconsulta_de_aviso_conclui_sem_efeito_e_lembra_o_recurso_negado()
    {
        var account = await ReadyAccountAsync(A, QueueHarness.Errors);
        await _h.WithDbAsync(A, async db =>
        {
            var now = _h.Clock.GetUtcNow();
            db.SyncRequests.Add(SyncRequest.Create(account, QueueHarness.Order, "gone-1", "{}", SyncPriority.ChannelOrder, SyncRequestOrigin.Webhook, now, now).Value);
            db.SyncRequests.Add(SyncRequest.Create(account, QueueHarness.Order, "gone-2", "{}", SyncPriority.ChannelOrder, SyncRequestOrigin.System, now, now).Value);
            await db.SaveChangesAsync();
            return 0;
        });
        Probe.Behavior = _ => ConnectorError.NotFound();
        await _h.RunAsync(A, account);
        var byKey = (await _h.RequestsAsync(A, account)).ToDictionary(r => r.Key);
        byKey["gone-1"].Status.Should().Be(SyncRequestStatus.Done);
        byKey["gone-2"].Status.Should().Be(SyncRequestStatus.Failed, "fora de aviso, não achar é falha");
        QueueDenied.Remembered.Should().ContainSingle(x => x.AccountId == account && x.Key == "gone-1");
    }

    // ---- CA 19: saúde soma ocorrências e fecha sozinha
    [Fact]
    public async Task Mesmo_problema_soma_ocorrencias_na_linha_aberta_e_fecha_quando_a_causa_some()
    {
        var account = await ReadyAccountAsync(A, QueueHarness.Errors);
        await _h.EnqueueAsync(A, account, QueueHarness.Stock, "k1");
        await _h.EnqueueAsync(A, account, QueueHarness.Stock, "k2");
        Probe.Behavior = _ => ConnectorError.Rejected("rej_code", "Recusado pelo canal.");
        await _h.RunAsync(A, account);
        var open = await _h.WithDbAsync(A, db => db.HealthEvents.AsNoTracking().Where(h => h.AccountId == account && h.Kind == HealthKinds.CallRejected).ToListAsync());
        open.Should().ContainSingle().Which.Occurrences.Should().Be(2);

        Probe.Behavior = null;
        await _h.EnqueueAsync(A, account, QueueHarness.Stock, "k3");
        await _h.RunAsync(A, account);
        var closed = await _h.WithDbAsync(A, db => db.HealthEvents.AsNoTracking().Where(h => h.AccountId == account && h.Kind == HealthKinds.CallRejected).ToListAsync());
        closed.Should().ContainSingle().Which.ResolvedAt.Should().NotBeNull("deu certo, a causa sumiu");

        Probe.Behavior = _ => ConnectorError.Rejected("rej_code", "Recusado pelo canal.");
        await _h.EnqueueAsync(A, account, QueueHarness.Stock, "k4");
        await _h.RunAsync(A, account);
        (await _h.WithDbAsync(A, db => db.HealthEvents.AsNoTracking().CountAsync(h => h.AccountId == account && h.Kind == HealthKinds.CallRejected))).Should().Be(2, "problema novo depois de fechado abre outra linha");
    }

    // ---- CA 20: Reenviar, detalhe e IDOR
    [Fact]
    public async Task Reenviar_volta_a_pendente_com_tentativas_zeradas_e_audita_e_pedido_de_outro_tenant_e_404()
    {
        var (_, client) = await _h.OwnerAsync(A);
        var (_, clientB) = await _h.OwnerAsync(B);
        var account = await ReadyAccountAsync(A, QueueHarness.Errors);
        await _h.EnqueueAsync(A, account, QueueHarness.Stock, "k1");
        Probe.Behavior = _ => ConnectorError.Rejected("rej_code", "Recusado pelo canal.");
        await _h.RunAsync(A, account);
        var request = (await _h.RequestsAsync(A, account)).Single();
        request.Status.Should().Be(SyncRequestStatus.Failed);

        var detail = await JsonAsync(await client.GetAsync($"/api/v1/marketplaces/sync-requests/{request.Id}"), HttpStatusCode.OK);
        detail.GetProperty("status").GetString().Should().Be("Failed");
        detail.GetProperty("lastError").GetString().Should().StartWith("rej_code");

        (await clientB.GetAsync($"/api/v1/marketplaces/sync-requests/{request.Id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await clientB.PostAsync($"/api/v1/marketplaces/sync-requests/{request.Id}/resend", null)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await client.PostAsync($"/api/v1/marketplaces/sync-requests/{Guid.NewGuid()}/resend", null)).StatusCode.Should().Be(HttpStatusCode.NotFound);

        var resent = await JsonAsync(await client.PostAsync($"/api/v1/marketplaces/sync-requests/{request.Id}/resend", null), HttpStatusCode.OK);
        resent.GetProperty("status").GetString().Should().Be("Pending");
        resent.GetProperty("attempts").GetInt32().Should().Be(0);
        (await client.PostAsync($"/api/v1/marketplaces/sync-requests/{request.Id}/resend", null)).StatusCode.Should().Be(HttpStatusCode.Conflict, "já voltou a pendente");
        (await _h.WithDbAsync(A, db => db.AuditEntries.CountAsync(a => a.Entity == nameof(SyncRequest) && a.EntityId == request.Id.ToString() && a.Action == "Resent"))).Should().Be(1);
    }

    [Fact]
    public async Task Tentar_agora_adianta_o_que_esperava_e_a_rota_tem_limite_de_taxa_por_usuario()
    {
        var (_, client) = await _h.OwnerAsync(A);
        var account = await ReadyAccountAsync(A, QueueHarness.Errors);
        await _h.EnqueueAsync(A, account, QueueHarness.Stock, "k1");
        Probe.Behavior = _ => ConnectorError.Transient();
        await _h.RunAsync(A, account);
        (await _h.RequestsAsync(A, account)).Single().NotBefore.Should().BeAfter(_h.Clock.GetUtcNow());

        var moved = await JsonAsync(await client.PostAsync($"/api/v1/marketplaces/accounts/{account}/sync-now", null), HttpStatusCode.OK);
        moved.GetInt32().Should().Be(1);
        (await _h.WithDbAsync(A, db => db.AuditEntries.CountAsync(a => a.Entity == nameof(ChannelAccount) && a.EntityId == account.ToString() && a.Action == "RunNow"))).Should().Be(1, "M-6: auditado como o Reenviar");
        (await _h.RequestsAsync(A, account)).Single().NotBefore.Should().BeOnOrBefore(_h.Clock.GetUtcNow());
        (await client.PostAsync($"/api/v1/marketplaces/accounts/{Guid.NewGuid()}/sync-now", null)).StatusCode.Should().Be(HttpStatusCode.NotFound);

        HttpStatusCode last = default;
        for (var i = 0; i < 25; i++)
        {
            last = (await client.PostAsync($"/api/v1/marketplaces/sync-requests/{Guid.NewGuid()}/resend", null)).StatusCode;
        }

        last.Should().Be(HttpStatusCode.TooManyRequests);
    }

    // ---- CA 21: expurgo
    [Fact]
    public async Task Expurgo_apaga_feitos_mortos_e_eventos_resolvidos_depois_dos_prazos()
    {
        var account = await ReadyAccountAsync(A, QueueHarness.Errors);
        var now = _h.Clock.GetUtcNow();
        await _h.WithDbAsync(A, async db =>
        {
            SyncRequest Make(string key, Action<SyncRequest> change)
            {
                var r = SyncRequest.Create(account, QueueHarness.Stock, key, "{}", SyncPriority.Stock, SyncRequestOrigin.System, now, now).Value;
                change(r);
                return r;
            }

            db.SyncRequests.AddRange(
                Make("done-old", r => r.Complete(now.AddDays(-8))),
                Make("done-new", r => r.Complete(now.AddDays(-6))),
                Make("dead-old", r => r.DeadLetter("transient: x", now.AddDays(-91))),
                Make("dead-new", r => r.DeadLetter("transient: x", now.AddDays(-89))),
                Make("failed-old", r => r.Fail("rej: x", now.AddDays(-200))),
                Make("pending", _ => { }));
            var oldEvent = HealthEvent.Open(account, "k1", "r1", HealthSeverity.Warning, "x", now.AddDays(-300));
            oldEvent.Resolve(now.AddDays(-181));
            var newEvent = HealthEvent.Open(account, "k1", "r2", HealthSeverity.Warning, "x", now.AddDays(-300));
            newEvent.Resolve(now.AddDays(-179));
            db.HealthEvents.AddRange(oldEvent, newEvent, HealthEvent.Open(account, "k1", "r3", HealthSeverity.Warning, "x", now.AddDays(-400)));
            await db.SaveChangesAsync();
            return 0;
        });

        await using (var scope = await _h.ScopeAsync(A))
        {
            (await scope.ServiceProvider.GetRequiredService<ChannelQueuePurge>().RunAsync()).Should().Be(3);
        }

        (await _h.RequestsAsync(A, account)).Select(r => r.Key).Should().BeEquivalentTo("done-new", "dead-new", "failed-old", "pending");
        (await _h.WithDbAsync(A, db => db.HealthEvents.AsNoTracking().Where(h => h.AccountId == account).Select(h => h.Reference).ToListAsync())).Should().BeEquivalentTo("r2", "r3");
    }

    private static async Task WaitAsync(Func<Task<bool>> condition)
    {
        for (var i = 0; i < 150; i++)
        {
            if (await condition())
            {
                return;
            }

            await Task.Delay(20);
        }

        throw new TimeoutException("A condição do teste não aconteceu a tempo.");
    }

    // ---- I-1: um job por conta, reserva própria, cota devolvida
    [Fact]
    public async Task Reenviar_e_tentar_agora_em_laco_abrem_no_maximo_uma_execucao_por_conta_e_a_cota_do_aplicativo_nao_passa_do_gasto_mais_um_bloco()
    {
        await _h.ReadyAsync();
        await _h.WithCatalogAsync(async c =>
        {
            await c.MarketplaceAppQuotas.Where(q => q.Channel == QueueHarness.PerApp).ExecuteDeleteAsync();
            return 0;
        });
        var account = await ReadyAccountAsync(A, QueueHarness.PerApp);
        for (var i = 0; i < 3; i++)
        {
            await _h.EnqueueAsync(A, account, QueueHarness.Stock, "k" + i);
        }

        while (_h.Dispatcher.Jobs.TryDequeue(out _))
        {
        }

        for (var i = 0; i < 25; i++)
        {
            await using var scope = await _h.ScopeAsync(A);
            (await scope.ServiceProvider.GetRequiredService<SyncQueueService>().RunNowAsync(account)).IsSuccess.Should().BeTrue();
        }

        var mine = _h.Dispatcher.Jobs.Where(j => j.AccountId == account).ToList();
        mine.Should().ContainSingle("a reserva do job é uma só por conta: os demais pedidos de acordar a conta se juntam ao job que já está na fila");

        await ActivatorUtilities.CreateInstance<ChannelQueueJob>(_h.Factory.Services).ExecuteAsync(A.Id, new ChannelQueueArgs(account, mine[0].ReservedUntil), CancellationToken.None);
        // O mesmo job de novo (sobra com a reserva já gasta) não faz nada.
        await ActivatorUtilities.CreateInstance<ChannelQueueJob>(_h.Factory.Services).ExecuteAsync(A.Id, new ChannelQueueArgs(account, mine[0].ReservedUntil), CancellationToken.None);

        Probe.Calls.Should().HaveCount(3);
        var reserved = await _h.WithCatalogAsync(c => c.MarketplaceAppQuotas.Where(q => q.Channel == QueueHarness.PerApp && q.WindowStart != MarketplaceAppQuota.ControlWindow).SumAsync(q => q.Reserved));
        reserved.Should().BeLessThanOrEqualTo(3 + 2, "o que foi gasto mais, no máximo, um bloco (QuotaBlock = 2)");
        reserved.Should().Be(3, "a sobra não usada volta ao catálogo");
        (await _h.WithDbAsync(A, db => db.ChannelThrottles.AsNoTracking().Where(t => t.AccountId == account).Select(t => t.QueuedUntil).SingleAsync())).Should().BeNull("o job soltou a própria reserva ao terminar");
    }

    [Fact]
    public async Task Soltar_ou_renovar_a_reserva_so_age_sobre_a_propria_reserva()
    {
        var account = await ReadyAccountAsync(A, QueueHarness.Basic);
        await using var scope = await _h.ScopeAsync(A);
        var budget = scope.ServiceProvider.GetRequiredService<ChannelBudget>();
        var now = _h.Clock.GetUtcNow();
        var window = SyncPolicy.WindowOf(now);
        var mine = now + TimeSpan.FromMinutes(5);
        (await budget.TryReserveJobAsync(account, window, now, mine)).Should().BeTrue();
        (await budget.TryReserveJobAsync(account, window, now, mine.AddMinutes(1))).Should().BeFalse("já há uma reserva viva");

        await budget.ReleaseJobAsync(account, mine.AddMinutes(1));
        (await budget.ExtendJobAsync(account, mine.AddMinutes(2), mine.AddMinutes(9))).Should().BeFalse("não é a reserva deste job");
        (await budget.TryReserveJobAsync(account, window, now, mine.AddMinutes(3))).Should().BeFalse("a reserva dos outros ficou intacta");

        (await budget.ExtendJobAsync(account, mine, mine.AddMinutes(1))).Should().BeTrue();
        await budget.ReleaseJobAsync(account, mine.AddMinutes(1));
        (await budget.TryReserveJobAsync(account, window, now, mine)).Should().BeTrue("solta a própria, libera o lugar");
    }

    // ---- M-4: teto geral de pendentes e assunto de lista fechada
    [Fact]
    public async Task Teto_geral_de_pendentes_vale_para_qualquer_origem_e_o_assunto_da_varredura_so_aceita_a_lista_do_executor()
    {
        var account = await ReadyAccountAsync(A, QueueHarness.Basic);
        for (var i = 0; i < 12; i++)
        {
            (await _h.EnqueueAsync(A, account, QueueHarness.Stock, "k" + i)).IsSuccess.Should().BeTrue();
        }

        var full = await _h.EnqueueAsync(A, account, QueueHarness.Stock, "k99", SyncRequestOrigin.Manual);
        full.IsSuccess.Should().BeFalse();
        full.ErrorCode.Should().Be("marketplaces.queue_full");

        var other = await _h.AccountAsync(A, QueueHarness.Basic);
        for (var i = 0; i < 4; i++)
        {
            await _h.EnqueueAsync(A, other, QueueHarness.Order, "w" + i, SyncRequestOrigin.Webhook);
        }

        (await _h.EnqueueAsync(A, other, QueueHarness.Order, "w9", SyncRequestOrigin.Webhook, subject: "assunto.inventado")).ErrorCode.Should().Be("validation");
        (await _h.EnqueueAsync(A, other, QueueHarness.Order, "w9", SyncRequestOrigin.Webhook, subject: QueueHarness.Order)).Outcome.Should().Be(SyncEnqueueOutcome.SweepInstead);
    }
}
