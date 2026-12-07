using System.Diagnostics.Metrics;

namespace BemAqui.BuildingBlocks.Messaging;

/// <summary>
/// Tempo do evento à entrega (MKT-00f CA 10): do momento em que entrou no outbox até o fim do despacho aos consumidores, só para os tipos
/// marcados com <see cref="IntegrationEventRegistry.MeasureDelivery{TEvent}"/>. Histograma <c>outbox_delivery_seconds{type,tenant}</c>: o nome
/// curto do tipo e a chave da empresa, sem nenhum dado do evento.
/// <para>
/// O início é o <c>OccurredAt</c> da mensagem, gravado quando o evento entra no outbox. No aviso de disponível isso acontece logo antes do commit
/// (gancho <c>IBeforeCommit</c>), então a métrica mede <b>do commit à entrega</b>: o tempo da própria transação do movimento (do primeiro toque na
/// posição até o commit) não entra. É a parte que depende do despacho; o acréscimo ao movimento é medido à parte (consulta de interesse).
/// </para>
/// </summary>
public sealed class OutboxDeliveryMetrics : IDisposable
{
    public const string MeterName = "BemAqui.Outbox";
    public const string InstrumentName = "outbox_delivery_seconds";

    private readonly Meter _meter = new(MeterName);
    private Histogram<double>? _histogram;

    private Histogram<double> Histogram => _histogram ??= _meter.CreateHistogram<double>(InstrumentName, "s", "Tempo do evento no outbox até a entrega aos consumidores");

    public void Record(string eventType, string tenantKey, TimeSpan elapsed)
    {
        ArgumentNullException.ThrowIfNull(eventType);
        var shortName = eventType[(eventType.LastIndexOf('.') + 1)..];
        Histogram.Record(Math.Max(elapsed.TotalSeconds, 0d), new KeyValuePair<string, object?>("type", shortName), new KeyValuePair<string, object?>("tenant", tenantKey));
    }

    public void Dispose() => _meter.Dispose();
}
