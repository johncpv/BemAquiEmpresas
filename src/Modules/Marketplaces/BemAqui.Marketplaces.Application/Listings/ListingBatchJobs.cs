using System.Globalization;
using BemAqui.BuildingBlocks.Email;
using BemAqui.BuildingBlocks.Identity;
using BemAqui.BuildingBlocks.Jobs;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.BuildingBlocks.Time;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Application.Health;
using BemAqui.Marketplaces.Domain;
using Hangfire;
using Hangfire.States;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace BemAqui.Marketplaces.Application.Listings;

public sealed record ListingBatchArgs(Guid BatchId);

/// <summary>Cria as fichas do lote (MKT-06g CA 1) dentro do escopo do tenant; argumentos só de ids. Confere o módulo no início.</summary>
public sealed class ListingBatchJob(ITenantDirectory directory, ITenantScopeFactory scopes, ILogger<ListingBatchJob> logger) : TenantJob<ListingBatchArgs>(directory, scopes, logger)
{
    protected override async Task RunAsync(IServiceProvider services, TenantInfo tenant, ListingBatchArgs args, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(args);
        if (services.GetRequiredService<TenantContextHolder>().Resolved?.IsReleased(ConnectorResolver.BaseModule) != true)
        {
            return;
        }

        await services.GetRequiredService<ListingBatchFiller>().FillAsync(args.BatchId, cancellationToken);
    }
}

/// <summary>Põe o <see cref="ListingBatchJob"/> na fila <c>channels</c> do Hangfire, com o tenant e o id do lote.</summary>
public sealed class HangfireListingBatchDispatcher(IBackgroundJobClient jobs) : IListingBatchDispatcher
{
    public void Dispatch(Guid tenantId, Guid batchId)
    {
        var args = new ListingBatchArgs(batchId);
        jobs.Create<ListingBatchJob>(j => j.ExecuteAsync(tenantId, args, CancellationToken.None), new EnqueuedState(JobQueues.Channels));
    }
}

/// <summary>
/// O resumo diário aos Proprietários (MKT-06g CA 9, P6-07): às 00:05 (São Paulo), sobre o dia anterior inteiro (do início de ontem ao início de hoje; revisão M1),
/// por conta, também a desconectada depois de publicar: "Ontem foram publicados 37 anúncios no {canal} — {conta}, por {pessoas}", com o link para a lista. Conta
/// cada tentativa de publicar pelo seu horário (a ficha pela dela; no formato um anúncio por variação, cada variação pela sua), então a publicação das 23:55 entra
/// e nada entra em dois dias. Sem publicação no dia, nada sai. O e-mail não leva preço, custo nem dado de comprador. Um por conta e dia (a marca do dia na conta
/// grava com os e-mails, na mesma transação). Confere o módulo no início.
/// </summary>
public sealed partial class ListingBatchDigest(
    IMarketplacesDb db, ConnectorResolver connectors, IUserDirectory users, IEmailSender email, TenantLinks links, TenantContextHolder tenant, TimeProvider clock,
    ILogger<ListingBatchDigest> logger)
{
    public const string Template = "marketplace-publish-digest";
    public const string RelatedType = "ChannelAccount";

    /// <summary>Quantas contas tiveram o resumo enfileirado.</summary>
    public async Task<int> RunAsync(CancellationToken cancellationToken = default)
    {
        if (tenant.Resolved?.IsReleased(ConnectorResolver.BaseModule) != true)
        {
            return 0;
        }

        var today = BusinessTime.Today(clock);
        var day = today.AddDays(-1);
        var start = BusinessTime.StartOfDayUtc(day);
        var end = BusinessTime.StartOfDayUtc(today);
        var accounts = await db.ChannelAccounts.AsNoTracking().Where(a => a.PublishDigestOn == null || a.PublishDigestOn < day)
            .Select(a => new { a.Id, a.Channel }).ToListAsync(cancellationToken);
        var owners = await users.OwnerIdsAsync(cancellationToken);
        if (owners.Count == 0)
        {
            return 0;
        }

        var sent = 0;
        foreach (var item in accounts.Where(a => connectors.IsChannelReleased(a.Channel)))
        {
            var published = await PublishedAsync(item.Id, start, end, cancellationToken);
            if (published.Count == 0)
            {
                continue;
            }

            if (await TrySendAsync(item.Id, day, published, owners, cancellationToken))
            {
                sent++;
            }
        }

        return sent;
    }

    /// <summary>
    /// Os anúncios da conta com tentativa de publicar em [<paramref name="start"/>, <paramref name="end"/>) que seguem no canal ou a caminho (quem publicou, um por
    /// anúncio): a ficha conta pela sua tentativa; a de grade no formato um anúncio por variação, cada variação não recusada pela tentativa dela.
    /// </summary>
    private async Task<List<Guid?>> PublishedAsync(Guid accountId, DateTimeOffset start, DateTimeOffset end, CancellationToken cancellationToken)
    {
        var drafts = db.ListingDrafts.IgnoreQueryFilters().AsNoTracking().Where(d => d.AccountId == accountId
            && (d.Status == ListingDraftStatus.Published || d.Status == ListingDraftStatus.UnderReview || d.Status == ListingDraftStatus.Publishing
                || d.Status == ListingDraftStatus.Checking));
        var single = await drafts.Where(d => d.PublishAttemptAt >= start && d.PublishAttemptAt < end && !(d.HasGrade && d.PreviewShape == VariationShape.ListingPerVariation))
            .Select(d => d.PublishedBy).ToListAsync(cancellationToken);
        var perVariation = await (from v in db.ListingDraftVariations.AsNoTracking()
                                  join d in drafts on v.DraftId equals d.Id
                                  where d.HasGrade && d.PreviewShape == VariationShape.ListingPerVariation && v.Selected && v.AttemptAt >= start && v.AttemptAt < end
                                      && v.Status != DraftVariationStatus.Failed
                                  select d.PublishedBy).ToListAsync(cancellationToken);
        return [.. single, .. perVariation];
    }

    private async Task<bool> TrySendAsync(Guid accountId, DateOnly day, List<Guid?> publishedBy, IReadOnlyList<Guid> owners, CancellationToken cancellationToken)
    {
        try
        {
            db.ChangeTracker.Clear();
            var account = await db.ChannelAccounts.FirstAsync(a => a.Id == accountId, cancellationToken);
            if (!account.MarkPublishDigest(day))
            {
                return false;
            }

            var people = await users.DisplayNamesAsync(publishedBy.Where(p => p is not null).Select(p => p!.Value).Distinct().ToList(), cancellationToken);
            var model = Model(connectors.NameOf(account.Channel), account.DisplayName, publishedBy.Count, people.Values.OrderBy(n => n, StringComparer.CurrentCulture).ToList(),
                links.Absolute("/app/canais/anuncios?conta=" + account.Id.ToString() + "&vinculo=publicar"));
            var enqueued = 0;
            foreach (var owner in owners)
            {
                if (await users.EmailOfAsync(owner, cancellationToken) is { Length: > 0 } to)
                {
                    email.Enqueue(Template, to, model, RelatedType, account.Id);
                    enqueued++;
                }
            }

            if (enqueued == 0)
            {
                db.ChangeTracker.Clear();
                return false;
            }

            // A marca do dia e os e-mails gravam juntos (o e-mail entra na fila na transação do comando): duas rodadas ao mesmo tempo, o xmin da conta barra a segunda.
            await db.SaveChangesAsync(cancellationToken);
            return true;
        }
        catch (DbUpdateException ex)
        {
            db.ChangeTracker.Clear();
            LogDigestFailed(logger, ex.GetType().Name);
            return false;
        }
    }

    /// <summary>Modelo do e-mail (o dia anterior): só a contagem, o canal, a conta, os nomes de quem publicou e o link. Nunca preço, custo nem comprador.</summary>
    public static Dictionary<string, object?> Model(string channel, string account, int count, IReadOnlyList<string> people, string link)
    {
        ArgumentNullException.ThrowIfNull(people);
        var who = people.Count == 0 ? "pelo sistema" : people.Count == 1 ? people[0] : string.Join(", ", people.Take(people.Count - 1)) + " e " + people[^1];
        var n = count.ToString(CultureInfo.InvariantCulture);
        return new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["headline"] = count == 1 ? $"Ontem foi publicado 1 anúncio no {channel} — {account}" : $"Ontem foram publicados {n} anúncios no {channel} — {account}",
            ["people"] = who,
            ["count"] = count,
            ["account"] = account,
            ["channel"] = channel,
            ["link"] = link,
        };
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Não foi possível enfileirar o resumo diário de publicações ({ExceptionType}); a próxima rodada tenta de novo.")]
    private static partial void LogDigestFailed(ILogger logger, string exceptionType);
}

public sealed record ListingBatchDigestArgs;

/// <summary>Execução por tenant do resumo diário de publicações e da retomada de lotes parados; argumentos só de ids (o tenant).</summary>
public sealed class ListingBatchDigestJob(ITenantDirectory directory, ITenantScopeFactory scopes, ILogger<ListingBatchDigestJob> logger)
    : TenantJob<ListingBatchDigestArgs>(directory, scopes, logger)
{
    protected override async Task RunAsync(IServiceProvider services, TenantInfo tenant, ListingBatchDigestArgs args, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(tenant);
        await services.GetRequiredService<ListingBatchDigest>().RunAsync(cancellationToken);

        // Lote que ficou "Criando fichas" sem andar (job perdido): retoma de onde parou, sem criar em dobro. Parado pela última atividade (revisão B2): o último
        // trecho gravado pelo job ou a última ficha do lote, não a criação do lote.
        var db = services.GetRequiredService<IMarketplacesDb>();
        var since = services.GetRequiredService<TimeProvider>().GetUtcNow() - ListingBatchService.StallAfter;
        var stalled = await db.ListingBatches.AsNoTracking()
            .Where(b => b.State == ListingBatchState.Creating && (b.ProgressAt ?? b.CreatedAt) < since
                && !db.ListingDrafts.IgnoreQueryFilters().Any(d => d.BatchId == b.Id && d.CreatedAt >= since))
            .Select(b => b.Id).Take(20).ToListAsync(cancellationToken);
        var dispatcher = services.GetRequiredService<IListingBatchDispatcher>();
        foreach (var id in stalled)
        {
            dispatcher.Dispatch(tenant.Id, id);
        }
    }
}

/// <summary>Recorrente global diário (00:05 de São Paulo, sobre o dia anterior; revisão M1) do resumo de publicações: um job por tenant ativo com o módulo <c>marketplaces</c> liberado.</summary>
public sealed class ListingBatchDigestRecurringJob(ITenantDirectory directory, IBackgroundJobClient jobs, ITenantResolver resolver)
    : GlobalRecurringJob<ListingBatchDigestJob, ListingBatchDigestArgs>(directory, jobs)
{
    public const string Id = "marketplaces-publish-digest";
    public const string Cron = "5 0 * * *";

    protected override string Queue => JobQueues.Maintenance;

    protected override ListingBatchDigestArgs ArgsFor(TenantInfo tenant) => new();

    protected override async Task<bool> ShouldEnqueueAsync(TenantInfo tenant, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(tenant);
        return (await resolver.FindByIdAsync(tenant.Id, cancellationToken))?.IsReleased(ConnectorResolver.BaseModule) == true;
    }
}
