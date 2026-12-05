using BemAqui.Marketplaces.Domain;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Marketplaces.Application.Queue;

/// <summary>
/// Eventos de saúde da integração (CA 19): o mesmo problema (conta, tipo e referência) soma <c>occurrences</c> na linha aberta numa escrita só
/// (<c>ON CONFLICT</c> no índice único parcial) e a linha fecha quando a causa some. Mensagem neutra, sem resposta do canal, token nem dado pessoal.
/// </summary>
public sealed class ChannelHealthService(IMarketplacesDb db, TimeProvider clock) : IChannelHealth
{
    public async Task RecordAsync(Guid accountId, string kind, string reference, HealthSeverity severity, string message, CancellationToken cancellationToken = default)
    {
        var now = clock.GetUtcNow();
        var id = Guid.CreateVersion7();
        var level = severity.ToString();
        var text = message.Length <= HealthEvent.MessageMax ? message : message[..HealthEvent.MessageMax];
        await db.Database.ExecuteSqlAsync(
            $@"INSERT INTO marketplaces.health_events (id, account_id, kind, reference, severity, message, occurrences, first_at, last_at)
               VALUES ({id}, {accountId}, {kind}, {reference}, {level}, {text}, 1, {now}, {now})
               ON CONFLICT (account_id, kind, reference) WHERE resolved_at IS NULL
               DO UPDATE SET occurrences = health_events.occurrences + 1, last_at = {now}, message = {text}, severity = {level}", cancellationToken);
    }

    public async Task ResolveAsync(Guid accountId, string kind, string reference, CancellationToken cancellationToken = default)
    {
        var now = clock.GetUtcNow();
        await db.Database.ExecuteSqlAsync(
            $"UPDATE marketplaces.health_events SET resolved_at = {now} WHERE account_id = {accountId} AND kind = {kind} AND reference = {reference} AND resolved_at IS NULL", cancellationToken);
    }
}
