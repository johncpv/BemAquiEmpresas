using BemAqui.Host.Persistence;
using BemAqui.Inventory.Contracts;
using BemAqui.Inventory.Domain;
using BemAqui.Sales.Application;
using BemAqui.Sales.Contracts;
using BemAqui.Sales.Domain;
using BemAqui.SharedKernel;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Integration.Tests.Sales;

/// <summary>
/// Deadlock de 16/12/2026 (modelo da demonstração do supermercado): o recebimento travava o item e esperava a numeração <c>MOV</c>; a baixa da venda
/// do caixa já tinha a <c>MOV</c> (saída do item com saldo) e esperava o item sem saldo, na FK de <c>stock_shortfalls</c>. Agora a baixa trava todos
/// os itens antes do primeiro movimento (ADR 0023 §3): ela espera o recebimento, nunca o contrário, e lê o disponível depois dele.
/// </summary>
public partial class SalesTests
{
    /// <summary>
    /// Ingere a venda do caixa e marca os eventos dela como entregues na mesma transação: o dispatcher do host de teste não baixa a venda, e o teste
    /// chama o consumidor do estoque na hora que quer.
    /// </summary>
    private async Task HoldSaleAsync(SaleIngestionRequest request)
    {
        var marked = 0;
        (await IngestAsync(request, async db =>
        {
            var id = request.SaleId.ToString();
            foreach (var message in (await db.OutboxMessages.Where(m => m.ProcessedAt == null).ToListAsync()).Where(m => m.Payload.Contains(id, StringComparison.Ordinal)))
            {
                message.ProcessedAt = DateTimeOffset.UtcNow;
                marked++;
            }

            await db.SaveChangesAsync();
        })).IsSuccess.Should().BeTrue();
        marked.Should().BeGreaterThan(0, "a venda publica SaleCompleted no outbox");
    }

    /// <summary>A baixa da venda como o outbox faz: transação própria, commit no fim.</summary>
    private async Task PostSaleStockAsync(SaleIngestionRequest request, decimal total)
    {
        await using var scope = await ScopeAsync();
        var db = scope.ServiceProvider.GetRequiredService<TenantDbContext>();
        await using var transaction = await db.Database.BeginTransactionAsync();
        await scope.ServiceProvider.GetRequiredService<SaleStockConsumer>()
            .HandleAsync(new SaleCompleted(request.SaleId, request.Number, SaleChannel.Pos, null, request.CashSessionId, DateOnly.FromDateTime(request.CompletedAt.UtcDateTime), total, DateTimeOffset.UtcNow), default);
        await transaction.CommitAsync();
    }

    /// <summary>Entrada de compra pelo motor, como o recebimento (CMP-04) lança: <c>PostManyAsync</c> trava os itens e numera.</summary>
    private static Task<Result<IReadOnlyList<StockMovementResult>>> ReceiveAsync(IServiceProvider services, Guid item, Guid location, decimal quantity, decimal cost) =>
        services.GetRequiredService<IStockMovements>().PostManyAsync([new StockPosting(StockMovementType.Receipt, item, location, null, quantity, cost, StockSources.GoodsReceipt, Guid.NewGuid())]);

    private async Task<decimal> IssuedAsync(Guid saleId, Guid item) =>
        -await WithDbAsync(db => db.StockMovements.Where(m => m.SourceType == StockSources.Sale && m.SourceId == saleId && m.ItemId == item).SumAsync(m => m.Quantity));

    private async Task<decimal> OpenShortfallAsync(Guid saleId, Guid item) =>
        await WithDbAsync(db => db.StockShortfalls.Where(s => s.SourceType == StockSources.Sale && s.SourceId == saleId && s.ItemId == item && s.Status == StockShortfallStatus.Open)
            .SumAsync(s => s.Quantity));

    [Fact]
    public async Task Baixa_da_venda_com_falta_espera_o_recebimento_que_tem_o_item_sem_deadlock()
    {
        var (_, owner) = await OwnerAsync();
        var methods = await MethodsAsync(owner);
        var location = await LocationAsync();
        var withStock = await ProductAsync(location, 5, 2.5m);
        var empty = await ProductAsync();
        var request = Register(Today.AddDays(-35), location, [Line(withStock, 1, 10m), Line(empty, 3, 10m)], [Paid(methods.Cash, 40m)]);
        await HoldSaleAsync(request);

        // 1) O recebimento trava o item sem saldo, como o motor faz antes de numerar, e segura a transação.
        await using var receipt = await ScopeAsync();
        var receiptDb = receipt.ServiceProvider.GetRequiredService<TenantDbContext>();
        await using var receiptTransaction = await receiptDb.Database.BeginTransactionAsync();
        var emptyItem = ItemOf(empty);
        await receiptDb.Database.SqlQuery<Guid>($"SELECT id AS \"Value\" FROM inventory.items WHERE id = {emptyItem} FOR UPDATE").ToListAsync();
        var receiptPid = (await receiptDb.Database.SqlQuery<int>($"SELECT pg_backend_pid() AS \"Value\"").ToListAsync()).Single();

        // 2) A baixa da venda começa e fica esperando o recebimento. Na ordem antiga ela já tinha lançado a saída do item com saldo (e presa a MOV).
        var sale = Task.Run(() => PostSaleStockAsync(request, 40m));
        var blocked = false;
        for (var i = 0; i < 100 && !blocked && !sale.IsCompleted; i++)
        {
            blocked = await WithDbAsync(async db =>
                (await db.Database.SqlQuery<int>($"SELECT count(*)::int AS \"Value\" FROM pg_stat_activity WHERE {receiptPid} = ANY(pg_blocking_pids(pid))").ToListAsync()).Single() > 0);
            if (!blocked)
            {
                await Task.Delay(100);
            }
        }

        blocked.Should().BeTrue("a baixa espera o item que o recebimento travou");

        // 3) O recebimento numera e grava. Na ordem antiga, aqui o PostgreSQL acusava 40P01 (cada um esperando o outro).
        var posted = await ReceiveAsync(receipt.ServiceProvider, emptyItem, location, 2m, 3m);
        posted.IsSuccess.Should().BeTrue();
        await receiptTransaction.CommitAsync();
        await sale.WaitAsync(TimeSpan.FromSeconds(30));

        // A baixa leu o disponível depois do recebimento: saem as 2 recebidas e só 1 fica em falta; o item com saldo baixa 1.
        (await OnHandAsync(withStock, location)).Should().Be(4m);
        (await OnHandAsync(empty, location)).Should().Be(0m);
        (await IssuedAsync(request.SaleId, emptyItem)).Should().Be(2m);
        (await OpenShortfallAsync(request.SaleId, emptyItem)).Should().Be(1m);
        (await WithDbAsync(db => db.Sales.Where(s => s.Id == request.SaleId).Select(s => s.StockStatus).SingleAsync())).Should().Be(SaleStockStatus.Shortfall);
        // As pernas de um documento dividem o número (PostManyAsync); documentos diferentes nunca.
        var saleNumbers = await WithDbAsync(db => db.StockMovements.Where(m => m.SourceId == request.SaleId).Select(m => m.Number).Distinct().ToListAsync());
        saleNumbers.Should().ContainSingle().Which.Should().NotBe(posted.Value[0].Number, "a numeração MOV não repete entre documentos");
    }

    [Fact]
    public async Task Recebimento_e_baixa_da_venda_com_falta_em_paralelo_no_mesmo_item_nunca_travam_e_fecham_o_saldo()
    {
        var (_, owner) = await OwnerAsync();
        var methods = await MethodsAsync(owner);
        var location = await LocationAsync();
        for (var round = 0; round < 12; round++)
        {
            var withStock = await ProductAsync(location, 5, 2.5m);
            var empty = await ProductAsync();
            var request = Register(Today.AddDays(-36 - round), location, [Line(withStock, 1, 10m), Line(empty, 3, 10m)], [Paid(methods.Cash, 40m)]);
            await HoldSaleAsync(request);
            var emptyItem = ItemOf(empty);

            using var start = new SemaphoreSlim(0, 2);
            var sale = Task.Run(async () =>
            {
                await start.WaitAsync();
                await PostSaleStockAsync(request, 40m);
            });
            var receipt = Task.Run(async () =>
            {
                await start.WaitAsync();
                await using var scope = await ScopeAsync();
                var db = scope.ServiceProvider.GetRequiredService<TenantDbContext>();
                await using var transaction = await db.Database.BeginTransactionAsync();
                (await ReceiveAsync(scope.ServiceProvider, emptyItem, location, 2m, 3m)).IsSuccess.Should().BeTrue();
                await transaction.CommitAsync();
            });
            start.Release(2);
            await Task.WhenAll(sale, receipt).WaitAsync(TimeSpan.FromSeconds(60));

            // Qualquer que seja a ordem: o vendido = o que saiu + a falta aberta, e o saldo = o recebido − o que saiu (nunca negativo).
            var issued = await IssuedAsync(request.SaleId, emptyItem);
            (issued + await OpenShortfallAsync(request.SaleId, emptyItem)).Should().Be(3m, "rodada {0}", round);
            (await OnHandAsync(empty, location)).Should().Be(2m - issued, "rodada {0}", round);
            issued.Should().BeOneOf([0m, 2m], "a baixa vê o recebimento inteiro ou nada dele");
            (await OnHandAsync(withStock, location)).Should().Be(4m);
        }
    }
}
