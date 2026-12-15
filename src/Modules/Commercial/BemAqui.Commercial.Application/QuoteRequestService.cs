using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using BemAqui.BuildingBlocks.Identity;
using BemAqui.BuildingBlocks.Notifications;
using BemAqui.BuildingBlocks.Persistence;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.BuildingBlocks.Time;
using BemAqui.Commercial.Domain;
using BemAqui.Parties.Contracts;
using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace BemAqui.Commercial.Application;

/// <summary>
/// Tetos diários dos pedidos de orçamento por aplicativo (ATD-03b CA 2, revisão de segurança M2): primeiro a cota de cada aplicativo
/// (<c>Integrations:QuoteRequestDailyCapPerApp</c>, padrão 50), depois o teto da empresa somando os aplicativos (<c>Integrations:QuoteRequestDailyCap</c>,
/// padrão 150). Dia de Brasília.
/// </summary>
public sealed class QuoteRequestOptions
{
    public const string Section = "Integrations";

    public int QuoteRequestDailyCapPerApp { get; set; } = QuoteRequestRules.DefaultDailyCapPerApp;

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
/// pelo Conecta:" + o texto puro, sem itens, preço ou custo. Idempotente por aplicativo: o id externo é único por origem + aplicativo (no banco do
/// tenant). Limites por cliente (3 em 24 h), por aplicativo no dia e pela empresa no dia, contados dentro da transação da criação depois das travas
/// <c>pg_advisory_xact_lock</c> por (tenant, cliente) e (tenant, dia); avisa quem tem <c>quotes.edit</c> e, no teto, o Proprietário.
/// </summary>
public sealed class QuoteRequestService(
    QuoteService quotes, ICommercialDb db, IParties parties, IUserDirectory users, INotificationService notifications, IOptionsMonitor<QuoteRequestOptions> options,
    ITenantContext tenant, TimeProvider clock)
{
    public const string NotificationType = "quotes.request";
    public const string LimitNotificationType = "quotes.request_limit";
    public const string CustomerLimitMessage = "Este cliente já tem 3 pedidos de orçamento nas últimas 24 horas. Tente mais tarde.";
    public const string AppLimitMessage = "Este aplicativo chegou ao limite diário de pedidos de orçamento. Tente amanhã.";
    public const string DailyLimitMessage = "A empresa chegou ao limite diário de pedidos de orçamento pelo aplicativo. Tente amanhã.";

    public static string Link(Guid quoteId) => "/app/orcamentos/" + quoteId;

    private enum Cap
    {
        None,
        App,
        Company,
    }

    public async Task<QuoteRequestOutcome> RequestAsync(QuoteRequestInput input, QuoteRequestActor actor, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(actor);
        var external = input.ExternalId?.Trim();
        if (string.IsNullOrEmpty(external))
        {
            return Invalid("externalId", "Informe o id externo do pedido de orçamento (externalId).");
        }

        if (!QuoteRequestRules.IsValidExternalId(external))
        {
            return Invalid("externalId", "O id externo tem até 80 caracteres: letras e números sem acento, ponto, sublinhado, dois-pontos e hífen.");
        }

        if (input.Request is { Length: > QuoteRequestRules.RawMaxLength })
        {
            return Invalid("request", "Escreva o pedido com até 2.000 caracteres.");
        }

        string text;
        try
        {
            text = QuoteRequestRules.Sanitize(input.Request);
        }
        catch (RegexMatchTimeoutException)
        {
            return Invalid("request", "Não foi possível ler o texto do pedido. Escreva sem marcação (HTML) e envie de novo.");
        }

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

        Quote? created = null;
        Result<QuoteDetail>? result = null;
        QuoteRequestOutcome? early = null;
        var cap = Cap.None;
        var duplicate = false;
        await using (var transaction = await db.Database.BeginTransactionAsync(cancellationToken))
        {
            // M3: duas entregas paralelas não passam juntas do limite. Trava por (tenant, cliente) e por (tenant, dia), sempre nessa ordem; conta depois.
            var today = BusinessTime.Today(clock);
            await LockAsync("quote-request-customer:" + TenantKey + ":" + input.CustomerId.ToString("N"), cancellationToken);
            await LockAsync("quote-request-day:" + TenantKey + ":" + today.ToString("yyyyMMdd", CultureInfo.InvariantCulture), cancellationToken);
            early = await ReplayAsync(actor, external, hash, cancellationToken);
            if (early is null)
            {
                (early, cap) = await LimitAsync(input.CustomerId, actor.AppId, today, cancellationToken);
            }

            if (early is null)
            {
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
                    if (result.IsSuccess)
                    {
                        await transaction.CommitAsync(cancellationToken);
                    }
                }
                catch (DbUpdateException ex) when (DbErrors.IsUniqueViolation(ex, QuoteRequestRules.ExternalIndex))
                {
                    // Outra entrega do mesmo pedido gravou primeiro: desfaz e devolve a dela.
                    await transaction.RollbackAsync(CancellationToken.None);
                    if (created is not null)
                    {
                        db.Entry(created).State = EntityState.Detached;
                    }

                    duplicate = true;
                }
            }
        }

        if (duplicate)
        {
            return await ReplayAsync(actor, external, hash, cancellationToken) ?? Conflict();
        }

        if (early is not null)
        {
            // Fora da transação (já desfeita): o aviso ao Proprietário não pode sumir com ela.
            if (cap != Cap.None)
            {
                await NotifyCapAsync(cap, actor, cancellationToken);
            }

            return early;
        }

        if (result!.IsFailure)
        {
            return QuoteRequestOutcome.Fail(result.Error!);
        }

        var detail = result.Value;
        await NotifyAsync(detail, party, actor.Origin, cancellationToken);
        return QuoteRequestOutcome.Ok(new QuoteRequestCreated(detail.Id, detail.Number, detail.Status, detail.CreatedAt));
    }

    private string TenantKey => tenant.Tenant?.Id.ToString("N") ?? "-";

    private async Task LockAsync(string key, CancellationToken ct) =>
        await db.Database.SqlQuery<int>($"SELECT 1 AS \"Value\" FROM (SELECT pg_advisory_xact_lock(hashtextextended({key}, 0))) AS l").ToListAsync(ct);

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

    /// <summary>
    /// CA 2 e M2: 3 por cliente em 24 h (somando os aplicativos); a cota do aplicativo no dia; o teto da empresa no dia (segunda barreira). Os apagados
    /// contam (apagar não libera vaga). Roda depois das travas, dentro da transação da criação.
    /// </summary>
    private async Task<(QuoteRequestOutcome?, Cap)> LimitAsync(Guid customerId, Guid appId, DateOnly today, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var since = now.AddHours(-24);
        var recent = await db.Quotes.IgnoreQueryFilters().AsNoTracking()
            .Where(q => q.SourceAppId != null && q.PartyId == customerId && q.CreatedAt > since)
            .OrderBy(q => q.CreatedAt).Select(q => q.CreatedAt).Take(QuoteRequestRules.PerCustomerPer24h).ToListAsync(ct);
        if (recent.Count >= QuoteRequestRules.PerCustomerPer24h)
        {
            return (QuoteRequestOutcome.Limited(QuoteRequestRules.CustomerRetryAfter(recent[0], now), CustomerLimitMessage), Cap.None);
        }

        var start = BusinessTime.StartOfDayUtc(today);
        var wait = BusinessTime.StartOfDayUtc(today.AddDays(1)) - now;
        wait = wait > TimeSpan.Zero ? wait : TimeSpan.FromSeconds(1);
        var current = options.CurrentValue;
        var ofApp = await db.Quotes.IgnoreQueryFilters().AsNoTracking().CountAsync(q => q.SourceAppId == appId && q.CreatedAt >= start, ct);
        if (ofApp >= Math.Max(0, current.QuoteRequestDailyCapPerApp))
        {
            return (QuoteRequestOutcome.Limited(wait, AppLimitMessage), Cap.App);
        }

        var all = await db.Quotes.IgnoreQueryFilters().AsNoTracking().CountAsync(q => q.SourceAppId != null && q.CreatedAt >= start, ct);
        if (all >= Math.Max(0, current.QuoteRequestDailyCap))
        {
            return (QuoteRequestOutcome.Limited(wait, DailyLimitMessage), Cap.Company);
        }

        return (null, Cap.None);
    }

    /// <summary>M2: o Proprietário fica sabendo quando um teto diário estoura; uma vez por dia, teto e aplicativo.</summary>
    private async Task NotifyCapAsync(Cap cap, QuoteRequestActor actor, CancellationToken ct)
    {
        var day = BusinessTime.Today(clock).ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        var (title, dedup) = cap == Cap.App
            ? ($"O aplicativo {actor.AppName} chegou ao limite diário de pedidos de orçamento ({options.CurrentValue.QuoteRequestDailyCapPerApp}). Os próximos ficam para amanhã.",
                $"quote-request-cap:app:{actor.AppId:N}:{day}")
            : ($"A empresa chegou ao limite diário de pedidos de orçamento pelos aplicativos ({options.CurrentValue.QuoteRequestDailyCap}). Os próximos ficam para amanhã.",
                $"quote-request-cap:company:{day}");
        foreach (var owner in await users.OwnerIdsAsync(ct))
        {
            await notifications.NotifyOnceAsync(owner, LimitNotificationType, title.Length > 200 ? title[..200] : title, "/app/orcamentos", dedup, ct);
        }
    }

    /// <summary>CA 3: aviso a quem tem <c>quotes.edit</c>, com o link do orçamento; uma vez só por orçamento e pessoa.</summary>
    private async Task NotifyAsync(QuoteDetail quote, PartySummary party, QuoteOrigin origin, CancellationToken ct)
    {
        // MKT-00o (revisão 2): o aviso vai a pessoas que podem não ter a ação; o comprador do canal sai com o nome reduzido.
        var name = party.ChannelBuyer ? BemAqui.BuildingBlocks.Privacy.BuyerDataMask.Name(party.LegalName) ?? ChannelBuyerLabels.MaskedName : party.TradeName ?? party.LegalName;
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
        QuoteRequestOutcome.Fail(Error.Conflict("external_id_conflict", "Este id externo já é de outro pedido de orçamento deste aplicativo."));

    private static QuoteRequestOutcome Invalid(string field, string message) =>
        QuoteRequestOutcome.Fail(Error.Validation(Error.Codes.Validation, message, new Dictionary<string, string[]> { [field] = [message] }));
}
