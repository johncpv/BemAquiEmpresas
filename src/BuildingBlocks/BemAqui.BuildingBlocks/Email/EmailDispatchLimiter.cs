using BemAqui.BuildingBlocks.Persistence;
using BemAqui.BuildingBlocks.Time;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.BuildingBlocks.Email;

/// <summary>
/// Limite diário dos envios de documento por e-mail (COM-03 CA 11 e CMP-03b CA 5): no tenant, 50 por dia somando orçamentos
/// (<c>quote-sent</c>) e pedidos de compra (<c>purchase-order-sent</c>); por usuário, o parâmetro <c>email.dispatch_max_per_user_day</c>
/// (padrão 20), também somado. A contagem é sobre <c>shared.email_logs</c> do dia em São Paulo e roda com a trava do tenant
/// (<c>pg_advisory_xact_lock</c>) na transação do envio: dois envios simultâneos no último lugar, só um passa.
/// </summary>
public sealed class EmailDispatchLimiter(BemAquiDbContext db, TimeProvider clock)
{
    public const string QuoteTemplate = "quote-sent";
    public const string PurchaseOrderTemplate = "purchase-order-sent";

    /// <summary>Termo de aceite do projeto de serviço (EXE-06 CA 3): somado aos envios de documentos.</summary>
    public const string AcceptanceTermTemplate = "project-acceptance-term";

    /// <summary>Aviso do reajuste anual da assinatura ao cliente (REC-01d CA 9): somado aos envios de documentos do dia.</summary>
    public const string SubscriptionAdjustedTemplate = "subscription-adjusted";
    public const int TenantDailyLimit = 50;
    public const int DefaultPerUserDailyLimit = 20;
    public const string TenantLimitCode = "email_dispatch_limit";
    public const string UserLimitCode = "email_dispatch_user_limit";

    /// <summary>Chave da trava; cada tenant tem o próprio banco, então a chave fixa já é por tenant.</summary>
    public const string LockKey = "email.document_dispatch";

    public static IReadOnlyList<string> DispatchTemplates { get; } = [QuoteTemplate, PurchaseOrderTemplate, AcceptanceTermTemplate, SubscriptionAdjustedTemplate];

    /// <summary>
    /// Trava o tenant e confere os dois limites. Exige a transação do envio aberta (a trava vale até o commit); devolve o erro 429
    /// ou null quando o envio pode entrar na fila.
    /// </summary>
    public async Task<Error?> CheckAsync(Guid? userId, int perUserLimit, CancellationToken cancellationToken = default)
    {
        if (db.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("O limite diário de envios precisa da transação do envio aberta.");
        }

        await db.Database.SqlQuery<int>($"SELECT 1 AS \"Value\" FROM (SELECT pg_advisory_xact_lock(hashtextextended({LockKey}, 0))) AS l").ToListAsync(cancellationToken);
        var since = BusinessTime.StartOfDayUtc(BusinessTime.Today(clock));
        var templates = DispatchTemplates.ToList();
        var today = db.EmailLogs.AsNoTracking().Where(l => templates.Contains(l.Template) && l.CreatedAt >= since);
        if (await today.CountAsync(cancellationToken) >= TenantDailyLimit)
        {
            return Error.TooManyRequests(TenantLimitCode, "Limite diário de envios atingido. Tente amanhã ou baixe o PDF.");
        }

        return userId is { } user && await today.CountAsync(l => l.RequestedBy == user, cancellationToken) >= perUserLimit
            ? Error.TooManyRequests(UserLimitCode, "Você atingiu o seu limite diário de envios. Tente amanhã ou baixe o PDF.")
            : null;
    }

    /// <summary>Envio do boleto (BNK-01b CA 13): somado aos do orçamento e do pedido no limite diário de Configurações → Cobrança.</summary>
    public const string BillingSlipTemplate = "billing-slip-issued";

    /// <summary>Lembrete da régua de cobrança (FIN-09 CA 7): também somado no limite diário de Configurações → Cobrança.</summary>
    public const string CollectionReminderTemplate = "collection-reminder";

    /// <summary>Cobrança da assinatura enviada sem boleto (REC-01b CA 8, só com confirmação): também somada no limite diário.</summary>
    public const string SubscriptionNoticeTemplate = "subscription-invoice-notice";

    public static IReadOnlyList<string> BillingTemplates { get; } = [QuoteTemplate, PurchaseOrderTemplate, AcceptanceTermTemplate, BillingSlipTemplate, CollectionReminderTemplate, SubscriptionNoticeTemplate];

    /// <summary>
    /// Trava o tenant (a mesma trava dos envios de documento) e devolve quantos envios ainda cabem hoje no limite de Configurações → Cobrança
    /// (FIN-09 CA 7: a régua enfileira até esse número e o resto fica para o dia seguinte). Exige a transação do envio aberta.
    /// </summary>
    public async Task<int> BillingRemainingAsync(int limit, CancellationToken cancellationToken = default)
    {
        if (db.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("O limite diário de envios precisa da transação do envio aberta.");
        }

        await db.Database.SqlQuery<int>($"SELECT 1 AS \"Value\" FROM (SELECT pg_advisory_xact_lock(hashtextextended({LockKey}, 0))) AS l").ToListAsync(cancellationToken);
        var since = BusinessTime.StartOfDayUtc(BusinessTime.Today(clock));
        var templates = BillingTemplates.ToList();
        var used = await db.EmailLogs.AsNoTracking().CountAsync(l => templates.Contains(l.Template) && l.CreatedAt >= since, cancellationToken);
        return Math.Max(0, limit - used);
    }

    /// <summary>
    /// Trava o tenant (a mesma trava dos envios de documento) e diz se o envio do boleto cabe no limite do dia (<paramref name="limit"/>,
    /// somando orçamentos, pedidos e boletos). Exige a transação do envio aberta. Fora do limite, o envio fica para o dia seguinte.
    /// </summary>
    public async Task<bool> BillingWithinLimitAsync(int limit, CancellationToken cancellationToken = default)
    {
        if (db.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("O limite diário de envios precisa da transação do envio aberta.");
        }

        await db.Database.SqlQuery<int>($"SELECT 1 AS \"Value\" FROM (SELECT pg_advisory_xact_lock(hashtextextended({LockKey}, 0))) AS l").ToListAsync(cancellationToken);
        var since = BusinessTime.StartOfDayUtc(BusinessTime.Today(clock));
        var templates = BillingTemplates.ToList();
        return await db.EmailLogs.AsNoTracking().CountAsync(l => templates.Contains(l.Template) && l.CreatedAt >= since, cancellationToken) < limit;
    }
}

/// <summary>Regras dos endereços e do texto de cabeçalho dos envios de documento (COM-03 CA 9 e 10, CMP-03b CA 6 e 7).</summary>
public static class EmailAddresses
{
    public const int MaxLength = 254;

    private static readonly char[] Forbidden = [',', ';', '<', '>', '"', ' ', '\t', (char)13, (char)10];

    /// <summary>Endereço puro: sem nome de exibição, separadores nem quebra de linha; formato válido; até 254 caracteres.</summary>
    public static bool IsPlain(string? address)
    {
        var value = address?.Trim() ?? string.Empty;
        return value.Length is > 0 and <= MaxLength && value.IndexOfAny(Forbidden) < 0
            && System.Net.Mail.MailAddress.TryCreate(value, out var parsed) && parsed.Address == value && string.IsNullOrEmpty(parsed.DisplayName);
    }

    /// <summary>Sem CR/LF: o nome da empresa vai no assunto e no remetente.</summary>
    public static string OneLine(string? text) =>
        string.Join(' ', (text ?? string.Empty).Split([(char)13, (char)10], StringSplitOptions.RemoveEmptyEntries).Select(p => p.Trim()).Where(p => p.Length > 0)).Trim();

    /// <summary>Endereço mascarado para quem não vê dado pessoal de terceiros (CMP-03b CA 11): "m***@aurora.com.br".</summary>
    public static string Mask(string address)
    {
        ArgumentNullException.ThrowIfNull(address);
        var at = address.IndexOf('@', StringComparison.Ordinal);
        return at <= 0 ? "***" : address[0] + "***" + address[at..];
    }
}
