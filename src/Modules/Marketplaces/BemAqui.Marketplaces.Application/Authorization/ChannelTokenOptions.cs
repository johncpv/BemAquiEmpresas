using BemAqui.Marketplaces.Application.Queue;
using BemAqui.Platform.Contracts;
using Microsoft.Extensions.Options;

namespace BemAqui.Marketplaces.Application.Authorization;

/// <summary>
/// Seção <c>Marketplaces:Tokens</c> (MKT-00b2, "todo número é configuração"): margem de renovação, trava, tempo limite da chamada de renovação, aviso de
/// vencimento, disjuntor e espera crescente. Nenhum número de canal mora aqui: a validade vem da resposta do canal.
/// </summary>
public sealed class ChannelTokenOptions
{
    public const string Section = "Marketplaces:Tokens";

    /// <summary>Renova quando faltam menos que isto para o acesso vencer (CA 3).</summary>
    public int RenewalMarginMinutes { get; set; } = 30;

    /// <summary>Duração da trava com dono (CA 3 e 4).</summary>
    public int LockSeconds { get; set; } = 120;

    /// <summary>Tempo limite da chamada de renovação ao canal (CA 4): sempre menor que a trava, com a folga mínima.</summary>
    public int RefreshTimeoutSeconds { get; set; } = 30;

    /// <summary>Folga mínima entre o fim do tempo limite da chamada e o fim da trava: o tempo de gravar o par novo (CA 4, S-6).</summary>
    public int MinLockSlackSeconds { get; set; } = 30;

    /// <summary>Renovação forçada (depois de "não autorizado") logo depois de outra que deu certo não chama o canal de novo: usa a renovada.</summary>
    public int RecentRenewalSeconds { get; set; } = 60;

    /// <summary>Aviso "O acesso à conta vence em {N} dias" quando falta menos que isto para o fim da validade da renovação (CA 9).</summary>
    public int ExpiryWarningDays { get; set; } = 7;

    /// <summary>Disjuntor (CA 11): mais que este número de vendedores diferentes com erro da conta, num canal, dentro da janela, param as renovações do canal.</summary>
    public int BreakerAccounts { get; set; } = 5;

    /// <summary>Mínimo de empresas distintas entre esses vendedores (uma empresa sozinha nunca abre o disjuntor; nunca menos que 2).</summary>
    public int BreakerMinTenants { get; set; } = 3;

    public int BreakerWindowMinutes { get; set; } = 30;

    /// <summary>
    /// Degrau da pausa temporária escalonada (MKT-00d1) a partir do qual a recusa do aplicativo corroborada vira pausa até a plataforma retomar. Abaixo dele, só a
    /// pausa temporária: uma pausa existente nunca vira indeterminada por uma recusa só.
    /// </summary>
    public int HoldAppFromPauseLevel { get; set; } = 3;

    /// <summary> Recusas seguidas da renovação de uma mesma conta que ainda contam para a pausa do aplicativo (revisão de segurança M2): a partir daí a conta repetida deixa
    /// de alimentar a corroboração, e uma conta "envenenada" por empresa não escala a pausa até o aplicativo ficar parado por tempo indeterminado.</summary>
    public int AppRefusalsPerAccount { get; set; } = 3;

    /// <summary>Espera crescente depois de falha passageira na renovação (CA 6).</summary>
    public int BackoffBaseSeconds { get; set; } = 60;

    public int BackoffMaxSeconds { get; set; } = 3600;

    /// <summary>Janela do recorrente: renova o que vence até a margem mais isto (o recorrente roda a cada 10 minutos).</summary>
    public int SweepLookaheadMinutes { get; set; } = 15;

    public TimeSpan Lock => TimeSpan.FromSeconds(LockSeconds);

    public TimeSpan RefreshTimeout => TimeSpan.FromSeconds(RefreshTimeoutSeconds);

    public TimeSpan Margin => TimeSpan.FromMinutes(RenewalMarginMinutes);

    /// <summary>Política do disjuntor com a pausa temporária escalonada da recusa do aplicativo (mesmos degraus da MKT-00d1).</summary>
    public AccountFailurePolicy Breaker(AppRefusalPolicy pauses)
    {
        ArgumentNullException.ThrowIfNull(pauses);
        return new(Math.Max(1, BreakerAccounts), Math.Max(2, BreakerMinTenants), TimeSpan.FromMinutes(Math.Max(1, BreakerWindowMinutes)), pauses.FirstPause, pauses.MaxPause);
    }

    /// <summary>Espera da tentativa <paramref name="failures"/> (1, 2, 3...): base × 2^(n-1), até o teto.</summary>
    public TimeSpan Backoff(int failures)
    {
        var exponent = Math.Clamp(failures - 1, 0, 20);
        var seconds = Math.Min((double)Math.Max(1, BackoffMaxSeconds), Math.Max(1, BackoffBaseSeconds) * Math.Pow(2, exponent));
        return TimeSpan.FromSeconds(seconds);
    }

    /// <summary>Precisa renovar: o acesso vence dentro da margem.</summary>
    public bool NeedsRenewal(DateTimeOffset accessExpiresAt, DateTimeOffset now) => accessExpiresAt - Margin <= now;

    /// <summary>
    /// Problemas da configuração (CA 4, S-6). A regra de segurança: a chamada de renovação acaba (por tempo) com a folga mínima antes de a trava vencer; senão
    /// outra execução tomaria a trava com a renovação ainda em voo e uma das duas queimaria o token de renovação de uso único.
    /// </summary>
    public static IReadOnlyList<string> Validate(ChannelTokenOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var problems = new List<string>();
        if (options.LockSeconds <= 0 || options.RefreshTimeoutSeconds <= 0 || options.MinLockSlackSeconds <= 0)
        {
            problems.Add("Marketplaces:Tokens: a trava, o tempo limite da renovação e a folga precisam ser maiores que zero.");
        }
        else if (2 * options.RefreshTimeoutSeconds + options.MinLockSlackSeconds > options.LockSeconds)
        {
            problems.Add($"Marketplaces:Tokens: duas vezes o tempo limite da renovação ({options.RefreshTimeoutSeconds} s, a chamada com o segredo atual e a com o anterior) mais a "
                + $"folga mínima ({options.MinLockSlackSeconds} s) passa da trava ({options.LockSeconds} s). A renovação poderia durar mais que a trava e outra execução renovaria ao mesmo tempo.");
        }

        if (options.RenewalMarginMinutes <= 0 || options.ExpiryWarningDays <= 0 || options.BreakerAccounts <= 0 || options.BreakerWindowMinutes <= 0 || options.BreakerMinTenants < 2
            || options.HoldAppFromPauseLevel < 1 || options.AppRefusalsPerAccount < 1
            || options.BackoffBaseSeconds <= 0 || options.BackoffMaxSeconds < options.BackoffBaseSeconds || options.RecentRenewalSeconds < 0 || options.SweepLookaheadMinutes <= 0)
        {
            problems.Add("Marketplaces:Tokens: margem, aviso, disjuntor e espera precisam ser positivos, com o teto da espera maior ou igual à base.");
        }

        return problems;
    }

    /// <summary>
    /// A renovação feita pela fila nunca passa da reserva do pedido (revisão de segurança do PR #364, item 6): a fila não espera a trava de outra execução, e a
    /// própria renovação dura no máximo a trava menos a folga; somada às duas chamadas ao canal (antes e depois de renovar), cabe na reserva.
    /// </summary>
    public static IReadOnlyList<string> ValidateWithQueue(ChannelTokenOptions options, ChannelQueueOptions queue)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(queue);
        var worst = 2 * queue.EffectiveCallTimeout.TotalSeconds + (options.LockSeconds - options.MinLockSlackSeconds);
        return worst < queue.LeaseSeconds ? []
            : [$"Marketplaces:Tokens: duas chamadas ao canal ({queue.EffectiveCallTimeout.TotalSeconds} s cada) mais a renovação (até {options.LockSeconds - options.MinLockSlackSeconds} s) "
                + $"passam da reserva do pedido da fila ({queue.LeaseSeconds} s)."];
    }
}

/// <summary>Confere a configuração na subida (<c>ValidateOnStart</c>): configuração inválida derruba a aplicação com o motivo (CA 4).</summary>
public sealed class ChannelTokenOptionsValidator(IOptions<ChannelQueueOptions> queue) : IValidateOptions<ChannelTokenOptions>
{
    public ValidateOptionsResult Validate(string? name, ChannelTokenOptions options)
    {
        var problems = ChannelTokenOptions.Validate(options).Concat(ChannelTokenOptions.ValidateWithQueue(options, queue.Value)).ToList();
        return problems.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(problems);
    }
}
