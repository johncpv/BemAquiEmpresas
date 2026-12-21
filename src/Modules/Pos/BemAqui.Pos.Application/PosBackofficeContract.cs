using System.Text.Json;
using System.Text.RegularExpressions;
using BemAqui.Identity.Contracts;
using BemAqui.Pos.Contracts;
using BemAqui.Pos.Domain;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Pos.Application;

/// <summary>
/// Leituras do PDV para a retaguarda de vendas (PDV-07, <see cref="IPosBackoffice"/>). A trilha procura os eventos da venda só no caixa dela (índice
/// por caixa) e confere o id da venda no conteúdo; os eventos internos da venda saem do próprio evento <c>pos.sale</c>.
/// <para>CX-04 (revisão de segurança): o conteúdo do evento é o que o aparelho mandou, e o aparelho pode ter sido adulterado. Por isso os eventos
/// internos saem só do <c>pos.sale</c> que o servidor aceitou (o de quarentena só entra quando a venda não tem outro, marcado como não conferido e
/// sem dizer quem autorizou), e "quem autorizou" só sai quando o servidor conferiu: o supervisor, pela aprovação por PIN usada por aquele mesmo
/// evento, da mesma ação e da mesma linha do passo, valendo para um único passo; o próprio operador, só nas ações em que a conferência da permissão
/// é obrigatória (remoção que não é a do último lançamento e troca de preço).</para>
/// </summary>
public sealed partial class PosBackofficeContract(IPosDb db, IRegisterDevices devices) : IPosBackoffice
{
    /// <summary>Aprovação já conferida na subida: de quem, o evento que a usou, a ação e a linha.</summary>
    private sealed record UsedApproval(Guid SupervisorId, Guid EventId, SupervisorAction Action, Guid? LineId);

    private static readonly string[] TrailKinds = [PosEventIngestion.SaleKind, PosEventIngestion.CancelKind, PosEventIngestion.PrintKind];

    public async Task<PosSaleTrail> SaleTrailAsync(Guid saleId, Guid? registerId, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken = default)
    {
        var approvals = await db.SupervisorApprovals.AsNoTracking().Where(a => a.SaleId == saleId).OrderBy(a => a.ApprovedAt)
            .Select(a => new PosTrailApproval(a.Id, a.Action.ToString(), a.OperatorId, a.SupervisorId, a.Reason, a.BeforeAmount, a.AfterAmount, a.Online, a.ApprovedAt))
            .ToListAsync(cancellationToken);
        var prints = await db.PrintRecords.AsNoTracking().Where(p => p.SaleId == saleId).OrderBy(p => p.PrintedAt)
            .Select(p => new PosTrailPrint(p.Id, p.Kind.ToString(), p.Copy, p.OperatorId, p.PrintedAt))
            .ToListAsync(cancellationToken);
        var divergences = await db.SyncDivergences.AsNoTracking().Where(d => d.SaleId == saleId).OrderBy(d => d.OccurredAt)
            .Select(d => new PosTrailDivergence(d.Id, d.Kind.ToString(), d.Status.ToString(), d.Quarantined, d.Summary, d.OccurredAt))
            .ToListAsync(cancellationToken);
        if (registerId is not { } register)
        {
            return new PosSaleTrail([], [], approvals, prints, divergences);
        }

        var needle = "%" + saleId.ToString() + "%";
        var events = await db.DeviceEvents.AsNoTracking()
            .Where(e => e.RegisterId == register && e.OccurredAt >= from && e.OccurredAt <= to && TrailKinds.Contains(e.Kind) && EF.Functions.Like(e.Payload, needle))
            .OrderBy(e => e.DeviceEpoch).ThenBy(e => e.Seq)
            .Select(e => new { e.EventId, e.Kind, e.OccurredAt, e.ReceivedAt, e.Outcome, e.ChainOk, e.Payload })
            .Take(50).ToListAsync(cancellationToken);
        // Aprovação conferida na subida: fica presa ao evento que a usou, à ação e à linha, e vale para um passo só (sai do mapa ao ser usada).
        var used = (await db.SupervisorApprovals.AsNoTracking().Where(a => a.SaleId == saleId && a.UsedByEventId != null)
            .Select(a => new { a.Id, a.SupervisorId, a.UsedByEventId, a.Action, a.LineId }).ToListAsync(cancellationToken))
            .ToDictionary(a => a.Id, a => new UsedApproval(a.SupervisorId, a.UsedByEventId!.Value, a.Action, a.LineId));
        var syncs = new List<PosTrailSync>();
        var accepted = new List<PosTrailEvent>();
        var quarantined = new List<PosTrailEvent>();
        foreach (var e in events)
        {
            var trusted = e.Outcome != DeviceEventOutcome.Quarantined;
            if (!Read(e.Payload, saleId, e.Kind == PosEventIngestion.SaleKind ? (trusted ? accepted : quarantined) : null, trusted, e.EventId, used))
            {
                continue;
            }

            syncs.Add(new PosTrailSync(e.EventId, e.Kind, e.OccurredAt, e.ReceivedAt, e.Outcome.ToString(), e.ChainOk));
        }

        var deviceEvents = accepted.Count > 0 ? accepted : quarantined;
        return new PosSaleTrail(deviceEvents.OrderBy(d => d.At).ToList(), syncs, approvals, prints, divergences);
    }

    public async Task<IReadOnlyList<PosOpenSession>> OpenSessionsAsync(CancellationToken cancellationToken = default)
    {
        var open = await (
            from s in db.CashSessions.AsNoTracking()
            where s.Status == CashSessionStatus.Open
            join r in db.Registers.AsNoTracking() on s.RegisterId equals r.Id
            join st in db.Stores.AsNoTracking() on r.StoreId equals st.Id
            where st.IsActive
            orderby s.OpenedAt
            select new
            {
                s.Id, StoreId = st.Id, StoreName = st.Name, RegisterId = r.Id, r.Number, s.OperatorId, s.OpenedAt, r.ActiveDeviceId, st.CancelAlertPercent,
                LastEvent = db.DeviceEvents.Where(e => e.RegisterId == r.Id).Max(e => (DateTimeOffset?)e.ReceivedAt),
            }).ToListAsync(cancellationToken);
        if (open.Count == 0)
        {
            return [];
        }

        var deviceIds = open.Where(o => o.ActiveDeviceId is not null).Select(o => o.ActiveDeviceId!.Value).Distinct().ToList();
        var info = deviceIds.Count == 0 ? new Dictionary<Guid, RegisterDeviceInfo>() : await devices.FindAsync(deviceIds, cancellationToken);
        return open.Select(o =>
        {
            var device = o.ActiveDeviceId is { } d ? info.GetValueOrDefault(d) : null;
            var last = new[] { o.LastEvent, device?.LastSyncAt, device?.LastSeenAt }.Where(x => x is not null).Max();
            return new PosOpenSession(o.Id, o.StoreId, o.StoreName, o.RegisterId, o.Number, o.OperatorId, o.OpenedAt, last, o.CancelAlertPercent);
        }).ToList();
    }

    /// <summary>
    /// CX-04: o motivo que o operador escolheu ou digitou, só nos eventos em que ele é texto para gente (na remoção, <c>motive</c>; no desconto, na
    /// troca de preço e no descarte, <c>reason</c>). No <c>LineChanged</c> o <c>reason</c> é um código do aparelho e não entra. Cortado em 140
    /// caracteres; texto com cara de número de cartão não sai, e sequência com cara de CPF ou CNPJ sai mascarada (o motivo da remoção não é validado
    /// na subida, para não mandar para a quarentena o que os caixas em uso já enviam).
    /// </summary>
    private static string? TrailReason(string type, JsonElement data)
    {
        var text = type switch
        {
            "LineRemoved" => PosSaleReplay.StringOf(data, "motive"),
            "DiscountApplied" or "PriceOverridden" or "SaleDiscarded" => PosSaleReplay.StringOf(data, "reason"),
            _ => null,
        };
        text = text?.Trim();
        if (string.IsNullOrEmpty(text) || PosText.LooksLikeCardNumber(text))
        {
            return null;
        }

        text = DocumentLike().Replace(text, "***");
        return text.Length > 140 ? text[..140] : text;
    }

    [GeneratedRegex(@"(?<!\d)(\d{3}\.?\d{3}\.?\d{3}[-.\s]?\d{2}|\d{2}\.?\d{3}\.?\d{3}[/.\s]?\d{4}[-.\s]?\d{2})(?!\d)")]
    private static partial Regex DocumentLike();

    /// <summary>
    /// Quem autorizou, só quando o servidor conferiu. Supervisor: a aprovação por PIN daquela venda, daquele supervisor, usada por este evento, da
    /// ação do passo (remoção e redução: cancelamento de item; desconto; troca de preço) e da mesma linha; cada aprovação marca um único passo.
    /// O próprio operador: só no evento aceito e nas ações em que o replay sempre confere a permissão (<c>LineRemoved</c> fora do "último item" e
    /// <c>PriceOverridden</c>); no resto (remoção ou redução livre, desconto dentro do limite) o campo do aparelho não foi conferido e não sai.
    /// </summary>
    private static Guid? CheckedAuthorizer(string type, JsonElement data, bool trusted, Guid eventId, Dictionary<Guid, UsedApproval> used)
    {
        if (!trusted || PosSaleReplay.GuidOf(data, "authorizedBy") is not { } by)
        {
            return null;
        }

        if (by != PosSaleReplay.GuidOf(data, "operatorId"))
        {
            SupervisorAction? action = type switch
            {
                "LineRemoved" or "LineChanged" => SupervisorAction.CancelItem,
                "DiscountApplied" => SupervisorAction.Discount,
                "PriceOverridden" => SupervisorAction.ChangePrice,
                _ => null,
            };
            if (action is null || PosSaleReplay.GuidOf(data, "approvalId") is not { } approval || !used.TryGetValue(approval, out var row)
                || row.SupervisorId != by || row.EventId != eventId || row.Action != action || row.LineId != PosSaleReplay.GuidOf(data, "lineId"))
            {
                return null;
            }

            used.Remove(approval);
            return by;
        }

        var alwaysChecked = type == "PriceOverridden" || (type == "LineRemoved" && PosSaleReplay.StringOf(data, "reason") != "last-item");
        return alwaysChecked && PosSaleReplay.GuidOf(data, "approvalId") is null ? by : null;
    }

    /// <summary>Confere que o evento é da venda e, no <c>pos.sale</c>, junta os eventos internos (tipo, instante, operador, quem autorizou conferido e motivo).</summary>
    private static bool Read(string payload, Guid saleId, List<PosTrailEvent>? into, bool trusted, Guid eventId, Dictionary<Guid, UsedApproval> used)
    {
        try
        {
            using var document = JsonDocument.Parse(payload);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || PosSaleReplay.GuidOf(root, "saleId") != saleId)
            {
                return false;
            }

            if (into is not null && root.TryGetProperty("events", out var list) && list.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in list.EnumerateArray().Take(500))
                {
                    if (PosSaleReplay.DateOf(item, "at") is not { } at)
                    {
                        continue;
                    }

                    var data = item.TryGetProperty("data", out var d) && d.ValueKind == JsonValueKind.Object ? d : default;
                    var type = PosSaleReplay.StringOf(item, "type") ?? "?";
                    var known = data.ValueKind == JsonValueKind.Object;
                    into.Add(new PosTrailEvent(at, type.Length > 40 ? type[..40] : type, known ? PosSaleReplay.GuidOf(data, "operatorId") : null,
                        known ? CheckedAuthorizer(type, data, trusted, eventId, used) : null, known ? TrailReason(type, data) : null, Quarantined: !trusted));
                }
            }

            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
