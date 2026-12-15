using System.Text.RegularExpressions;
using BemAqui.BuildingBlocks.Jobs;
using BemAqui.BuildingBlocks.Webhooks;
using BemAqui.Marketplaces.Application.Notices;
using BemAqui.Marketplaces.Domain;

namespace BemAqui.Marketplaces.Application.Connectors;

/// <summary>Resultado da leitura de um aviso: lido (com os quatro campos e o aplicativo), ilegível, ou de canal sem conector.</summary>
public enum NoticeReadStatus
{
    Read,
    Illegible,
    UnknownChannel,
}

/// <summary>O que sobra de um aviso depois da leitura: só os quatro campos e o aplicativo que o canal diz ter avisado.</summary>
public sealed record NoticeRead(NoticeReadStatus Status, ChannelNotice? Notice = null)
{
    public static NoticeRead Illegible { get; } = new(NoticeReadStatus.Illegible);

    public static NoticeRead UnknownChannel { get; } = new(NoticeReadStatus.UnknownChannel);
}

/// <summary>
/// Leitura dos avisos pela rota do host de integrações (MKT-00c2 CA 6 e 8). O conector extrai (<c>ParseNotification</c>) e o núcleo confere tudo de novo:
/// vendedor como id externo, tópico neutro conhecido, id do recurso com o formato que o conector declara para aquele tópico, no tamanho máximo e sem nada
/// que pareça endereço. Exceção do conector, JSON quebrado, campo ausente ou tipo errado: ilegível. O corpo nunca sai daqui (nem para log).
/// </summary>
public sealed class ChannelNoticeReader
{
    /// <summary>Tempo máximo de uma expressão do conector sobre um id (o id já tem no máximo 64 caracteres).</summary>
    public static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(50);

    private readonly ConnectorRegistry _registry;
    private readonly Dictionary<string, Dictionary<string, Regex>> _formats = new(StringComparer.Ordinal);

    public ChannelNoticeReader(ConnectorRegistry registry)
    {
        _registry = registry ?? throw new ArgumentNullException(nameof(registry));
        foreach (var connector in registry.Connectors)
        {
            var formats = new Dictionary<string, Regex>(StringComparer.Ordinal);
            foreach (var (topic, format) in connector.NoticeResourceFormats ?? new Dictionary<string, string>())
            {
                formats[topic] = new Regex(format, RegexOptions.CultureInvariant, RegexTimeout);
            }

            _formats[connector.Channel] = formats;
        }
    }

    /// <summary>Expressão ancorada que compila (conferida na subida pelo registro de conectores).</summary>
    public static bool IsValidFormat(string? format)
    {
        if (string.IsNullOrEmpty(format) || !format.StartsWith('^') || !format.EndsWith('$') || format.Length > 200)
        {
            return false;
        }

        try
        {
            _ = new Regex(format, RegexOptions.CultureInvariant, RegexTimeout);
            return true;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    /// <summary>O canal tem conector registrado.</summary>
    /// <summary>Canais com conector registrado (para quem está fora do módulo não tocar no registro).</summary>
    public IEnumerable<string> Channels => _registry.Connectors.Select(c => c.Channel);

    public bool IsKnownChannel(string? channel) => channel is not null && _registry.Find(channel) is not null;

    /// <summary>Prazo de resposta que o conector declara (MKT-000); nulo para canal sem conector.</summary>
    public TimeSpan? AnswerDeadline(string channel) => _registry.Find(channel)?.Limits?.NoticeAnswerDeadline;

    /// <summary>O menor prazo de resposta entre os conectores (o tempo mínimo da rota é um só para todos os canais, para o tempo não dizer nada); nulo sem conector.</summary>
    public TimeSpan? ShortestAnswerDeadline() =>
        _registry.Connectors.Select(c => c.Limits?.NoticeAnswerDeadline).Where(d => d is { } v && v > TimeSpan.Zero).Min();

    public NoticeRead Read(string channel, ReadOnlyMemory<byte> body)
    {
        if (_registry.Find(channel) is not { } connector || !_formats.TryGetValue(channel, out var formats))
        {
            return NoticeRead.UnknownChannel;
        }

        ChannelNotice? notice;
        try
        {
            notice = connector.ParseNotification(body);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Corpo malformado, campo de tipo errado, exceção do conector: ilegível. Nada do corpo nem da exceção vai ao log.
            return NoticeRead.Illegible;
        }

        return IsValid(formats, notice) ? new NoticeRead(NoticeReadStatus.Read, notice) : NoticeRead.Illegible;
    }

    /// <summary>
    /// A mesma conferência da rota para um aviso que não chegou por ela (MKT-01b CA 9: a lista de avisos perdidos): vendedor, tópico neutro, id do recurso no
    /// formato do tópico e aplicativo. Falso: o aviso é descartado.
    /// </summary>
    public bool IsValid(string channel, ChannelNotice? notice) => _formats.TryGetValue(channel, out var formats) && IsValid(formats, notice);

    private static bool IsValid(Dictionary<string, Regex> formats, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] ChannelNotice? notice) =>
        notice is not null && ChannelValues.IsExternalId(notice.SellerId) && ChannelNoticeTopics.IsTopic(notice.Topic)
        && ChannelNoticeValues.IsResourceId(notice.ResourceId) && (notice.AppId is null || IsAppId(notice.AppId))
        && formats.TryGetValue(notice.Topic, out var format) && Matches(format, notice.ResourceId);

    private static bool Matches(Regex format, string value)
    {
        try
        {
            return format.IsMatch(value);
        }
        catch (RegexMatchTimeoutException)
        {
            return false;
        }
    }

    /// <summary>Aplicativo informado no corpo: texto curto imprimível, comparado em tempo constante com o nosso <c>client_id</c>.</summary>
    private static bool IsAppId(string value) => value.Length is > 0 and <= 80 && value.All(c => c is > ' ' and < (char)0x7F);
}

/// <summary>
/// Um provedor de aviso por canal de venda (MKT-00c2 CA 17, A-11): código = o canal, dono = o <b>módulo do canal</b> (que tem <c>view</c> e <c>edit</c>,
/// conferido pelo registro de conectores), validador "vendedor conhecido pela caixa de entrada", handler no módulo Canais de venda e a fila <c>channels</c>.
/// Entram no <see cref="WebhookProviderRegistry"/> junto com os fixos; canal sem validador derruba a subida, como hoje.
/// </summary>
public sealed class ChannelNoticeProviders(ConnectorRegistry registry) : IWebhookProviderSource
{
    public IEnumerable<WebhookProvider> Providers => registry.Connectors.Select(c => new WebhookProvider
    {
        Code = c.Channel,
        Name = c.DisplayName,
        OwnerModule = c.RequiredModule,
        Validator = ChannelInboxValidator.Instance,
        HandlerType = typeof(ChannelNoticeHandler),
        Queue = JobQueues.Channels,
    });
}
