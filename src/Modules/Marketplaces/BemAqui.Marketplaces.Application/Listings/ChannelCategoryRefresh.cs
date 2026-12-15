using BemAqui.BuildingBlocks.Jobs;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Application.Queue;
using BemAqui.Marketplaces.Domain;
using BemAqui.Platform.Contracts;
using Microsoft.Extensions.Logging;

namespace BemAqui.Marketplaces.Application.Listings;

/// <summary>Resultado de uma rodada do job de categorias de um canal (para o log e o teste): só o canal, o código e contagens.</summary>
public sealed record ChannelCategoryRunResult(string Channel, string Outcome, int Read = 0, int Gone = 0, int Failed = 0, int Discarded = 0)
{
    public const string Done = "done";
    public const string Idle = "idle";
    public const string AppUnavailable = "app_unavailable";
}

/// <summary>
/// O <b>job de plataforma</b> que escreve o cache de categorias dos canais (MKT-06b CA 1 a 3, R-07, R-09). É o único escritor do cache: lê o canal com o acesso
/// do <b>dono do aplicativo</b> (em memória, como a conferência dos avisos perdidos da MKT-01b2), nunca com o token de uma conta de empresa, e grava no catálogo
/// pelo <see cref="IChannelCategoryCacheWriter"/>. Não abre banco de empresa nem recebe <c>tenantId</c>: a categoria é do canal, não de uma empresa. Atende os
/// pedidos coalescidos (um por canal e categoria); cada chamada gasta da cota do aplicativo. Todo texto do canal é limpo e cortado (CA 13); id fora da forma é
/// descartado e contado; categoria com mais de 400 atributos ou atributo com mais de 500 valores grava só o teto e registra (CA 1).
/// </summary>
public sealed partial class ChannelCategoryRefresh(
    ConnectorRegistry registry, IMarketplaceDirectory directory, ChannelAppOwnerAccess access, IChannelCategoryCacheWriter cache, TimeProvider clock, ILogger<ChannelCategoryRefresh> logger)
{
    /// <summary>Pedidos atendidos por canal em cada rodada.</summary>
    public const int BatchSize = 20;

    public static readonly TimeSpan Lease = TimeSpan.FromMinutes(5);

    /// <summary>Espera depois de uma falha do canal (o pedido volta sozinho).</summary>
    public static readonly TimeSpan RetryAfter = TimeSpan.FromMinutes(15);

    public const int MaxAttempts = 5;

    public async Task<IReadOnlyList<ChannelCategoryRunResult>> RunAsync(CancellationToken cancellationToken = default)
    {
        var results = new List<ChannelCategoryRunResult>();
        var due = await cache.ChannelsDueAsync(clock.GetUtcNow(), cancellationToken);
        foreach (var connector in registry.Connectors.Where(c => c.SpecRules.UsesCategories && due.Contains(c.Channel, StringComparer.Ordinal))
                     .OrderBy(c => c.Channel, StringComparer.Ordinal))
        {
            results.Add(await RunChannelAsync(connector, cancellationToken));
        }

        return results;
    }

    public async Task<ChannelCategoryRunResult> RunChannelAsync(IMarketplaceConnector connector, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connector);
        var channel = connector.Channel;
        var now = clock.GetUtcNow();
        if (await directory.AppAsync(channel, cancellationToken) is not { ClientId.Length: > 0 } app || app.Status is not ("Active" or "Testing") || app.Paused
            || await directory.AppPausedUntilAsync(channel, now, cancellationToken) is not null)
        {
            return new ChannelCategoryRunResult(channel, ChannelCategoryRunResult.AppUnavailable);
        }

        var claimed = await cache.ClaimAsync(channel, BatchSize, Lease, now, cancellationToken);
        if (claimed.Count == 0)
        {
            return new ChannelCategoryRunResult(channel, ChannelCategoryRunResult.Idle);
        }

        var call = await AppCallAsync(connector, app, cancellationToken);
        if (call is null)
        {
            foreach (var id in claimed)
            {
                await cache.FailAsync(channel, id, "app_access", clock.GetUtcNow() + RetryAfter, false, cancellationToken);
            }

            return new ChannelCategoryRunResult(channel, ChannelCategoryRunResult.AppUnavailable);
        }

        var result = new ChannelCategoryRunResult(channel, ChannelCategoryRunResult.Done);
        for (var index = 0; index < claimed.Count; index++)
        {
            var id = claimed[index];
            if (result.Outcome == ChannelCategoryRunResult.AppUnavailable)
            {
                // B4: o canal recusou o acesso do aplicativo: os itens que sobraram do lote ficam para depois, sem chamada (a cota é de todas as empresas).
                await cache.FailAsync(channel, id, "app_access", clock.GetUtcNow() + RetryAfter, false, cancellationToken);
                continue;
            }

            // MKT-06h1: a reserva é o que a leitura pode gastar (a árvore: uma; a categoria: ela e os atributos, que o conector declara), e o que não for usado
            // (galho sem atributos, categoria sumida, falha no meio) volta à cota do aplicativo.
            var declared = id is null ? 1 : 1 + Math.Max(1, connector.CategoryAttributesCalls);
            var window = SyncPolicy.WindowOf(clock.GetUtcNow());
            if (!await ReserveAsync(connector, declared, window, cancellationToken))
            {
                await cache.FailAsync(channel, id, "rate_limited", clock.GetUtcNow() + RetryAfter, false, cancellationToken);
                continue;
            }

            var meter = new ChannelCallMeter();
            try
            {
                result = id is null ? await RootAsync(connector, call, meter, result, cancellationToken) : await CategoryAsync(connector, call, id, meter, result, cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                // Só o tipo do erro vai ao log: nunca o token nem a resposta do canal. B2: o que ficou pela metade no contexto sai antes de gravar a falha.
                LogFailed(logger, channel, ex.GetType().Name);
                cache.Discard();
                await cache.FailAsync(channel, id, "error", clock.GetUtcNow() + RetryAfter, false, CancellationToken.None);
                result = result with { Failed = result.Failed + 1 };
            }

            await ReleaseAsync(connector, declared - meter.Made, window);
        }

        LogDone(logger, channel, result.Read, result.Gone, result.Failed, result.Discarded);
        return result;
    }

    private async Task<ChannelCategoryRunResult> RootAsync(
        IMarketplaceConnector connector, ChannelCall call, ChannelCallMeter meter, ChannelCategoryRunResult result, CancellationToken cancellationToken)
    {
        var channel = connector.Channel;
        var roots = await connector.ListRootCategoriesAsync(call, meter, cancellationToken);
        if (roots is null || !roots.IsSuccess || roots.Value is null)
        {
            return await FailAsync(channel, null, roots?.Error, result, cancellationToken);
        }

        var (children, discarded) = Children(roots.Value, connector.SpecRules);
        await cache.SaveChildrenAsync(channel, Site(connector), null, string.Empty, children, clock.GetUtcNow(), cancellationToken);
        await cache.DoneAsync(channel, null, cancellationToken);
        return result with { Read = result.Read + 1, Discarded = result.Discarded + discarded };
    }

    private async Task<ChannelCategoryRunResult> CategoryAsync(
        IMarketplaceConnector connector, ChannelCall call, string categoryId, ChannelCallMeter meter, ChannelCategoryRunResult result, CancellationToken cancellationToken)
    {
        var channel = connector.Channel;
        var now = clock.GetUtcNow();
        var read = await connector.GetCategoryAsync(call, categoryId, meter, cancellationToken);
        if (read is { Error: ConnectorError.NotFoundError })
        {
            // Sumiu do canal: "Não aceita mais anúncios"; as fichas em Rascunho ou Pronta ganham a pendência no próximo recálculo (CA 3).
            await cache.MarkGoneAsync(channel, categoryId, null, now, cancellationToken);
            await cache.DoneAsync(channel, categoryId, cancellationToken);
            return result with { Gone = result.Gone + 1 };
        }

        var rules = connector.SpecRules;
        if (read is null || !read.IsSuccess || read.Value is not { } category || category.Id is null || !string.Equals(rules.CategoryKey(category.Id), categoryId, StringComparison.Ordinal))
        {
            return await FailAsync(channel, categoryId, read?.Error, result, cancellationToken);
        }

        // B1: categoria de outro site do canal não entra no cache deste canal (descartada e contada; o pedido sai).
        if (!string.IsNullOrEmpty(connector.CategorySite) && category.Site is not null && !string.Equals(category.Site, connector.CategorySite, StringComparison.Ordinal))
        {
            await cache.DoneAsync(channel, categoryId, cancellationToken);
            return result with { Discarded = result.Discarded + 1 };
        }

        if (!category.Enabled || category.MigratedTo is not null)
        {
            var target = ChannelValues.IsExternalId(category.MigratedTo) ? rules.CategoryKey(category.MigratedTo!) : null;
            await cache.MarkGoneAsync(channel, categoryId, target, now, cancellationToken);
            await cache.DoneAsync(channel, categoryId, cancellationToken);
            return result with { Gone = result.Gone + 1 };
        }

        var path = category.Path.Where(p => p is not null && ChannelValues.IsExternalId(p.Id)).Select(p => ChannelText.Clean(p.Name, ListingSpecLimits.NameMax))
            .Where(n => n is not null).ToList();
        var name = ChannelText.Clean(category.Name, ListingSpecLimits.NameMax) ?? categoryId;
        if (path.Count == 0 || path[^1] != name)
        {
            path.Add(name);
        }

        var pathText = string.Join(" > ", path);
        pathText = pathText.Length > ListingSpecLimits.PathMax ? pathText[^ListingSpecLimits.PathMax..] : pathText;
        var parent = category.Path.Where(p => p is not null && ChannelValues.IsExternalId(p.Id)).Select(p => rules.CategoryKey(p.Id)).Where(p => p != categoryId).LastOrDefault();
        var (children, discarded) = Children(category.Children ?? [], rules);
        var isLeaf = children.Count == 0;
        var attributes = new List<ChannelCategoryAttributeWrite>();
        var truncated = false;
        if (isLeaf)
        {
            var read2 = await connector.GetCategoryAttributesAsync(call, categoryId, meter, cancellationToken);
            if (read2 is null || !read2.IsSuccess || read2.Value is null)
            {
                return await FailAsync(channel, categoryId, read2?.Error, result, cancellationToken);
            }

            (attributes, truncated, var dropped) = Attributes(read2.Value);
            discarded += dropped;
            if (truncated)
            {
                LogTruncated(logger, channel, categoryId);
            }
        }

        var write = new ChannelCategoryWrite(categoryId, Site(connector), name, pathText, parent, isLeaf, isLeaf && category.ListingAllowed, category.CatalogOnly,
            category.MaxTitleLength, category.MaxPictures, category.MaxPicturesPerVariation, category.MaxVariations,
            (category.Conditions ?? []).Where(Enum.IsDefined).Select(c => c.ToString()).Distinct().ToList());
        await cache.SaveCategoryAsync(channel, write, attributes, truncated, now, cancellationToken);
        if (children.Count > 0)
        {
            await cache.SaveChildrenAsync(channel, Site(connector), categoryId, pathText, children, now, cancellationToken);
        }

        await cache.DoneAsync(channel, categoryId, cancellationToken);
        return result with { Read = result.Read + 1, Discarded = result.Discarded + discarded };
    }

    /// <summary>Filhos da árvore: id na forma conferida (CA 13; fora dela, descartado e contado) e nome limpo.</summary>
    private static (List<ChannelCategoryChildWrite> Children, int Discarded) Children(IReadOnlyList<ChannelCategoryNodeData> nodes, ListingSpecRules rules)
    {
        var kept = new List<ChannelCategoryChildWrite>();
        var discarded = 0;
        foreach (var node in nodes)
        {
            if (node is null || !ChannelValues.IsExternalId(node.Id) || ChannelText.Clean(node.Name, ListingSpecLimits.NameMax) is not { } name)
            {
                discarded++;
                continue;
            }

            kept.Add(new ChannelCategoryChildWrite(rules.CategoryKey(node.Id), name, node.IsLeaf));
        }

        return (kept, discarded);
    }

    /// <summary>Atributos limpos (CA 1 e 13): no máximo 400, cada um com no máximo 500 valores, etiquetas só da lista fechada, textos cortados.</summary>
    public static (List<ChannelCategoryAttributeWrite> Attributes, bool Truncated, int Discarded) Attributes(IReadOnlyList<ChannelAttributeData> read)
    {
        ArgumentNullException.ThrowIfNull(read);
        var kept = new List<ChannelCategoryAttributeWrite>();
        var discarded = 0;
        var truncated = false;
        foreach (var attribute in read)
        {
            if (attribute is null || !ChannelValues.IsExternalId(attribute.Id) || ChannelText.Clean(attribute.Name, ListingSpecLimits.NameMax) is not { } name
                || !Enum.IsDefined(attribute.Type))
            {
                discarded++;
                continue;
            }

            if (kept.Count >= ListingSpecLimits.MaxAttributes)
            {
                truncated = true;
                break;
            }

            var values = new List<ChannelAttributeValueInfo>();
            foreach (var value in attribute.Values ?? [])
            {
                if (value is null || !ChannelValues.IsExternalId(value.Id) || ChannelText.Clean(value.Name, ListingSpecLimits.ValueMax) is not { } valueName)
                {
                    discarded++;
                    continue;
                }

                if (values.Count >= ListingSpecLimits.MaxValues)
                {
                    truncated = true;
                    break;
                }

                values.Add(new ChannelAttributeValueInfo(value.Id, valueName));
            }

            var units = (attribute.Units ?? []).Select(u => ChannelText.Clean(u, ListingSpecLimits.UnitMax)).Where(u => u is not null).Select(u => u!)
                .Distinct(StringComparer.Ordinal).Take(ListingSpecLimits.MaxUnits).ToList();
            var tags = (attribute.Tags ?? []).Where(ChannelAttributeTags.IsKnown).Distinct(StringComparer.Ordinal).ToList();
            kept.Add(new ChannelCategoryAttributeWrite(attribute.Id, name, attribute.Type.ToString(), units,
                attribute.MaxLength is > 0 and <= ListingSpecLimits.ValueMax ? attribute.MaxLength : null, tags, values));
        }

        return (kept, truncated, discarded);
    }

    private async Task<ChannelCategoryRunResult> FailAsync(string channel, string? categoryId, ConnectorError? error, ChannelCategoryRunResult result, CancellationToken cancellationToken)
    {
        var code = Notices.AppMissedNoticesConference.ErrorCode(error);
        await cache.FailAsync(channel, categoryId, code, clock.GetUtcNow() + RetryAfter, false, cancellationToken);
        LogFailed(logger, channel, code);
        return error is ConnectorError.AppUnauthorizedError
            ? result with { Failed = result.Failed + 1, Outcome = ChannelCategoryRunResult.AppUnavailable }
            : result with { Failed = result.Failed + 1 };
    }

    private async Task<ChannelCall?> AppCallAsync(IMarketplaceConnector connector, MarketplaceAppInfo app, CancellationToken cancellationToken)
    {
        if (await access.AppAsync(app, cancellationToken) is not { } channelApp || !await ReserveAsync(connector, 1, SyncPolicy.WindowOf(clock.GetUtcNow()), cancellationToken))
        {
            return null;
        }

        var limits = connector.Limits;
        var maxAccess = app.MaxAccessLifetimeSeconds is { } seconds ? TimeSpan.FromSeconds(seconds) : limits.MaxAccessLifetime;
        var tokens = ConnectorGuard.CheckTokens(await connector.RequestAppAccessAsync(channelApp, cancellationToken), maxAccess, limits.MaxRefreshLifetime, requireRefresh: false);
        // O job não é de conta nenhuma: a chamada leva só o acesso do dono do aplicativo (em memória) e os limites do canal.
        return tokens.IsSuccess ? new ChannelCall(new ChannelAccountRef(Guid.Empty, string.Empty), ChannelTokenStore.ForFreshTokens(tokens.Value), limits) : null;
    }

    /// <summary>Chamadas da cota do aplicativo (todas as empresas): sem cota, o pedido volta depois.</summary>
    private async Task<bool> ReserveAsync(IMarketplaceConnector connector, int calls, DateTimeOffset window, CancellationToken cancellationToken)
    {
        if (connector.Limits.CallsPerMinutePerApp is not { } appLimit)
        {
            return true;
        }

        var reserved = await directory.ReserveQuotaAsync(connector.Channel, appLimit, calls, window, clock.GetUtcNow(), cancellationToken);
        if (reserved >= calls)
        {
            return true;
        }

        // Reserva parcial: nada sai, e o pedaço reservado volta à cota.
        await ReleaseAsync(connector, reserved, window);
        return false;
    }

    /// <summary>Devolve à cota do aplicativo as chamadas reservadas e não feitas (sem cota declarada, não houve reserva).</summary>
    private async Task ReleaseAsync(IMarketplaceConnector connector, int calls, DateTimeOffset window)
    {
        if (calls > 0 && connector.Limits.CallsPerMinutePerApp is not null)
        {
            await directory.ReleaseQuotaAsync(connector.Channel, calls, window, clock.GetUtcNow(), CancellationToken.None);
        }
    }

    private static string Site(IMarketplaceConnector connector) => connector.CategorySite;

    [LoggerMessage(Level = LogLevel.Information, Message = "Categorias do canal {Channel}: {Read} lidas, {Gone} sumidas ou migradas, {Failed} com falha, {Discarded} descartadas")]
    private static partial void LogDone(ILogger logger, string channel, int read, int gone, int failed, int discarded);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Categorias do canal {Channel}: leitura não concluída ({Code})")]
    private static partial void LogFailed(ILogger logger, string channel, string code);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Categorias do canal {Channel}: a categoria {CategoryId} passou do teto de atributos ou valores; gravado só o teto")]
    private static partial void LogTruncated(ILogger logger, string channel, string categoryId);
}

public sealed record ChannelCategoriesArgs;

/// <summary>
/// Job <b>de plataforma</b> do cache de categorias (MKT-06b, R-09): a cada 2 minutos atende os pedidos de leitura de categoria de todos os canais. Não recebe
/// <c>tenantId</c> porque não é de empresa nenhuma e não abre banco de empresa: só lê o canal com o acesso do aplicativo e grava no catálogo.
/// </summary>
public sealed class ChannelCategoriesJob(ChannelCategoryRefresh refresh) : PlatformJob<ChannelCategoriesArgs>
{
    public const string Id = "marketplaces-channel-categories";
    public const string Cron = "*/2 * * * *";

    /// <summary>B2: uma execução por vez (a reserva com prazo já impede que dois trabalhadores peguem o mesmo pedido; isto evita gastar a cota em dobro).</summary>
    [Hangfire.DisableConcurrentExecution(timeoutInSeconds: 600)]
    public override Task ExecuteAsync(ChannelCategoriesArgs args, CancellationToken cancellationToken) => refresh.RunAsync(cancellationToken);
}
