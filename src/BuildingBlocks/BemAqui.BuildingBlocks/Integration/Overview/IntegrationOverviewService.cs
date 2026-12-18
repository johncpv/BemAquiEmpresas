using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using BemAqui.BuildingBlocks.Identity;
using BemAqui.BuildingBlocks.Sandbox;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.BuildingBlocks.Time;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BemAqui.BuildingBlocks.Integration.Overview;

public sealed class IntegrationOverviewOptions
{
    public const string Section = "IntegrationOverview";

    /// <summary>Tempo limite de cada fonte; passou, o cartão vira "não foi possível carregar" e os outros aparecem (falha parcial).</summary>
    public int SourceTimeoutMs { get; set; } = 1500;

    /// <summary>
    /// Quanto tempo o resultado bruto de cada fonte fica guardado por tenant (revisão de segurança da ITG-02: a Central e a pauta não refazem as consultas a
    /// cada GET). O filtro de módulo e de permissão por usuário roda depois do cache. Zero desliga.
    /// </summary>
    public int CacheSeconds { get; set; } = 30;
}

/// <summary>
/// Cache curto do resultado bruto das fontes da Central, por tenant (ITG-02). <see cref="Invalidate"/> descarta o que está guardado para o tenant (credencial
/// do Inter, integração fiscal, pedido ou decisão de liberação); vale nesta instância, nas outras o tempo curto do cache resolve.
/// </summary>
public interface IIntegrationOverviewCache
{
    void Invalidate(Guid? tenantId);
}

/// <summary>Guarda no <see cref="IMemoryCache"/> com uma geração por tenant na chave: invalidar sobe a geração e o que estava guardado deixa de ser lido.</summary>
public sealed class IntegrationOverviewCache(IMemoryCache cache) : IIntegrationOverviewCache
{
    private readonly ConcurrentDictionary<Guid, long> _generations = new();

    public void Invalidate(Guid? tenantId)
    {
        if (tenantId is { } id)
        {
            _generations.AddOrUpdate(id, 1, (_, current) => current + 1);
        }
    }

    internal string Key(Guid tenantId, string part) =>
        "itg-overview:" + tenantId.ToString("N") + ":" + _generations.GetValueOrDefault(tenantId).ToString(CultureInfo.InvariantCulture) + ":" + part;

    internal bool TryGet(string key, out IReadOnlyList<IntegrationStatus>? value) => cache.TryGetValue(key, out value);

    internal void Set(string key, IReadOnlyList<IntegrationStatus> value, TimeSpan ttl) => cache.Set(key, value, ttl);
}

/// <summary>Regras puras da Central (ITG-02): ordem dos cartões, tom pior, dias úteis e textos de prazo.</summary>
public static class IntegrationOverviewRules
{
    public const string FailureLabel = "Não foi possível carregar";

    public static string FailureMessage(string name) => "Não foi possível carregar a situação de " + name + ". Tente de novo em instantes.";

    /// <summary>Peso do cartão na ordem: crítico, alerta (e a fonte que falhou), informativo, ok, não começou e, por último, os com cadeado.</summary>
    public static int Rank(IntegrationCard card)
    {
        ArgumentNullException.ThrowIfNull(card);
        return card.State switch
        {
            IntegrationCardState.Locked => 10,
            IntegrationCardState.Failed => (int)IntegrationTone.Warning,
            _ => (int)card.Tone,
        };
    }

    /// <summary>Ordem da Central (parecer de UX); no empate, a ordem do catálogo.</summary>
    public static IReadOnlyList<IntegrationCard> Sort(IEnumerable<IntegrationCard> cards)
    {
        var order = IntegrationCatalog.All.Select((d, i) => (d.Key, i)).ToDictionary(x => x.Key, x => x.i, StringComparer.Ordinal);
        return [.. cards.OrderBy(Rank).ThenBy(c => order.GetValueOrDefault(c.Key, int.MaxValue))];
    }

    /// <summary>O tom mais grave entre as partes (Critical &lt; Warning &lt; Info &lt; Ok &lt; NotStarted na ordem de urgência).</summary>
    public static IntegrationTone Worst(IEnumerable<IntegrationTone> tones)
    {
        var list = tones.ToList();
        return list.Count == 0 ? IntegrationTone.NotStarted : list.Min();
    }

    /// <summary>Início (UTC) da janela de <paramref name="businessDays"/> dias úteis que termina hoje: conta para trás de segunda a sexta (feriado não entra).</summary>
    public static DateTimeOffset BusinessWindowStart(DateOnly today, int businessDays)
    {
        var day = today;
        var counted = 0;
        while (counted < businessDays)
        {
            day = day.AddDays(-1);
            if (day.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday))
            {
                counted++;
            }
        }

        return BusinessTime.StartOfDayUtc(day);
    }

    /// <summary>
    /// Dias úteis depois de <paramref name="from"/> até <paramref name="to"/>, inclusive: de segunda a sexta, sem feriado (mesma lacuna da janela do aviso).
    /// Pedido numa segunda e hoje é a segunda seguinte: 5. Data futura ou o mesmo dia: 0.
    /// </summary>
    public static int BusinessDaysBetween(DateOnly from, DateOnly to)
    {
        if (to <= from)
        {
            return 0;
        }

        var total = to.DayNumber - from.DayNumber;
        var weeks = total / 7;
        var count = weeks * 5;
        for (var day = from.AddDays((weeks * 7) + 1); day <= to; day = day.AddDays(1))
        {
            if (day.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday))
            {
                count++;
            }
        }

        return count;
    }

    /// <summary>
    /// Espera do banco desde <paramref name="requestedOn"/> (ITG-03 CA 3): com <paramref name="chaseAfter"/> dias úteis sugere cobrar o banco; passado
    /// <paramref name="limit"/>, o prazo informado venceu.
    /// </summary>
    public static IntegrationStepWait Wait(DateOnly requestedOn, DateOnly today, int chaseAfter, int limit)
    {
        var days = BusinessDaysBetween(requestedOn, today);
        return new IntegrationStepWait(days, limit, days >= chaseAfter, days > limit);
    }

    /// <summary>Dias inteiros até <paramref name="due"/> (arredondado para baixo, como o certificado e a autorização do Conecta da ITG-02); negativo é vencido.</summary>
    public static int DaysLeft(DateTimeOffset due, DateTimeOffset now) => (int)Math.Floor((due - now).TotalDays);

    /// <summary>"vence hoje", "vence amanhã", "vence em N dias", "venceu".</summary>
    public static string ExpiryText(int days) => days switch
    {
        < 0 => "venceu",
        0 => "vence hoje",
        1 => "vence amanhã",
        _ => "vence em " + days.ToString(System.Globalization.CultureInfo.InvariantCulture) + " dias",
    };
}

/// <summary>
/// Agregador da Central de integrações (ITG-02), no padrão da Minha pauta: calcula na leitura, sem tabela. Por integração do catálogo: módulo oculto some
/// (ADR 0046); no perfil e fora do plano vira cartão com cadeado; liberado, só com uma das leituras do cartão. As fontes rodam em sequência no mesmo
/// escopo, cada uma com tempo limite; a que falha vira cartão com erro e os outros aparecem. As ações só ficam para quem tem <c>settings.edit</c> (e o pedido
/// de liberação só para o Proprietário e fora da empresa de teste). Por cartão, as três camadas: módulo dono liberado no tenant, habilitado em algum grupo
/// de quem pede (<see cref="EffectivePermissions.HasModule"/>, a mesma regra da ajuda) e uma das leituras do cartão.
/// O resultado bruto de cada fonte fica no <see cref="IntegrationOverviewCache"/> por tenant (a fonte <see cref="IIntegrationStatusSource.UserScoped"/>, por
/// tenant e usuário); o filtro por usuário roda sempre depois, então o cache não passa nada de um usuário para outro.
/// </summary>
public sealed partial class IntegrationOverviewService(
    IEnumerable<IIntegrationStatusSource> sources, ICurrentUser currentUser, IPermissionService permissions, TenantContextHolder tenant, TimeProvider clock,
    IOptions<IntegrationOverviewOptions> options, IntegrationOverviewCache cache, ILogger<IntegrationOverviewService> logger) : IIntegrationOverviewService
{
    public const string ActPermission = "settings.edit";

    private readonly IReadOnlyList<IIntegrationStatusSource> _sources = [.. sources];

    public async Task<IntegrationOverview> ForUserAsync(bool stallsOnly = false, CancellationToken cancellationToken = default)
    {
        if (currentUser.UserId is not { } userId || tenant.Resolved is not { } resolved)
        {
            return new IntegrationOverview(false, false, []);
        }

        var effective = await permissions.GetAsync(userId, cancellationToken);
        var simulated = !SandboxEffects.IsLive(resolved);
        var canAct = effective.Has(ActPermission);
        var cards = new List<IntegrationCard>();
        var wanted = new List<IntegrationDefinition>();
        foreach (var definition in IntegrationCatalog.All.Where(d => !stallsOnly || d.CanStall))
        {
            if (!resolved.IsReleased(definition.Module))
            {
                // ADR 0046: fora de todos os perfis, some; no perfil e fora do plano, cadeado informativo (a tela de destino mostra a padrão).
                if (!stallsOnly && !resolved.IsHidden(definition.Module))
                {
                    cards.Add(Locked(definition));
                }

                continue;
            }

            // Camada 2 (módulo dono habilitado em grupo do usuário) e camada 3 (uma das leituras do cartão): sem as duas, o cartão não aparece.
            if (effective.HasModule(definition.Module) && definition.ViewPermissions.Any(effective.Has))
            {
                wanted.Add(definition);
            }
        }

        // Chaves liberadas no tenant, sem olhar o usuário: é o que a fonte por tenant calcula e o cache guarda; o usuário só recebe as dele.
        var releasedKeys = IntegrationCatalog.All.Where(d => resolved.IsReleased(d.Module)).Select(d => d.Key).ToHashSet(StringComparer.Ordinal);

        var today = BusinessTime.Today(clock);
        var timeout = TimeSpan.FromMilliseconds(Math.Max(1, options.Value.SourceTimeoutMs));
        foreach (var source in _sources)
        {
            var mine = wanted.Where(d => source.Keys.Contains(d.Key)).ToList();
            if (mine.Count == 0)
            {
                continue;
            }

            // Fonte por tenant: todas as chaves liberadas dela, sem o usuário (Guid vazio, sem permissão), para o mesmo resultado servir a todos.
            // Fonte por usuário: só as chaves dele, com a identidade e a permissão efetiva, e o cache separado por usuário.
            var request = source.UserScoped
                ? new IntegrationStatusRequest(userId, effective, mine.Select(d => d.Key).ToHashSet(StringComparer.Ordinal), today, simulated)
                : new IntegrationStatusRequest(Guid.Empty, EffectivePermissions.None, source.Keys.Where(releasedKeys.Contains).ToHashSet(StringComparer.Ordinal), today, simulated);
            var (result, error) = await CachedAsync(source, request, resolved.Tenant.Id, timeout, cancellationToken);
            if (error is not null)
            {
                LogSourceFailed(logger, error, source.GetType().Name, string.Join(',', mine.Select(d => d.Key)), resolved.Tenant.Id);
            }

            foreach (var definition in mine)
            {
                var status = error is null ? result!.FirstOrDefault(s => s.Key == definition.Key) : null;
                if (status is null)
                {
                    if (error is null)
                    {
                        LogSourceMissing(logger, source.GetType().Name, definition.Key, resolved.Tenant.Id);
                    }

                    cards.Add(Failed(definition));
                    continue;
                }

                cards.Add(Card(definition, status, canAct, effective.IsOwner, simulated));
            }
        }

        return new IntegrationOverview(simulated, canAct, IntegrationOverviewRules.Sort(cards));
    }

    private static IntegrationCard Card(IntegrationDefinition definition, IntegrationStatus status, bool canAct, bool isOwner, bool simulated)
    {
        var action = status.Action;
        if (action is not null && (!canAct || (action.OwnerOnly && !isOwner) || (action.RequestsRelease && simulated) || !Agenda.AgendaText.IsAppLink(action.Link)))
        {
            action = null; // CA 6 e decisão 7: quem só vê não recebe o botão; pedir liberação é do Proprietário e não existe na empresa de teste
        }

        return new IntegrationCard(definition.Key, definition.Module, definition.Name, definition.DetailsLink, definition.HelpKey, IntegrationCardState.Ready, status.Tone, status.Label,
            status.NextStep, status.Summary, action, status.Steps, status.Items, simulated ? [] : status.Stalls, status.FileNextStep);
    }

    private static IntegrationCard Locked(IntegrationDefinition definition) =>
        new(definition.Key, definition.Module, definition.Name, definition.DetailsLink, definition.HelpKey, IntegrationCardState.Locked, IntegrationTone.NotStarted,
            "Não liberada", "Funcionalidade não liberada nessa versão do sistema.", null, null, [], [], []);

    private static IntegrationCard Failed(IntegrationDefinition definition) =>
        new(definition.Key, definition.Module, definition.Name, definition.DetailsLink, definition.HelpKey, IntegrationCardState.Failed, IntegrationTone.Warning,
            IntegrationOverviewRules.FailureLabel, IntegrationOverviewRules.FailureMessage(definition.Name), null, null, [], [], []);

    /// <summary>O resultado guardado ou a fonte rodando com o tempo limite. Só o que deu certo fica guardado: a falha tenta de novo no próximo GET.</summary>
    private async Task<(IReadOnlyList<IntegrationStatus>? Items, Exception? Error)> CachedAsync(IIntegrationStatusSource source, IntegrationStatusRequest request, Guid tenantId,
        TimeSpan timeout, CancellationToken ct)
    {
        var ttl = TimeSpan.FromSeconds(Math.Max(0, options.Value.CacheSeconds));
        var part = source.GetType().FullName + ":" + request.Today.DayNumber.ToString(CultureInfo.InvariantCulture) + ":" + (request.Simulated ? "sim" : "live") + ":"
            + string.Join(',', request.Keys.Order(StringComparer.Ordinal)) + (source.UserScoped ? ":" + request.UserId.ToString("N") : string.Empty);
        var key = cache.Key(tenantId, part);
        if (ttl > TimeSpan.Zero && cache.TryGet(key, out var cached) && cached is not null)
        {
            return (cached, null);
        }

        var (items, error) = await RunAsync(source, request, timeout, ct);
        if (items is not null && ttl > TimeSpan.Zero)
        {
            cache.Set(key, items, ttl);
        }

        return (items, error);
    }

    private static async Task<(IReadOnlyList<IntegrationStatus>? Items, Exception? Error)> RunAsync(IIntegrationStatusSource source, IntegrationStatusRequest request, TimeSpan timeout,
        CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(timeout);
        var watch = Stopwatch.StartNew();
        try
        {
            var result = await source.StatusAsync(request, limit.Token);
            return watch.Elapsed > timeout ? (null, new TimeoutException($"A fonte passou de {timeout.TotalMilliseconds:0} ms.")) : (result, null);
        }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
        {
            return (null, new TimeoutException($"A fonte passou de {timeout.TotalMilliseconds:0} ms.", ex));
        }
#pragma warning disable CA1031 // falha de uma fonte não derruba a Central: vira o cartão com erro, com log e o tenant
        catch (Exception ex) when (ex is not OperationCanceledException)
#pragma warning restore CA1031
        {
            return (null, ex);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Central de integrações: a fonte {Source} ({Keys}) falhou no tenant {TenantId}")]
    private static partial void LogSourceFailed(ILogger logger, Exception exception, string source, string keys, Guid tenantId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Central de integrações: a fonte {Source} não devolveu a situação de {Key} no tenant {TenantId}")]
    private static partial void LogSourceMissing(ILogger logger, string source, string key, Guid tenantId);
}

public static class IntegrationOverviewServiceCollectionExtensions
{
    /// <summary>Agregador da Central e as opções; as fontes são registradas por cada módulo (<c>TryAddEnumerable</c>).</summary>
    public static IServiceCollection AddBemAquiIntegrationOverview(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<IntegrationOverviewOptions>(configuration.GetSection(IntegrationOverviewOptions.Section));
        services.AddMemoryCache();
        services.TryAddSingleton<IntegrationOverviewCache>();
        services.TryAddSingleton<IIntegrationOverviewCache>(sp => sp.GetRequiredService<IntegrationOverviewCache>());
        services.TryAddScoped<IIntegrationOverviewService, IntegrationOverviewService>();
        services.TryAddScoped<IntegrationRoadmapService>(); // ITG-06: "Baixar roteiro" (PDF a partir do cartão da Central)
        return services;
    }
}
