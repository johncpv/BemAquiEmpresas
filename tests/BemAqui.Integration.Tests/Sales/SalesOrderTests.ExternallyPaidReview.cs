using System.Net;
using System.Net.Http.Json;
using BemAqui.BuildingBlocks.Messaging;
using BemAqui.BuildingBlocks.Persistence.Auditing;
using BemAqui.Host.Persistence;
using BemAqui.Sales.Application;
using BemAqui.Sales.Contracts;
using BemAqui.Sales.Domain;
using BemAqui.SharedKernel;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Integration.Tests.Sales;

/// <summary>
/// MKT-00i1, achados da revisão de segurança: o caminho de erro não deixa nada no contexto de quem chama (pedido, eventos, auditoria), a gravação usa a transação
/// de quem chama, a reentrega já paga segue pelo MarkPaid, o hash cobre os campos de cabeçalho e o pedido de canal fica fora da expiração e do cancelamento da tela.
/// </summary>
public sealed partial class SalesOrderTests
{
    [Fact]
    public async Task Falha_no_pagamento_de_fora_deixa_o_pedido_aberto_e_nada_sujo_no_contexto_de_quem_chama()
    {
        var s = await SetupAsync();
        var (product, item) = await ProductAsync(s.Location, 5);
        var account = Guid.NewGuid();
        var open = await ImportExternalAsync(External(s, account, "6001", [new ExternallyPaidOrderLine(product, 1m, 50m)], paid: false));
        open.Value.Status.Should().Be(SalesOrderStatus.Open);
        var orderId = open.Value.OrderId!.Value;

        // Produto inativado entre a importação e o pagamento: a venda é recusada ("Produto inativo").
        await fixture.QueryAsync(db => db.Products.Where(p => p.Id == product).ExecuteUpdateAsync(u => u.SetProperty(p => p.IsActive, false)));
        await using (var scope = await fixture.ScopeAsync())
        {
            var db = scope.ServiceProvider.GetRequiredService<TenantDbContext>();
            var failed = await scope.ServiceProvider.GetRequiredService<IExternallyPaidOrders>().MarkPaidAsync(SalesOrderOrigin.Marketplace, Key(account, "6001"), "Integração canal-teste");
            failed.IsFailure.Should().BeTrue();
            db.ChangeTracker.HasChanges().Should().BeFalse("nada do comando desfeito fica para o próximo SaveChanges");
            db.ChangeTracker.Entries<SalesOrder>().Should().BeEmpty();
            db.ChangeTracker.Entries<OutboxMessage>().Should().BeEmpty();

            // O módulo de canais grava o erro no mesmo escopo: o pedido não vira "Pago" sem venda.
            await db.SaveChangesAsync();
        }

        var order = await OrderAsync(orderId);
        (order.Status, order.PaidAt).Should().Be((SalesOrderStatus.Open, (DateTimeOffset?)null));
        order.PaymentKind.Should().NotBe(SalesOrderPaymentKind.PaidExternally);
        (await fixture.QueryAsync(db => db.Sales.AsNoTracking().CountAsync(x => x.SourceId == orderId))).Should().Be(0);
        (await ReservedAsync(item, s.Location)).Should().Be(1m, "a reserva continua com o pedido aberto");

        // Na transação de quem chama: a falha desfaz só o savepoint; o que quem chama gravou antes continua.
        await using (var scope = await fixture.ScopeAsync())
        {
            var db = scope.ServiceProvider.GetRequiredService<TenantDbContext>();
            await using var transaction = await db.Database.BeginTransactionAsync();
            var failed = await scope.ServiceProvider.GetRequiredService<IExternallyPaidOrders>().MarkPaidAsync(SalesOrderOrigin.Marketplace, Key(account, "6001"), "Integração canal-teste");
            failed.IsFailure.Should().BeTrue();
            db.ChangeTracker.HasChanges().Should().BeFalse();
            await db.SaveChangesAsync();
            await transaction.CommitAsync();
        }

        (await OrderAsync(orderId)).Status.Should().Be(SalesOrderStatus.Open);

        // Reativado, o pagamento passa.
        await fixture.QueryAsync(db => db.Products.Where(p => p.Id == product).ExecuteUpdateAsync(u => u.SetProperty(p => p.IsActive, true)));
        (await MarkPaidExternalAsync(Key(account, "6001"))).Value.Status.Should().Be(SalesOrderStatus.Paid);
    }

    [Fact]
    public async Task Importacao_desfeita_nao_deixa_evento_nem_auditoria_orfaos_e_o_contrato_usa_a_transacao_de_quem_chama()
    {
        var s = await SetupAsync();
        var (product, _) = await ProductAsync(s.Location, 1);
        var account = Guid.NewGuid();
        var created = IntegrationEventRegistry.NameOf(typeof(OrderCreated));

        // Falta de saldo depois do primeiro SaveChanges (pedido, OrderCreated e auditoria já foram ao banco e voltaram): nada disso fica no contexto.
        await using (var scope = await fixture.ScopeAsync())
        {
            var db = scope.ServiceProvider.GetRequiredService<TenantDbContext>();
            var shortage = await scope.ServiceProvider.GetRequiredService<IExternallyPaidOrders>()
                .ImportAsync(External(s, account, "7001", [new ExternallyPaidOrderLine(product, 3m, 12345.67m)]));
            shortage.Value.Outcome.Should().Be(ExternallyPaidOrderOutcome.StockShortage);
            db.ChangeTracker.HasChanges().Should().BeFalse();
            db.ChangeTracker.Entries<OutboxMessage>().Should().BeEmpty();
            db.ChangeTracker.Entries<AuditEntry>().Should().BeEmpty();
            db.ChangeTracker.Entries<SalesOrder>().Should().BeEmpty();
            await db.SaveChangesAsync();
        }

        // Tipo filtrado no SQL; o conteúdo do jsonb, em memória.
        (await fixture.QueryAsync(db => db.OutboxMessages.AsNoTracking().Where(m => m.Type == created).Select(m => m.Payload).ToListAsync()))
            .Should().NotContain(p => p.Contains("12345.67", StringComparison.Ordinal), "o OrderCreated do pedido desfeito não é gravado depois");

        // Contexto com alteração pendente: o contrato recusa (gravaria o que é de quem chama).
        await using (var scope = await fixture.ScopeAsync())
        {
            var db = scope.ServiceProvider.GetRequiredService<TenantDbContext>();
            db.OutboxMessages.Add(new OutboxMessage { Type = "teste.pendente", Payload = "{}", OccurredAt = DateTimeOffset.UtcNow, NextAttemptAt = DateTimeOffset.UtcNow });
            var act = () => scope.ServiceProvider.GetRequiredService<IExternallyPaidOrders>().ImportAsync(External(s, account, "7002", [new ExternallyPaidOrderLine(product, 1m, 10m)]));
            await act.Should().ThrowAsync<InvalidOperationException>();
        }

        // Na transação de quem chama: quem chama desfaz, o pedido some junto.
        await using (var scope = await fixture.ScopeAsync())
        {
            var db = scope.ServiceProvider.GetRequiredService<TenantDbContext>();
            await using var transaction = await db.Database.BeginTransactionAsync();
            var imported = await scope.ServiceProvider.GetRequiredService<IExternallyPaidOrders>()
                .ImportAsync(External(s, account, "7003", [new ExternallyPaidOrderLine(product, 1m, 10m)]));
            imported.Value.Status.Should().Be(SalesOrderStatus.Paid);
            db.Database.CurrentTransaction.Should().BeSameAs(transaction, "o contrato não abre nem fecha a transação de quem chama");
            await transaction.RollbackAsync();
        }

        (await fixture.QueryAsync(db => db.SalesOrders.AsNoTracking().CountAsync(o => o.ExternalId == Key(account, "7003", TestSource)))).Should().Be(0);
    }

    [Fact]
    public async Task Reentrega_ja_paga_de_pedido_aberto_paga_e_o_hash_cobre_o_cabecalho()
    {
        var s = await SetupAsync();
        var (product, _) = await ProductAsync(s.Location, 5);
        var account = Guid.NewGuid();
        var unpaid = External(s, account, "8001", [new ExternallyPaidOrderLine(product, 1m, 40m)], paid: false) with { Note = "Primeira" };
        var open = await ImportExternalAsync(unpaid);
        open.Value.Status.Should().Be(SalesOrderStatus.Open);

        // A mesma reentrega (inclusive o prazo) não diverge; com outra observação ou outro número, diverge.
        (await ImportExternalAsync(unpaid)).Value.Diverged.Should().BeFalse();
        (await ImportExternalAsync(unpaid with { Note = "Outra" })).Value.Diverged.Should().BeTrue();
        (await ImportExternalAsync(unpaid with { ExternalNumber = "8001-b" })).Value.Diverged.Should().BeTrue();
        (await ImportExternalAsync(unpaid with { HoldUntil = unpaid.HoldUntil!.Value.AddHours(1) })).Value.Diverged.Should().BeTrue();

        // Chega de novo já pago: segue pelo MarkPaid (vira venda), sem marcar divergência só por ter sido pago.
        var paid = await ImportExternalAsync(unpaid with { Paid = true, HoldUntil = null });
        paid.IsSuccess.Should().BeTrue(paid.Error?.Message);
        (paid.Value.Status, paid.Value.Replayed, paid.Value.Diverged, paid.Value.OrderId).Should().Be((SalesOrderStatus.Paid, false, false, open.Value.OrderId));
        (await fixture.QueryAsync(db => db.Sales.AsNoTracking().CountAsync(x => x.SourceId == open.Value.OrderId))).Should().Be(1);
        (await ImportExternalAsync(unpaid with { Paid = true, HoldUntil = null })).Value.Replayed.Should().BeTrue();
    }

    [Fact]
    public async Task Pedido_de_canal_fica_fora_da_expiracao_a_tela_nao_cancela_e_entradas_de_cabecalho_sao_validadas()
    {
        var s = await SetupAsync();
        var (product, _) = await ProductAsync(s.Location, 5);
        var account = Guid.NewGuid();
        var open = await ImportExternalAsync(External(s, account, "9001", [new ExternallyPaidOrderLine(product, 1m, 30m)], paid: false));
        var orderId = open.Value.OrderId!.Value;

        // Baixa 5: prazo vencido não cancela o pedido de canal (a regra do prazo é da MKT-00i2).
        await fixture.QueryAsync(db => db.SalesOrders.Where(o => o.Id == orderId).ExecuteUpdateAsync(u => u.SetProperty(o => o.HoldUntil, (DateTimeOffset?)DateTimeOffset.UtcNow.AddMinutes(-5))));
        await using (var scope = await fixture.ScopeAsync())
        {
            await scope.ServiceProvider.GetRequiredService<SalesOrderService>().ExpireAsync();
        }

        (await OrderAsync(orderId)).Status.Should().Be(SalesOrderStatus.Open);

        // Baixa 6: a tela recusa o cancelamento; ele vem do canal (MKT-00k1).
        var detail = await Ok(await s.Owner.GetAsync($"{Orders}/{orderId}"));
        var cancel = await s.Owner.PostAsJsonAsync($"{Orders}/{orderId}/cancel", new { reason = "Cliente desistiu", version = Version(detail), refundedOutside = true });
        var refused = await Ok(cancel, HttpStatusCode.Conflict);
        refused.GetProperty("code").GetString().Should().Be(SalesOrderService.ExternalCancelCode);
        refused.GetProperty("detail").GetString().Should().Be("Este pedido veio de um canal de venda: o cancelamento vem do canal.");
        (await OrderAsync(orderId)).Status.Should().Be(SalesOrderStatus.Open);

        // Baixa 7: teto do preço, total maior que zero, chave sem caractere de controle e loja existente e ativa.
        var bad = new[]
        {
            External(s, account, "9002", [new ExternallyPaidOrderLine(product, 1m, 10_000_000m)]),
            External(s, account, "9003", [new ExternallyPaidOrderLine(product, 1m, 0m)]),
            External(s, account, "9004", [new ExternallyPaidOrderLine(product, 1m, 10m)], orderDiscount: 10m),
            External(s, account, "9005", [new ExternallyPaidOrderLine(product, 1m, 10m)]) with { ExternalKey = "canal-teste:9005\u0000" },
            External(s, account, "9006", [new ExternallyPaidOrderLine(product, 1m, 10m)]) with { StoreId = Guid.NewGuid() },
        };
        foreach (var input in bad)
        {
            (await ImportExternalAsync(input)).Error!.Type.Should().Be(ErrorType.Validation, input.ExternalKey);
        }
    }
}
