using BemAqui.BuildingBlocks.Messaging;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace BemAqui.BuildingBlocks.Tests;

/// <summary>Deadlock de 16/12/2026: pausa do dispatcher por tenant (roteiro da demonstração) e o 40P01 como falha transitória do handler.</summary>
public class OutboxHoldsTests
{
    [Fact]
    public void Pausa_aninhada_so_solta_na_ultima_e_nao_afeta_outro_tenant()
    {
        var holds = new OutboxHolds();
        var tenant = Guid.NewGuid();
        var outer = holds.Hold(tenant);
        var inner = holds.Hold(tenant);
        holds.IsHeld(Guid.NewGuid()).Should().BeFalse();
        inner.Dispose();
        inner.Dispose();
        holds.IsHeld(tenant).Should().BeTrue("o descarte repetido não solta a pausa de fora");
        outer.Dispose();
        holds.IsHeld(tenant).Should().BeFalse();
    }

    [Fact]
    public void Deadlock_e_conflito_otimista_sao_transitorios_e_o_resto_nao()
    {
        var deadlock = new PostgresException("deadlock detected", "ERROR", "ERROR", PostgresErrorCodes.DeadlockDetected);
        OutboxProcessor.IsTransient(deadlock).Should().BeTrue();
        OutboxProcessor.IsTransient(new DbUpdateException("x", deadlock)).Should().BeTrue();
        OutboxProcessor.IsTransient(new DbUpdateConcurrencyException("x")).Should().BeTrue();
        OutboxProcessor.IsTransient(new PostgresException("check", "ERROR", "ERROR", PostgresErrorCodes.CheckViolation)).Should().BeFalse();
        OutboxProcessor.IsTransient(new InvalidOperationException("Baixa da venda recusada")).Should().BeFalse();
    }
}
