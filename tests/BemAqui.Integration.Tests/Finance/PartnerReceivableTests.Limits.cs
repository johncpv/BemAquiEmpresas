using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using BemAqui.BuildingBlocks.Identity;
using BemAqui.Finance.Application;
using BemAqui.Finance.Application.PartnerLimits;
using BemAqui.Finance.Application.PartnerReceivables;
using BemAqui.Finance.Contracts;
using BemAqui.Finance.Domain;
using BemAqui.Identity.Application;
using BemAqui.Identity.Contracts;
using BemAqui.Identity.Domain;
using BemAqui.Integration.Tests.Tenancy;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Integration.Tests.Finance;

/// <summary>
/// INT-18: teto de baixas automáticas por aplicativo. Acima do teto a operação fica aguardando aprovação (202, o título não muda), a reserva do consumo é transacional,
/// a decisão é atômica e a aprovação reexecuta a operação com as regras e a concessão atuais.
/// </summary>
public partial class PartnerReceivableTests
{
    private const string Queue = "/api/v1/finance/partner-pending-operations";
    private const string PendingRoute = "/api/v1/integration/pending-operations/";

    private static string LimitsRoute(string clientId) => "/api/v1/connected-apps/partners/" + clientId + "/limits";

    /// <summary>Grava o teto do aplicativo direto no banco (o caminho da tela é provado à parte).</summary>
    private Task<int> LimitsAsync(string clientId, int count, decimal daily, decimal single, bool enabled = true) =>
        QueryAsync(db => db.PartnerAccountSettings.Where(s => s.ClientId == clientId).ExecuteUpdateAsync(u => u
            .SetProperty(s => s.LimitEnabled, enabled).SetProperty(s => s.LimitDailyCount, count).SetProperty(s => s.LimitDailyAmount, daily)
            .SetProperty(s => s.LimitSingleAmount, single).SetProperty(s => s.LimitStartsOn, (DateOnly?)null)));

    /// <summary>Recebimento igual em valor e conta, com outra forma (corpo diferente do mesmo título).</summary>
    private static object PaidBy(decimal amount, string method) => new { paidOn = Iso(Today), amount, accountKey = "bank_main", method };

    private Task<PartnerLimitUsage?> UsageAsync(string clientId) =>
        QueryAsync(db => db.PartnerLimitUsage.AsNoTracking().FirstOrDefaultAsync(u => u.ClientId == clientId && u.Day == Today));

    /// <summary>Payloads do outbox de um tipo de evento (o tipo filtra no SQL; o texto, em memória, porque o payload é jsonb).</summary>
    private async Task<List<string>> OutboxPayloadsAsync(string eventType)
        => await QueryAsync(db => db.OutboxMessages.AsNoTracking().Where(m => m.Type.EndsWith(eventType)).Select(m => m.Payload).ToListAsync());

    private Task<PartnerPendingOperation> OperationAsync(Guid id) => QueryAsync(db => db.PartnerPendingOperations.AsNoTracking().SingleAsync(o => o.Id == id));

    /// <summary>Pessoa de um grupo só com as ações pedidas (<c>modulo.acao</c>), com 2FA recente.</summary>
    private async Task<HttpClient> UserWithAsync(params string[] permissions)
    {
        await SetModulesAsync();
        var (id, stamp) = await tenancy.SeedUserAsync(tenancy.TenantA, "lim" + Guid.NewGuid().ToString("N")[..10] + "@teste.com");
        await using (var scope = await ScopeAsync())
        {
            var db = scope.ServiceProvider.GetRequiredService<IIdentityDb>();
            var group = new Group { Name = "Teto " + Guid.NewGuid().ToString("N")[..6], Description = "Teste" };
            db.Groups.Add(group);
            foreach (var module in permissions.Select(p => p.Split('.')[0]).Distinct())
            {
                db.GroupModules.Add(new GroupModule { GroupId = group.Id, ModuleCode = module, Enabled = true });
            }

            db.GroupPermissions.AddRange(permissions.Select(p => new GroupGrant { GroupId = group.Id, ModuleCode = p.Split('.')[0], Action = p.Split('.')[1] }));
            db.UserGroups.Add(new UserGroup { UserId = id, GroupId = group.Id });
            await db.SaveChangesAsync();
            await scope.ServiceProvider.GetRequiredService<IPermissionService>().BumpAsync([id]);
        }

        var client = Factory.CreateClient();
        client.DefaultRequestHeaders.Host = HostA;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer",
            TestTokens.Create(tenancy.TenantA.Id, HostA, userId: id, stamp: stamp, otpAt: DateTimeOffset.UtcNow));
        return client;
    }

    /// <summary>Aplicativo com o mapa, a chave da conta e o teto pedido; devolve o cliente do aplicativo, o cliente e contrato externos e a pessoa (Proprietário).</summary>
    private async Task<(HttpClient App, string ClientId, string Party, string Contract, HttpClient Person, Guid ConnectionId)> LimitedAppAsync(int count, decimal daily,
        decimal single)
    {
        var clientId = NewId("teto");
        var (app, _, connectionId) = await ConnectAppAsync(clientId, [], null, null);
        var (party, contract) = await PartyAndContractAsync(app);
        var person = await PersonAsync();
        await AccountKeyAsync(clientId, person);
        await LimitsAsync(clientId, count, daily, single);
        return (app, clientId, party, contract, person, connectionId);
    }

    private static async Task<Guid> PendingAsync(HttpResponseMessage response, string reason)
    {
        var body = await BodyAsync(response, HttpStatusCode.Accepted);
        body.GetProperty("result").GetString().Should().Be("pending_approval");
        body.GetProperty("reason").GetString().Should().Be(reason);
        body.GetProperty("status").GetString().Should().Be("open", "CA 7: o próprio título, na situação real");
        var id = body.GetProperty("pendingOperationId").GetGuid();
        if (response.Headers.Location is { } location)
        {
            location.ToString().Should().Be(PendingRoute + id, "a primeira resposta aponta a operação (a repetição pela chave devolve só o corpo)");
        }

        return id;
    }

    [Fact]
    public async Task Teto_nasce_ligado_e_a_baixa_acima_fica_aguardando_sem_mudar_o_titulo_nem_a_regua()
    {
        var clientId = NewId("teto");
        var (app, _) = await AppAsync(clientId);
        var (party, contract) = await PartyAndContractAsync(app);
        var person = await PersonAsync();
        await AccountKeyAsync(clientId, person);

        // CA 6: sem configuração do teto, a primeira baixa faz o teto nascer ligado com os padrões do tenant (D8) e avisa os Proprietários.
        (await SendAsync(app, HttpMethod.Put, Base + NewId("fat"), Title(party, contract, 1000m, settlement: Paid()))).StatusCode.Should().Be(HttpStatusCode.Created);
        var settings = await QueryAsync(db => db.PartnerAccountSettings.AsNoTracking().SingleAsync(s => s.ClientId == clientId));
        (settings.LimitEnabled, settings.LimitDailyCount, settings.LimitDailyAmount, settings.LimitSingleAmount).Should().Be((true, 10, 20_000m, 5_000m));
        (await QueryAsync(db => db.Notifications.CountAsync(n => n.Type == PartnerReceivableService.LimitNotification && n.Link.Contains(clientId))))
            .Should().BeGreaterThan(0);
        (await UsageAsync(clientId))!.Count.Should().Be(1);

        // CA 7: R$ 6.000,00 passa do valor máximo de uma baixa (R$ 5.000,00): 202 com o título em aberto, nada baixado; o título nasce sem boleto.
        var id = NewId("fat");
        var key = Guid.NewGuid().ToString();
        var body = Title(party, contract, 6000m, collection: "erp", settlement: Paid(6000m));
        var operationId = await PendingAsync(await SendAsync(app, HttpMethod.Put, Base + id, body, key), PartnerOperationReasons.SingleAmount);
        var receivable = await ReceivableAsync(id);
        (receivable.Status, receivable.PaidAmount).Should().Be((ReceivableStatus.Open, 0m));
        (await QueryAsync(db => db.ReceivableSettlements.CountAsync(s => s.ReceivableId == receivable.Id))).Should().Be(0);
        (await QueryAsync(db => db.BillingSlips.CountAsync(s => s.ReceivableId == receivable.Id))).Should().Be(0, "o cliente já pagou, segundo o aplicativo: sem boleto");
        (await UsageAsync(clientId))!.Should().Match<PartnerLimitUsage>(u => u.Count == 1 && u.Amount == 1000m, "a operação aguardando não consome o teto");
        (await CollectionReasonAsync(receivable.Id)).Should().Be(CollectionEligibility.AwaitingAppReason, "CA 27: régua pausada");
        var detail = await BodyAsync(await person.GetAsync("/api/v1/finance/receivables/" + receivable.Id), HttpStatusCode.OK);
        detail.GetProperty("awaitingPartnerApproval").GetBoolean().Should().BeTrue("faixa no título");

        // CA 10: mesma chave, mesma resposta; corpo igual com chave nova, a mesma operação (não cria outra nem soma ao teto).
        (await PendingAsync(await SendAsync(app, HttpMethod.Put, Base + id, body, key), PartnerOperationReasons.SingleAmount)).Should().Be(operationId);
        (await PendingAsync(await SendAsync(app, HttpMethod.Put, Base + id, body), PartnerOperationReasons.SingleAmount)).Should().Be(operationId);
        (await QueryAsync(db => db.PartnerPendingOperations.CountAsync(o => o.ClientId == clientId))).Should().Be(1);

        // CA 9: o aplicativo relê a operação; o GET do título mostra a operação aguardando.
        var read = await BodyAsync(await app.GetAsync(PendingRoute + operationId), HttpStatusCode.OK);
        (read.GetProperty("status").GetString(), read.GetProperty("externalId").GetString(), read.GetProperty("reason").GetString())
            .Should().Be(("pending_approval", id, "single_amount"));
        (await BodyAsync(await app.GetAsync(Base + id), HttpStatusCode.OK)).GetProperty("pendingOperationId").GetGuid().Should().Be(operationId);

        // CA 16 (IDOR): outro aplicativo não vê a operação (404 igual ao inexistente); pessoa não usa a rota de integração.
        var (other, _) = await AppAsync(NewId("teto"));
        (await other.GetAsync(PendingRoute + operationId)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await other.GetAsync(PendingRoute + Guid.NewGuid())).StatusCode.Should().Be(HttpStatusCode.NotFound);

        // CA 26: outra baixa diferente no título aguardando: 409; redução no título aguardando: vai para a fila (title_pending).
        Code(await BodyAsync(await SendAsync(app, HttpMethod.Put, Base + id, Title(party, contract, 6000m, collection: "erp", settlement: PaidBy(6000m, "boleto"))),
            HttpStatusCode.Conflict)).Should().Be(PartnerReceivableService.NotEditableCode);
        await PendingAsync(await SendAsync(app, HttpMethod.Put, Base + id, Title(party, contract, 5000m, collection: "erp")), PartnerOperationReasons.TitlePending);
        (await ReceivableAsync(id)).Amount.Should().Be(6000m, "a redução também espera");
    }

    [Fact]
    public async Task Fronteira_inclusiva_contagem_e_valor_do_dia_e_reducao_e_cancelamento_abaixo_da_alcada_contam()
    {
        var (app, clientId, party, contract, _, _) = await LimitedAppAsync(3, 1_500m, 1_000m);
        (await SendAsync(app, HttpMethod.Put, Base + NewId("fat"), Title(party, contract, 1000m, settlement: Paid(1000m)))).StatusCode.Should().Be(HttpStatusCode.Created);
        (await SendAsync(app, HttpMethod.Put, Base + NewId("fat"), Title(party, contract, 500m, settlement: Paid(500m)))).StatusCode
            .Should().Be(HttpStatusCode.Created, "CA 15: exatamente o valor do dia passa");
        await PendingAsync(await SendAsync(app, HttpMethod.Put, Base + NewId("fat"), Title(party, contract, 0.01m, settlement: Paid(0.01m))), PartnerOperationReasons.DailyAmount);
        (await UsageAsync(clientId))!.Should().Match<PartnerLimitUsage>(u => u.Count == 2 && u.Amount == 1_500m);

        // CA 2 e 22: a redução conta a diferença; o cancelamento abaixo da alçada conta o valor; acima da contagem, a operação espera.
        var (app2, client2, party2, contract2, _, _) = await LimitedAppAsync(2, 10_000m, 5_000m);
        var reduced = NewId("fat");
        (await SendAsync(app2, HttpMethod.Put, Base + reduced, Title(party2, contract2, 800m))).StatusCode.Should().Be(HttpStatusCode.Created);
        (await SendAsync(app2, HttpMethod.Put, Base + reduced, Title(party2, contract2, 500m))).StatusCode.Should().Be(HttpStatusCode.OK);
        var cancelled = NewId("fat");
        (await SendAsync(app2, HttpMethod.Put, Base + cancelled, Title(party2, contract2, 900m))).StatusCode.Should().Be(HttpStatusCode.Created);
        (await SendAsync(app2, HttpMethod.Post, Base + cancelled + "/cancel", new { reason = "Duplicada" })).StatusCode.Should().Be(HttpStatusCode.OK);
        (await UsageAsync(client2))!.Should().Match<PartnerLimitUsage>(u => u.Count == 2 && u.Amount == 300m + 900m);
        var third = NewId("fat");
        (await SendAsync(app2, HttpMethod.Put, Base + third, Title(party2, contract2, 700m))).StatusCode.Should().Be(HttpStatusCode.Created);
        await PendingAsync(await SendAsync(app2, HttpMethod.Post, Base + third + "/cancel", new { reason = "Duplicada" }), PartnerOperationReasons.DailyCount);
        (await ReceivableAsync(third)).Status.Should().Be(ReceivableStatus.Open);
    }

    [Fact]
    public async Task Cancelamento_acima_da_alcada_sempre_aguarda_com_o_teto_ligado_ou_desligado_e_nao_consome_o_teto()
    {
        var (app, clientId, party, contract, _, _) = await LimitedAppAsync(10, 20_000m, 5_000m);
        var on = NewId("fat");
        (await SendAsync(app, HttpMethod.Put, Base + on, Title(party, contract, 1500m))).StatusCode.Should().Be(HttpStatusCode.Created);
        await PendingAsync(await SendAsync(app, HttpMethod.Post, Base + on + "/cancel", new { reason = "Desistência" }), PartnerOperationReasons.ApprovalThreshold);
        (await UsageAsync(clientId)).Should().BeNull("CA 3: acima da alçada não consome o teto");

        await LimitsAsync(clientId, 10, 20_000m, 5_000m, enabled: false);
        var off = NewId("fat");
        (await SendAsync(app, HttpMethod.Put, Base + off, Title(party, contract, 1500m))).StatusCode.Should().Be(HttpStatusCode.Created);
        await PendingAsync(await SendAsync(app, HttpMethod.Post, Base + off + "/cancel", new { reason = "Desistência" }), PartnerOperationReasons.ApprovalThreshold);
        (await ReceivableAsync(off)).Status.Should().Be(ReceivableStatus.Open, "a alçada do tenant vale sempre (D3)");
    }

    [Fact]
    public async Task Vinte_baixas_paralelas_nunca_passam_do_teto_e_a_reserva_volta_quando_a_gravacao_falha()
    {
        var (app, clientId, party, contract, _, _) = await LimitedAppAsync(5, 100_000m, 10_000m);
        var ids = Enumerable.Range(0, 20).Select(_ => NewId("fat")).ToList();
        foreach (var id in ids)
        {
            (await SendAsync(app, HttpMethod.Put, Base + id, Title(party, contract, 100m))).StatusCode.Should().Be(HttpStatusCode.Created);
        }

        // CA 13: 20 envios ao mesmo tempo (mais 4 com chave de conta desconhecida, que falham no meio): só 5 baixas passam; o resto aguarda.
        var sends = ids.Select(id => SendAsync(app, HttpMethod.Put, Base + id, Title(party, contract, 100m, settlement: Paid(100m))))
            .Concat(Enumerable.Range(0, 4).Select(_ => SendAsync(app, HttpMethod.Put, Base + ids[0], Title(party, contract, 100m, settlement: Paid(100m, accountKey: "sem_mapa")))))
            .ToList();
        var responses = await Task.WhenAll(sends);
        responses.Count(r => r.StatusCode == HttpStatusCode.OK).Should().Be(5);
        responses.Count(r => r.StatusCode == HttpStatusCode.Accepted).Should().Be(15);
        (await UsageAsync(clientId))!.Should().Match<PartnerLimitUsage>(u => u.Count == 5 && u.Amount == 500m);
        (await QueryAsync(db => db.PartnerReceivables.Where(p => p.ClientId == clientId).Join(db.ReceivableSettlements, p => p.ReceivableId, s => s.ReceivableId, (p, s) => s)
            .CountAsync())).Should().Be(5);

        // B4: a reserva é feita na transação de quem grava; se a gravação falha (rollback), o consumo volta.
        await using (var scope = await ScopeAsync())
        {
            var db = scope.ServiceProvider.GetRequiredService<IFinanceDb>();
            var gate = scope.ServiceProvider.GetRequiredService<PartnerLimitGate>();
            await using var transaction = await db.Database.BeginTransactionAsync();
            var reserved = await gate.ReserveAsync(clientId, new PartnerLimitValues(true, 100, 100_000m, 10_000m), 50m, CancellationToken.None);
            reserved.Reason.Should().BeNull();
            reserved.Count.Should().Be(6);
            await transaction.RollbackAsync();
        }

        (await UsageAsync(clientId))!.Count.Should().Be(5, "a reserva voltou com a gravação desfeita");
    }

    [Fact]
    [Trait(LoadTest.Trait, LoadTest.Value)]
    public async Task Mil_reservas_paralelas_nao_passam_do_teto()
    {
        var clientId = NewId("carga");
        await AppAsync(clientId);
        var limits = new PartnerLimitValues(true, 250, 1_000_000m, 10_000m);
        using var gateLimit = new SemaphoreSlim(40);
        var results = await Task.WhenAll(Enumerable.Range(0, 1000).Select(async _ =>
        {
            await gateLimit.WaitAsync();
            try
            {
                await using var scope = await ScopeAsync();
                var db = scope.ServiceProvider.GetRequiredService<IFinanceDb>();
                await using var transaction = await db.Database.BeginTransactionAsync();
                var reservation = await scope.ServiceProvider.GetRequiredService<PartnerLimitGate>().ReserveAsync(clientId, limits, 10m, CancellationToken.None);
                await transaction.CommitAsync();
                return reservation.Reason is null;
            }
            finally
            {
                gateLimit.Release();
            }
        }));
        results.Count(passed => passed).Should().Be(250);
        (await UsageAsync(clientId))!.Should().Match<PartnerLimitUsage>(u => u.Count == 250 && u.Amount == 2_500m);
    }

    [Fact]
    public async Task Aprovar_pede_2FA_executa_com_as_regras_atuais_emite_os_eventos_de_sempre_e_nao_conta_no_teto()
    {
        var (app, clientId, party, contract, person, _) = await LimitedAppAsync(10, 20_000m, 500m);
        var id = NewId("fat");
        (await SendAsync(app, HttpMethod.Put, Base + id, Title(party, contract, 800m))).StatusCode.Should().Be(HttpStatusCode.Created);
        var body = Title(party, contract, 800m, settlement: Paid(800m));
        var operationId = await PendingAsync(await SendAsync(app, HttpMethod.Put, Base + id, body), PartnerOperationReasons.SingleAmount);

        // CA 18: a fila mostra a operação e quanto falta do teto.
        var queue = await BodyAsync(await person.GetAsync(Queue + "?clientId=" + clientId), HttpStatusCode.OK);
        queue.EnumerateArray().Should().ContainSingle(o => o.GetProperty("id").GetGuid() == operationId);
        queue[0].GetProperty("remainingCount").GetInt32().Should().Be(10);

        // CA 8: sem 2FA recente, 403 two_factor_required; sem finance.approve, 403.
        var noTwoFactor = await PersonAsync(recentTwoFactor: false);
        Code(await BodyAsync(await SendAsync(noTwoFactor, HttpMethod.Post, $"{Queue}/{operationId}/approve", new { }), HttpStatusCode.Forbidden))
            .Should().Be("two_factor_required");
        (await SendAsync(await EditorAsync(), HttpMethod.Post, $"{Queue}/{operationId}/approve", new { })).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var approved = await BodyAsync(await SendAsync(person, HttpMethod.Post, $"{Queue}/{operationId}/approve", new { }), HttpStatusCode.OK);
        approved.GetProperty("status").GetString().Should().Be(PartnerOperationStatuses.Approved);
        var receivable = await ReceivableAsync(id);
        receivable.Status.Should().Be(ReceivableStatus.Paid);
        (await QueryAsync(db => db.ReceivableSettlements.SingleAsync(s => s.ReceivableId == receivable.Id))).Source.Should().Be(SettlementSource.PartnerApp);
        var operation = await OperationAsync(operationId);
        operation.Status.Should().Be(PartnerOperationStatuses.Approved);
        operation.DecisionText.Should().StartWith($"Aplicativo Parceiro {clientId}, aprovado por ", "CA 24: auditoria com o aplicativo e o aprovador");
        (await UsageAsync(clientId)).Should().BeNull("CA 14: a operação aprovada não conta no teto");
        (await OutboxPayloadsAsync("PartnerReceivableNoticeRaised"))
            .Count(p => p.Contains(receivable.Id.ToString(), StringComparison.Ordinal) && p.Contains(PartnerReceivableNoticeTypes.Settled, StringComparison.Ordinal))
            .Should().BeGreaterThan(0, "CA 29: o receivable.settled de sempre");
        (await CollectionReasonAsync(receivable.Id)).Should().NotBe(CollectionEligibility.AwaitingAppReason);

        // CA 10: depois de aprovada, o reenvio igual é unchanged; a segunda decisão, 409.
        (await BodyAsync(await SendAsync(app, HttpMethod.Put, Base + id, body), HttpStatusCode.OK)).GetProperty("result").GetString().Should().Be("unchanged");
        Code(await BodyAsync(await SendAsync(person, HttpMethod.Post, $"{Queue}/{operationId}/approve", new { }), HttpStatusCode.Conflict))
            .Should().Be(PartnerPendingOperationService.DecidedCode);
        (await BodyAsync(await app.GetAsync(PendingRoute + operationId), HttpStatusCode.OK)).GetProperty("status").GetString().Should().Be("approved");
    }

    [Fact]
    public async Task Aprovar_titulo_cancelado_no_meio_ou_aplicativo_sem_conexao_fica_nao_executada_sem_efeito()
    {
        var (app, _, party, contract, person, connectionId) = await LimitedAppAsync(10, 20_000m, 500m);
        var id = NewId("fat");
        (await SendAsync(app, HttpMethod.Put, Base + id, Title(party, contract, 800m))).StatusCode.Should().Be(HttpStatusCode.Created);
        var first = await PendingAsync(await SendAsync(app, HttpMethod.Put, Base + id, Title(party, contract, 800m, settlement: Paid(800m))), PartnerOperationReasons.SingleAmount);

        // CA 8: o título foi cancelado no ERP enquanto a baixa aguardava: a aprovação não executa, com o motivo.
        var receivable = await ReceivableAsync(id);
        var detail = await BodyAsync(await person.GetAsync("/api/v1/finance/receivables/" + receivable.Id), HttpStatusCode.OK);
        (await person.PostAsJsonAsync($"/api/v1/finance/receivables/{receivable.Id}/cancel", new { reason = "Venda desfeita", version = detail.GetProperty("version").GetUInt32() }))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        var result = await BodyAsync(await SendAsync(person, HttpMethod.Post, $"{Queue}/{first}/approve", new { }), HttpStatusCode.OK);
        result.GetProperty("status").GetString().Should().Be(PartnerOperationStatuses.NotExecuted);
        result.GetProperty("message").GetString().Should().NotBeNullOrWhiteSpace();
        (await OperationAsync(first)).NotExecutedCode.Should().Be(PartnerReceivableService.NotEditableCode);
        (await QueryAsync(db => db.ReceivableSettlements.CountAsync(s => s.ReceivableId == receivable.Id))).Should().Be(0);
        (await OutboxPayloadsAsync("PartnerOperationDecided"))
            .Count(p => p.Contains(first.ToString(), StringComparison.Ordinal) && p.Contains(PartnerOperationNoticeTypes.NotExecuted, StringComparison.Ordinal))
            .Should().Be(1, "CA 9: aviso de não executada ao parceiro");

        // CA 24: a conexão foi revogada depois do pedido: não executa, nada muda.
        var other = NewId("fat");
        (await SendAsync(app, HttpMethod.Put, Base + other, Title(party, contract, 800m))).StatusCode.Should().Be(HttpStatusCode.Created);
        var second = await PendingAsync(await SendAsync(app, HttpMethod.Put, Base + other, Title(party, contract, 800m, settlement: Paid(800m))), PartnerOperationReasons.SingleAmount);
        await using (var scope = await ScopeAsync())
        {
            await scope.ServiceProvider.GetRequiredService<IIdentityDb>().AppConnections.Where(c => c.Id == connectionId)
                .ExecuteUpdateAsync(u => u.SetProperty(c => c.Status, AppConnectionStatus.Revoked));
        }

        (await BodyAsync(await SendAsync(person, HttpMethod.Post, $"{Queue}/{second}/approve", new { }), HttpStatusCode.OK)).GetProperty("status").GetString()
            .Should().Be(PartnerOperationStatuses.NotExecuted);
        (await OperationAsync(second)).NotExecutedCode.Should().Be(PartnerPendingOperationService.AppUnavailableCode);
        (await ReceivableAsync(other)).PaidAmount.Should().Be(0m);
    }

    [Fact]
    public async Task Recusar_exige_motivo_avisa_o_parceiro_com_codigo_e_o_reenvio_devolve_rejected_sem_executar()
    {
        var (app, _, party, contract, person, _) = await LimitedAppAsync(10, 20_000m, 500m);
        var id = NewId("fat");
        (await SendAsync(app, HttpMethod.Put, Base + id, Title(party, contract, 800m))).StatusCode.Should().Be(HttpStatusCode.Created);
        var body = Title(party, contract, 800m, settlement: Paid(800m));
        var operationId = await PendingAsync(await SendAsync(app, HttpMethod.Put, Base + id, body), PartnerOperationReasons.SingleAmount);

        (await SendAsync(person, HttpMethod.Post, $"{Queue}/{operationId}/reject", new { code = "duplicate", note = " " })).StatusCode
            .Should().Be(HttpStatusCode.UnprocessableEntity, "motivo obrigatório");
        (await SendAsync(person, HttpMethod.Post, $"{Queue}/{operationId}/reject", new { code = "inventado", note = "Não reconheço" })).StatusCode
            .Should().Be(HttpStatusCode.UnprocessableEntity);
        (await BodyAsync(await SendAsync(person, HttpMethod.Post, $"{Queue}/{operationId}/reject", new { code = "duplicate", note = "Recebimento lançado à mão ontem" }),
            HttpStatusCode.OK)).GetProperty("status").GetString().Should().Be(PartnerOperationStatuses.Rejected);

        var read = await BodyAsync(await app.GetAsync(PendingRoute + operationId), HttpStatusCode.OK);
        (read.GetProperty("status").GetString(), read.GetProperty("rejectCode").GetString()).Should().Be(("rejected", "duplicate"));
        read.GetRawText().Should().NotContain("lançado à mão", "CA 9: o texto livre fica interno");
        var notice = (await OutboxPayloadsAsync("PartnerOperationDecided"))
            .Single(p => p.Contains(operationId.ToString(), StringComparison.Ordinal) && p.Contains(PartnerOperationNoticeTypes.Rejected, StringComparison.Ordinal));
        notice.Should().NotContain("lançado à mão");

        // CA 23: o mesmo corpo depois da recusa devolve a recusa, sem executar; recebimento diferente vai sempre para aprovação.
        var again = await BodyAsync(await SendAsync(app, HttpMethod.Put, Base + id, body), HttpStatusCode.OK);
        (again.GetProperty("result").GetString(), again.GetProperty("pendingOperationId").GetGuid()).Should().Be(("rejected", operationId));
        (await ReceivableAsync(id)).PaidAmount.Should().Be(0m);
        await LimitsAsync((await PartnerAsync(id)).ClientId, 10, 20_000m, 5_000m);
        await PendingAsync(await SendAsync(app, HttpMethod.Put, Base + id, Title(party, contract, 800m, settlement: PaidBy(800m, "boleto"))),
            PartnerOperationReasons.AfterRejection);
    }

    [Fact]
    public async Task Decisoes_concorrentes_sobre_a_mesma_operacao_a_segunda_recebe_409()
    {
        var (app, _, party, contract, person, _) = await LimitedAppAsync(10, 20_000m, 500m);
        var id = NewId("fat");
        (await SendAsync(app, HttpMethod.Put, Base + id, Title(party, contract, 800m))).StatusCode.Should().Be(HttpStatusCode.Created);
        var operationId = await PendingAsync(await SendAsync(app, HttpMethod.Put, Base + id, Title(party, contract, 800m, settlement: Paid(800m))),
            PartnerOperationReasons.SingleAmount);
        var other = await PersonAsync();

        var responses = await Task.WhenAll(
            SendAsync(person, HttpMethod.Post, $"{Queue}/{operationId}/approve", new { }),
            SendAsync(other, HttpMethod.Post, $"{Queue}/{operationId}/reject", new { code = "other", note = "Conferir com o cliente" }));
        responses.Count(r => r.StatusCode == HttpStatusCode.OK).Should().Be(1);
        responses.Count(r => r.StatusCode == HttpStatusCode.Conflict).Should().Be(1, "CA 25: a segunda decisão perde");
        var operation = await OperationAsync(operationId);
        var paid = (await ReceivableAsync(id)).PaidAmount;
        (operation.Status == PartnerOperationStatuses.Approved ? paid == 800m : paid == 0m).Should().BeTrue("a decisão que ganhou é a que vale");
    }

    [Fact]
    public async Task Limite_pela_tela_pede_a_acao_e_2FA_afrouxar_pede_aprovar_valores_ocultos_sem_financeiro_e_quem_mexeu_nao_aprova()
    {
        var (app, clientId, party, contract, person, _) = await LimitedAppAsync(10, 20_000m, 500m);
        var id = NewId("fat");
        (await SendAsync(app, HttpMethod.Put, Base + id, Title(party, contract, 800m))).StatusCode.Should().Be(HttpStatusCode.Created);
        var operationId = await PendingAsync(await SendAsync(app, HttpMethod.Put, Base + id, Title(party, contract, 800m, settlement: Paid(800m))),
            PartnerOperationReasons.SingleAmount);

        // CA 1 e 30: só partner_apps.view vê a quantidade e não os valores; não grava.
        var viewer = await UserWithAsync("partner_apps.view");
        var hidden = await BodyAsync(await viewer.GetAsync(LimitsRoute(clientId)), HttpStatusCode.OK);
        (hidden.GetProperty("dailyCount").GetInt32(), hidden.GetProperty("valuesHidden").GetBoolean(), hidden.GetProperty("canEdit").GetBoolean()).Should().Be((10, true, false));
        hidden.GetProperty("dailyAmount").ValueKind.Should().Be(JsonValueKind.Null);
        hidden.GetProperty("noHistoryMessage").GetString().Should().Be(PartnerLimitService.NoHistoryMessage, "CA 5");
        Code(await BodyAsync(await SendAsync(viewer, HttpMethod.Put, LimitsRoute(clientId), new { enabled = true, dailyCount = 5 }), HttpStatusCode.Forbidden))
            .Should().Be("forbidden");

        // CA 11: sem 2FA recente, 403 two_factor_required.
        Code(await BodyAsync(await SendAsync(await PersonAsync(recentTwoFactor: false), HttpMethod.Put, LimitsRoute(clientId),
            new { enabled = true, dailyCount = 5, dailyAmount = 20_000m, singleAmount = 500m }), HttpStatusCode.Forbidden)).Should().Be("two_factor_required");

        // CA 30: com set_limits e finance.view, mas sem finance.approve: apertar pode, afrouxar não.
        var setter = await UserWithAsync("partner_apps.view", "partner_apps.set_limits", "finance.view");
        (await SendAsync(setter, HttpMethod.Put, LimitsRoute(clientId), new { enabled = true, dailyCount = 8, dailyAmount = 20_000m, singleAmount = 500m }))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        (await BodyAsync(await SendAsync(setter, HttpMethod.Put, LimitsRoute(clientId), new { enabled = false, dailyCount = 8, dailyAmount = 20_000m, singleAmount = 500m }),
            HttpStatusCode.Forbidden)).GetProperty("detail").GetString().Should().Be(PartnerLimitService.LoosenForbiddenMessage);

        // CA 11: o Proprietário sobe o teto (com 2FA): grava auditoria antes/depois e avisa os Proprietários com o resumo.
        var raised = await BodyAsync(await SendAsync(person, HttpMethod.Put, LimitsRoute(clientId), new { enabled = true, dailyCount = 20, dailyAmount = 20_000m, singleAmount = 900m }),
            HttpStatusCode.OK);
        (raised.GetProperty("dailyCount").GetInt32(), raised.GetProperty("singleAmount").GetDecimal()).Should().Be((20, 900m));
        (await QueryAsync(db => db.Notifications.CountAsync(n => n.Type == PartnerReceivableService.LimitNotification && n.Title.Contains("de 8 baixas para 20 baixas por dia"))))
            .Should().BeGreaterThan(0);
        (await QueryAsync(db => db.AuditEntries.Where(a => a.Entity.Contains("PartnerAccountSettings")).Select(a => a.Changes).ToListAsync()))
            .Count(c => c is not null && c.Contains("imitDailyCount", StringComparison.Ordinal)).Should().BeGreaterThan(0);

        // D10: subir o teto não libera a operação já aguardando. D13: quem mexeu no teto nas últimas 24 h não decide as operações deste aplicativo.
        (await OperationAsync(operationId)).Status.Should().Be(PartnerOperationStatuses.Pending);
        (await BodyAsync(await SendAsync(person, HttpMethod.Post, $"{Queue}/{operationId}/approve", new { }), HttpStatusCode.Forbidden)).GetProperty("detail").GetString()
            .Should().Be(PartnerPendingOperationService.SegregationMessage);
        (await SendAsync(await PersonAsync(), HttpMethod.Post, $"{Queue}/{operationId}/approve", new { })).StatusCode.Should().Be(HttpStatusCode.OK);

        // CA 17: o aplicativo não tem rota para o teto.
        (await app.GetAsync(LimitsRoute(clientId))).StatusCode.Should().BeOneOf(HttpStatusCode.Forbidden, HttpStatusCode.NotFound, HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Teto_nasce_na_primeira_conexao_e_reconectar_mantem_limites_e_consumo()
    {
        var clientId = NewId("teto");
        var (app, _, connectionId) = await ConnectAppAsync(clientId, [], null, null);
        var (party, contract) = await PartyAndContractAsync(app);
        var person = await PersonAsync();
        await AccountKeyAsync(clientId, person);
        async Task ConnectedAsync()
        {
            await using var scope = await ScopeAsync();
            await scope.ServiceProvider.GetRequiredService<PartnerLimitConnectionConsumer>()
                .HandleAsync(new AppConnected(connectionId, Guid.NewGuid(), clientId, Guid.NewGuid(), null), CancellationToken.None);
        }

        await ConnectedAsync();
        (await QueryAsync(db => db.PartnerAccountSettings.AsNoTracking().SingleAsync(s => s.ClientId == clientId))).LimitDailyCount.Should().Be(10, "CA 6: nasce com o padrão");
        await LimitsAsync(clientId, 7, 7_000m, 1_000m);
        (await SendAsync(app, HttpMethod.Put, Base + NewId("fat"), Title(party, contract, 1000m, settlement: Paid()))).StatusCode.Should().Be(HttpStatusCode.Created);

        await ConnectedAsync();
        (await QueryAsync(db => db.PartnerAccountSettings.AsNoTracking().SingleAsync(s => s.ClientId == clientId))).LimitDailyCount.Should().Be(7, "B1: reconectar mantém");
        (await UsageAsync(clientId))!.Count.Should().Be(1, "e o consumo do dia");
    }

    [Fact]
    public async Task Operacao_aguardando_segura_o_aceite_do_fechamento_da_competencia()
    {
        var (app, _, party, contract, _, _) = await LimitedAppAsync(10, 20_000m, 500m);
        var id = NewId("fat");
        (await SendAsync(app, HttpMethod.Put, Base + id, Title(party, contract, 800m))).StatusCode.Should().Be(HttpStatusCode.Created);
        await PendingAsync(await SendAsync(app, HttpMethod.Put, Base + id, Title(party, contract, 800m, settlement: Paid(800m))), PartnerOperationReasons.SingleAmount);
        var partner = await PartnerAsync(id);
        await using var scope = await ScopeAsync();
        var db = scope.ServiceProvider.GetRequiredService<IFinanceDb>();
        (await PartnerClosingDecisionService.PendingOperationsAsync(db, partner.AppId, partner.Competence, CancellationToken.None)).Should().Be(1, "CA 28");
        PartnerClosingDecisionService.PendingOperationsMessage(1).Should().StartWith("1 operação do aplicativo aguardando aprovação");
    }

    [Fact]
    public async Task Depois_de_uma_recusa_reducao_e_cancelamento_de_outro_corpo_vao_sempre_para_aprovacao_mesmo_com_teto_livre()
    {
        // Revisão de segurança (M1): a recusa não se contorna mudando o corpo (valor da redução, texto do cancelamento) com o teto folgado.
        var (app, clientId, party, contract, person, _) = await LimitedAppAsync(10, 20_000m, 50m);
        var reduced = NewId("fat");
        (await SendAsync(app, HttpMethod.Put, Base + reduced, Title(party, contract, 800m))).StatusCode.Should().Be(HttpStatusCode.Created);
        var first = await PendingAsync(await SendAsync(app, HttpMethod.Put, Base + reduced, Title(party, contract, 700m)), PartnerOperationReasons.SingleAmount);
        (await SendAsync(person, HttpMethod.Post, $"{Queue}/{first}/reject", new { code = "other", note = "Conferir com o cliente" })).StatusCode.Should().Be(HttpStatusCode.OK);
        await LimitsAsync(clientId, 10, 20_000m, 5_000m);
        await PendingAsync(await SendAsync(app, HttpMethod.Put, Base + reduced, Title(party, contract, 600m)), PartnerOperationReasons.AfterRejection);
        (await ReceivableAsync(reduced)).Amount.Should().Be(800m, "o título não mudou");

        var cancelled = NewId("fat");
        (await SendAsync(app, HttpMethod.Put, Base + cancelled, Title(party, contract, 300m))).StatusCode.Should().Be(HttpStatusCode.Created);
        await LimitsAsync(clientId, 10, 20_000m, 100m);
        var cancelOp = await PendingAsync(await SendAsync(app, HttpMethod.Post, Base + cancelled + "/cancel", new { reason = "Duplicada" }), PartnerOperationReasons.SingleAmount);
        (await SendAsync(person, HttpMethod.Post, $"{Queue}/{cancelOp}/reject", new { code = "other", note = "Conferir com o cliente" })).StatusCode.Should().Be(HttpStatusCode.OK);
        await LimitsAsync(clientId, 10, 20_000m, 5_000m);
        await PendingAsync(await SendAsync(app, HttpMethod.Post, Base + cancelled + "/cancel", new { reason = "Desistência do cliente" }), PartnerOperationReasons.AfterRejection);
        (await ReceivableAsync(cancelled)).Status.Should().Be(ReceivableStatus.Open);
    }

    [Fact]
    public async Task Duas_gravacoes_do_teto_ao_mesmo_tempo_nao_se_atropelam_e_cada_uma_registra_o_antes_certo()
    {
        // Revisão de segurança (M2): a linha é travada; a segunda gravação enxerga o resultado da primeira como "antes".
        var (_, clientId, _, _, person, _) = await LimitedAppAsync(10, 20_000m, 5_000m);
        var other = await PersonAsync();
        var responses = await Task.WhenAll(
            SendAsync(person, HttpMethod.Put, LimitsRoute(clientId), new { enabled = true, dailyCount = 20, dailyAmount = 20_000m, singleAmount = 5_000m }),
            SendAsync(other, HttpMethod.Put, LimitsRoute(clientId), new { enabled = true, dailyCount = 30, dailyAmount = 20_000m, singleAmount = 5_000m }));
        responses.Should().OnlyContain(r => r.StatusCode == HttpStatusCode.OK || r.StatusCode == HttpStatusCode.Conflict);
        responses.Count(r => r.StatusCode == HttpStatusCode.OK).Should().BeGreaterThan(0);
        var changes = await QueryAsync(db => db.PartnerLimitChanges.AsNoTracking().Where(x => x.ClientId == clientId).Select(x => x.Summary).ToListAsync());
        changes.Count.Should().Be(responses.Count(r => r.StatusCode == HttpStatusCode.OK));
        changes.Count(x => x.Contains("de 10 baixas")).Should().Be(1, "só a primeira parte do valor original");
        if (changes.Count == 2)
        {
            changes.Single(x => !x.Contains("de 10 baixas")).Should().MatchRegex("de (20|30) baixas para (30|20) baixas");
        }
    }
}
