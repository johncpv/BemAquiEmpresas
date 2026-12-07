using BemAqui.BuildingBlocks.Persistence;
using FluentAssertions;

namespace BemAqui.BuildingBlocks.Tests;

/// <summary>MKT-00f: a fila de ações "logo antes do commit": uma por chave e transação, roda só a da transação que confirma, some no rollback.</summary>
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
        queue.TryAdd(null, key, _ => { ran.Add("sem"); return Task.CompletedTask; }).Should().BeTrue();

        queue.Discard(t2);
        await queue.RunAsync(t1);
        ran.Should().Equal("t1");
        discarded.Should().Equal("t2");

        queue.TryAdd(t1, key, _ => { ran.Add("t1-outra-vez"); return Task.CompletedTask; }).Should().BeTrue("depois de rodar, a chave volta a valer");
        queue.DiscardOthers(Guid.NewGuid());
        queue.Count.Should().Be(1, "só a sem transação fica");
        await queue.RunAsync(null);
        ran.Should().Equal("t1", "sem");
    }
}
