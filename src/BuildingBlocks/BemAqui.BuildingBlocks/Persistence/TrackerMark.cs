using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;

namespace BemAqui.BuildingBlocks.Persistence;

/// <summary>
/// Marca o que o contexto rastreia antes de um comando que pode ser desfeito (rollback da transação ou do savepoint) e, no caminho de erro, devolve o
/// contexto ao estado da marca: tira do rastreamento tudo que entrou depois (entidades, eventos do outbox, linhas de auditoria) e recarrega do banco o que
/// já estava rastreado. Assim um <c>SaveChanges</c> seguinte no mesmo escopo não grava nada do comando desfeito (MKT-00i1, revisão de segurança).
/// </summary>
public sealed class TrackerMark
{
    private readonly ChangeTracker _tracker;
    private readonly HashSet<object> _before;

    private TrackerMark(ChangeTracker tracker)
    {
        _tracker = tracker;
        _before = tracker.Entries().Select(e => e.Entity).ToHashSet(ReferenceEqualityComparer.Instance);
    }

    /// <summary>Marca o estado atual. Quem chama não pode ter alteração pendente (ela seria gravada pelo comando).</summary>
    public static TrackerMark Take(ChangeTracker tracker)
    {
        ArgumentNullException.ThrowIfNull(tracker);
        if (tracker.HasChanges())
        {
            throw new InvalidOperationException("Chame sem alterações pendentes no contexto: o comando grava e pode desfazer o que estiver rastreado.");
        }

        return new TrackerMark(tracker);
    }

    /// <summary>Tira do rastreamento o que entrou depois da marca.</summary>
    public void DetachAdded()
    {
        foreach (var entry in _tracker.Entries().Where(e => !_before.Contains(e.Entity)).ToList())
        {
            entry.State = EntityState.Detached;
        }
    }

    /// <summary>Desfaz no contexto: tira o que entrou depois da marca e recarrega do banco o que já estava rastreado (pode ter sido alterado e gravado).</summary>
    public async Task UndoAsync(CancellationToken cancellationToken)
    {
        DetachAdded();
        foreach (var entry in _tracker.Entries().ToList())
        {
            await entry.ReloadAsync(cancellationToken);
        }
    }
}
