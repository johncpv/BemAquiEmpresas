using System.Globalization;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Application.Queue;
using BemAqui.Marketplaces.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Marketplaces.Application.Listings;

/// <summary>
/// Publicar em <b>família de anúncios</b> (MKT-06e CA 7 e 8): um anúncio por variação marcada, uma variação por execução do <c>listing.publish</c>, que se põe de
/// novo na fila até acabar. A regra de "não publicar duas vezes" da 06d vale <b>por variação</b> (R-05): a marca de criação vai ao banco antes da chamada, a
/// variação com a marca e sem resposta vai a "Conferindo no canal" e é procurada pelo SKU dela e pela chave da tentativa dela (1, 5, 15 e 60 minutos), nunca
/// recriada. No fim, a ficha fica "Publicado" ou "Publicado em parte: 4 de 5" com o motivo, e nada publicado é repetido.
/// O custo é o do executor: procura + perfil + validação + criação; o que não foi usado volta ao orçamento.
/// </summary>
public sealed class ListingFamilyPublisher(IMarketplacesDb db, IServiceProvider services, TimeProvider clock)
{
    private ListingPublishAdopter Adopter => services.GetRequiredService<ListingPublishAdopter>();

    private ListingPublishNotices Notices => services.GetRequiredService<ListingPublishNotices>();

    private ISyncQueue Queue => services.GetRequiredService<ISyncQueue>();

    public async Task<SyncExecution> ExecuteAsync(
        SyncContext context, ChannelAccount account, ListingDraft draft, PublishPlan plan, int cost, int made, bool anySent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(account);
        ArgumentNullException.ThrowIfNull(draft);
        ArgumentNullException.ThrowIfNull(plan);
        var connector = context.Connector;
        var draftId = draft.Id;
        var now = clock.GetUtcNow();
        var rows = await db.ListingDraftVariations.Where(v => v.DraftId == draftId && v.Selected && v.AttemptKey != null)
            .OrderBy(v => v.CreatedAt).ThenBy(v => v.Id).ToListAsync(cancellationToken);
        var planned = plan.Variants.ToDictionary(v => v.View.Variant.Product.ProductId);

        // R-05: uma execução anterior mandou criar e não gravou a resposta: a variação vai a "Conferindo no canal", nunca é criada de novo.
        var sent = rows.Where(r => r.Status == DraftVariationStatus.Pending && r.CreateSentAt is not null).ToList();
        foreach (var row in sent)
        {
            row.MarkChecking(now);
        }

        if (sent.Count > 0)
        {
            await db.SaveChangesAsync(cancellationToken);
        }

        // 1) A conferência vencida de uma variação: procura pelo SKU e pela chave dela.
        var due = rows.FirstOrDefault(r => r.Status == DraftVariationStatus.Checking && now >= r.UpdatedAt + Offset(r.CheckRound));
        if (due is not null)
        {
            return await CheckAsync(context, account, draft, due, planned.GetValueOrDefault(due.ProductId), cost, made, cancellationToken);
        }

        var pending = rows.FirstOrDefault(r => r.Status == DraftVariationStatus.Pending);
        if (pending is null)
        {
            if (rows.Where(r => r.Status == DraftVariationStatus.Checking).Select(r => (DateTimeOffset?)(r.UpdatedAt + Offset(r.CheckRound))).Min() is { } next)
            {
                await AgainAsync(account, draft, next, cancellationToken);
                return SyncExecution.Unused(cost - made);
            }

            await FinishAsync(account, draft, rows, plan, cancellationToken);
            return SyncExecution.Unused(cost - made);
        }

        // 2) A próxima variação: relida agora (preço da tabela, mínimo, estoque, ligação), nunca pior que a prévia dela.
        var item = planned.GetValueOrDefault(pending.ProductId);
        var blocked = item is null ? "A variação não está mais marcada no produto."
            : !item.View.Publishable || item.View.Facts.Minimum is not { } min || BemAqui.SharedKernel.PriceFloor.IsBelow(item.View.Price!.Value, min)
                ? item.View.Reason ?? (item.View.Problems is { Count: > 0 } problems ? problems[0] : null) ?? "O preço ou o estoque da variação saiu da regra de publicar."
                : ListingPublishRules.WorseThanPreview(item.View.Price!.Value, item.View.Quantity, pending.PreviewPrice, pending.PreviewQuantity);
        if (blocked is not null)
        {
            return await SkipAsync(account, draft, pending, item?.View.Label, blocked, anySent, cost - made, cancellationToken);
        }

        // "Tentar de novo só as que faltam" (CA 8): procura antes de criar.
        if (pending.SearchFirst)
        {
            made += Math.Clamp(connector.FindListingsCalls, 1, 5);
            var search = await ListingPublishFlow.SearchAsync(db, connector, context.Call, account, draft, item!.Data.Sku, pending.AttemptKey, cancellationToken);
            if (search.Error is { } searchError)
            {
                return await ErrorAsync(account, draft, pending, "A procura no canal", searchError, cost - made, cancellationToken);
            }

            if (search.Matches.Count > 0)
            {
                await ResolveAsync(context, account, draft, pending, item, search.Matches, cancellationToken);
                await AgainAsync(account, draft, now, cancellationToken);
                return SyncExecution.Unused(cost - made);
            }

            pending.SearchDone();
            await db.SaveChangesAsync(cancellationToken);
        }

        // Valida no canal: o que bloqueia fica como motivo desta variação.
        if (connector.Capabilities.HasFlag(ConnectorCapabilities.ListingValidate))
        {
            made += Math.Clamp(connector.ValidateListingCalls, 1, 5);
            var checkedResult = await connector.ValidateListingAsync(context.Call, item!.Listing, cancellationToken);
            var checkError = checkedResult is null || (checkedResult.IsSuccess && checkedResult.Value is null)
                ? ConnectorError.Rejected(ConnectorGuard.InvalidValueCode, ConnectorGuard.InvalidValueMessage)
                : checkedResult.IsSuccess ? null : ConnectorGuard.CheckError(checkedResult.Error);
            if (checkError is not null)
            {
                return await ErrorAsync(account, draft, pending, "A validação no canal", checkError, cost - made, cancellationToken);
            }

            if (ListingPublishFlow.Causes(checkedResult!.Value!).FirstOrDefault(c => c.Blocking) is { } cause)
            {
                return await SkipAsync(account, draft, pending, item.View.Label, "o canal apontou o que corrigir: " + cause.Message, anySent, cost - made,
                    cancellationToken);
            }
        }

        // Cria. A marca da variação vai ao banco antes da chamada (R-05, por variação).
        // Revisão M3: a linha tem versão (xmin); outra execução que já mandou criar esta variação faz este gravar falhar, e nada é criado em dobro.
        pending.MarkCreateSent(clock.GetUtcNow());
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return SyncExecution.Unused(cost - made);
        }

        made++;
        var created = await connector.CreateListingAsync(context.Call, item!.Listing, pending.AttemptKey!.Value, cancellationToken);
        now = clock.GetUtcNow();
        var error = created?.Error;
        if (created is not null && error is null && created.Value is { } listing && ChannelValues.IsExternalId(listing.ExternalId)
            && string.Equals(listing.SellerId, account.SellerId, StringComparison.Ordinal)
            && await Adopter.AdoptVariationAsync(account, draft, pending, item, listing, connector.ChannelHosts ?? [], cancellationToken))
        {
            await AgainAsync(account, draft, now, cancellationToken);
            return SyncExecution.Unused(cost - made);
        }

        if (error is ConnectorError.RateLimitedError or ConnectorError.UnauthorizedError or ConnectorError.AppUnauthorizedError)
        {
            // Recusado antes de criar: a fila repete como sempre.
            pending.CreateNotSent();
            await db.SaveChangesAsync(cancellationToken);
            return SyncExecution.Fail(error, cost - made);
        }

        if (error is ConnectorError.ConflictError { Code: PublishSupport.ShapeChangedCode })
        {
            // MKT-06h2 CA 3 (R-19): o formato da conta mudou e nada foi criado; a variação fica "Não publicada" com o motivo e a família termina com o que foi.
            pending.CreateNotSent();
            pending.MarkFailed(ListingVariationRules.ShapeChangedNote, now);
            await db.SaveChangesAsync(cancellationToken);
            await AgainAsync(account, draft, now, cancellationToken);
            return SyncExecution.Unused(cost - made);
        }

        if (error is ConnectorError.RejectedError rejected)
        {
            pending.CreateNotSent(); // a recusa é resposta certa: nada foi criado nesta tentativa
            pending.MarkFailed("Recusada pelo canal: " + (ChannelText.Clean(rejected.SafeMessage, ListingDraftRules.MessageMax - 40) ?? "o canal não disse o motivo."), now);
            await db.SaveChangesAsync(cancellationToken);
            await AgainAsync(account, draft, now, cancellationToken);
            return SyncExecution.Unused(cost - made);
        }

        // Sem resposta certa: a variação vai a "Conferindo no canal"; a primeira conferência sai em 1 minuto.
        pending.MarkChecking(now);
        await db.SaveChangesAsync(cancellationToken);
        await Notices.RecordAsync(account.Id, draft.Id, HealthKinds.ListingPublishChecking, HealthSeverity.Info,
            "Não tivemos a resposta do canal para uma variação. Estamos procurando o anúncio antes de tentar de novo.", cancellationToken);
        await AgainAsync(account, draft, now + ListingPublishRules.CheckOffsets[0], cancellationToken);
        return SyncExecution.Unused(cost - made);
    }

    private static TimeSpan Offset(int round) => ListingPublishRules.CheckOffsets[Math.Clamp(round, 0, ListingPublishRules.CheckOffsets.Count - 1)];

    private async Task<SyncExecution> CheckAsync(
        SyncContext context, ChannelAccount account, ListingDraft draft, ListingDraftVariation row, PlannedVariant? item, int cost, int made, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        if (item is null)
        {
            row.MarkFailed("A variação não está mais marcada no produto: confira no canal se o anúncio dela foi criado.", now);
            await db.SaveChangesAsync(cancellationToken);
            await AgainAsync(account, draft, now, cancellationToken);
            return SyncExecution.Unused(cost - made);
        }

        made += Math.Clamp(context.Connector.FindListingsCalls, 1, 5);
        var search = await ListingPublishFlow.SearchAsync(db, context.Connector, context.Call, account, draft, item.Data.Sku, row.AttemptKey, cancellationToken);
        if (search.Error is { } error)
        {
            if (!ListingPublishFlow.IsFinal(error))
            {
                return SyncExecution.Fail(error, cost - made); // só leitura: a fila repete com a espera de sempre
            }

            row.MarkFailed(ListingPublishFlow.FinalNote("A conferência no canal", error), now);
        }
        else if (search.Matches.Count > 0)
        {
            await ResolveAsync(context, account, draft, row, item, search.Matches, cancellationToken);
        }
        else if (row.NextRound() >= ListingPublishRules.CheckOffsets.Count)
        {
            row.MarkFailed("Não achamos o anúncio desta variação no canal depois de 4 conferências. Confira no canal antes de tentar de novo.", now);
            await Notices.RecordAsync(account.Id, draft.Id, HealthKinds.ListingPublishChecking, HealthSeverity.Warning,
                "O anúncio de uma variação não foi achado no canal depois da criação sem resposta: confira e tente de novo.", cancellationToken);
        }

        await db.SaveChangesAsync(cancellationToken);
        await AgainAsync(account, draft, now, cancellationToken);
        return SyncExecution.Unused(cost - made);
    }

    /// <summary>Um achado: a variação segue com ele. Mais de um: a variação fica "Não publicada" com o aviso de dobro (nunca escolhe um sozinha).</summary>
    private async Task ResolveAsync(
        SyncContext context, ChannelAccount account, ListingDraft draft, ListingDraftVariation row, PlannedVariant item, IReadOnlyList<ChannelListingMatch> matches,
        CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        if (matches.Count == 1)
        {
            if (!await Adopter.AdoptVariationAsync(account, draft, row, item, matches[0].Listing, context.Connector.ChannelHosts ?? [], cancellationToken))
            {
                row.MarkFailed("Achamos no canal um anúncio com o SKU desta variação que não deu para ligar a esta ficha: confira no canal.", now);
                await db.SaveChangesAsync(cancellationToken);
            }

            return;
        }

        row.MarkFailed("Pode haver anúncio em dobro desta variação: confira no canal antes de tentar de novo.", now);
        await db.SaveChangesAsync(cancellationToken);
        await Notices.RecordAsync(account.Id, draft.Id, HealthKinds.ListingPossibleDuplicate, HealthSeverity.Warning, "Pode haver anúncio em dobro: confira no canal.",
            cancellationToken);
        await Notices.NotifyAsync(draft, "Pode haver anúncio em dobro: confira no canal", "duplicate", cancellationToken);
    }

    /// <summary>Erro do canal numa variação: sem volta, a variação fica com o motivo e a família segue; passageiro, a fila repete.</summary>
    private async Task<SyncExecution> ErrorAsync(
        ChannelAccount account, ListingDraft draft, ListingDraftVariation row, string step, ConnectorError error, int unused, CancellationToken cancellationToken)
    {
        if (!ListingPublishFlow.IsFinal(error))
        {
            return SyncExecution.Fail(error, unused);
        }

        var now = clock.GetUtcNow();
        row.MarkFailed(ListingPublishFlow.FinalNote(step, error), now);
        await db.SaveChangesAsync(cancellationToken);
        await AgainAsync(account, draft, now, cancellationToken);
        return SyncExecution.Unused(unused);
    }

    /// <summary>
    /// A variação saiu da regra (ou o canal apontou o que corrigir): sem nada enviado ao canal ainda, a publicação para inteira (a ficha volta a Rascunho com o
    /// motivo, como na 06d); com alguma variação enviada (marca de criação, conferindo ou publicada; revisão A1), só esta fica "Não publicada" e a família segue.
    /// </summary>
    private async Task<SyncExecution> SkipAsync(
        ChannelAccount account, ListingDraft draft, ListingDraftVariation row, string? label, string reason, bool anySent, int unused, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var note = (label is null ? string.Empty : label + ": ") + reason;
        if (!anySent)
        {
            draft.StopPublish("A publicação parou: " + note, now);
            await db.SaveChangesAsync(cancellationToken);
            await services.GetRequiredService<ListingDraftIssueCalculator>().RecalculateAsync([draft], cancellationToken);
            await Notices.NotifyAsync(draft, "A publicação parou: confira a ficha", "stopped:" + draft.UpdatedAt.UtcTicks.ToString(CultureInfo.InvariantCulture),
                cancellationToken);
            return SyncExecution.Unused(unused);
        }

        row.MarkFailed(note, now);
        await db.SaveChangesAsync(cancellationToken);
        await AgainAsync(account, draft, now, cancellationToken);
        return SyncExecution.Unused(unused);
    }

    /// <summary>A família terminou: "Publicado" ou "Publicado em parte: X de Y" com o motivo da primeira que falhou; nenhuma publicada, "Não publicado: erro".</summary>
    private async Task FinishAsync(ChannelAccount account, ListingDraft draft, List<ListingDraftVariation> rows, PublishPlan plan, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var published = rows.Count(r => r.IsPublished);
        var failure = rows.FirstOrDefault(r => r.Status == DraftVariationStatus.Failed)?.Note;
        if (draft.FinishFamily(published, rows.Count, false, failure, plan.ContentFingerprint, now).IsFailure)
        {
            return;
        }

        await db.SaveChangesAsync(cancellationToken);
        if (published == 0)
        {
            await Notices.NotifyAsync(draft, "Anúncio não publicado: veja o motivo e use Tentar de novo", "failed:" + now.UtcTicks.ToString(CultureInfo.InvariantCulture),
                cancellationToken);
            return;
        }

        await Queue.EnqueueAsync(new SyncEnqueueRequest(account.Id, ListingMediaSyncKinds.Description, draft.Id.ToString(), SyncRequestOrigin.System), cancellationToken);
        await Notices.ResolveAsync(account.Id, draft.Id, cancellationToken);
        if (published < rows.Count)
        {
            await Notices.NotifyAsync(draft, ListingVariationRules.Partial(published, rows.Count) + " Veja o motivo na ficha.",
                "partial:" + now.UtcTicks.ToString(CultureInfo.InvariantCulture), cancellationToken);
        }
    }

    /// <summary>A próxima variação vai à fila. Revisão B1: a fila cheia não passa em silêncio; o aviso da conta diz que a família parou no meio.</summary>
    private async Task AgainAsync(ChannelAccount account, ListingDraft draft, DateTimeOffset at, CancellationToken cancellationToken)
    {
        var queued = await Queue.EnqueueAsync(new SyncEnqueueRequest(account.Id, ListingPublishSyncKinds.Publish, draft.Id.ToString(), SyncRequestOrigin.System, NotBefore: at),
            cancellationToken);
        if (queued.IsFailure)
        {
            await Notices.RecordAsync(account.Id, draft.Id, HealthKinds.ListingPublishChecking, HealthSeverity.Warning,
                "A fila do canal está cheia: as variações que faltam seguem quando houver espaço. Se demorar, use Tentar de novo.", cancellationToken);
        }
    }
}
