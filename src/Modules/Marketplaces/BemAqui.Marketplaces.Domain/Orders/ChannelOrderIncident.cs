using System.Text.RegularExpressions;
using BemAqui.SharedKernel;

namespace BemAqui.Marketplaces.Domain;

/// <summary>
/// Tipos de ocorrência do pedido do canal (MKT-00k1 CA 13): texto conferido aqui, sem <c>CHECK</c> fechado no banco. <c>PartialCancellation</c> é o cancelamento ou
/// reembolso de só uma parte (um item ou um pedido do carrinho, CA 11).
/// </summary>
public static class ChannelIncidentKinds
{
    public const int KindMax = 24;

    public const string Claim = "Claim";
    public const string Return = "Return";
    public const string Mediation = "Mediation";
    public const string Chargeback = "Chargeback";
    public const string PartialCancellation = "PartialCancellation";

    private static readonly HashSet<string> Known = new(StringComparer.Ordinal) { Claim, Return, Mediation, Chargeback, PartialCancellation };

    /// <summary>Reclamação e mediação: a resposta é no painel do canal, com prazo ("Responder no {canal} (abre em outra aba)" e "Já fiz", CA 15).</summary>
    public static readonly IReadOnlySet<string> RespondInChannel = new HashSet<string>(StringComparer.Ordinal) { Claim, Mediation };

    /// <summary>
    /// MKT-01i (revisão M1): a mesma reclamação do canal pode mudar de tipo (reclamação que vira mediação ou devolução), com o mesmo id. A linha do tipo anterior
    /// é fechada com <see cref="Superseded"/> quando o id volta com outro tipo desta família.
    /// </summary>
    public static readonly IReadOnlySet<string> ClaimFamily = new HashSet<string>(StringComparer.Ordinal) { Claim, Mediation, Return };

    /// <summary>Resultado em código da ocorrência substituída pela mesma, com outro tipo (revisão M1).</summary>
    public const string Superseded = "superseded";

    public static bool IsKnown(string? kind) => kind is not null && Known.Contains(kind);

    public static string Label(string kind) => kind switch
    {
        Claim => "Reclamação",
        Return => "Devolução",
        Mediation => "Mediação",
        Chargeback => "Estorno",
        PartialCancellation => "Cancelamento parcial",
        _ => "Ocorrência",
    };
}

/// <summary>Situação da ocorrência no canal.</summary>
public enum ChannelIncidentStatus
{
    Open,
    Closed,
}

/// <summary>
/// O que a ocorrência pede à loja (modelo 02 §2.4, coluna <c>task</c>): nada, "Receber a devolução" (devolução aprovada, CA 14) ou responder no painel do canal
/// (reclamação e mediação, CA 15). A tarefa da nota ("Cancelar ou devolver a nota") nasce do cancelamento e fica nas pendências do pedido (CA 7).
/// </summary>
public enum ChannelIncidentTask
{
    None,
    ReceiveReturn,
    RespondInChannel,
}

/// <summary>Ocorrência como o canal a informou, já saneada (CA 13 e 20): tipo conhecido, ids no formato, valor não negativo, motivo em código e nunca o texto.</summary>
public sealed record ChannelIncidentSnapshot(
    string Kind, string ExternalId, ChannelIncidentStatus Status, string? Outcome, decimal? Amount, DateTimeOffset OpenedAt, DateTimeOffset? ClosedAt,
    DateTimeOffset? RespondBy, string? ReasonCode, bool ReturnApproved);

/// <summary>Ocorrência crua, como o conector a devolve (entrada não confiável). O texto escrito pelo comprador nunca chega aqui.</summary>
public sealed record ChannelIncidentRaw(
    string? Kind, string? ExternalId, string? Status, string? Outcome, decimal? Amount, DateTimeOffset? OpenedAt, DateTimeOffset? ClosedAt, DateTimeOffset? RespondBy,
    string? ReasonCode, bool ReturnApproved = false);

/// <summary>Por que a ocorrência foi descartada (código e texto seguro, sem nada do canal).</summary>
public sealed record ChannelIncidentRejection(string Code, string Message);

/// <summary>
/// Saneamento das ocorrências relidas (CA 20): tipo desconhecido, id fora do tamanho ou do formato, valor negativo ou acima do teto, situação desconhecida e data
/// ausente são descartados com o motivo (quem chama registra). O motivo é só um código curto (<c>[A-Za-z0-9_.-]</c>); o resultado também.
/// </summary>
public static partial class ChannelIncidentInput
{
    public const int CodeMax = 40;
    public const int OutcomeMax = 80;
    public const int MaxPerOrder = 50;

    private static DateTimeOffset Latest(DateTimeOffset a, DateTimeOffset b) => a < b ? b : a;

    /// <param name="raw">Ocorrência como o conector a devolveu.</param>
    /// <param name="orderedAt">Data do pedido (revisão B4): a abertura nunca fica antes dela.</param>
    public static (ChannelIncidentSnapshot? Snapshot, ChannelIncidentRejection? Rejection) Sanitize(ChannelIncidentRaw raw, DateTimeOffset? orderedAt = null)
    {
        ArgumentNullException.ThrowIfNull(raw);
        if (!ChannelIncidentKinds.IsKnown(raw.Kind))
        {
            return (null, new ChannelIncidentRejection("incident_kind", "Ocorrência de tipo desconhecido descartada."));
        }

        if (!ChannelValues.IsExternalId(raw.ExternalId))
        {
            return (null, new ChannelIncidentRejection("incident_id", "Ocorrência com identificador fora do padrão descartada."));
        }

        if (raw.Amount is { } amount && (amount < 0 || amount > ChannelOrderInput.MaxAmount || decimal.Round(amount, 2) != amount))
        {
            return (null, new ChannelIncidentRejection("incident_amount", "Ocorrência com valor inválido descartada."));
        }

        ChannelIncidentStatus? status = raw.Status switch
        {
            "Open" => ChannelIncidentStatus.Open,
            "Closed" => ChannelIncidentStatus.Closed,
            _ => null,
        };
        if (status is null || raw.OpenedAt is null)
        {
            return (null, new ChannelIncidentRejection("incident_status", "Ocorrência sem situação ou sem data descartada."));
        }

        // Revisão B4: a abertura não fica antes do pedido; o fechamento e o prazo de resposta não ficam antes da abertura.
        var openedAt = orderedAt is { } floor && raw.OpenedAt.Value < floor ? floor : raw.OpenedAt.Value;
        DateTimeOffset? closedAt = status == ChannelIncidentStatus.Closed ? Latest(raw.ClosedAt ?? openedAt, openedAt) : null;
        DateTimeOffset? respondBy = raw.RespondBy is { } due ? Latest(due, openedAt) : null;
        return (new ChannelIncidentSnapshot(raw.Kind!, raw.ExternalId!, status.Value, Code(raw.Outcome, OutcomeMax), raw.Amount, openedAt,
            closedAt, respondBy, Code(raw.ReasonCode, CodeMax), raw.ReturnApproved), null);
    }

    /// <summary>Só código: letras, números, ponto, hífen e sublinhado, até o tamanho; outro texto (ex.: o que o comprador escreveu) vira nulo.</summary>
    public static string? Code(string? value, int max) => value is { Length: > 0 } v && v.Length <= max && CodePattern().IsMatch(v) ? v : null;

    [GeneratedRegex("^[A-Za-z0-9_.-]+$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 200)]
    private static partial Regex CodePattern();
}

/// <summary>
/// Ocorrência do pedido do canal (<c>marketplaces.channel_order_incidents</c>, MKT-00k1): reclamação, devolução, mediação, estorno ou cancelamento parcial. Única por
/// (pedido, tipo, id no canal). Guarda situação, resultado, valor, datas, prazo de resposta e motivo <b>em código</b>; o texto do comprador nunca é guardado.
/// Nenhum efeito em estoque, nota ou dinheiro nasce daqui (CA 16 e 21): a tarefa só aponta o que a pessoa faz, e quem conclui fica gravado (CA 17).
/// </summary>
[DocumentName("Ocorrência do pedido do canal")]
public sealed class ChannelOrderIncident : Entity, IAuditable, IConcurrencyVersioned
{
    public const string UniqueIndex = "ux_channel_order_incidents_order_kind_external";

    public Guid ChannelOrderId { get; private set; }

    public Guid AccountId { get; private set; }

    public string Kind { get; private set; } = string.Empty;

    public string ExternalId { get; private set; } = string.Empty;

    public ChannelIncidentStatus Status { get; private set; }

    public string? Outcome { get; private set; }

    public decimal? Amount { get; private set; }

    public DateTimeOffset OpenedAt { get; private set; }

    public DateTimeOffset? ClosedAt { get; private set; }

    public DateTimeOffset? RespondBy { get; private set; }

    public string? ReasonCode { get; private set; }

    public ChannelIncidentTask TaskKind { get; private set; }

    /// <summary>Quem concluiu a tarefa ("Marcar como recebida", "Marcar como resolvida" ou "Já fiz") e quando (CA 17).</summary>
    public Guid? TaskDoneBy { get; private set; }

    public DateTimeOffset? TaskDoneAt { get; private set; }

    public DateTimeOffset FirstSeenAt { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    public uint Version { get; set; }

    /// <summary>A tarefa ainda pede a pessoa (aberta e não concluída).</summary>
    public bool AwaitingYou => TaskKind != ChannelIncidentTask.None && TaskDoneAt is null && (Status == ChannelIncidentStatus.Open || TaskKind == ChannelIncidentTask.ReceiveReturn);

    public static ChannelOrderIncident Create(Guid orderId, Guid accountId, ChannelIncidentSnapshot snapshot, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var incident = new ChannelOrderIncident { ChannelOrderId = orderId, AccountId = accountId, Kind = snapshot.Kind, ExternalId = snapshot.ExternalId, FirstSeenAt = now };
        incident.Apply(snapshot, now);
        return incident;
    }

    /// <summary>
    /// MKT-00k1 CA 11 (carrinho): o pedido do carrinho cancelado no canal depois do pedido de venda, como ocorrência de cancelamento parcial com o valor dele.
    /// </summary>
    public static ChannelOrderIncident CartMember(Guid orderId, Guid accountId, string memberId, decimal? total, DateTimeOffset now) =>
        Create(orderId, accountId, new ChannelIncidentSnapshot(ChannelIncidentKinds.PartialCancellation, memberId, ChannelIncidentStatus.Closed, CartMemberCode,
            total is >= 0 ? total : null, now, now, null, CartMemberCode, false), now);

    public const string CartMemberCode = "cart_member_cancelled";

    /// <summary>Atualiza pelo que o canal mostra. Devolve <c>true</c> quando algo mudou. A tarefa concluída não volta a abrir.</summary>
    public bool Apply(ChannelIncidentSnapshot snapshot, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var task = TaskFor(snapshot);
        var changed = Status != snapshot.Status || Outcome != snapshot.Outcome || Amount != snapshot.Amount || OpenedAt != snapshot.OpenedAt || ClosedAt != snapshot.ClosedAt
            || RespondBy != snapshot.RespondBy || ReasonCode != snapshot.ReasonCode || (TaskKind == ChannelIncidentTask.None && task != ChannelIncidentTask.None);
        if (!changed)
        {
            return false;
        }

        Status = snapshot.Status;
        Outcome = snapshot.Outcome;
        Amount = snapshot.Amount;
        OpenedAt = snapshot.OpenedAt;
        ClosedAt = snapshot.ClosedAt;
        RespondBy = snapshot.RespondBy;
        ReasonCode = snapshot.ReasonCode;
        if (TaskKind == ChannelIncidentTask.None)
        {
            TaskKind = task;
        }

        UpdatedAt = now;
        return true;
    }

    /// <summary>CA 14 e 15: devolução aprovada pede "Receber a devolução"; reclamação e mediação abertas pedem a resposta no canal.</summary>
    public static ChannelIncidentTask TaskFor(ChannelIncidentSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (snapshot.Kind == ChannelIncidentKinds.Return && snapshot.ReturnApproved)
        {
            return ChannelIncidentTask.ReceiveReturn;
        }

        return ChannelIncidentKinds.RespondInChannel.Contains(snapshot.Kind) && snapshot.Status == ChannelIncidentStatus.Open
            ? ChannelIncidentTask.RespondInChannel
            : ChannelIncidentTask.None;
    }

    /// <summary>
    /// MKT-01i (revisão M1): o canal passou a informar esta ocorrência com outro tipo (mesmo id). Fecha com o resultado <see cref="ChannelIncidentKinds.Superseded"/>:
    /// sai das abertas, do aviso de prazo e da varredura. A tarefa de receber a devolução, se houver, continua (a mercadoria pode estar voltando).
    /// </summary>
    public bool Supersede(DateTimeOffset now)
    {
        if (Status == ChannelIncidentStatus.Closed)
        {
            return false;
        }

        Status = ChannelIncidentStatus.Closed;
        Outcome = ChannelIncidentKinds.Superseded;
        ClosedAt = now < OpenedAt ? OpenedAt : now;
        UpdatedAt = now;
        return true;
    }

    /// <summary>Conclui a tarefa (CA 17): grava quem e quando. Não movimenta estoque nem nota: só a marca.</summary>
    public bool CompleteTask(Guid by, DateTimeOffset at)
    {
        if (TaskKind == ChannelIncidentTask.None || TaskDoneAt is not null)
        {
            return false;
        }

        TaskDoneBy = by;
        TaskDoneAt = at;
        UpdatedAt = at;
        return true;
    }
}
