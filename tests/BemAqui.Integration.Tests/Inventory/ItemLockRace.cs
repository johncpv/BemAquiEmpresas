using BemAqui.Host.Persistence;
using BemAqui.Inventory.Contracts;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Integration.Tests.Inventory;

/// <summary>
/// Corrida determinística da ordem de trava (ADR 0023 §3, adendo de 16/12/2026): um "recebimento" trava o item, espera o outro fluxo ficar
/// bloqueado nele (<c>pg_blocking_pids</c>) e só então numera a MOV e grava. Se o outro fluxo tivesse numerado antes de travar o item, aqui o
/// PostgreSQL acusaria 40P01; com a ordem certa, ele espera o recebimento e segue depois do commit. O outro fluxo por HTTP precisa do host já
/// aquecido (um request antes): o primeiro request de um host novo monta as rotas e leva segundos, e a espera aqui não pode medir isso.
/// </summary>
internal static class ItemLockRace
{
    public static async Task<T> ReceiveWhileBlockedAsync<T>(Func<Task<AsyncServiceScope>> scopes, Guid item, Guid location, decimal quantity, decimal unitCost, Func<Task<T>> other)
    {
        await using var receipt = await scopes();
        var db = receipt.ServiceProvider.GetRequiredService<TenantDbContext>();
        await using var transaction = await db.Database.BeginTransactionAsync();
        await db.Database.SqlQuery<Guid>($"SELECT id AS \"Value\" FROM inventory.items WHERE id = {item} FOR UPDATE").ToListAsync();
        var pid = (await db.Database.SqlQuery<int>($"SELECT pg_backend_pid() AS \"Value\"").ToListAsync()).Single();

        var running = Task.Run(other);
        var blocked = false;
        for (var i = 0; i < 300 && !blocked && !running.IsCompleted; i++)
        {
            await using (var probe = await scopes())
            {
                var probeDb = probe.ServiceProvider.GetRequiredService<TenantDbContext>();
                blocked = (await probeDb.Database.SqlQuery<int>($"SELECT count(*)::int AS \"Value\" FROM pg_stat_activity WHERE {pid} = ANY(pg_blocking_pids(pid))").ToListAsync()).Single() > 0;
            }

            if (!blocked)
            {
                await Task.Delay(100);
            }
        }

        blocked.Should().BeTrue("o outro fluxo espera o item que o recebimento travou (situação do fluxo: {0})", running.Status);
        var posted = await receipt.ServiceProvider.GetRequiredService<IStockMovements>()
            .PostManyAsync([new StockPosting(StockMovementType.Receipt, item, location, null, quantity, unitCost, StockSources.GoodsReceipt, Guid.NewGuid())]);
        posted.IsSuccess.Should().BeTrue(posted.Error?.Message);
        await transaction.CommitAsync();
        return await running.WaitAsync(TimeSpan.FromSeconds(30));
    }
}
