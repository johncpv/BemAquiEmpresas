using System.Globalization;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Application.Queue;
using BemAqui.Marketplaces.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Marketplaces.Application.Listings;

/// <summary>
/// <c>listing.publish</c> (MKT-06d CA 4 a 9, R-05): (a) relê preço, mínimo, estoque, perfil (vencido: pede a leitura e espera) e pendências; algo saiu da regra ou pior que a prévia, para sem chamar o
/// canal; (b) as fotos que faltam sobem antes (pela fila, 06c); (c) valida no canal; (d) cria com a chave da tentativa, <b>com a marca gravada antes</b>: uma nova
/// execução que acha a marca nunca cria de novo, vai para "Conferindo no canal"; (e) a descrição vai pela fila. Erro de criação que pode ter criado
/// (<c>Transient</c>, conflito, resposta fora da forma) vira procura; erro antes do envio segue a fila de sempre; recusa vira "Reprovado pelo canal".
/// O custo declarado é o de verdade: procura (só em "Tentar de novo") + validação + criação; o que não foi usado volta ao orçamento. Erro sem volta (recusa,
/// conflito, não achado) ou tentativas esgotadas nunca deixam a ficha em "Publicando": ela vai a "Não publicado: erro" com o motivo (revisão M1).
/// </summary>
public sealed class ListingPublishExecutor(IMarketplacesDb db, IServiceProvider services, TimeProvider clock) : ISyncExecutor
{
    // Resolvidos na hora do uso: o catálogo da fila monta os executores, e a fila não pode depender dela mesma (sem ciclo via fábrica).
    private ListingPublishPlanner Planner => services.GetRequiredService<ListingPublishPlanner>();

    private ListingPublishAdopter Adopter => services.GetRequiredService<ListingPublishAdopter>();

    private ListingPublishNotices Notices => services.GetRequiredService<ListingPublishNotices>();

    private ListingPictureUploads Pictures => services.GetRequiredService<ListingPictureUploads>();

    private ISyncQueue Queue => services.GetRequiredService<ISyncQueue>();

    public string Kind => ListingPublishSyncKinds.Publish;

    public SyncPriority Priority => SyncPriority.Sweep;

    public IReadOnlyCollection<string> PayloadKeys => [];

    public int CallCost(IMarketplaceConnector connector)
    {
        ArgumentNullException.ThrowIfNull(connector);
        // Procura (só em "Tentar de novo" ou na conferência de uma variação) + perfil relido (MKT-06e, só com grade) + validação (as chamadas declaradas pelo
        // conector, MKT-06h2) + criação.
        return Math.Clamp(connector.FindListingsCalls, 1, 5) + 2 + Math.Clamp(connector.ValidateListingCalls, 1, 5);
    }

    public async Task<SyncExecution> ExecuteAsync(SyncContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var connector = context.Connector;
        var cost = CallCost(connector);
        var accountId = context.Call.Account.AccountId;
        if (!connector.Capabilities.HasFlag(ConnectorCapabilities.ListingPublish) || !Guid.TryParse(context.Key, out var draftId))
        {
            return SyncExecution.NoCall;
        }

        var account = await db.ChannelAccounts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == accountId && a.Status == ChannelAccountStatus.Connected, cancellationToken);
        var draft = account is null ? null
            : await db.ListingDrafts.FirstOrDefaultAsync(d => d.Id == draftId && d.AccountId == accountId && !d.IsDeleted, cancellationToken);
        if (account is null || draft is null || draft.Status != ListingDraftStatus.Publishing || draft.PublishAttemptKey is not { } attemptKey)
        {
            return SyncExecution.NoCall;
        }

        // R-05: uma execução anterior mandou criar e não gravou a resposta (queda, tempo esgotado do executor). Nunca cria de novo: procura.
        if (draft.CreateSentAt is not null)
        {
            await ListingPublishFlow.ToCheckingAsync(db, Queue, Notices, account, draft, clock.GetUtcNow(), cancellationToken);
            return SyncExecution.NoCall;
        }

        // MKT-06e (revisão A1): na família, a variação que já foi ao canal (marca de criação, conferindo ou publicada) impede a ficha de voltar a Rascunho ou falhar
        // inteira: o que sair da regra falha só nas variações que faltam, e a família termina com o que foi publicado.
        var family = draft.HasGrade && draft.PreviewShape == VariationShape.ListingPerVariation;
        var anySent = family && await db.ListingDraftVariations.AnyAsync(v => v.DraftId == draftId
            && (v.FirstSentAt != null || v.CreateSentAt != null || v.Status == DraftVariationStatus.Checking || v.Status == DraftVariationStatus.Published), cancellationToken);

        // MKT-06e (revisão M1): produto com grade só em canal que declara variações.
        if (draft.HasGrade && !connector.Capabilities.HasFlag(ConnectorCapabilities.Variations))
        {
            if (!anySent)
            {
                await StopAsync(draft, ListingVariationRules.NotSupportedNote, cancellationToken);
                return SyncExecution.NoCall;
            }

            // Revisão 2 (item 5): com variação enviada, as que faltam ficam "Não publicadas" e a família termina (conferindo o que ficou incerto).
            await FailPendingAsync(draft, ListingVariationRules.NotSupportedNote, cancellationToken);
            return await Family.ExecuteAsync(context, account, draft, await Planner.PlanAsync(account, draft, cancellationToken), cost, 0, true, cancellationToken);
        }

        // (a) Relê tudo antes de qualquer chamada. Perfil de publicação vencido (B5): pede a leitura pela fila e volta em 2 minutos, com o teto da tentativa.
        var now = clock.GetUtcNow();
        if (account.ReadPublishProfile() is null || PublishProfile.IsStale(account.PublishProfileReadAt, now))
        {
            if (ListingPublishRules.AttemptWaited(draft.PublishAttemptAt, draft.PublishStartedAt, now, ListingPublishRules.PicturesWait))
            {
                if (anySent)
                {
                    await FailPendingAsync(draft, "O formato de publicação da conta no canal não foi lido a tempo.", cancellationToken);
                    return await Family.ExecuteAsync(context, account, draft, await Planner.PlanAsync(account, draft, cancellationToken), cost, 0, true, cancellationToken);
                }

                await FailAsync(draft, "O formato de publicação da conta no canal não foi lido a tempo. Use Tentar de novo.", cancellationToken);
                return SyncExecution.NoCall;
            }

            await Queue.EnqueueAsync(new SyncEnqueueRequest(account.Id, ListingDraftSyncKinds.Profile, ListingDraftSyncKinds.ProfileKey, SyncRequestOrigin.System),
                cancellationToken);
            await Queue.EnqueueAsync(new SyncEnqueueRequest(account.Id, Kind, draft.Id.ToString(), SyncRequestOrigin.System, NotBefore: now + TimeSpan.FromMinutes(2)),
                cancellationToken);
            return SyncExecution.NoCall;
        }

        var plan = await Planner.PlanAsync(account, draft, cancellationToken);
        if (!plan.Publishable && !anySent)
        {
            var reason = plan.Issues.Count > 0 ? plan.Issues[0].Message : "o preço ou o estoque saiu da regra de publicar.";
            await StopAsync(draft, "A publicação parou: " + reason, cancellationToken);
            return SyncExecution.NoCall;
        }

        if (!family && (ListingPublishRules.WorseThanPreview(plan.Price!.Value, plan.Quantity, draft.PreviewPrice, draft.PreviewQuantity)
                ?? await VariantWorseAsync(draft, plan, cancellationToken)) is { } worse)
        {
            await StopAsync(draft, worse, cancellationToken);
            return SyncExecution.NoCall;
        }

        // (b) As fotos que faltam sobem antes (06c), pela fila; a publicação volta a rodar em 1 minuto, com teto de espera.
        if (plan.MissingPictures.Count > 0)
        {
            // M2: a espera conta do início desta tentativa; "Tentar de novo" ganha a espera inteira.
            if (ListingPublishRules.AttemptWaited(draft.PublishAttemptAt, draft.PublishStartedAt, now, ListingPublishRules.PicturesWait))
            {
                if (anySent)
                {
                    await FailPendingAsync(draft, "As fotos não chegaram ao canal a tempo.", cancellationToken);
                    return await Family.ExecuteAsync(context, account, draft, plan, cost, 0, true, cancellationToken);
                }

                await FailAsync(draft, "As fotos não chegaram ao canal a tempo. Use Tentar de novo.", cancellationToken);
                return SyncExecution.NoCall;
            }

            await Pictures.QueueAsync(account, draft, cancellationToken);
            await Queue.EnqueueAsync(new SyncEnqueueRequest(account.Id, Kind, draft.Id.ToString(), SyncRequestOrigin.System, NotBefore: now + TimeSpan.FromMinutes(1)),
                cancellationToken);
            return SyncExecution.NoCall;
        }

        var made = 0;

        // MKT-06e CA 9 (R-19): com grade, o formato da conta é relido no canal uma vez por tentativa, antes de criar; mudou desde a prévia, nada é criado.
        if (draft.HasGrade && draft.ShapeCheckedAt is null)
        {
            made++;
            var shape = await CheckShapeAsync(context, draft, anySent, cancellationToken);
            if (shape is not null)
            {
                return shape with { CallsUnused = cost - made };
            }
        }

        if (family)
        {
            return await Family.ExecuteAsync(context, account, draft, plan, cost, made, anySent, cancellationToken);
        }

        // "Tentar de novo" (CA 8): procura antes de criar; achou, segue com ele; mais de um, fica conferindo com o alerta de dobro.
        if (draft.PublishSearchFirst)
        {
            made += Math.Clamp(connector.FindListingsCalls, 1, 5);
            var search = await ListingPublishFlow.SearchAsync(db, connector, context.Call, account, draft, cancellationToken);
            if (search.Error is { } searchError)
            {
                if (ListingPublishFlow.IsFinal(searchError))
                {
                    await FailAsync(draft, ListingPublishFlow.FinalNote("A procura no canal", searchError), cancellationToken);
                }

                return SyncExecution.Fail(searchError, cost - made);
            }

            if (search.Matches.Count > 0)
            {
                await ListingPublishFlow.ResolveMatchesAsync(db, Notices, Adopter, connector, account, draft, search.Matches, plan.Price ?? 0m, plan.Minimum,
                    plan.Quantity, plan.ContentFingerprint, clock.GetUtcNow(), plan.Variants, cancellationToken);
                return SyncExecution.Unused(cost - made);
            }

            draft.SearchDone();
            await db.SaveChangesAsync(cancellationToken);
        }

        // (c) Valida no canal: causa que bloqueia devolve a ficha a Rascunho com as pendências.
        if (connector.Capabilities.HasFlag(ConnectorCapabilities.ListingValidate))
        {
            made += Math.Clamp(connector.ValidateListingCalls, 1, 5);
            var checkedResult = await connector.ValidateListingAsync(context.Call, plan.Data, cancellationToken);
            var checkError = checkedResult is null || (checkedResult.IsSuccess && checkedResult.Value is null)
                ? ConnectorError.Rejected(ConnectorGuard.InvalidValueCode, ConnectorGuard.InvalidValueMessage)
                : checkedResult.IsSuccess ? null : ConnectorGuard.CheckError(checkedResult.Error);
            if (checkError is not null)
            {
                // M1: recusa da validação (nada foi criado) tira a ficha de "Publicando" com o motivo; passageira, limite e acesso seguem a fila.
                if (ListingPublishFlow.IsFinal(checkError))
                {
                    await FailAsync(draft, ListingPublishFlow.FinalNote("A validação no canal", checkError), cancellationToken);
                }

                return SyncExecution.Fail(checkError, cost - made);
            }

            var causes = ListingPublishFlow.Causes(checkedResult!.Value!);
            if (causes.Any(c => c.Blocking))
            {
                await ListingPublishFlow.SaveReadAsync(db, draft.Id, ListingDraftReadKind.Check, plan.Specs.Fingerprint, ListingSpecReader.Serialize(causes), now, cancellationToken);
                await StopAsync(draft, "A publicação parou: o canal apontou o que corrigir na ficha.", cancellationToken);
                return SyncExecution.Unused(cost - made);
            }
        }

        // (d) Cria. A marca vai ao banco antes da chamada (R-05).
        draft.MarkCreateSent(plan.ContentFingerprint, clock.GetUtcNow());
        await db.SaveChangesAsync(cancellationToken);
        made++;
        var created = await connector.CreateListingAsync(context.Call, plan.Data, attemptKey, cancellationToken);
        now = clock.GetUtcNow();
        var error = created?.Error;
        if (created is not null && error is null && created.Value is { } listing && ChannelValues.IsExternalId(listing.ExternalId)
            && string.Equals(listing.SellerId, account.SellerId, StringComparison.Ordinal)
            && await Adopter.AdoptAsync(account, draft, listing, connector.ChannelHosts ?? [], plan.Price ?? 0m, plan.Minimum, plan.Quantity, plan.ContentFingerprint,
                plan.Variants, cancellationToken))
        {
            await RecordBaselineAsync(account, draft, listing.ExternalId, plan, cancellationToken);
            return SyncExecution.Unused(cost - made);
        }

        if (error is ConnectorError.RateLimitedError or ConnectorError.UnauthorizedError or ConnectorError.AppUnauthorizedError)
        {
            // CA 9: recusado antes de criar; a fila repete como sempre.
            draft.CreateNotSent();
            await db.SaveChangesAsync(cancellationToken);
            return SyncExecution.Fail(error, cost - made);
        }

        if (error is ConnectorError.ConflictError { Code: PublishSupport.ShapeChangedCode })
        {
            // MKT-06h2 CA 3 (R-19): o canal recusou porque o formato da conta mudou; nada foi criado. A publicação para e a pessoa refaz a prévia.
            draft.CreateNotSent();
            await db.SaveChangesAsync(cancellationToken);
            await StopAsync(draft, ListingVariationRules.ShapeChangedNote, cancellationToken);
            return SyncExecution.Unused(cost - made);
        }

        if (error is ConnectorError.RejectedError rejected)
        {
            await ListingPublishFlow.RejectAsync(db, Notices, draft, rejected.SafeMessage, null, null, now, cancellationToken);
            return SyncExecution.Unused(cost - made);
        }

        // Sem resposta certa (tempo esgotado, conexão caída, erro depois do envio, resposta fora da forma): procura antes de qualquer nova tentativa.
        await ListingPublishFlow.ToCheckingAsync(db, Queue, Notices, account, draft, now, cancellationToken);
        return SyncExecution.Unused(cost - made);
    }

    /// <summary>M1: tentativas esgotadas (o canal não respondeu) tiram a ficha de "Publicando"; "Tentar de novo" procura antes de criar.</summary>
    public async Task OnDeadLetteredAsync(Guid accountId, string key, CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(key, out var draftId))
        {
            return;
        }

        var draft = await db.ListingDrafts.FirstOrDefaultAsync(d => d.Id == draftId && d.AccountId == accountId && !d.IsDeleted && d.Status == ListingDraftStatus.Publishing,
            cancellationToken);
        if (draft is null)
        {
            return;
        }

        // Revisão 2: família com variação enviada: só as que faltam ficam "Não publicadas" e a família volta à fila para terminar (confere as incertas).
        if (draft.HasGrade && draft.PreviewShape == VariationShape.ListingPerVariation
            && await db.ListingDraftVariations.AnyAsync(v => v.DraftId == draftId && (v.FirstSentAt != null || v.CreateSentAt != null || v.Status == DraftVariationStatus.Checking || v.Status == DraftVariationStatus.Published), cancellationToken))
        {
            await FailPendingAsync(draft, "O canal não respondeu depois de várias tentativas.", cancellationToken);
            await Queue.EnqueueAsync(new SyncEnqueueRequest(accountId, Kind, draft.Id.ToString(), SyncRequestOrigin.System,
                NotBefore: clock.GetUtcNow() + ListingPublishRules.CheckOffsets[0]), cancellationToken);
            return;
        }

        await FailAsync(draft, "O canal não respondeu depois de várias tentativas. Confira no canal e use Tentar de novo.", cancellationToken);
    }

    private Task FailAsync(ListingDraft draft, string note, CancellationToken cancellationToken) =>
        ListingPublishFlow.FailAsync(db, Notices, draft, note, clock.GetUtcNow(), cancellationToken);

    private ListingFamilyPublisher Family => services.GetRequiredService<ListingFamilyPublisher>();

    /// <summary>Revisão A1: as variações da tentativa que ainda não foram ao canal ficam "Não publicadas" com o motivo; as enviadas seguem a conferência.</summary>
    private async Task FailPendingAsync(ListingDraft draft, string note, CancellationToken cancellationToken)
    {
        var draftId = draft.Id;
        var now = clock.GetUtcNow();
        var rows = await db.ListingDraftVariations.Where(v => v.DraftId == draftId && v.Selected && v.AttemptKey != null
            && v.Status == DraftVariationStatus.Pending && v.CreateSentAt == null).ToListAsync(cancellationToken);
        foreach (var row in rows)
        {
            row.MarkFailed(note, now);
        }

        if (rows.Count > 0)
        {
            await db.SaveChangesAsync(cancellationToken);
        }
    }

    /// <summary>MKT-06e: no anúncio com variações, cada variação marcada também não pode estar pior que a prévia dela (preço diferente, estoque menor).</summary>
    /// <summary>MKT-06f CA 4: o conteúdo publicado vira o ponto de partida da comparação ("Alterado no canal" e "O que muda no canal").</summary>
    private async Task RecordBaselineAsync(ChannelAccount account, ListingDraft draft, string externalId, PublishPlan plan, CancellationToken cancellationToken)
    {
        var accountId = account.Id;
        var listingId = await db.Listings.Where(l => l.AccountId == accountId && l.ExternalId == externalId).Select(l => (Guid?)l.Id).FirstOrDefaultAsync(cancellationToken);
        if (listingId is { } id)
        {
            await services.GetRequiredService<ListingContentBaseline>().RecordAsync(account, draft, id, ListingContentStore.FromPlan(plan, draft, null),
                ListingContentStore.PictureShas(plan), cancellationToken);
        }
    }

    private async Task<string?> VariantWorseAsync(ListingDraft draft, PublishPlan plan, CancellationToken cancellationToken)
    {
        if (!plan.Grade)
        {
            return null;
        }

        var draftId = draft.Id;
        var rows = await db.ListingDraftVariations.AsNoTracking().Where(v => v.DraftId == draftId && v.Selected).ToDictionaryAsync(v => v.ProductId, cancellationToken);
        foreach (var planned in plan.Variants)
        {
            var row = rows.GetValueOrDefault(planned.View.Variant.Product.ProductId);
            if (row is null || row.AttemptKey is null)
            {
                return "A publicação parou: as variações marcadas mudaram depois da prévia. Refaça a prévia.";
            }

            if (ListingPublishRules.WorseThanPreview(planned.View.Price ?? 0m, planned.View.Quantity, row.PreviewPrice, row.PreviewQuantity) is { } worse)
            {
                return planned.View.Label + ": " + worse;
            }
        }

        return rows.Values.Count(r => r.AttemptKey is not null) != plan.Variants.Count
            ? "A publicação parou: as variações marcadas mudaram depois da prévia. Refaça a prévia." : null;
    }

    /// <summary>
    /// MKT-06e CA 9 (R-19): relê o formato da conta no canal (uma chamada) e grava na conta. Mudou desde a prévia: nada é criado e a ficha volta (a "Pronta",
    /// pelo recálculo) com "O formato da sua conta no canal mudou: refaça a prévia". Nulo: o formato confere e a publicação segue.
    /// </summary>
    private async Task<SyncExecution?> CheckShapeAsync(SyncContext context, ListingDraft draft, bool anySent, CancellationToken cancellationToken)
    {
        var result = await context.Connector.GetPublishProfileAsync(context.Call, cancellationToken);
        if (result is null || (result.IsSuccess && result.Value is not { IsValid: true }))
        {
            return SyncExecution.Fail(ConnectorError.Rejected(ConnectorGuard.InvalidValueCode, ConnectorGuard.InvalidValueMessage));
        }

        if (!result.IsSuccess)
        {
            var error = ConnectorGuard.CheckError(result.Error);
            if (ListingPublishFlow.IsFinal(error))
            {
                if (anySent)
                {
                    // Revisão 2: com variação enviada, só as que faltam ficam "Não publicadas"; a família segue para terminar.
                    await FailPendingAsync(draft, ListingPublishFlow.FinalNote("A leitura do formato da conta", error), cancellationToken);
                    draft.ShapeChecked(clock.GetUtcNow());
                    await db.SaveChangesAsync(cancellationToken);
                    return null;
                }

                await FailAsync(draft, ListingPublishFlow.FinalNote("A leitura do formato da conta", error), cancellationToken);
            }

            return SyncExecution.Fail(error);
        }

        var now = clock.GetUtcNow();
        var accountId = draft.AccountId;
        var tracked = await db.ChannelAccounts.FirstAsync(a => a.Id == accountId, cancellationToken);
        if (tracked.SetPublishProfile(result.Value, now))
        {
            await db.SaveChangesAsync(cancellationToken);
        }

        if (result.Value.VariationShape != draft.PreviewShape)
        {
            if (!anySent)
            {
                await StopAsync(draft, ListingVariationRules.ShapeChangedNote, cancellationToken);
                return SyncExecution.Ok;
            }

            // Revisão A1: parte já foi ao canal: nada novo é criado, as que faltam ficam "Não publicadas" com o motivo e a família termina com o que foi enviado.
            await FailPendingAsync(draft, ListingVariationRules.ShapeChangedNote, cancellationToken);
        }

        draft.ShapeChecked(now);
        await db.SaveChangesAsync(cancellationToken);
        return null;
    }

    private async Task StopAsync(ListingDraft draft, string note, CancellationToken cancellationToken)
    {
        draft.StopPublish(note, clock.GetUtcNow());
        await db.SaveChangesAsync(cancellationToken);
        // Resolvido na hora do uso, sem ciclo de serviços (o recálculo pode enfileirar pedidos).
        await services.GetRequiredService<ListingDraftIssueCalculator>().RecalculateAsync([draft], cancellationToken);
        await Notices.NotifyAsync(draft, "A publicação parou: confira a ficha", "stopped:" + draft.UpdatedAt.UtcTicks.ToString(CultureInfo.InvariantCulture), cancellationToken);
    }
}

/// <summary>
/// <c>listing.check</c> (MKT-06d CA 7 e 8): procura o anúncio pelo SKU e pela chave da tentativa, só os criados depois do início do ciclo e do mesmo tipo de
/// anúncio. Achou um, segue a publicação com ele; mais de um, fica "Conferindo no canal" com "Pode haver anúncio em dobro: confira no canal"; nenhum, a próxima
/// rodada (1, 5, 15, 60 minutos); na quarta sem achar, "Não publicado: erro". <b>Nunca cria</b>. Uma chamada (a procura).
/// </summary>
public sealed class ListingCheckExecutor(IMarketplacesDb db, IServiceProvider services, TimeProvider clock) : ISyncExecutor
{
    private ListingPublishPlanner Planner => services.GetRequiredService<ListingPublishPlanner>();

    private ListingPublishAdopter Adopter => services.GetRequiredService<ListingPublishAdopter>();

    private ListingPublishNotices Notices => services.GetRequiredService<ListingPublishNotices>();

    private ISyncQueue Queue => services.GetRequiredService<ISyncQueue>();

    public string Kind => ListingPublishSyncKinds.Check;

    public SyncPriority Priority => SyncPriority.Sweep;

    public IReadOnlyCollection<string> PayloadKeys => [ListingPublishSyncKinds.RoundPayloadKey];

    public int CallCost(IMarketplaceConnector connector)
    {
        ArgumentNullException.ThrowIfNull(connector);
        return Math.Clamp(connector.FindListingsCalls, 1, 5);
    }

    public async Task<SyncExecution> ExecuteAsync(SyncContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var accountId = context.Call.Account.AccountId;
        if (!context.Connector.Capabilities.HasFlag(ConnectorCapabilities.ListingPublish) || !Guid.TryParse(context.Key, out var draftId))
        {
            return SyncExecution.NoCall;
        }

        var account = await db.ChannelAccounts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == accountId && a.Status == ChannelAccountStatus.Connected, cancellationToken);
        var draft = account is null ? null
            : await db.ListingDrafts.FirstOrDefaultAsync(d => d.Id == draftId && d.AccountId == accountId && !d.IsDeleted, cancellationToken);
        if (account is null || draft is null || draft.Status != ListingDraftStatus.Checking)
        {
            return SyncExecution.NoCall;
        }

        var round = int.TryParse(context.Payload.GetValueOrDefault(ListingPublishSyncKinds.RoundPayloadKey), NumberStyles.None, CultureInfo.InvariantCulture, out var r)
            ? Math.Clamp(r, 1, ListingPublishRules.CheckOffsets.Count) : 1;
        var search = await ListingPublishFlow.SearchAsync(db, context.Connector, context.Call, account, draft, cancellationToken);
        var now = clock.GetUtcNow();
        if (search.Error is { } error)
        {
            // Só leitura: a fila repete com a espera de sempre; erro sem volta tira a ficha da conferência (M1).
            if (ListingPublishFlow.IsFinal(error))
            {
                await ListingPublishFlow.FailAsync(db, Notices, draft, ListingPublishFlow.FinalNote("A conferência no canal", error), now, cancellationToken);
            }

            return SyncExecution.Fail(error);
        }

        if (search.Matches.Count > 0)
        {
            // M3: o alvo vem do plano de agora (preço da tabela com o mínimo, estoque publicado), nunca da prévia sem mínimo; o publicado é o que o canal mostra.
            var plan = await Planner.PlanAsync(account, draft, cancellationToken);
            await ListingPublishFlow.ResolveMatchesAsync(db, Notices, Adopter, context.Connector, account, draft, search.Matches, plan.Price ?? draft.PreviewPrice ?? 0m,
                plan.Minimum, plan.Quantity, draft.PublishedContentHash ?? plan.ContentFingerprint, now, plan.Variants, cancellationToken);
            return SyncExecution.Ok;
        }

        if (round < ListingPublishRules.CheckOffsets.Count)
        {
            var wait = ListingPublishRules.CheckOffsets[round] - ListingPublishRules.CheckOffsets[round - 1];
            await Queue.EnqueueAsync(new SyncEnqueueRequest(account.Id, Kind, draft.Id.ToString(), SyncRequestOrigin.System,
                new Dictionary<string, string> { [ListingPublishSyncKinds.RoundPayloadKey] = (round + 1).ToString(CultureInfo.InvariantCulture) }, NotBefore: now + wait),
                cancellationToken);
            return SyncExecution.Ok;
        }

        // CA 8: as quatro conferências sem achar: "Não publicado: erro" com "Tentar de novo" (nunca sai sozinha).
        draft.MarkFailed("Não achamos o anúncio no canal depois de 4 conferências. Confira no canal antes de usar Tentar de novo.", now);
        await db.SaveChangesAsync(cancellationToken);
        await Notices.RecordAsync(account.Id, draft.Id, HealthKinds.ListingPublishChecking, HealthSeverity.Warning,
            "O anúncio não foi achado no canal depois da criação sem resposta: confira e use Tentar de novo.", cancellationToken);
        await Notices.NotifyAsync(draft, "Anúncio não publicado: confira no canal e tente de novo", "failed", cancellationToken);
        return SyncExecution.Ok;
    }

    /// <summary>M1: a conferência esgotou as tentativas (o canal não respondeu): a ficha sai de "Conferindo no canal" para "Não publicado: erro".</summary>
    public async Task OnDeadLetteredAsync(Guid accountId, string key, CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(key, out var draftId))
        {
            return;
        }

        var draft = await db.ListingDrafts.FirstOrDefaultAsync(d => d.Id == draftId && d.AccountId == accountId && !d.IsDeleted && d.Status == ListingDraftStatus.Checking,
            cancellationToken);
        if (draft is not null)
        {
            await ListingPublishFlow.FailAsync(db, Notices, draft, "Não conseguimos conferir no canal: ele não respondeu. Confira no canal antes de usar Tentar de novo.",
                clock.GetUtcNow(), cancellationToken);
        }
    }
}

/// <summary>
/// <c>listing.moderation</c> (MKT-06d CA 10 a 12): lê a revisão do canal do anúncio publicado pela ficha e traduz: aguardando = "Em revisão no canal"; aprovado =
/// "Publicado"; pede correção ou escondeu = "Reprovado pelo canal" com o motivo e como corrigir (texto limpo, até 500, sem HTML nem link); cancelado sem volta =
/// "Encerrado". Sem mudança, nada é gravado. Uma chamada.
/// </summary>
public sealed class ListingModerationExecutor(IMarketplacesDb db, IServiceProvider services, TimeProvider clock) : ISyncExecutor
{
    private ListingPublishNotices Notices => services.GetRequiredService<ListingPublishNotices>();

    public string Kind => ListingPublishSyncKinds.Moderation;

    public SyncPriority Priority => SyncPriority.Sweep;

    public IReadOnlyCollection<string> PayloadKeys => [];

    /// <summary>MKT-06h2: o que o conector declara para a leitura da revisão (a situação e o motivo).</summary>
    public int CallCost(IMarketplaceConnector connector)
    {
        ArgumentNullException.ThrowIfNull(connector);
        return Math.Clamp(connector.GetModerationCalls, 1, 5);
    }

    public async Task<SyncExecution> ExecuteAsync(SyncContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var accountId = context.Call.Account.AccountId;
        if (!context.Connector.Capabilities.HasFlag(ConnectorCapabilities.ListingPublish) || !Guid.TryParse(context.Key, out var draftId))
        {
            return SyncExecution.NoCall;
        }

        var draft = await db.ListingDrafts.FirstOrDefaultAsync(d => d.Id == draftId && d.AccountId == accountId && !d.IsDeleted
            && (d.Status == ListingDraftStatus.UnderReview || d.Status == ListingDraftStatus.Published || d.Status == ListingDraftStatus.Rejected), cancellationToken);
        var listing = draft is null ? null : await ListingDescriptionTarget.FindAsync(db, accountId, draftId, cancellationToken);
        if (draft is null || listing is null)
        {
            return SyncExecution.NoCall;
        }

        var result = await context.Connector.GetModerationAsync(context.Call, listing.ExternalId, cancellationToken);
        if (result is null || (result.IsSuccess && (result.Value is null || !Enum.IsDefined(result.Value.State)
                || (result.Value.Section is { } s && !Enum.IsDefined(s)))))
        {
            return SyncExecution.Fail(ConnectorError.Rejected(ConnectorGuard.InvalidValueCode, ConnectorGuard.InvalidValueMessage));
        }

        if (!result.IsSuccess)
        {
            // O anúncio não existe mais: a releitura do anúncio marca como removido; aqui nada muda.
            return result.Error is ConnectorError.NotFoundError ? SyncExecution.Ok : SyncExecution.Fail(ConnectorGuard.CheckError(result.Error));
        }

        var moderation = result.Value;
        var now = clock.GetUtcNow();
        var reason = ChannelText.Clean(moderation.Reason, ListingModerationLimits.TextMax);
        var remedy = ChannelText.Clean(moderation.Remedy, ListingModerationLimits.TextMax);
        switch (moderation.State)
        {
            case ChannelModerationState.Pending or ChannelModerationState.Approved:
            {
                var changed = draft.MarkModeration(moderation.State == ChannelModerationState.Approved, now);
                if (changed.IsSuccess && changed.Value)
                {
                    await db.SaveChangesAsync(cancellationToken);
                    if (draft.Status == ListingDraftStatus.Published)
                    {
                        await Notices.ResolveAsync(accountId, draft.Id, cancellationToken);
                    }
                }

                return SyncExecution.Ok;
            }

            case ChannelModerationState.Cancelled:
                if (draft.CloseByChannel(reason ?? "O canal cancelou o anúncio sem dizer o motivo.", now).IsSuccess)
                {
                    await db.SaveChangesAsync(cancellationToken);
                    await Notices.NotifyAsync(draft, "O canal encerrou o anúncio: crie outra ficha a partir desta", "closed", cancellationToken);
                }

                return SyncExecution.Ok;

            default:
                await ListingPublishFlow.RejectAsync(db, Notices, draft, reason, remedy, ListingModerationRules.SectionOf(moderation.Section), now, cancellationToken);
                return SyncExecution.Ok;
        }
    }
}

/// <summary>
/// <c>listing.fees</c> (MKT-06d CA 2): a tarifa estimada pelo canal por tipo de anúncio, para o preço e a categoria de agora, guardada para a prévia desta ficha.
/// Canal que não informa: guardado como "não informa" (a prévia diz "Tarifa: o canal não informa antes da venda"). Só tarifa em real, não negativa, até o preço.
/// </summary>
public sealed class ListingFeesExecutor(IMarketplacesDb db, IServiceProvider services, TimeProvider clock) : ISyncExecutor
{
    private ListingPublishPreviewReader Previews => services.GetRequiredService<ListingPublishPreviewReader>();

    public string Kind => ListingPublishSyncKinds.Fees;

    public SyncPriority Priority => SyncPriority.Sweep;

    public IReadOnlyCollection<string> PayloadKeys => [];

    public int CallCost(IMarketplaceConnector connector)
    {
        ArgumentNullException.ThrowIfNull(connector);
        return Math.Clamp(connector.EstimateFeesCalls, 1, 5);
    }

    public async Task<SyncExecution> ExecuteAsync(SyncContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var accountId = context.Call.Account.AccountId;
        if (!Guid.TryParse(context.Key, out var draftId))
        {
            return SyncExecution.NoCall;
        }

        var account = await db.ChannelAccounts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == accountId && a.Status == ChannelAccountStatus.Connected, cancellationToken);
        var draft = account is null ? null
            : await db.ListingDrafts.AsNoTracking().FirstOrDefaultAsync(d => d.Id == draftId && d.AccountId == accountId && !d.IsDeleted && d.Status != ListingDraftStatus.Closed,
                cancellationToken);
        if (account is null || draft is null || await Previews.FeeRequestAsync(account, draft, cancellationToken) is not { } request)
        {
            return SyncExecution.NoCall;
        }

        var result = await context.Connector.EstimateFeesAsync(context.Call, draft.CategoryId, request.Types, request.Price, cancellationToken);
        if (result is null || (result.IsSuccess && result.Value is null))
        {
            return SyncExecution.Fail(ConnectorError.Rejected(ConnectorGuard.InvalidValueCode, ConnectorGuard.InvalidValueMessage));
        }

        FeeReadData read;
        if (result.IsSuccess)
        {
            var fees = result.Value.Where(f => f is not null && request.Types.Contains(f.ListingType, StringComparer.Ordinal)
                    && string.Equals(f.Currency, "BRL", StringComparison.Ordinal) && ListingPublishRules.IsFeeReadable(f.Fee, request.Price))
                .DistinctBy(f => f.ListingType, StringComparer.Ordinal).Select(f => new FeeReadItem(f.ListingType, f.Fee)).ToList();
            read = new FeeReadData(true, fees);
        }
        else if (result.Error is ConnectorError.RejectedError)
        {
            read = new FeeReadData(false, []);
        }
        else
        {
            return SyncExecution.Fail(ConnectorGuard.CheckError(result.Error));
        }

        await ListingPublishFlow.SaveReadAsync(db, draft.Id, ListingDraftReadKind.Fees, request.Key, read.Serialize(), clock.GetUtcNow(), cancellationToken);
        return SyncExecution.Ok;
    }
}

/// <summary>O que publicar, conferir e revisar fazem em comum (procura, achados, recusa, conferência).</summary>
internal static class ListingPublishFlow
{
    public sealed record SearchOutcome(IReadOnlyList<ChannelListingMatch> Matches, ConnectorError? Error);

    /// <summary>Tolerância de relógio entre o ERP e o canal na data de criação do anúncio achado.</summary>
    private static readonly TimeSpan ClockSkew = TimeSpan.FromMinutes(2);

    /// <summary>
    /// Procura pelo SKU (CA 7): só anúncios do vendedor da conta, com o SKU da ficha, criados depois do início do ciclo, do mesmo tipo de anúncio, que o ERP não
    /// conhecia antes do ciclo nem são de outra ficha. Achado com a chave desta tentativa vale sozinho.
    /// </summary>
    public static Task<SearchOutcome> SearchAsync(
        IMarketplacesDb db, IMarketplaceConnector connector, ChannelCall call, ChannelAccount account, ListingDraft draft, CancellationToken cancellationToken) =>
        SearchAsync(db, connector, call, account, draft, draft.Sku, draft.PublishAttemptKey, cancellationToken);

    /// <summary>MKT-06e: a mesma procura para uma variação da família (o SKU e a chave da tentativa dela).</summary>
    public static async Task<SearchOutcome> SearchAsync(
        IMarketplacesDb db, IMarketplaceConnector connector, ChannelCall call, ChannelAccount account, ListingDraft draft, string sku, Guid? attemptKey,
        CancellationToken cancellationToken)
    {
        var since = draft.PublishStartedAt ?? draft.UpdatedAt;
        var key = attemptKey?.ToString();
        var result = await connector.FindListingsBySkuAsync(call, sku, since, cancellationToken);
        if (result is null || (result.IsSuccess && result.Value is null))
        {
            return new([], ConnectorError.Rejected(ConnectorGuard.InvalidValueCode, ConnectorGuard.InvalidValueMessage));
        }

        if (!result.IsSuccess)
        {
            return new([], ConnectorGuard.CheckError(result.Error));
        }

        var candidates = result.Value.Where(m => m?.Listing is not null && ChannelValues.IsExternalId(m.Listing.ExternalId)
                && string.Equals(m.Listing.SellerId, account.SellerId, StringComparison.Ordinal)
                && (m.Listing.SellerSku is null
                    ? key is not null && string.Equals(m.AttemptKey, key, StringComparison.OrdinalIgnoreCase) // B1: sem SKU, só com a chave exata desta tentativa
                    : string.Equals(m.Listing.SellerSku.Trim(), sku, StringComparison.OrdinalIgnoreCase))
                && (m.CreatedAt is null || m.CreatedAt >= since - ClockSkew)
                && (draft.ListingType is null || m.ListingType is null || string.Equals(m.ListingType, draft.ListingType, StringComparison.Ordinal)))
            .DistinctBy(m => m.Listing.ExternalId, StringComparer.Ordinal).Take(20).ToList();
        if (candidates.Count == 0)
        {
            return new([], null);
        }

        var ids = candidates.Select(m => m.Listing.ExternalId).ToArray();
        var accountId = account.Id;
        var draftId = draft.Id;
        var known = await db.Listings.AsNoTracking().Where(l => l.AccountId == accountId && ids.Contains(l.ExternalId))
            .Select(l => new { l.ExternalId, l.DraftId, l.FirstSeenAt }).ToListAsync(cancellationToken);
        var excluded = known.Where(l => (l.DraftId is { } other && other != draftId) || (l.DraftId is null && l.FirstSeenAt < since - ClockSkew))
            .Select(l => l.ExternalId).ToHashSet(StringComparer.Ordinal);
        candidates = candidates.Where(m => !excluded.Contains(m.Listing.ExternalId)).ToList();
        var exact = key is null ? [] : candidates.Where(m => string.Equals(m.AttemptKey, key, StringComparison.OrdinalIgnoreCase)).ToList();
        return new(exact.Count == 1 ? exact : candidates, null);
    }

    /// <summary>
    /// Um achado: segue a publicação com ele (CA 5); achado que não passa no saneamento não é "em dobro" (B2), fica conferindo com o aviso próprio. Mais de um:
    /// "Pode haver anúncio em dobro: confira no canal", com a lista para "Ver no canal". Os dois casos têm teto (<see cref="ListingPublishRules.DuplicateCeiling"/>):
    /// passado, a ficha vai a "Não publicado: erro" com o motivo e o alerta fica aberto. <paramref name="price"/>, <paramref name="minimum"/> e
    /// <paramref name="quantity"/> são o alvo de agora; o publicado é o que o canal mostra (M3).
    /// </summary>
    public static async Task ResolveMatchesAsync(
        IMarketplacesDb db, ListingPublishNotices notices, ListingPublishAdopter adopter, IMarketplaceConnector connector, ChannelAccount account,
        ListingDraft draft, IReadOnlyList<ChannelListingMatch> matches, decimal price, decimal? minimum, int quantity, string contentHash, DateTimeOffset now,
        IReadOnlyList<PlannedVariant>? variants, CancellationToken cancellationToken)
    {
        if (draft.Status == ListingDraftStatus.Publishing)
        {
            // "Tentar de novo" achou: a ficha passa por "Conferindo no canal" e segue como a conferência (as transições são as mesmas).
            draft.MarkChecking(now);
            await db.SaveChangesAsync(cancellationToken);
        }

        var expired = ListingPublishRules.AttemptWaited(draft.PublishAttemptAt, draft.PublishStartedAt, now, ListingPublishRules.DuplicateCeiling);
        if (matches.Count == 1)
        {
            if (await adopter.AdoptAsync(account, draft, matches[0].Listing, connector.ChannelHosts ?? [], price, minimum, quantity, contentHash, variants, cancellationToken))
            {
                return;
            }

            await notices.RecordAsync(account.Id, draft.Id, HealthKinds.ListingPublishChecking, HealthSeverity.Warning,
                "Achamos no canal um anúncio com este SKU que não deu para ligar a esta ficha: confira no canal.", cancellationToken);
            if (expired)
            {
                await FailAsync(db, notices, draft, "Achamos no canal um anúncio com este SKU que não deu para ligar a esta ficha: confira no canal antes de usar Tentar de novo.",
                    now, cancellationToken);
            }

            return;
        }

        var hosts = connector.ChannelHosts ?? [];
        var items = matches.Select(m => new MatchReadItem(m.Listing.ExternalId, ListingText.SafeLink(m.Listing.Permalink, hosts))).ToList();
        await SaveReadAsync(db, draft.Id, ListingDraftReadKind.Matches, "matches", ListingSpecReader.Serialize(items), now, cancellationToken);
        await notices.RecordAsync(account.Id, draft.Id, HealthKinds.ListingPossibleDuplicate, HealthSeverity.Warning, "Pode haver anúncio em dobro: confira no canal.",
            cancellationToken);
        await notices.NotifyAsync(draft, "Pode haver anúncio em dobro: confira no canal", "duplicate", cancellationToken);
        if (expired)
        {
            await FailAsync(db, notices, draft, ListingPublishRules.DuplicateNote, now, cancellationToken);
        }
    }

    /// <summary>Erro do canal que não muda com nova tentativa (recusa, conflito, não achado): a ficha não fica esperando a fila (M1).</summary>
    public static bool IsFinal(ConnectorError error) => error is ConnectorError.RejectedError or ConnectorError.ConflictError or ConnectorError.NotFoundError;

    /// <summary>O motivo de um erro sem volta, com o texto seguro da recusa (nunca o texto cru do canal).</summary>
    public static string FinalNote(string step, ConnectorError error) => error is ConnectorError.RejectedError rejected
        ? step + " foi recusada: " + (ChannelText.Clean(rejected.SafeMessage, ListingDraftRules.MessageMax - 80) ?? "o canal não disse o motivo.") + " Use Tentar de novo depois de conferir."
        : step + " não deu certo: o canal recusou o pedido. Confira no canal e use Tentar de novo.";

    /// <summary>"Não publicado: erro" com o motivo e o aviso a quem publicou (M1). Ficha que já saiu daí: nada muda.</summary>
    public static async Task FailAsync(IMarketplacesDb db, ListingPublishNotices notices, ListingDraft draft, string note, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (draft.MarkFailed(note, now).IsFailure)
        {
            return;
        }

        await db.SaveChangesAsync(cancellationToken);
        await notices.NotifyAsync(draft, "Anúncio não publicado: veja o motivo e use Tentar de novo",
            "failed:" + now.UtcTicks.ToString(CultureInfo.InvariantCulture), cancellationToken);
    }

    /// <summary>"Conferindo no canal" (CA 7): a criação não é repetida; a primeira conferência sai em 1 minuto.</summary>
    public static async Task ToCheckingAsync(
        IMarketplacesDb db, ISyncQueue queue, ListingPublishNotices notices, ChannelAccount account, ListingDraft draft, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (draft.MarkChecking(now).IsFailure)
        {
            return;
        }

        await db.SaveChangesAsync(cancellationToken);
        await queue.EnqueueAsync(new SyncEnqueueRequest(account.Id, ListingPublishSyncKinds.Check, draft.Id.ToString(), SyncRequestOrigin.System,
            new Dictionary<string, string> { [ListingPublishSyncKinds.RoundPayloadKey] = "1" }, NotBefore: now + ListingPublishRules.CheckOffsets[0]), cancellationToken);
        await notices.RecordAsync(account.Id, draft.Id, HealthKinds.ListingPublishChecking, HealthSeverity.Info,
            "Não tivemos a resposta do canal. Estamos procurando o anúncio antes de tentar de novo.", cancellationToken);
    }

    /// <summary>"Reprovado pelo canal" (CA 9 e 10): motivo limpo, aviso a quem publicou e na Saúde (informativo, fora da contagem de erro).</summary>
    public static async Task RejectAsync(
        IMarketplacesDb db, ListingPublishNotices notices, ListingDraft draft, string? reason, string? remedy, string? section, DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var clean = ChannelText.Clean(reason, ListingModerationLimits.TextMax) ?? "O canal não disse o motivo.";
        var marked = draft.MarkRejected(clean, ChannelText.Clean(remedy, ListingModerationLimits.TextMax), section, now);
        if (marked.IsFailure || !marked.Value)
        {
            return;
        }

        await db.SaveChangesAsync(cancellationToken);
        await notices.RecordAsync(draft.AccountId, draft.Id, HealthKinds.ListingChannelRejected, HealthSeverity.Info, "Anúncio reprovado pelo canal: confira o motivo na ficha.",
            cancellationToken);
        await notices.NotifyAsync(draft, "Anúncio reprovado pelo canal: veja o motivo e corrija", "rejected:" + now.UtcTicks.ToString(CultureInfo.InvariantCulture), cancellationToken);
    }

    /// <summary>As causas da validação no canal, limpas (as mesmas regras da conferência da 06b).</summary>
    public static List<SpecCheckCause> Causes(IReadOnlyList<ListingCheckCauseData> causes) =>
        causes.Where(c => c is not null)
            .Select(c => new SpecCheckCause(ChannelValues.IsExternalId(c.AttributeId) ? c.AttributeId : null, ChannelValues.IsExternalId(c.Code) ? c.Code : "channel",
                ChannelText.Clean(c.Message, ListingDraftRules.MessageMax) ?? "O canal recusou a ficha sem dizer o motivo.", c.Blocking))
            .Take(ListingSpecLimits.MaxCauses).ToList();

    /// <summary>Guarda uma leitura do canal para a ficha (uma linha por ficha e tipo).</summary>
    public static async Task SaveReadAsync(
        IMarketplacesDb db, Guid draftId, ListingDraftReadKind kind, string inputKey, string data, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var row = await db.ListingDraftChannelReads.FirstOrDefaultAsync(r => r.DraftId == draftId && r.Kind == kind, cancellationToken);
        if (row is null)
        {
            db.ListingDraftChannelReads.Add(ListingDraftChannelRead.Create(draftId, kind, inputKey, data, now));
        }
        else if (string.Equals(row.InputKey, inputKey, StringComparison.Ordinal) && string.Equals(row.Data, data, StringComparison.Ordinal))
        {
            return; // B4: a mesma leitura de novo não grava
        }
        else
        {
            row.Replace(inputKey, data, now);
        }

        await db.SaveChangesAsync(cancellationToken);
    }
}
