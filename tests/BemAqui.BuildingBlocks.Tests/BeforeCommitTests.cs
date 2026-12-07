using BemAqui.BuildingBlocks.Messaging;
using BemAqui.BuildingBlocks.Persistence;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.BuildingBlocks.Tests;

/// <summary>
/// MKT-00f: a fila de ações "logo antes do commit": uma por chave e transação, roda só a da transação que confirma, some no rollback; e o gancho
/// nunca grava mudança que o chamador não salvou, só as mensagens de outbox que as ações acrescentaram.
/// </summary>
public class BeforeCommitTests
{
    [Fact]
    public async Task Roda_so_a_da_transacao_uma_vez_por_chave_e_descarta_no_rollback()
    {
        var queue = new BeforeCommitActions();
        var ran = new List<string>();
        var discarded = new List<string>();
        var t1 = Guid.NewGuid();
        var t2 = Guid.NewGuid();
        var key = new object();

        queue.TryAdd(t1, key, _ => { ran.Add("t1"); return Task.CompletedTask; }, () => discarded.Add("t1")).Should().BeTrue();
        queue.TryAdd(t1, key, _ => { ran.Add("t1-de-novo"); return Task.CompletedTask; }).Should().BeFalse("mesma chave na mesma transação");
        queue.TryAdd(t2, key, _ => { ran.Add("t2"); return Task.CompletedTask; }, () => discarded.Add("t2")).Should().BeTrue();
        queue.HasPending(t1).Should().BeTrue();

        queue.Discard(t2);
        await queue.RunAsync(t1);
        ran.Should().Equal("t1");
        discarded.Should().Equal("t2");
        queue.HasPending(t1).Should().BeFalse();

        queue.TryAdd(t1, key, _ => { ran.Add("t1-outra-vez"); return Task.CompletedTask; }).Should().BeTrue("depois de rodar, a chave volta a valer");
        queue.DiscardOthers(Guid.NewGuid());
        queue.Count.Should().Be(0, "a ação de outra transação sai da fila no commit");
    }

    [Fact]
    public void Mudanca_pendente_do_chamador_nao_e_gravada_pelo_gancho()
    {
        using var db = new HookDb();
        db.Things.Add(new Thing { Name = "não salvo" });

        var act = () => BeforeCommitInterceptor.EnsureNoPendingChanges(db);

        act.Should().Throw<InvalidOperationException>().WithMessage("*mudanças não salvas antes do commit*Thing*");
    }

    [Fact]
    public void Depois_das_acoes_grava_so_outbox_novo_e_recusa_outra_entidade()
    {
        using var db = new HookDb();
        BeforeCommitInterceptor.EnsureNoPendingChanges(db);
        BeforeCommitInterceptor.OnlyOutboxAdded(db).Should().BeFalse("nada a gravar");

        db.Outbox.Add(new OutboxMessage { Type = "t", Payload = "{}" });
        BeforeCommitInterceptor.OnlyOutboxAdded(db).Should().BeTrue();

        db.Things.Add(new Thing { Name = "mudada pela ação" });
        var act = () => BeforeCommitInterceptor.OnlyOutboxAdded(db);
        act.Should().Throw<InvalidOperationException>().WithMessage("*só pode acrescentar mensagens de outbox*Thing*");
    }

    private sealed class Thing
    {
        public Guid Id { get; init; } = Guid.CreateVersion7();

        public required string Name { get; init; }
    }

    /// <summary>Contexto só para o rastreador de mudanças: nunca abre conexão.</summary>
    private sealed class HookDb : DbContext
    {
        public DbSet<Thing> Things => Set<Thing>();

        public DbSet<OutboxMessage> Outbox => Set<OutboxMessage>();

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder) =>
            optionsBuilder.UseNpgsql("Host=unused;Database=unused");
    }
}
