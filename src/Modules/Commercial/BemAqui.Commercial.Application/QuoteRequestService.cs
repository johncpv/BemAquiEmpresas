using System.Security.Cryptography;
using System.Text;
using BemAqui.BuildingBlocks.Identity;
using BemAqui.BuildingBlocks.Notifications;
using BemAqui.BuildingBlocks.Persistence;
using BemAqui.BuildingBlocks.Time;
using BemAqui.Commercial.Domain;
using BemAqui.Parties.Contracts;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace BemAqui.Commercial.Application;

/// <summary>Teto diário de pedidos de orçamento por aplicativo na empresa (<c>Integrations:QuoteRequestDailyCap</c>, ATD-03b CA 2).</summary>
public sealed class QuoteRequestOptions
{
    public const string Section = "Integrations";

    public int QuoteRequestDailyCap { get; set; } = QuoteRequestRules.DefaultDailyCap;
}

/// <summary>Quem abre o pedido de orçamento: a origem e o aplicativo vêm do token, nunca do corpo (ADR 0053 §13).</summary>
public sealed record QuoteRequestActor(QuoteOrigin Origin, Guid AppId, string AppName);

/// <summary>Pedido de orçamento do aplicativo (ATD-03b CA 1): cliente, id externo e o texto do que o cliente pediu.</summary>
public sealed record QuoteRequestInput(Guid CustomerId, string? ExternalId, string? Request);

/// <summary>Resposta mínima: id, número, situação e data. Sem preço, custo ou dado do cliente.</summary>
public sealed record QuoteRequestCreated(Guid Id, string Number, QuoteStatus Status, DateTimeOffset CreatedAt, bool Replayed = false);

/// <summary>Resultado do pedido: criado (ou repetido), erro, ou limite com o tempo de espera (429 com <c>Retry-After</c>).</summary>
public sealed record QuoteRequestOutcome(QuoteRequestCreated? Created, Error? Error, TimeSpan? RetryAfter = null, string? LimitMessage = null)
{
    public static QuoteRequestOutcome Ok(QuoteRequestCreated created) => new(created, null);

    public static QuoteRequestOutcome Fail(Error error) => new(null, error);

    public static QuoteRequestOutcome Limited(TimeSpan wait, string message) => new(null, null, wait, message);
}

/// <summary>
/// Pedido de orçamento pelo aplicativo (ATD-03b): orçamento <c>Draft</c> pelo <see cref="QuoteService"/> com as observações "Pedido de orçamento
/// pelo Conecta:" + o texto puro, sem itens, preço ou custo. Idempotente por origem + aplicativo + id externo; limites por cliente (3 em 24 h) e por
/// empresa no dia; avisa quem tem <c>quotes.edit</c>.
/// </summary>
public sealed class QuoteRequestService(
    QuoteService quotes, ICommercialDb db, IParties parties, IUserDirectory users, INotificationService notifications, IOptionsMonitor<QuoteRequestOptions> options,
    TimeProvider clock)
{
    public const string NotificationType = "quotes.request";
    public const string CustomerLimitMessage = "Este cliente já tem 3 pedidos de orçamento nas últimas 24 horas. Tente mais tarde.";
    public const string DailyLimitMessage = "A empresa chegou ao limite diário de pedidos de orçamento pelo aplicativo. Tente amanhã.";

    public static string Link(Guid quoteId) => "/app/orcamentos/" + quoteId;

    public async Task<QuoteRequestOutcome> RequestAsync(QuoteRequestInput input, QuoteRequestActor actor, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(actor);
        var external = input.ExternalId?.Trim();
        if (string.IsNullOrEmpty(external))
        {
            return Invalid("externalId", "Informe o id externo do pedido de orçamento (externalId).");
        }

        if (external.Length > QuoteRequestRules.ExternalIdMaxLength)
        {
            return Invalid("externalId", "O id externo tem até 80 caracteres.");
        }

        if (input.Request is { Length: > QuoteRequestRules.RawMaxLength })
        {
            return Invalid("request", "Escreva o pedido com até 2.000 caracteres.");
        }

        var text = QuoteRequestRules.Sanitize(input.Request);
        if (text.Length == 0)
        {
            return Invalid("request", "Escreva o que o cliente pediu.");
        }

        if (text.Length > QuoteRequestRules.RequestMaxLength)
        {
            return Invalid("request", "Escreva o pedido com até 2.000 caracteres.");
        }

        var hash = Hash(input.CustomerId, text);
        if (await ReplayAsync(actor, external, hash, cancellationToken) is { } replay)
        {
            return replay;
        }

        // IDOR (CA 1): inexistente, apagado, de outro tenant ou sem o papel Cliente, o mesmo 404.
        if (await parties.FindAsync(input.CustomerId, cancellationToken) is not { IsDeleted: false } party || !party.Roles.Contains(PartyRoleKind.Customer))
        {
            return QuoteRequestOutcome.Fail(Error.NotFound(Error.Codes.NotFound, "Não encontrado."));
        }

        if (await LimitAsync(input.CustomerId, cancellationToken) is { } limited)
        {
            return limited;
        }

        Quote? created = null;
        Result<QuoteDetail> result;
        try
        {
            result = await quotes.CreateAsync(new QuoteCreateInput(input.CustomerId, null, null), quote =>
            {
                created = quote;
                quote.Origin = actor.Origin;
                quote.SourceAppId = actor.AppId;
                quote.SourceAppName = actor.AppName.Length > 80 ? actor.AppName[..80] : actor.AppName;
                quote.ExternalId = external;
                quote.ExternalHash = hash;
                quote.Notes = QuoteRequestRules.Notes(actor.Origin, text);
            }, cancellationToken);
        }
        catch (DbUpdateException ex) when (DbErrors.IsUniqueViolation(ex, QuoteRequestRules.ExternalIndex))
        {
            // Duas entregas do mesmo pedido ao mesmo tempo: a outra gravou primeiro.
            if (created is not null)
            {
                db.Entry(created).State = EntityState.Detached;
            }

            return await ReplayAsync(actor, external, hash, cancellationToken) ?? Conflict();
        }

        if (result.IsFailure)
        {
            return QuoteRequestOutcome.Fail(result.Error!);
        }

        var detail = result.Value;
        await NotifyAsync(detail, party, actor.Origin, cancellationToken);
        return QuoteRequestOutcome.Ok(new QuoteRequestCreated(detail.Id, detail.Number, detail.Status, detail.CreatedAt));
    }

    private async Task<QuoteRequestOutcome?> ReplayAsync(QuoteRequestActor actor, string external, string hash, CancellationToken ct)
    {
        var existing = await db.Quotes.IgnoreQueryFilters().AsNoTracking()
            .Where(q => q.Origin == actor.Origin && q.SourceAppId == actor.AppId && q.ExternalId == external)
            .Select(q => new { q.Id, q.Number, q.Status, q.CreatedAt, q.ExternalHash })
            .FirstOrDefaultAsync(ct);
        if (existing is null)
        {
            return null;
        }

        return existing.ExternalHash == hash
            ? QuoteRequestOutcome.Ok(new QuoteRequestCreated(existing.Id, existing.Number, existing.Status, existing.CreatedAt, Replayed: true))
            : Conflict();
    }

    /// <summary>CA 2: 3 por cliente em 24 h (somando os aplicativos) e o teto diário da empresa; os apagados contam (apagar não libera vaga).</summary>
    private async Task<QuoteRequestOutcome?> LimitAsync(Guid customerId, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var since = now.AddHours(-24);
        var recent = await db.Quotes.IgnoreQueryFilters().AsNoTracking()
            .Where(q => q.SourceAppId != null && q.PartyId == customerId && q.CreatedAt > since)
            .OrderBy(q => q.CreatedAt).Select(q => q.CreatedAt).Take(QuoteRequestRules.PerCustomerPer24h).ToListAsync(ct);
        if (recent.Count >= QuoteRequestRules.PerCustomerPer24h)
        {
            return QuoteRequestOutcome.Limited(QuoteRequestRules.CustomerRetryAfter(recent[0], now), CustomerLimitMessage);
        }

        var today = BusinessTime.Today(clock);
        var start = BusinessTime.StartOfDayUtc(today);
        var cap = Math.Max(0, options.CurrentValue.QuoteRequestDailyCap);
        var count = await db.Quotes.IgnoreQueryFilters().AsNoTracking().CountAsync(q => q.SourceAppId != null && q.CreatedAt >= start, ct);
        if (count >= cap)
        {
            var wait = BusinessTime.StartOfDayUtc(today.AddDays(1)) - now;
            return QuoteRequestOutcome.Limited(wait > TimeSpan.Zero ? wait : TimeSpan.FromSeconds(1), DailyLimitMessage);
        }

        return null;
    }

    /// <summary>CA 3: aviso a quem tem <c>quotes.edit</c>, com o link do orçamento; uma vez só por orçamento e pessoa.</summary>
    private async Task NotifyAsync(QuoteDetail quote, PartySummary party, QuoteOrigin origin, CancellationToken ct)
    {
        var name = party.TradeName ?? party.LegalName;
        var title = (origin == QuoteOrigin.Conecta ? "Novo pedido de orçamento pelo Conecta: " : "Novo pedido de orçamento pelo aplicativo: ") + name;
        if (title.Length > 200)
        {
            title = title[..200];
        }

        foreach (var user in await users.UsersWithPermissionAsync("quotes.edit", ct))
        {
            await notifications.NotifyOnceAsync(user, NotificationType, title, Link(quote.Id), "quote-request:" + quote.Id.ToString("N"), ct);
        }
    }

    private static string Hash(Guid customerId, string text) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(customerId.ToString("N") + "\n" + text)));

    private static QuoteRequestOutcome Conflict() =>
        QuoteRequestOutcome.Fail(Error.Conflict("external_id_conflict", "Este id externo já é de outro pedido de orçamento."));

    private static QuoteRequestOutcome Invalid(string field, string message) =>
        QuoteRequestOutcome.Fail(Error.Validation(Error.Codes.Validation, message, new Dictionary<string, string[]> { [field] = [message] }));
}
