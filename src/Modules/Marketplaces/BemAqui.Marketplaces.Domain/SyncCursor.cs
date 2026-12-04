using BemAqui.SharedKernel;

namespace BemAqui.Marketplaces.Domain;

/// <summary>
/// Cursor de varredura de uma conta (<c>marketplaces.sync_cursors</c>, A-10): muda a cada varredura, por isso mora fora da linha auditada da conta e
/// não é auditado. O tipo é texto conferido no domínio (cada canal e cada história traz tipos novos), sem <c>CHECK</c> fechado. Único por (conta, tipo).
/// </summary>
public sealed class SyncCursor : Entity
{
    public const string AccountKindIndex = "ux_sync_cursors_account_kind";

    public Guid AccountId { get; private set; }

    public string Kind { get; private set; } = string.Empty;

    public string? Cursor { get; private set; }

    public DateTimeOffset? LastRunAt { get; private set; }

    public static SyncCursor Create(Guid accountId, string kind) => new() { AccountId = accountId, Kind = kind };

    public void Advance(string? cursor, DateTimeOffset at)
    {
        Cursor = cursor;
        LastRunAt = at;
    }
}
