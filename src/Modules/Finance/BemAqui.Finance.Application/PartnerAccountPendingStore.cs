using BemAqui.Finance.Domain;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Finance.Application;

/// <summary>
/// Registro das chaves que o aplicativo enviou sem mapa (INT-13 CA 3 e 6b). Grava por SQL próprio, fora do rastreador do contexto: uma resolução recusada
/// (422) nunca pode levar junto, por um <c>SaveChanges</c>, o que o chamador deixou pendente. Cada chave é um upsert (<c>ON CONFLICT DO UPDATE</c>), sem
/// corrida nem 500; a pendência não é auditável (sem valor, sem dado pessoal). Teto de <see cref="MaxPerApp"/> por aplicativo: acima dele só atualiza o
/// <c>last_seen_at</c> das que já existem.
/// </summary>
public sealed class PartnerAccountPendingStore(IFinanceDb db, TimeProvider clock)
{
    public const int MaxPerApp = 200;

    public async Task RecordAsync(string clientId, IReadOnlyCollection<(string Kind, string Path, string Type, string Category, string Key)> items, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        foreach (var (kind, path, type, category, key) in items.Distinct())
        {
            var updated = await db.Database.ExecuteSqlInterpolatedAsync(
                $"""
                UPDATE finance.partner_account_pending SET last_seen_at = {now}
                WHERE client_id = {clientId} AND kind = {kind} AND path = {path} AND line_type = {type} AND category = {category} AND account_key = {key}
                """, cancellationToken);
            if (updated > 0)
            {
                continue;
            }

            var id = Guid.CreateVersion7();
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"""
                INSERT INTO finance.partner_account_pending (id, client_id, kind, path, line_type, category, account_key, first_seen_at, last_seen_at)
                SELECT {id}, {clientId}, {kind}, {path}, {type}, {category}, {key}, {now}, {now}
                WHERE (SELECT count(*) FROM finance.partner_account_pending WHERE client_id = {clientId}) < {MaxPerApp}
                ON CONFLICT (client_id, kind, path, line_type, category, account_key) DO UPDATE SET last_seen_at = EXCLUDED.last_seen_at
                """, cancellationToken);
        }
    }
}
