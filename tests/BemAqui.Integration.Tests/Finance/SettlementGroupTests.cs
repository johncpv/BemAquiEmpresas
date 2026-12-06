using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BemAqui.BuildingBlocks.Time;
using BemAqui.Finance.Application;
using BemAqui.Finance.Contracts;
using BemAqui.Finance.Domain;
using BemAqui.Host.Persistence;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static BemAqui.Integration.Tests.Finance.BankIntegrationFixture;

namespace BemAqui.Integration.Tests.Finance;

/// <summary>
/// INT-14b, integração (Testcontainers): conciliação do lote de liquidação com o extrato, várias linhas ↔ um lançamento resumido. Sugestão com soma, quantidade e
/// diferença (CA 1), confirmação com a segregação da BNK-03b (CA 2), soma diferente só parcial e lote "Parcialmente conciliado" (CA 3), desfazer (CA 4), linha de fora
/// tirada do grupo (CA 5), "Conferido sem extrato" na conta de gateway (CA 6), concorrência, idempotência, linhas já conciliadas fora de outro grupo, isolamento por
/// conta e por empresa, e a carga de 500 linhas (CA 7).
/// </summary>
public class SettlementGroupTests(BankIntegrationFixture fixture) : IClassFixture<BankIntegrationFixture>
{
    private static readonly DateOnly Today = BusinessTime.Today(TimeProvider.System);
    private static readonly DateOnly Day = Today.AddDays(-2);

    private static string Account(Guid id) => $"/api/v1/finance/bank-accounts/{id}";

    private static string Range => $"?from={Today.AddDays(-20):yyyy-MM-dd}&to={Today:yyyy-MM-dd}";

    private static async Task<JsonElement> OkAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.OK, body);
        return JsonDocument.Parse(body).RootElement.Clone();
    }

    private static async Task<string?> CodeAsync(HttpResponseMessage response, HttpStatusCode status)
    {
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(status, body);
        return JsonDocument.Parse(body).RootElement.TryGetProperty("code", out var code) ? code.GetString() : null;
    }

    private Task<(Guid Id, HttpClient Client, string Stamp)> UserAsync(params string[] grants) =>
        fixture.ActorAsync(fixture.Tenancy.TenantA, HostA, owner: false, recentTwoFactor: false, grants);

    private async Task<(HttpClient Owner, Guid Account)> AccountAsync(BankAccountKind kind = BankAccountKind.Bank)
    {
        var (_, owner, _) = await fixture.ActorAsync(fixture.Tenancy.TenantA, HostA, owner: true, recentTwoFactor: true);
        var account = await BankAccountAsync(owner, "341");
        if (kind != BankAccountKind.Bank)
        {
            await DbAsync(async db =>
            {
                (await db.BankAccounts.SingleAsync(a => a.Id == account)).Kind = kind;
                return await db.SaveChangesAsync();
            });
        }

        return (owner, account);
    }

    private async Task<T> DbAsync<T>(Func<TenantDbContext, Task<T>> action)
    {
        await using var scope = await fixture.ScopeAsync(fixture.Tenancy.TenantA);
        return await action(scope.ServiceProvider.GetRequiredService<TenantDbContext>());
    }

    /// <summary>Lote de liquidação já recebido (como a INT-14a grava): uma linha por lançamento resumido. Devolve o lote e as transações, na ordem das linhas.</summary>
    private Task<(Guid Batch, List<Guid> Transactions)> BatchAsync(Guid account, params (string Type, decimal Effect, int Count)[] lines) => DbAsync(async db =>
    {
        var chart = await db.Accounts.AsNoTracking().Where(a => a.AcceptsEntries).Select(a => a.Id).FirstAsync();
        var now = DateTimeOffset.UtcNow;
        var batch = new SettlementBatch
        {
            AppId = Guid.CreateVersion7(), ClientId = "app-teste", AppName = "App de teste", ConnectionId = Guid.CreateVersion7(), ExternalId = "liq-" + Guid.NewGuid().ToString("N")[..10],
            AccountKey = "gateway", BankAccountId = account, Date = Day, LineCount = lines.Length, BodyHash = new string('0', 64), ReceivedAt = now,
        };
        db.SettlementBatches.Add(batch);
        var transactions = new List<Guid>();
        for (var i = 0; i < lines.Length; i++)
        {
            var (type, effect, count) = lines[i];
            var entry = new BankEntry
            {
                BankAccountId = account, Kind = effect > 0 ? BankEntryKind.OtherIn : BankEntryKind.OtherOut, Date = Day, Amount = effect, AccountId = chart,
                Reason = $"Liquidação App de teste: {SettlementBatchRules.Labels[type]} ({count} mov.)", CreatedAt = now,
            };
            BankMovementService.AddSettlementEntry(db, entry);
            db.SettlementBatchLines.Add(new SettlementBatchLine
            {
                BatchId = batch.Id, Revision = 1, Sequence = i + 1, Type = type, Amount = Math.Abs(effect), Effect = effect, Count = count, AccountId = chart, BankEntryId = entry.Id,
                Fingerprint = new string((char)('a' + i), 64), CreatedAt = now,
            });
            transactions.Add(entry.TransactionId!.Value);
        }

        await db.SaveChangesAsync();
        return (batch.Id, transactions);
    });

    /// <summary>Linhas do extrato no dia do lote (API, ou OFX de quem importou).</summary>
    private Task<List<Guid>> LinesAsync(Guid account, IEnumerable<decimal> amounts, StatementSource source = StatementSource.Api, Guid? importedBy = null, DateOnly? date = null) => DbAsync(async db =>
    {
        var list = amounts.ToList();
        var batch = new BankStatementBatch
        {
            BankAccountId = account, Source = source, Trigger = source == StatementSource.Ofx ? StatementTrigger.Upload : StatementTrigger.Manual, BankVerified = true, NewCount = list.Count,
            ImportedAt = DateTimeOffset.UtcNow, ImportedBy = importedBy,
        };
        db.BankStatementBatches.Add(batch);
        var rows = list.Select((amount, i) => new BankStatementLine
        {
            BankAccountId = account, BatchId = batch.Id, Date = date ?? Day, Amount = amount, Description = amount < 0 ? "PIX ENVIADO" : "PIX RECEBIDO", Kind = StatementLineKind.Pix,
            ExternalId = "x-" + Guid.NewGuid().ToString("N"), Source = source, BankVerified = true, Sequence = i, ImportedAt = DateTimeOffset.UtcNow,
        }).ToList();
        db.BankStatementLines.AddRange(rows);
        await db.SaveChangesAsync();
        return rows.Select(r => r.Id).ToList();
    });

    private static async Task<JsonElement> ViewAsync(HttpClient client, Guid account) => await OkAsync(await client.GetAsync(Account(account) + "/reconciliation" + Range));

    private static JsonElement GroupOf(JsonElement view, Guid transaction) =>
        view.GetProperty("groups").EnumerateArray().Single(g => g.GetProperty("transaction").GetProperty("id").GetGuid() == transaction);

    private static Task<HttpResponseMessage> ConfirmAsync(HttpClient client, Guid account, JsonElement group, IEnumerable<Guid> lines, bool partial = false)
    {
        var candidates = group.GetProperty("candidates").EnumerateArray().ToDictionary(c => c.GetProperty("id").GetGuid(), c => c.GetProperty("version").GetUInt32());
        return client.PostAsJsonAsync(Account(account) + "/reconciliations/settlement-group", new
        {
            transactionId = group.GetProperty("transaction").GetProperty("id").GetGuid(), transactionVersion = group.GetProperty("transaction").GetProperty("version").GetUInt32(),
            lines = lines.Select(id => new { id, version = candidates[id] }).ToArray(), partial,
        });
    }

    private static IEnumerable<Guid> Selected(JsonElement group) => group.GetProperty("selected").EnumerateArray().Select(s => s.GetGuid());

    private static async Task<string> BatchStatusAsync(HttpClient client, Guid batch) =>
        (await OkAsync(await client.GetAsync($"/api/v1/finance/settlement-batches/{batch}"))).GetProperty("batch").GetProperty("status").GetString()!;

    [Fact]
    public async Task Sugere_o_grupo_das_38_saidas_tira_o_fornecedor_e_concilia_o_lote()
    {
        var (owner, account) = await AccountAsync();
        var (_, editor, _) = await UserAsync("finance.view", "finance.edit");
        var (batch, txs) = await BatchAsync(account, ("repasse_terceiros", -3800m, 38), ("taxa_gateway", -12.40m, 1));
        var payouts = await LinesAsync(account, Enumerable.Repeat(-100m, 38));
        var supplier = (await LinesAsync(account, [-1234.56m]))[0];
        var fee = (await LinesAsync(account, [-12.40m]))[0];

        // CA 1: a sugestão com soma, quantidade e diferença; a linha do fornecedor fica entre as candidatas, fora da seleção (CA 5); a taxa vira par 1×1.
        var view = await ViewAsync(editor, account);
        var group = GroupOf(view, txs[0]);
        group.GetProperty("count").GetInt32().Should().Be(38);
        group.GetProperty("selectedCount").GetInt32().Should().Be(38);
        group.GetProperty("selectedSum").GetDecimal().Should().Be(-3800m);
        group.GetProperty("difference").GetDecimal().Should().Be(0m);
        group.GetProperty("exact").GetBoolean().Should().BeTrue();
        Selected(group).Should().BeEquivalentTo(payouts).And.NotContain(supplier);
        group.GetProperty("candidates").EnumerateArray().Select(c => c.GetProperty("id").GetGuid()).Should().Contain(supplier);
        view.GetProperty("pairs").EnumerateArray().Single().GetProperty("line").GetProperty("id").GetGuid().Should().Be(fee);
        view.GetProperty("bankOnly").EnumerateArray().Select(u => u.GetProperty("line").GetProperty("id").GetGuid()).Should().Equal(supplier);
        view.GetProperty("systemOnly").EnumerateArray().Select(u => u.GetProperty("transaction").GetProperty("id").GetGuid()).Should().NotContain(txs[0]);

        // Quem só vê não confirma (finance.edit na rota).
        var (_, viewer, _) = await UserAsync("finance.view");
        (await ConfirmAsync(viewer, account, group, payouts)).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // CA 2: confirmar liga as 38 linhas ao lançamento.
        var result = await OkAsync(await ConfirmAsync(editor, account, group, Selected(group)));
        result.GetProperty("complete").GetBoolean().Should().BeTrue();
        result.GetProperty("lines").GetInt32().Should().Be(38);

        var stored = await DbAsync(async db => new
        {
            Lines = await db.BankStatementLines.AsNoTracking().Where(l => payouts.Contains(l.Id)).ToListAsync(),
            Tx = await db.FinancialTransactions.AsNoTracking().SingleAsync(t => t.Id == txs[0]),
            Rec = await db.BankReconciliations.AsNoTracking().SingleAsync(r => r.BankAccountId == account),
            Links = await db.BankReconciliationLinks.AsNoTracking().CountAsync(k => k.TransactionId == txs[0]),
            Supplier = await db.BankStatementLines.AsNoTracking().SingleAsync(l => l.Id == supplier),
        });
        stored.Lines.Should().OnlyContain(l => l.Status == StatementLineStatus.Reconciled && l.MatchedTransactionId == txs[0]);
        stored.Tx.Reconciled.Should().BeTrue();
        stored.Rec.Kind.Should().Be(ReconciliationKind.SettlementGroup);
        stored.Rec.Partial.Should().BeFalse();
        stored.Rec.Difference.Should().Be(0m);
        stored.Links.Should().Be(38);
        stored.Supplier.Status.Should().Be(StatementLineStatus.Pending);

        // Uma linha de lançamento conciliada e a taxa pendente: "Parcialmente conciliado"; a taxa pelo par 1×1 fecha o lote.
        (await BatchStatusAsync(editor, batch)).Should().Be("PartiallyReconciled");
        var pair = (await ViewAsync(editor, account)).GetProperty("pairs").EnumerateArray().Single();
        (await editor.PostAsJsonAsync(Account(account) + "/reconciliations", new
        {
            lines = new[] { new { id = fee, version = pair.GetProperty("line").GetProperty("version").GetUInt32() } },
            transactions = new[] { new { id = txs[1], version = pair.GetProperty("transaction").GetProperty("version").GetUInt32() } }, accepted = true,
        })).StatusCode.Should().Be(HttpStatusCode.OK);
        (await BatchStatusAsync(owner, batch)).Should().Be("Reconciled");

        // Idempotência: a mesma confirmação de novo não grava outra conciliação.
        (await CodeAsync(await ConfirmAsync(editor, account, group, Selected(group)), HttpStatusCode.Conflict)).Should().BeOneOf("transaction_reconciled", "concurrency_conflict");
        (await DbAsync(db => db.BankReconciliations.CountAsync(r => r.BankAccountId == account && r.Kind == ReconciliationKind.SettlementGroup))).Should().Be(1);
    }

    [Fact]
    public async Task Soma_diferente_so_confirma_parcial_o_lote_fica_parcial_e_o_resto_completa_depois()
    {
        var (_, account) = await AccountAsync();
        var (_, editor, _) = await UserAsync("finance.view", "finance.edit");
        var (batch, txs) = await BatchAsync(account, ("repasse_terceiros", -3800m, 38));
        var first = await LinesAsync(account, Enumerable.Repeat(-100m, 37));

        var view = await ViewAsync(editor, account);
        var group = GroupOf(view, txs[0]);
        group.GetProperty("exact").GetBoolean().Should().BeFalse();
        group.GetProperty("difference").GetDecimal().Should().Be(-100m);

        // CA 3: sem "parcial", a soma diferente é recusada com a diferença; com "parcial", liga as 37 e o lançamento continua aberto.
        var refused = await ConfirmAsync(editor, account, group, first);
        (await CodeAsync(refused, HttpStatusCode.UnprocessableEntity)).Should().Be("reconciliation_sum_mismatch");
        var partial = await OkAsync(await ConfirmAsync(editor, account, group, first, partial: true));
        partial.GetProperty("complete").GetBoolean().Should().BeFalse();
        partial.GetProperty("remaining").GetDecimal().Should().Be(-100m);
        (await DbAsync(db => db.FinancialTransactions.AsNoTracking().SingleAsync(t => t.Id == txs[0]))).Reconciled.Should().BeFalse();
        (await BatchStatusAsync(editor, batch)).Should().Be("PartiallyReconciled");
        var detail = await OkAsync(await editor.GetAsync($"/api/v1/finance/settlement-batches/{batch}"));
        detail.GetProperty("lines")[0].GetProperty("partial").GetBoolean().Should().BeTrue();

        // O lançamento com grupo parcial não entra no par 1×1 nem na conciliação à mão (a soma contaria duas vezes).
        var late = await LinesAsync(account, [-100m, -3800m]);
        view = await ViewAsync(editor, account);
        view.GetProperty("pairs").EnumerateArray().Should().NotContain(p => p.GetProperty("transaction").GetProperty("id").GetGuid() == txs[0]);
        var manual = await editor.PostAsJsonAsync(Account(account) + "/reconciliations", new
        {
            lines = new[] { new { id = late[1], version = GroupOf(view, txs[0]).GetProperty("candidates").EnumerateArray().Single(c => c.GetProperty("id").GetGuid() == late[1]).GetProperty("version").GetUInt32() } },
            transactions = new[] { new { id = txs[0], version = GroupOf(view, txs[0]).GetProperty("transaction").GetProperty("version").GetUInt32() } },
        });
        (await CodeAsync(manual, HttpStatusCode.Conflict)).Should().Be("transaction_partially_reconciled");

        // O grupo agora pede só o que falta (R$ 100): a linha de R$ 3.800 passaria do lançamento e é recusada.
        group = GroupOf(view, txs[0]);
        group.GetProperty("alreadyLinked").GetDecimal().Should().Be(-3700m);
        group.GetProperty("remaining").GetDecimal().Should().Be(-100m);
        Selected(group).Should().Equal(late[0]);
        (await CodeAsync(await ConfirmAsync(editor, account, group, [late[1]], partial: true), HttpStatusCode.UnprocessableEntity)).Should().Be("group_exceeds_entry");

        // Linhas já conciliadas não entram em outro grupo: nem como candidatas, nem à força.
        group.GetProperty("candidates").EnumerateArray().Select(c => c.GetProperty("id").GetGuid()).Should().NotIntersectWith(first);
        var forced = await editor.PostAsJsonAsync(Account(account) + "/reconciliations/settlement-group", new
        {
            transactionId = txs[0], transactionVersion = group.GetProperty("transaction").GetProperty("version").GetUInt32(), lines = new[] { new { id = first[0], version = 0u } },
        });
        (await CodeAsync(forced, HttpStatusCode.Conflict)).Should().Be("bank_statement_line_not_pending");

        var done = await OkAsync(await ConfirmAsync(editor, account, group, [late[0]]));
        done.GetProperty("complete").GetBoolean().Should().BeTrue();
        (await DbAsync(db => db.FinancialTransactions.AsNoTracking().SingleAsync(t => t.Id == txs[0]))).Reconciled.Should().BeTrue();
        (await BatchStatusAsync(editor, batch)).Should().Be("Reconciled");

        // Desfazer o parcial anterior: o grupo que completou volta a parcial com o que falta agora (R$ 3.700), e o lote também.
        var firstId = partial.GetProperty("reconciliationId").GetGuid();
        var firstVersion = await DbAsync(db => db.BankReconciliations.AsNoTracking().Where(r => r.Id == firstId).Select(r => r.Version).SingleAsync());
        (await editor.PostAsJsonAsync(Account(account) + $"/reconciliations/{firstId}/undo", new { reason = "Parcial errado", version = firstVersion })).StatusCode.Should().Be(HttpStatusCode.OK);
        var lastId = done.GetProperty("reconciliationId").GetGuid();
        var last = await DbAsync(db => db.BankReconciliations.AsNoTracking().SingleAsync(r => r.Id == lastId));
        last.Partial.Should().BeTrue();
        last.Difference.Should().Be(-3700m);
        (await BatchStatusAsync(editor, batch)).Should().Be("PartiallyReconciled");
    }

    [Fact]
    public async Task Desfazer_o_grupo_volta_todas_as_linhas_a_pendente_e_o_lote_muda_de_situacao()
    {
        var (_, account) = await AccountAsync();
        var (_, editor, _) = await UserAsync("finance.view", "finance.edit");
        var (batch, txs) = await BatchAsync(account, ("repasse_terceiros", -500m, 5));
        var lines = await LinesAsync(account, Enumerable.Repeat(-100m, 5));
        var group = GroupOf(await ViewAsync(editor, account), txs[0]);
        var confirmed = await OkAsync(await ConfirmAsync(editor, account, group, Selected(group)));
        (await BatchStatusAsync(editor, batch)).Should().Be("Reconciled");

        // CA 4: o desfazer da BNK-03b, com motivo, solta todas as linhas e o lançamento, sem estornar nada.
        var id = confirmed.GetProperty("reconciliationId").GetGuid();
        var version = await DbAsync(db => db.BankReconciliations.AsNoTracking().Where(r => r.Id == id).Select(r => r.Version).SingleAsync());
        (await editor.PostAsJsonAsync(Account(account) + $"/reconciliations/{id}/undo", new { reason = "Linha errada no grupo", version })).StatusCode.Should().Be(HttpStatusCode.OK);

        var stored = await DbAsync(async db => new
        {
            Lines = await db.BankStatementLines.AsNoTracking().Where(l => lines.Contains(l.Id)).ToListAsync(),
            Tx = await db.FinancialTransactions.AsNoTracking().SingleAsync(t => t.Id == txs[0]),
            Rec = await db.BankReconciliations.AsNoTracking().SingleAsync(r => r.Id == id),
            Reversals = await db.FinancialTransactions.AsNoTracking().CountAsync(t => t.ReversesTransactionId == txs[0]),
        });
        stored.Lines.Should().OnlyContain(l => l.Status == StatementLineStatus.Pending && l.MatchedTransactionId == null);
        stored.Tx.Reconciled.Should().BeFalse();
        stored.Rec.UndoneAt.Should().NotBeNull();
        stored.Rec.UndoReason.Should().Be("Linha errada no grupo");
        stored.Reversals.Should().Be(0);
        (await BatchStatusAsync(editor, batch)).Should().Be("Received");

        // O grupo volta a ser sugerido.
        Selected(GroupOf(await ViewAsync(editor, account), txs[0])).Should().BeEquivalentTo(lines);

        // Auditoria: confirmar e desfazer ficam no histórico da conciliação.
        (await DbAsync(db => db.AuditEntries.AsNoTracking().CountAsync(a => a.Entity == nameof(BankReconciliation) && a.EntityId == id.ToString()))).Should().BeGreaterThanOrEqualTo(2);
    }

    [Fact]
    public async Task Quem_importou_o_OFX_nao_confirma_o_grupo_e_outra_pessoa_confirma()
    {
        var (_, account) = await AccountAsync();
        var (importerId, importer, _) = await UserAsync("finance.view", "finance.edit", "finance.approve");
        var (_, other, _) = await UserAsync("finance.view", "finance.edit");
        var (_, txs) = await BatchAsync(account, ("repasse_terceiros", -300m, 3));
        var lines = await LinesAsync(account, Enumerable.Repeat(-100m, 3), StatementSource.Ofx, importerId);

        var group = GroupOf(await ViewAsync(importer, account), txs[0]);
        group.GetProperty("blocked").GetBoolean().Should().BeTrue();
        group.GetProperty("blockedReason").GetString().Should().NotBeNullOrEmpty();
        (await CodeAsync(await ConfirmAsync(importer, account, group, lines), HttpStatusCode.Forbidden)).Should().Be("segregation_required");
        (await DbAsync(db => db.BankStatementLines.AsNoTracking().CountAsync(l => lines.Contains(l.Id) && l.Status == StatementLineStatus.Pending))).Should().Be(3);

        var otherGroup = GroupOf(await ViewAsync(other, account), txs[0]);
        otherGroup.GetProperty("blocked").GetBoolean().Should().BeFalse();
        (await ConfirmAsync(other, account, otherGroup, lines)).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Duas_confirmacoes_do_mesmo_grupo_ao_mesmo_tempo_so_uma_passa()
    {
        var (owner, account) = await AccountAsync();
        var (_, editor, _) = await UserAsync("finance.view", "finance.edit");
        var (_, txs) = await BatchAsync(account, ("repasse_terceiros", -400m, 4), ("repasse_terceiros", -900m, 3));
        var whole = await LinesAsync(account, Enumerable.Repeat(-100m, 4));
        var view = await ViewAsync(editor, account);

        // O mesmo grupo inteiro duas vezes.
        var group = GroupOf(view, txs[0]);
        var same = await Task.WhenAll(ConfirmAsync(owner, account, group, whole), ConfirmAsync(editor, account, group, whole));
        same.Count(r => r.StatusCode == HttpStatusCode.OK).Should().Be(1);
        same.Single(r => r.StatusCode != HttpStatusCode.OK).StatusCode.Should().Be(HttpStatusCode.Conflict);

        // Dois parciais com linhas diferentes no mesmo lançamento: o xmin do lançamento deixa passar só um (a soma nunca passa do lançamento).
        var parts = await LinesAsync(account, [-300m, -300m, -300m], date: Day);
        var second = GroupOf(await ViewAsync(editor, account), txs[1]);
        var disjoint = await Task.WhenAll(ConfirmAsync(owner, account, second, [parts[0]], partial: true), ConfirmAsync(editor, account, second, [parts[1]], partial: true));
        disjoint.Count(r => r.StatusCode == HttpStatusCode.OK).Should().Be(1);
        disjoint.Single(r => r.StatusCode != HttpStatusCode.OK).StatusCode.Should().Be(HttpStatusCode.Conflict);

        var links = await DbAsync(async db => await db.BankReconciliationLinks.AsNoTracking()
            .Join(db.BankReconciliations.AsNoTracking().Where(r => r.UndoneAt == null), k => k.ReconciliationId, r => r.Id, (k, _) => k)
            .Where(k => k.TransactionId == txs[1]).SumAsync(k => k.Amount));
        links.Should().Be(-300m, "só um dos parciais passou");
    }

    [Fact]
    public async Task Lancamento_de_outra_conta_de_fora_do_lote_ou_de_outra_empresa_e_recusado()
    {
        var (owner, account) = await AccountAsync();
        var (_, editor, _) = await UserAsync("finance.view", "finance.edit");
        var (_, other) = await AccountAsync();
        var (_, txs) = await BatchAsync(other, ("repasse_terceiros", -200m, 2));
        var lines = await LinesAsync(account, [-100m, -100m]);
        var view = await ViewAsync(editor, account);
        var line = view.GetProperty("bankOnly").EnumerateArray().First().GetProperty("line");

        // Transação de outra conta: 422 sem dizer de quem é (IDOR).
        var idor = await editor.PostAsJsonAsync(Account(account) + "/reconciliations/settlement-group", new
        {
            transactionId = txs[0], transactionVersion = 0u, lines = new[] { new { id = lines[0], version = line.GetProperty("version").GetUInt32() } },
        });
        (await CodeAsync(idor, HttpStatusCode.UnprocessableEntity)).Should().Be("validation");

        // Transação comum (não veio de lote): 422 not_settlement_entry.
        var plain = await DbAsync(async db =>
        {
            var tx = new FinancialTransaction { BankAccountId = account, Date = Day, Amount = -200m, Type = TransactionType.Payment, Description = "Pagamento", CreatedAt = DateTimeOffset.UtcNow };
            db.FinancialTransactions.Add(tx);
            await db.SaveChangesAsync();
            return tx.Id;
        });
        var notBatch = await editor.PostAsJsonAsync(Account(account) + "/reconciliations/settlement-group", new
        {
            transactionId = plain, transactionVersion = 0u, lines = new[] { new { id = lines[0], version = 0u } },
        });
        (await CodeAsync(notBatch, HttpStatusCode.UnprocessableEntity)).Should().Be("not_settlement_entry");

        // Outra empresa: a conta e o lançamento não existem lá (o banco é outro), e nada muda aqui.
        var (_, ownerB, _) = await fixture.ActorAsync(fixture.Tenancy.TenantB, HostB, owner: true, recentTwoFactor: true);
        (await ownerB.GetAsync(Account(account) + "/reconciliation" + Range)).StatusCode.Should().BeOneOf(HttpStatusCode.NotFound, HttpStatusCode.Forbidden);
        (await ownerB.PostAsJsonAsync(Account(other) + "/reconciliations/settlement-group", new
        {
            transactionId = txs[0], transactionVersion = 0u, lines = new[] { new { id = lines[0], version = 0u } },
        })).StatusCode.Should().BeOneOf(HttpStatusCode.NotFound, HttpStatusCode.Forbidden);
        (await DbAsync(db => db.BankStatementLines.AsNoTracking().CountAsync(l => lines.Contains(l.Id) && l.Status == StatementLineStatus.Pending))).Should().Be(2);
        (await owner.GetAsync(Account(account) + "/reconciliation" + Range)).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Conta_de_gateway_sem_extrato_e_conferida_por_quem_aprova_com_motivo()
    {
        var (_, gateway) = await AccountAsync(BankAccountKind.Gateway);
        var (_, bank) = await AccountAsync();
        var (_, editor, _) = await UserAsync("finance.view", "finance.edit");
        var (_, approver, _) = await UserAsync("finance.view", "finance.approve");
        var (batch, _) = await BatchAsync(gateway, ("recebimento", 1500m, 20));
        var (bankBatch, _) = await BatchAsync(bank, ("recebimento", 80m, 2));

        var row = (await OkAsync(await approver.GetAsync($"/api/v1/finance/settlement-batches/{batch}"))).GetProperty("batch");
        row.GetProperty("gatewayWithoutStatement").GetBoolean().Should().BeTrue();
        var version = row.GetProperty("version").GetUInt32();
        var url = $"/api/v1/finance/settlement-batches/{batch}/checked-without-statement";

        // CA 6: finance.approve e motivo.
        (await editor.PostAsJsonAsync(url, new { reason = "Conferido no painel do gateway", version })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await CodeAsync(await approver.PostAsJsonAsync(url, new { reason = " ", version }), HttpStatusCode.UnprocessableEntity)).Should().Be("validation");
        var checkedRow = await OkAsync(await approver.PostAsJsonAsync(url, new { reason = "Conferido no painel do gateway", version }));
        checkedRow.GetProperty("status").GetString().Should().Be("CheckedWithoutStatement");
        checkedRow.GetProperty("checkedWithoutStatementReason").GetString().Should().Be("Conferido no painel do gateway");
        (await CodeAsync(await approver.PostAsJsonAsync(url, new { reason = "De novo", version = checkedRow.GetProperty("version").GetUInt32() }), HttpStatusCode.Conflict))
            .Should().Be("settlement_batch_checked");

        // Auditoria da conferência.
        (await DbAsync(db => db.AuditEntries.AsNoTracking().CountAsync(a => a.Entity == nameof(SettlementBatch) && a.EntityId == batch.ToString()))).Should().BeGreaterThanOrEqualTo(1);

        // Desfazer volta a "Recebido".
        var undone = await OkAsync(await approver.PostAsJsonAsync(url + "/undo", new { version = checkedRow.GetProperty("version").GetUInt32() }));
        undone.GetProperty("status").GetString().Should().Be("Received");

        // Conta que não é de gateway: 422; gateway com extrato no dia: 409 (concilie pelo extrato).
        var bankRow = (await OkAsync(await approver.GetAsync($"/api/v1/finance/settlement-batches/{bankBatch}"))).GetProperty("batch");
        bankRow.GetProperty("gatewayWithoutStatement").GetBoolean().Should().BeFalse();
        (await CodeAsync(await approver.PostAsJsonAsync($"/api/v1/finance/settlement-batches/{bankBatch}/checked-without-statement",
            new { reason = "Teste", version = bankRow.GetProperty("version").GetUInt32() }), HttpStatusCode.UnprocessableEntity)).Should().Be("not_gateway_account");
        // Conferido de novo e, depois, chega o extrato do dia (R$ 300 a menos): a conferência deixa de valer e o lote volta a "Recebido".
        var again = await OkAsync(await approver.PostAsJsonAsync(url, new { reason = "Conferido no painel do gateway", version = undone.GetProperty("version").GetUInt32() }));
        again.GetProperty("status").GetString().Should().Be("CheckedWithoutStatement");
        await LinesAsync(gateway, [1200m]);
        var arrived = (await OkAsync(await approver.GetAsync($"/api/v1/finance/settlement-batches/{batch}"))).GetProperty("batch");
        arrived.GetProperty("status").GetString().Should().Be("Received");
        arrived.GetProperty("checkedWithoutStatementAt").ValueKind.Should().NotBe(JsonValueKind.Null);
        arrived.GetProperty("gatewayWithoutStatement").GetBoolean().Should().BeFalse();
        (await CodeAsync(await approver.PostAsJsonAsync(url + "/undo", new { version = arrived.GetProperty("version").GetUInt32() }), HttpStatusCode.OK)).Should().BeNull();
        (await CodeAsync(await approver.PostAsJsonAsync(url, new { reason = "Teste", version = arrived.GetProperty("version").GetUInt32() + 0 }), HttpStatusCode.Conflict))
            .Should().BeOneOf("statement_available", "concurrency_conflict");
    }

    [Fact]
    [Trait(LoadTest.Trait, LoadTest.Value)]
    public async Task Quinhentas_linhas_no_dia_a_sugestao_responde_em_menos_de_2_segundos()
    {
        var (_, account) = await AccountAsync();
        var (_, editor, _) = await UserAsync("finance.view", "finance.edit");
        var amounts = Enumerable.Range(0, 500).Select(i => -(10m + (i % 97) * 0.5m)).ToList();
        var (_, txs) = await BatchAsync(account, ("repasse_terceiros", amounts.Sum(), 500));
        await LinesAsync(account, amounts);
        await ViewAsync(editor, account); // aquece

        var watch = Stopwatch.StartNew();
        var view = await ViewAsync(editor, account);
        watch.Stop();

        watch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(2));
        GroupOf(view, txs[0]).GetProperty("selectedCount").GetInt32().Should().Be(500);
    }
}
