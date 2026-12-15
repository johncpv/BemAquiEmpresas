using BemAqui.BuildingBlocks.Identity;
using BemAqui.BuildingBlocks.Messaging;
using BemAqui.BuildingBlocks.Paging;
using BemAqui.BuildingBlocks.Persistence;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.BuildingBlocks.Webhooks;

/// <summary>Evento recebido como o módulo dono o lê na tela dele (MKT-00c2 CA 20): o conteúdo só existe enquanto não passou o expurgo.</summary>
public sealed record ScopedWebhookEventRow(Guid Id, string EventType, DateTimeOffset ReceivedAt, WebhookEventStatus Status, string? LastError, byte[]? Payload);

/// <summary>
/// Leitura e "Processar de novo" de eventos de <b>um escopo</b> (MKT-00c2 CA 20): o módulo dono mostra os avisos de uma conta (o escopo do evento é a conta)
/// na tela dele, com as permissões dele, sem passar pelas telas de Configurações (que continuam exigindo <c>settings</c>). Quem chama já conferiu a
/// permissão e que o escopo é do tenant; aqui só se lê o banco do tenant do escopo atual, filtrando pelo provedor e pelo escopo (evento de outro escopo: 404).
/// </summary>
public sealed class ScopedWebhookEvents(BemAquiDbContext db, ICurrentUser currentUser, IEventPublisher publisher, TimeProvider clock)
{
    public async Task<PagedList<ScopedWebhookEventRow>> ListAsync(IReadOnlyCollection<string> providers, Guid scopeId, PageRequest page, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(providers);
        var codes = providers.ToList();
        return await db.WebhookEvents.AsNoTracking().Where(e => codes.Contains(e.Provider) && e.ScopeId == scopeId)
            .OrderByDescending(e => e.ReceivedAt).ThenByDescending(e => e.Id)
            .Select(e => new ScopedWebhookEventRow(e.Id, e.EventType, e.ReceivedAt, e.Status, e.LastError, e.Payload))
            .ToPagedListAsync(page, cancellationToken);
    }

    /// <summary>
    /// Quantos eventos chegaram a cada escopo desde <paramref name="since"/> (MKT-01b, "Números do dia"): o total e, à parte, os que têm o id da entrega começando
    /// por <paramref name="externalIdPrefix"/> (os recuperados por uma conferência). Só contagens; nenhum conteúdo sai.
    /// </summary>
    public async Task<IReadOnlyDictionary<Guid, (int Total, int WithPrefix)>> CountSinceAsync(
        IReadOnlyCollection<string> providers, IReadOnlyCollection<Guid> scopeIds, DateTimeOffset since, string externalIdPrefix, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(providers);
        ArgumentNullException.ThrowIfNull(scopeIds);
        var codes = providers.ToList();
        var ids = scopeIds.ToList();
        // LIKE com o prefixo escapado (o caractere de escape padrão do PostgreSQL é a barra invertida).
        var pattern = externalIdPrefix.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("%", "\\%", StringComparison.Ordinal).Replace("_", "\\_", StringComparison.Ordinal) + "%";
        var rows = await db.WebhookEvents.AsNoTracking().Where(e => codes.Contains(e.Provider) && ids.Contains(e.ScopeId) && e.ReceivedAt >= since)
            .GroupBy(e => e.ScopeId)
            .Select(g => new { g.Key, Total = g.Count(), WithPrefix = g.Count(e => EF.Functions.Like(e.ExternalId, pattern)) })
            .ToListAsync(cancellationToken);
        return rows.ToDictionary(r => r.Key, r => (r.Total, r.WithPrefix));
    }

    /// <summary>
    /// Põe de novo na fila o evento parado (<c>DeadLettered</c>) do escopo, com a auditoria do reprocessamento (a mesma da tela de Configurações). Outro escopo,
    /// outro provedor ou inexistente: 404; evento que não está parado: 409.
    /// </summary>
    public async Task<Result> ReprocessAsync(IReadOnlyCollection<string> providers, Guid scopeId, Guid id, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(providers);
        var codes = providers.ToList();
        var evt = await db.WebhookEvents.FirstOrDefaultAsync(e => e.Id == id && e.ScopeId == scopeId && codes.Contains(e.Provider), cancellationToken);
        if (evt is null)
        {
            return Error.NotFound(Error.Codes.NotFound, "Aviso não encontrado.");
        }

        if (evt.Status != WebhookEventStatus.DeadLettered)
        {
            return Error.Conflict("webhook_event_not_stalled", "O aviso não está parado: só o aviso parado pode ser processado de novo.");
        }

        var now = clock.GetUtcNow();
        db.AuditEntries.Add(WebhookAudit.Reprocessed(evt, currentUser.UserId, now));
        evt.Status = WebhookEventStatus.Received;
        evt.Attempts = 0;
        evt.LastError = null;
        evt.Requeues = 0;
        evt.LastQueuedAt = now;
        publisher.Publish(new WebhookReceived(evt.Id, evt.Provider));
        await db.SaveChangesAsync(cancellationToken); // xmin: dois "Processar de novo" ao mesmo tempo, o segundo dá 409
        return Result.Success();
    }
}
