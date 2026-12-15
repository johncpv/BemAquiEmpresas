using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using BemAqui.BuildingBlocks.Identity;
using BemAqui.BuildingBlocks.Integration;
using BemAqui.BuildingBlocks.Modules;
using BemAqui.BuildingBlocks.Security;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.BuildingBlocks.Time;
using BemAqui.Commercial.Domain;
using BemAqui.Finance.Application;
using BemAqui.Finance.Application.PartnerSettlement;
using BemAqui.Finance.Contracts;
using BemAqui.Finance.Domain;
using BemAqui.Host.Persistence;
using BemAqui.Identity.Application;
using BemAqui.Identity.Application.ConnectedApps;
using BemAqui.Identity.Domain;
using BemAqui.Integration.Tests.Tenancy;
using BemAqui.Platform.Application.Modules;
using BemAqui.Platform.Application.PartnerApps;
using BemAqui.Platform.Domain;
using BemAqui.Platform.Infrastructure.Catalog;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Integration.Tests.Finance;

/// <summary>
/// INT-14a: lote de liquidação diário pela API dos aplicativos parceiros (<c>POST/GET /api/v1/integration/settlement-batches</c>, contrato <c>partner-finance-v1</c>), com
/// parceiro do catálogo de verdade, token gravado pelo hash e o mapa de contas (INT-13) gravado no banco. Prova o lançamento resumido por tipo (CA 1, 2d, 2e, 4), a recusa
/// sem gravar (CA 2, 2b, 3, 7), a substituição (CA 5), o 409 de conta e data, o isolamento entre aplicativos, a tela (CA 8) e o estorno à mão recusado.
/// </summary>
public class SettlementBatchTests(TenancyFixture tenancy) : IClassFixture<TenancyFixture>
{
    private const string HostA = "a.localhost";
    private const string Base = "/api/v1/integration/settlement-batches";
    private static int _code = 100;

    private static string Sha(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    private WebApplicationFactory<Program> Factory => tenancy.Shared("parceiros-liquidacao", b =>
    {
        b.UseSetting("Integrations:Conecta:StartUrl", "https://conecta.test/conectar");
        b.UseSetting("Integrations:Conecta:RedirectUris:0", "https://conecta.test/oauth/callback");
        b.UseSetting("Integrations:Conecta:ClientSecretHash", Sha("segredo-do-conecta"));
        b.UseSetting("Integrations:AppRateLimit:TokenPerMinute", "100000");
        b.UseSetting("Integrations:PartnerApps:StaleGrace", "00:00:00");
    });

    private static DateOnly Today => BusinessTime.Today(TimeProvider.System);

    private async Task<AsyncServiceScope> ScopeAsync()
    {
        var info = (await Factory.Services.GetRequiredService<ITenantDirectory>().FindAsync(tenancy.TenantA.Id))!;
        return await Factory.Services.GetRequiredService<ITenantScopeFactory>().CreateScopeAsync(info);
    }

    private async Task<T> DbAsync<T>(Func<TenantDbContext, Task<T>> action)
    {
        await using var scope = await ScopeAsync();
        return await action(scope.ServiceProvider.GetRequiredService<TenantDbContext>());
    }

    private async Task SetModulesAsync()
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        (await scope.ServiceProvider.GetRequiredService<TenantModuleService>().SaveAsync(tenancy.TenantA.Id,
            [new ModuleReleaseChange(ModuleCatalog.PartnerAppsCode, true), new ModuleReleaseChange("finance", true)], null, null)).IsSuccess.Should().BeTrue();
        Factory.Services.GetRequiredService<ITenantResolver>().Invalidate();
    }

    private async Task AddPartnerAsync(string clientId)
    {
        var app = new PartnerApp
        {
            ClientId = clientId, Name = "Parceiro " + clientId, StartUrl = "https://" + clientId + ".test/iniciar", RedirectUris = ["https://" + clientId + ".test/cb"],
            AllowedScopes = ["finance.view", "finance.create"], EventTypes = [], Status = PartnerAppStatus.Homologated, CreatedAt = DateTimeOffset.UtcNow,
            WebhookUrl = string.Empty, UpdatedAt = DateTimeOffset.UtcNow,
        };
        await using (var scope = Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CatalogDbContext>();
            db.PartnerApps.Add(app);
            db.PartnerAppSecrets.Add(new PartnerAppSecret { PartnerAppId = app.Id, Environment = PartnerAppEnvironment.Production, SecretHash = Sha(clientId + "-s"), CreatedAt = DateTimeOffset.UtcNow });
            db.TenantPartnerApps.Add(new TenantPartnerApp { TenantId = tenancy.TenantA.Id, PartnerAppId = app.Id, ReleasedAt = DateTimeOffset.UtcNow });
            await db.SaveChangesAsync();
        }

        await Factory.Services.GetRequiredService<IPartnerAppCatalog>().RefreshAsync();
        Factory.Services.GetRequiredService<ITenantResolver>().Invalidate();
    }

    private async Task<Guid> OwnerIdAsync()
    {
        var (id, _) = await tenancy.SeedUserAsync(tenancy.TenantA, "liq" + Guid.NewGuid().ToString("N")[..10] + "@teste.com");
        await using var scope = await ScopeAsync();
        var db = scope.ServiceProvider.GetRequiredService<IIdentityDb>();
        var groupId = await db.Groups.Where(g => g.SeedKey == Group.OwnerSeedKey).Select(g => g.Id).SingleAsync();
        db.UserGroups.Add(new UserGroup { UserId = id, GroupId = groupId });
        await db.SaveChangesAsync();
        await scope.ServiceProvider.GetRequiredService<IPermissionService>().BumpAsync([id]);
        return id;
    }

    private async Task<HttpClient> AppAsync(string clientId, params string[] scopes)
    {
        await SetModulesAsync();
        await AddPartnerAsync(clientId);
        var grantor = await OwnerIdAsync();
        var token = AppClaims.AccessPrefix + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
        var now = DateTimeOffset.UtcNow;
        await using var scope = await ScopeAsync();
        var db = scope.ServiceProvider.GetRequiredService<IIdentityDb>();
        var definition = scope.ServiceProvider.GetRequiredService<IAppDefinitions>().Find(clientId)!;
        var app = await scope.ServiceProvider.GetRequiredService<OAuthAuthorizeService>().EnsureAppAsync(definition, CancellationToken.None);
        var connection = AppConnection.Create(app.Id, grantor, scopes.Length == 0 ? ["finance.view", "finance.create"] : scopes, "Empresa de teste", now);
        db.AppConnections.Add(connection);
        db.AppTokens.Add(new AppToken
        {
            TokenHash = OpaqueToken.Hash(token), Kind = AppTokenKind.Access, ConnectionId = connection.Id, FamilyId = Guid.NewGuid(), CreatedAt = now, ExpiresAt = now + AppToken.AccessLifetime,
        });
        await db.SaveChangesAsync();
        var client = Factory.CreateClient();
        client.DefaultRequestHeaders.Host = HostA;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    /// <summary>Contas e mapa do aplicativo: conta do lote (gateway) e de destino (banco), uma conta Fora da DRE por tipo, adiantamento em passivo e o centro padrão.</summary>
    private sealed record Setup(string ClientId, Guid Gateway, Guid Bank, Guid Transit, Guid Advances, Guid DefaultCenter, Guid FeeCenter);

    private async Task<Setup> MapAsync(string clientId) => await DbAsync(async db =>
    {
        BankAccount Bank(string name) => new() { Name = name + " " + Guid.NewGuid().ToString("N")[..6], Kind = BankAccountKind.Cash, IsActive = true, CreatedAt = DateTimeOffset.UtcNow.AddDays(-60) };
        Account Plan(string name, AccountType type) => new() { Code = "9.7." + Interlocked.Increment(ref _code), Name = name, Type = type, DreGroup = DreGroup.OutsideDre, IsActive = true };
        CostCenter Center(string name) => new() { Code = "9.6." + Interlocked.Increment(ref _code), Name = name };
        var gateway = Bank("Gateway");
        var bank = Bank("Banco");
        var transit = Plan("Em trânsito", AccountType.Asset);
        var advances = Plan("Adiantamentos de clientes", AccountType.Liability);
        var center = Center("Operação do aplicativo");
        var feeCenter = Center("Taxas");
        db.BankAccounts.AddRange(gateway, bank);
        db.Accounts.AddRange(transit, advances);
        db.CostCenters.AddRange(center, feeCenter);
        foreach (var type in new[] { "recebimento", "repasse_terceiros", "ajuste" })
        {
            db.PartnerAccountRules.Add(new PartnerAccountRule { ClientId = clientId, Path = PartnerMapPath.Settlement, LineType = type, AccountId = transit.Id, UpdatedAt = DateTimeOffset.UtcNow });
        }

        db.PartnerAccountRules.Add(new PartnerAccountRule { ClientId = clientId, Path = PartnerMapPath.Settlement, LineType = "taxa_gateway", AccountId = transit.Id, CostCenterId = feeCenter.Id, UpdatedAt = DateTimeOffset.UtcNow });
        db.PartnerAccountRules.Add(new PartnerAccountRule { ClientId = clientId, Path = PartnerMapPath.Settlement, LineType = "adiantamento_cliente", AccountId = advances.Id, UpdatedAt = DateTimeOffset.UtcNow });
        db.PartnerAccountKeys.Add(new PartnerAccountKey { ClientId = clientId, AccountKey = "gateway", BankAccountId = gateway.Id, UpdatedAt = DateTimeOffset.UtcNow });
        db.PartnerAccountKeys.Add(new PartnerAccountKey { ClientId = clientId, AccountKey = "bank_main", BankAccountId = bank.Id, UpdatedAt = DateTimeOffset.UtcNow });
        db.PartnerAccountSettings.Add(new PartnerAccountSettings { ClientId = clientId, DefaultCostCenterId = center.Id, UpdatedAt = DateTimeOffset.UtcNow });
        await db.SaveChangesAsync();
        return new Setup(clientId, gateway.Id, bank.Id, transit.Id, advances.Id, center.Id, feeCenter.Id);
    });

    private static object Line(string type, decimal amount, int? count = null, string? memo = null, string? contract = null, string? counter = null, string[]? receivables = null) =>
        new { type, amount, count, memo, contractExternalId = contract, counterAccountKey = counter, receivableExternalIds = receivables };

    private static object Batch(string externalId, DateOnly date, object[] lines, (decimal In, decimal Out, decimal Net, int Lines)? totals = null)
    {
        var t = totals ?? Compute(lines);
        return new { externalId, accountKey = "gateway", date = date.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), lines, totals = new { @in = t.In, @out = t.Out, net = t.Net, lines = t.Lines } };
    }

    private static (decimal, decimal, decimal, int) Compute(object[] lines)
    {
        var items = lines.Select(l => JsonSerializer.SerializeToElement(l)).Select(e => (e.GetProperty("type").GetString()!, e.GetProperty("amount").GetDecimal())).ToList();
        return SettlementBatchRules.Totals(items);
    }

    private static Task<HttpResponseMessage> PostAsync(HttpClient client, object body)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, Base) { Content = JsonContent.Create(body) };
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        return client.SendAsync(request);
    }

    private static async Task<JsonElement> BodyAsync(HttpResponseMessage response, HttpStatusCode status)
    {
        var text = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(status, text);
        return JsonDocument.Parse(text).RootElement.Clone();
    }

    private static string Code(JsonElement problem) => problem.GetProperty("code").GetString()!;

    private static string NewApp() => "liq-" + Guid.NewGuid().ToString("N")[..8];

    [Fact]
    public async Task Cada_linha_vira_um_lancamento_resumido_na_conta_do_mapa()
    {
        var clientId = NewApp();
        var app = await AppAsync(clientId);
        var s = await MapAsync(clientId);
        var date = Today.AddDays(-1);
        object[] lines =
        [
            Line("recebimento", 1000m, 12), Line("repasse_terceiros", 380m, 38, "Bônus de campanha"), Line("taxa_gateway", 25.5m), Line("transferencia", 500m, counter: "bank_main"),
            Line("ajuste", -4.5m),
        ];

        var created = await BodyAsync(await PostAsync(app, Batch("liq:gateway:" + date.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), date, lines)), HttpStatusCode.Created);

        created.GetProperty("result").GetString().Should().Be("created");
        created.GetProperty("status").GetString().Should().Be("received");
        created.GetProperty("lines").GetArrayLength().Should().Be(5);
        var entries = await DbAsync(db => db.BankEntries.AsNoTracking().Where(e => e.BankAccountId == s.Gateway).OrderBy(e => e.Amount).ToListAsync());
        entries.Select(e => e.Amount).Should().Equal(-380m, -25.5m, -4.5m, 1000m);
        entries.Should().OnlyContain(e => e.Date == date && e.AccountId == s.Transit && e.ReversedAt == null && e.TransactionId != null);
        entries.Single(e => e.Amount == -380m).CostCenterId.Should().Be(s.DefaultCenter, "repasse sem contrato vai para o centro padrão do aplicativo (CA 2d)");
        entries.Single(e => e.Amount == -380m).Reason.Should().Contain("(38 mov.)").And.Contain("Bônus de campanha");
        entries.Single(e => e.Amount == -25.5m).CostCenterId.Should().Be(s.FeeCenter);
        var transactions = await DbAsync(db => db.FinancialTransactions.AsNoTracking().Where(t => t.BankAccountId == s.Gateway || t.BankAccountId == s.Bank).ToListAsync());
        transactions.Should().OnlyContain(t => !t.Reconciled && t.Date == date, "tudo pendente de conciliação (CA 1)");
        transactions.Where(t => t.TransferId != null).Select(t => (t.BankAccountId, t.Amount)).Should().BeEquivalentTo(new[] { (s.Gateway, -500m), (s.Bank, 500m) }, "transferência: sai do lote e entra no destino (CA 4)");
        transactions.Where(t => t.BankAccountId == s.Gateway).Sum(t => t.Amount).Should().Be(1000m - 380m - 25.5m - 500m - 4.5m);

        var read = await BodyAsync(await app.GetAsync(new Uri(Base + "/liq:gateway:" + date.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), UriKind.Relative)), HttpStatusCode.OK);
        read.GetProperty("totals").GetProperty("net").GetDecimal().Should().Be(90m);
        read.TryGetProperty("result", out _).Should().BeFalse();

        // Tela (CA 8).
        await using var scope = await ScopeAsync();
        var queries = scope.ServiceProvider.GetRequiredService<SettlementBatchQueries>();
        var list = await queries.ListAsync(s.Gateway, null, null, new BemAqui.BuildingBlocks.Paging.PageRequest());
        var row = list.Items.Should().ContainSingle().Subject;
        row.Status.Should().Be(SettlementBatchStatus.Received);
        var detail = (await queries.GetAsync(row.Id)).Value;
        detail.Lines.Should().HaveCount(5);
        detail.Lines.Single(l => l.Type == "transferencia").CounterAccountName.Should().StartWith("Banco");
        detail.Lines.Should().OnlyContain(l => !l.Changed && !l.Reconciled);
    }

    [Fact]
    public async Task Recusa_sem_gravar_totais_adiantamento_sem_contrato_titulo_e_periodo_fechado()
    {
        var clientId = NewApp();
        var app = await AppAsync(clientId);
        var s = await MapAsync(clientId);
        var date = Today.AddDays(-2);

        Code(await BodyAsync(await PostAsync(app, Batch("liq:a", date, [Line("recebimento", 10m)], (11m, 0m, 11m, 1))), HttpStatusCode.UnprocessableEntity)).Should().Be("totals_mismatch");
        Code(await BodyAsync(await PostAsync(app, Batch("liq:b", date, [Line("adiantamento_cliente", 10m)])), HttpStatusCode.UnprocessableEntity)).Should().Be("validation");
        Code(await BodyAsync(await PostAsync(app, Batch("liq:c", date, [Line("adiantamento_cliente", 10m, contract: "ctr-1")])), HttpStatusCode.UnprocessableEntity))
            .Should().Be("contract_not_found", "o aplicativo não enviou esse contrato");
        Code(await BodyAsync(await PostAsync(app, Batch("liq:d", date, [Line("recebimento", 10m, receivables: ["fat-1"])])), HttpStatusCode.UnprocessableEntity)).Should().Be("receivable_not_found");
        Code(await BodyAsync(await PostAsync(app, Batch("liq:e", Today.AddDays(1), [Line("recebimento", 10m)])), HttpStatusCode.UnprocessableEntity)).Should().Be("date_out_of_window");
        Code(await BodyAsync(await PostAsync(app, Batch("liq:f", date, [Line("repasse_terceiros", 10m, memo: "Pix 11 98888-7777")])), HttpStatusCode.UnprocessableEntity))
            .Should().Be("personal_data_not_allowed");
        var unknownKey = new { externalId = "liq:g", accountKey = "outra_conta", date = date.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), lines = new[] { Line("recebimento", 1m) }, totals = new { @in = 1m, @out = 0m, net = 1m, lines = 1 } };
        Code(await BodyAsync(await PostAsync(app, unknownKey), HttpStatusCode.UnprocessableEntity)).Should().Be("unknown_account_key");

        await DbAsync(async db =>
        {
            db.BankReconciliationClosings.Add(new BankReconciliationClosing { BankAccountId = s.Gateway, UntilDate = date, ClosedAt = DateTimeOffset.UtcNow });
            return await db.SaveChangesAsync();
        });
        Code(await BodyAsync(await PostAsync(app, Batch("liq:h", date, [Line("recebimento", 10m)])), HttpStatusCode.Conflict)).Should().Be("period_closed");

        (await DbAsync(db => db.SettlementBatches.CountAsync(b => b.ClientId == clientId))).Should().Be(0);
        (await DbAsync(db => db.BankEntries.CountAsync(e => e.BankAccountId == s.Gateway))).Should().Be(0, "nada grava (CA 2)");
    }

    [Fact]
    public async Task Reenvio_substitui_linha_igual_mantem_conciliacao_e_a_alterada_volta_a_pendente()
    {
        var clientId = NewApp();
        var app = await AppAsync(clientId);
        var s = await MapAsync(clientId);
        var date = Today.AddDays(-3);
        var id = "liq:gateway:subst";
        await BodyAsync(await PostAsync(app, Batch(id, date, [Line("recebimento", 300m, 3), Line("taxa_gateway", 9m)])), HttpStatusCode.Created);

        // As duas linhas conciliadas com o extrato (uma linha do extrato para cada).
        var (kept, changed) = await DbAsync(async db =>
        {
            var entries = await db.BankEntries.Where(e => e.BankAccountId == s.Gateway).ToListAsync();
            var statement = new BankStatementBatch { BankAccountId = s.Gateway, Source = StatementSource.Api, Trigger = StatementTrigger.Manual, NewCount = 2, ImportedAt = DateTimeOffset.UtcNow };
            db.BankStatementBatches.Add(statement);
            foreach (var (entry, i) in entries.Select((e, i) => (e, i)))
            {
                var tx = await db.FinancialTransactions.SingleAsync(t => t.Id == entry.TransactionId);
                var line = new BankStatementLine
                {
                    BankAccountId = s.Gateway, BatchId = statement.Id, Date = date, Amount = entry.Amount, Description = "Extrato", Kind = StatementLineKind.Other,
                    ExternalId = "x-" + Guid.NewGuid().ToString("N"), Source = StatementSource.Api, Sequence = i, ImportedAt = DateTimeOffset.UtcNow,
                };
                db.BankStatementLines.Add(line);
                var reconciliation = new BankReconciliation { BankAccountId = s.Gateway, Kind = ReconciliationKind.Manual, CreatedAt = DateTimeOffset.UtcNow };
                db.BankReconciliations.Add(reconciliation);
                db.BankReconciliationLinks.Add(new BankReconciliationLink { ReconciliationId = reconciliation.Id, StatementLineId = line.Id, TransactionId = tx.Id, Amount = tx.Amount });
                line.Reconcile(tx.Id);
                tx.MarkReconciled(line.Id);
            }

            await db.SaveChangesAsync();
            return (entries.Single(e => e.Amount == 300m).Id, entries.Single(e => e.Amount == -9m).Id);
        });

        var replaced = await BodyAsync(await PostAsync(app, Batch(id, date, [Line("recebimento", 300m, 3), Line("taxa_gateway", 9.9m)])), HttpStatusCode.OK);

        replaced.GetProperty("result").GetString().Should().Be("replaced");
        replaced.GetProperty("revision").GetInt32().Should().Be(2);
        replaced.GetProperty("replacedAt").ValueKind.Should().NotBe(JsonValueKind.Null);
        replaced.GetProperty("status").GetString().Should().Be("partially_reconciled");
        replaced.GetProperty("lines")[0].GetProperty("reconciled").GetBoolean().Should().BeTrue("linha igual continua conciliada");
        replaced.GetProperty("lines")[1].GetProperty("reconciled").GetBoolean().Should().BeFalse("linha alterada volta a pendente");

        var entries = await DbAsync(db => db.BankEntries.AsNoTracking().Where(e => e.BankAccountId == s.Gateway).ToListAsync());
        entries.Single(e => e.Id == kept).ReversedAt.Should().BeNull();
        var old = entries.Single(e => e.Id == changed);
        old.ReversedAt.Should().NotBeNull();
        entries.Should().ContainSingle(e => e.Amount == -9.9m && e.ReversedAt == null);
        var reversal = await DbAsync(db => db.FinancialTransactions.AsNoTracking().SingleAsync(t => t.BankEntryId == changed && t.ReversesTransactionId != null));
        (reversal.Amount, reversal.Date).Should().Be((9m, date), "estorno na data do lote");
        (await DbAsync(db => db.BankStatementLines.CountAsync(l => l.BankAccountId == s.Gateway && l.Status == StatementLineStatus.Pending))).Should().Be(1, "a linha do extrato da taxa voltou a pendente");
        (await DbAsync(db => db.SettlementBatchLines.CountAsync(l => l.SupersededAt != null && l.BatchId == db.SettlementBatches.Single(b => b.ExternalId == id && b.ClientId == clientId).Id)))
            .Should().Be(2, "a versão anterior fica guardada");

        // Reenvio idêntico não refaz nada.
        var same = await BodyAsync(await PostAsync(app, Batch(id, date, [Line("recebimento", 300m, 3), Line("taxa_gateway", 9.9m)])), HttpStatusCode.OK);
        same.GetProperty("result").GetString().Should().Be("unchanged");
        same.GetProperty("revision").GetInt32().Should().Be(2);

        // Tela: "Mudou" só na linha alterada.
        await using var scope = await ScopeAsync();
        var queries = scope.ServiceProvider.GetRequiredService<SettlementBatchQueries>();
        var batchId = (await queries.ListAsync(s.Gateway, null, null, new BemAqui.BuildingBlocks.Paging.PageRequest())).Items.Single().Id;
        var detail = (await queries.GetAsync(batchId)).Value;
        detail.Batch.ReplacedAt.Should().NotBeNull();
        detail.Lines.Select(l => (l.Type, l.Changed, l.Reconciled)).Should().Equal(("recebimento", false, true), ("taxa_gateway", true, false));

        // Estorno à mão do lançamento do lote: recusado, a correção é o reenvio.
        var movements = scope.ServiceProvider.GetRequiredService<BankMovementService>();
        var entry = await scope.ServiceProvider.GetRequiredService<IFinanceDb>().BankEntries.AsNoTracking().SingleAsync(e => e.Id == kept);
        (await movements.ReverseEntryAsync(kept, new ReasonInput("teste", entry.Version))).Error!.Code.Should().Be("settlement_batch_managed");
    }

    /// <summary>Concilia as transações com uma linha do extrato da conta (a soma delas), como a tela de conciliação faria.</summary>
    private async Task ReconcileAsync(Guid bankAccountId, DateOnly date, params Guid[] transactionIds) => await DbAsync(async db =>
    {
        var transactions = await db.FinancialTransactions.Where(t => transactionIds.Contains(t.Id)).ToListAsync();
        var statement = new BankStatementBatch { BankAccountId = bankAccountId, Source = StatementSource.Api, Trigger = StatementTrigger.Manual, NewCount = 1, ImportedAt = DateTimeOffset.UtcNow };
        db.BankStatementBatches.Add(statement);
        var line = new BankStatementLine
        {
            BankAccountId = bankAccountId, BatchId = statement.Id, Date = date, Amount = transactions.Sum(t => t.Amount), Description = "Extrato", Kind = StatementLineKind.Other,
            ExternalId = "x-" + Guid.NewGuid().ToString("N"), Source = StatementSource.Api, Sequence = 0, ImportedAt = DateTimeOffset.UtcNow,
        };
        db.BankStatementLines.Add(line);
        var reconciliation = new BankReconciliation { BankAccountId = bankAccountId, Kind = ReconciliationKind.Manual, CreatedAt = DateTimeOffset.UtcNow };
        db.BankReconciliations.Add(reconciliation);
        foreach (var tx in transactions)
        {
            db.BankReconciliationLinks.Add(new BankReconciliationLink { ReconciliationId = reconciliation.Id, StatementLineId = line.Id, TransactionId = tx.Id, Amount = tx.Amount });
            tx.MarkReconciled(line.Id);
        }

        line.Reconcile(transactions[0].Id);
        return await db.SaveChangesAsync();
    });

    [Fact]
    public async Task Substituir_lote_que_estorna_transferencia_para_conta_fechada_e_recusado_sem_gravar()
    {
        var clientId = NewApp();
        var app = await AppAsync(clientId);
        var s = await MapAsync(clientId);
        var date = Today.AddDays(-5);
        var id = "liq:gateway:fechada";
        await BodyAsync(await PostAsync(app, Batch(id, date, [Line("recebimento", 800m), Line("transferencia", 500m, counter: "bank_main")])), HttpStatusCode.Created);

        // A entrada da transferência na conta B (banco) conciliada, e a conciliação de B fechada até a data do lote.
        var incoming = await DbAsync(db => db.FinancialTransactions.AsNoTracking().SingleAsync(t => t.BankAccountId == s.Bank && t.TransferId != null));
        await ReconcileAsync(s.Bank, date, incoming.Id);
        await DbAsync(async db =>
        {
            db.BankReconciliationClosings.Add(new BankReconciliationClosing { BankAccountId = s.Bank, UntilDate = date, ClosedAt = DateTimeOffset.UtcNow });
            return await db.SaveChangesAsync();
        });

        // O reenvio sem a transferência só toca a conta do lote, mas estornaria a transferência e desfaria a conciliação em B: recusado.
        Code(await BodyAsync(await PostAsync(app, Batch(id, date, [Line("recebimento", 800m)])), HttpStatusCode.Conflict)).Should().Be("period_closed");

        var batch = await DbAsync(db => db.SettlementBatches.AsNoTracking().SingleAsync(b => b.ClientId == clientId && b.ExternalId == id));
        batch.Revision.Should().Be(1, "nada foi gravado");
        (await DbAsync(db => db.BankTransfers.AsNoTracking().SingleAsync(t => t.Id == incoming.TransferId))).ReversedAt.Should().BeNull();
        (await DbAsync(db => db.FinancialTransactions.AsNoTracking().SingleAsync(t => t.Id == incoming.Id))).Reconciled.Should().BeTrue();
        (await DbAsync(db => db.BankReconciliations.CountAsync(r => r.BankAccountId == s.Bank && r.UndoneAt == null))).Should().Be(1);
    }

    [Fact]
    public async Task Conciliacao_misturada_com_movimento_de_fora_do_lote_recusa_o_reenvio()
    {
        var clientId = NewApp();
        var app = await AppAsync(clientId);
        var s = await MapAsync(clientId);
        var date = Today.AddDays(-6);
        var id = "liq:gateway:misturada";
        await BodyAsync(await PostAsync(app, Batch(id, date, [Line("recebimento", 300m), Line("taxa_gateway", 9m)])), HttpStatusCode.Created);
        // Movimento de fora deste lote (o lote do dia seguinte) na mesma conta.
        await BodyAsync(await PostAsync(app, Batch("liq:gateway:outro-dia", date.AddDays(1), [Line("taxa_gateway", 1m)])), HttpStatusCode.Created);

        var fee = await DbAsync(db => db.FinancialTransactions.AsNoTracking().SingleAsync(t => t.BankAccountId == s.Gateway && t.Amount == -9m && t.ReversesTransactionId == null));
        var outside = await DbAsync(db => db.FinancialTransactions.AsNoTracking().SingleAsync(t => t.BankAccountId == s.Gateway && t.Amount == -1m && t.ReversesTransactionId == null));
        await ReconcileAsync(s.Gateway, date, fee.Id, outside.Id);

        Code(await BodyAsync(await PostAsync(app, Batch(id, date, [Line("recebimento", 300m), Line("taxa_gateway", 9.9m)])), HttpStatusCode.Conflict))
            .Should().Be("settlement_reconciliation_mixed");

        (await DbAsync(db => db.SettlementBatches.AsNoTracking().SingleAsync(b => b.ClientId == clientId && b.ExternalId == id))).Revision.Should().Be(1, "nada foi gravado");
        (await DbAsync(db => db.BankEntries.AsNoTracking().SingleAsync(e => e.TransactionId == fee.Id))).ReversedAt.Should().BeNull();
        (await DbAsync(db => db.FinancialTransactions.AsNoTracking().Where(t => t.Id == fee.Id || t.Id == outside.Id).ToListAsync())).Should().OnlyContain(t => t.Reconciled);

        // A conciliação só do lote é desfeita no reenvio (CA 5).
        var receipt = await DbAsync(db => db.FinancialTransactions.AsNoTracking().SingleAsync(t => t.BankAccountId == s.Gateway && t.Amount == 300m && t.ReversesTransactionId == null));
        await ReconcileAsync(s.Gateway, date, receipt.Id);
        var replaced = await BodyAsync(await PostAsync(app, Batch(id, date, [Line("recebimento", 310m), Line("taxa_gateway", 9m)])), HttpStatusCode.OK);
        replaced.GetProperty("result").GetString().Should().Be("replaced");
        (await DbAsync(db => db.FinancialTransactions.AsNoTracking().SingleAsync(t => t.Id == receipt.Id))).Reconciled.Should().BeFalse();
    }

    [Fact]
    public async Task Contrato_de_outro_aplicativo_com_o_mesmo_externalId_nao_e_achado()
    {
        var clientId = NewApp();
        var app = await AppAsync(clientId);
        await MapAsync(clientId);
        var date = Today.AddDays(-7);
        var appId = await DbAsync(db => db.ConnectedApps.Where(a => a.ClientId == clientId).Select(a => a.Id).SingleAsync());

        async Task<Guid> ContractAsync(Guid owner, string externalId, ContractStatus status = ContractStatus.Active) => await DbAsync(async db =>
        {
            var party = Guid.NewGuid();
            var contract = new Contract
            {
                Number = "CT-T" + Guid.NewGuid().ToString("N")[..10], PartyId = party, SignedAt = date.AddDays(-30), CreatedAt = DateTimeOffset.UtcNow, Status = status,
                ExternalOrigin = "Aplicativo de teste",
            };
            db.Contracts.Add(contract);
            db.ContractExternalRefs.Add(new ContractExternalRef
            {
                AppId = owner, ExternalId = externalId, ContractId = contract.Id, PartyId = party, ConnectionId = Guid.NewGuid(), StartsOn = date.AddDays(-30), CreatedAt = DateTimeOffset.UtcNow,
            });
            await db.SaveChangesAsync();
            return contract.Id;
        });

        // O mesmo externalId ligado a outro aplicativo: invisível (IDOR).
        await ContractAsync(Guid.NewGuid(), "ctr-compartilhado");
        Code(await BodyAsync(await PostAsync(app, Batch("liq:ctr:1", date, [Line("adiantamento_cliente", 10m, contract: "ctr-compartilhado")])), HttpStatusCode.UnprocessableEntity))
            .Should().Be("contract_not_found");

        // Contrato do próprio aplicativo, mas cancelado: também não serve.
        await ContractAsync(appId, "ctr-cancelado", ContractStatus.Cancelled);
        Code(await BodyAsync(await PostAsync(app, Batch("liq:ctr:2", date, [Line("adiantamento_cliente", 10m, contract: "ctr-cancelado")])), HttpStatusCode.UnprocessableEntity))
            .Should().Be("contract_not_found");

        // O do próprio aplicativo, ativo e vigente: a linha liga ao contrato dele.
        var own = await ContractAsync(appId, "ctr-compartilhado");
        await BodyAsync(await PostAsync(app, Batch("liq:ctr:3", date, [Line("adiantamento_cliente", 10m, contract: "ctr-compartilhado")])), HttpStatusCode.Created);
        (await DbAsync(db => db.SettlementBatchLines.AsNoTracking().SingleAsync(l => l.ContractExternalId == "ctr-compartilhado"))).ContractId.Should().Be(own);
    }

    [Fact]
    public async Task Outro_externalId_na_mesma_conta_e_data_e_lote_de_outro_aplicativo_nao_aparece()
    {
        var clientId = NewApp();
        var app = await AppAsync(clientId);
        await MapAsync(clientId);
        var date = Today.AddDays(-4);
        await BodyAsync(await PostAsync(app, Batch("liq:um", date, [Line("recebimento", 10m)])), HttpStatusCode.Created);

        Code(await BodyAsync(await PostAsync(app, Batch("liq:dois", date, [Line("recebimento", 10m)])), HttpStatusCode.Conflict)).Should().Be("settlement_batch_exists");
        Code(await BodyAsync(await PostAsync(app, Batch("liq:um", date.AddDays(-1), [Line("recebimento", 10m)])), HttpStatusCode.Conflict)).Should().Be("external_id_conflict");

        var otherId = NewApp();
        var other = await AppAsync(otherId);
        await MapAsync(otherId);
        (await other.GetAsync(new Uri(Base + "/liq:um", UriKind.Relative))).StatusCode.Should().Be(HttpStatusCode.NotFound, "lote de outro aplicativo responde 404 igual");
        await BodyAsync(await PostAsync(other, Batch("liq:um", date, [Line("recebimento", 20m)])), HttpStatusCode.Created);
        (await BodyAsync(await app.GetAsync(new Uri(Base + "/liq:um", UriKind.Relative)), HttpStatusCode.OK)).GetProperty("totals").GetProperty("in").GetDecimal().Should().Be(10m);
    }

    [Fact]
    public async Task Sem_finance_create_o_post_e_recusado()
    {
        var clientId = NewApp();
        var app = await AppAsync(clientId, "finance.view");
        await MapAsync(clientId);

        var problem = await BodyAsync(await PostAsync(app, Batch("liq:x", Today, [Line("recebimento", 1m)])), HttpStatusCode.Forbidden);
        Code(problem).Should().Be("insufficient_scope");
    }
    [Fact]
    public async Task Lote_em_competencia_com_fechamento_aceito_responde_period_closed_inclusive_o_reenvio_igual()
    {
        // INT-09b CA 4: a competência aceita trava os lotes do aplicativo (gravar, reenviar igual ou substituir); a de outro aplicativo não interfere.
        var clientId = NewApp();
        var app = await AppAsync(clientId);
        await MapAsync(clientId);
        var date = Today.AddDays(-1);
        var body = Batch("liq:trava:" + Guid.NewGuid().ToString("N")[..6], date, [Line("recebimento", 100m)]);
        (await PostAsync(app, body)).StatusCode.Should().Be(HttpStatusCode.Created);

        Guid appId;
        await using (var scope = await ScopeAsync())
        {
            appId = await scope.ServiceProvider.GetRequiredService<IIdentityDb>().ConnectedApps.Where(a => a.ClientId == clientId).Select(a => a.Id).SingleAsync();
        }

        var month = new DateOnly(date.Year, date.Month, 1);
        await DbAsync(async db =>
        {
            db.PartnerPeriodClosings.Add(new PartnerPeriodClosing
            {
                AppId = Guid.NewGuid(), ClientId = "outro", AppName = "Outro", ExternalId = "f-outro-" + Guid.NewGuid().ToString("N")[..6], Competence = month,
                Status = PartnerClosingStatus.Accepted, BodyHash = "x", ReceivedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow,
            });
            return await db.SaveChangesAsync();
        });
        (await PostAsync(app, Batch("liq:livre:" + Guid.NewGuid().ToString("N")[..6], date.AddDays(-1), [Line("recebimento", 10m)]))).StatusCode
            .Should().Be(HttpStatusCode.Created, "o fechamento de outro aplicativo não trava este");

        await DbAsync(async db =>
        {
            db.PartnerPeriodClosings.Add(new PartnerPeriodClosing
            {
                AppId = appId, ClientId = clientId, AppName = "Parceiro", ExternalId = "f-" + Guid.NewGuid().ToString("N")[..6], Competence = month,
                Status = PartnerClosingStatus.Accepted, BodyHash = "x", ReceivedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow,
            });
            return await db.SaveChangesAsync();
        });

        Code(await BodyAsync(await PostAsync(app, body), HttpStatusCode.Conflict)).Should().Be("period_closed", "nem o reenvio igual entra na competência aceita");
        Code(await BodyAsync(await PostAsync(app, Batch("liq:novo:" + Guid.NewGuid().ToString("N")[..6], date.AddDays(-2), [Line("recebimento", 5m)])), HttpStatusCode.Conflict))
            .Should().Be("period_closed");
    }
}
