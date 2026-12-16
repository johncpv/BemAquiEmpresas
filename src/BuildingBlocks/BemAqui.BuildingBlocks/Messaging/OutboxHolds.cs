namespace BemAqui.BuildingBlocks.Messaging;

/// <summary>
/// Tenants cujo outbox o <see cref="OutboxDispatcher"/> deste processo deixa de lado por um tempo, porque outro dono entrega os eventos na hora certa.
/// Uso: o motor de roteiros da demonstração (DEMO-02), que processa o outbox do modelo dentro do quadro do dia, com a hora do roteiro; sem a pausa,
/// o dispatcher em segundo plano entregava o mesmo outbox ao mesmo tempo, com o relógio real, e a baixa das vendas do dia corria junto com o
/// recebimento do dia seguinte (deadlock de 16/12/2026). Contado por tenant: pausas aninhadas só soltam na última.
/// </summary>
public sealed class OutboxHolds
{
    private readonly Dictionary<Guid, int> held = [];
    private readonly Lock gate = new();

    /// <summary>Pausa o dispatcher para o tenant até o descarte do retorno.</summary>
    public IDisposable Hold(Guid tenantId)
    {
        lock (gate)
        {
            held[tenantId] = held.GetValueOrDefault(tenantId) + 1;
        }

        return new Release(this, tenantId);
    }

    public bool IsHeld(Guid tenantId)
    {
        lock (gate)
        {
            return held.ContainsKey(tenantId);
        }
    }

    private void Drop(Guid tenantId)
    {
        lock (gate)
        {
            if (held.TryGetValue(tenantId, out var count) && count > 1)
            {
                held[tenantId] = count - 1;
            }
            else
            {
                held.Remove(tenantId);
            }
        }
    }

    private sealed class Release(OutboxHolds owner, Guid tenantId) : IDisposable
    {
        private int disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) == 0)
            {
                owner.Drop(tenantId);
            }
        }
    }
}
