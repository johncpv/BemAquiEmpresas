using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using BemAqui.BuildingBlocks.Security;
using BemAqui.Identity.Application.Shopfloor;
using BemAqui.Identity.Domain;
using BemAqui.Pos.Application;
using BemAqui.Pos.Contracts;
using BemAqui.Pos.Domain;
using BemAqui.SharedKernel;

namespace BemAqui.DemoScripts.Retail;

/// <summary>Uma linha do cupom: o produto como o caixa o vende (preço e versão da tabela da loja).</summary>
internal sealed record TillLine(Guid ProductId, string Name, string Unit, bool Fractional, double Quantity, long UnitCents, long PriceVersion, string? Plu, string? Note = null);

/// <summary>Como o cupom foi pago (uma forma só; o roteiro não divide pagamento).</summary>
internal sealed record TillTender(Guid MethodId, string MethodName, string MethodType, long AmountCents, long? ReceivedCents, string? CardBrand, int? Installments, string? Nsu);

/// <summary>Um evento já selado, pronto para a fila de subida (e quando aconteceu, para a ordem do lote).</summary>
internal sealed record TillEvent(DateTimeOffset At, PosSyncEventInput Input);

/// <summary>
/// A cadeia de eventos de um caixa (aparelho registrado, época, seq e hash do último evento, sequência de vendas): o mesmo selo que o aparelho real faz. O
/// estado fica na memória do processo; se faltar (outro processo, ou o modelo foi restaurado) ou estiver à frente do servidor (evento selado que não subiu,
/// num dia que caiu no meio), o aparelho é registrado de novo (época nova, cadeia nova).
/// </summary>
internal sealed class TillState(Guid storeId, string storeCode, Guid registerId, int registerNumber, Guid deviceId, int epoch)
{
    public Guid StoreId { get; } = storeId;
    public Guid RegisterId { get; } = registerId;
    public int RegisterNumber { get; } = registerNumber;
    public Guid DeviceId { get; } = deviceId;
    public int Epoch { get; } = epoch;
    public string Prefix { get; } = PosSaleNumber.Prefix(storeCode, registerNumber, epoch);
    public long Seq { get; set; }

    /// <summary>Último seq que a ingestão aceitou: enquanto for menor que <see cref="Seq"/>, há evento selado que não subiu.</summary>
    public long Sent { get; set; }

    public string? Head { get; set; }
    public int SaleSeq { get; set; }
    public DeviceIdentity Identity => new(DeviceId, "Register", StoreId, RegisterId, Epoch, false);
}

/// <summary>
/// Caixa do varejo (base comum dos roteiros de supermercado, loja e lanchonete): registra o aparelho, sela os eventos de venda e de caixa e sobe os lotes
/// pela mesma ingestão do aparelho real, que é o único caminho que mantém sessão de caixa, fechamento e vendas coerentes.
/// </summary>
internal static class RetailTill
{
    private static readonly ConcurrentDictionary<(Guid Tenant, Guid Register), TillState> Cache = new();
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    /// <summary>
    /// O estado em memória só serve se tudo o que foi selado subiu: se um dia caiu no meio (o motor retoma do último dia concluído, às vezes no mesmo
    /// processo), a cadeia em memória está à frente do servidor e o caixa é registrado de novo.
    /// </summary>
    public static bool TryGet(Guid tenantId, Guid registerId, out TillState state) =>
        Cache.TryGetValue((tenantId, registerId), out state!) && state.Sent == state.Seq;

    public static void Forget(Guid tenantId) =>
        Cache.Keys.Where(k => k.Tenant == tenantId).ToList().ForEach(k => Cache.TryRemove(k, out _));

    /// <summary>Registra o aparelho do caixa (o antigo, se houver, é substituído: época nova) e guarda o estado da cadeia.</summary>
    public static async Task<TillState> RegisterAsync(
        RegisterDeviceService devices, Guid tenantId, Guid ownerId, string storeCode, Guid storeId, Guid registerId, int registerNumber, CancellationToken ct)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var publicKey = Convert.ToBase64String(key.ExportSubjectPublicKeyInfo());
        var registered = await devices.RegisterAsync(
            new RegisterPosDeviceInput($"Caixa {registerNumber:00} (DEMO)", DeviceKind.Register, storeId, registerId, publicKey, ReplaceActive: true), null, ownerId, true, ct);
        if (registered.IsFailure)
        {
            throw new InvalidOperationException($"Roteiro do varejo: falha ao registrar o caixa {registerNumber}: [{registered.Error!.Code}] {registered.Error.Message}");
        }

        var view = registered.Value.Device;
        var state = new TillState(storeId, storeCode, registerId, registerNumber, view.Id, view.Epoch);
        Cache[(tenantId, registerId)] = state;
        return state;
    }

    /// <summary>O estado em memória só vale se ainda é o aparelho ativo do caixa na loja.</summary>
    public static bool IsCurrent(TillState state, RegisterView register) => register.Device?.Id == state.DeviceId && register.DeviceEpoch == state.Epoch;

    private static string Stamp(DateTimeOffset at) => at.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);

    public static TillEvent Seal(TillState till, string kind, object payload, DateTimeOffset at)
    {
        var eventId = Guid.CreateVersion7();
        var text = JsonSerializer.Serialize(payload, Web);
        var occurredAt = Stamp(at);
        var seq = till.Seq + 1;
        var previous = till.Head;
        var hash = PosEventChain.Hash(eventId, till.DeviceId, till.RegisterId, till.Epoch, seq, 1, kind, occurredAt, previous, text);
        till.Seq = seq;
        till.Head = hash;
        return new TillEvent(at, new PosSyncEventInput(eventId, till.DeviceId, till.RegisterId, till.Epoch, seq, 1, kind, occurredAt, previous, hash, text));
    }

    public static object Ev(Guid saleId, string type, DateTimeOffset at, object data) => new { id = Guid.CreateVersion7(), saleId, type, at, data };

    public static long LineCents(TillLine line) => (long)Math.Round(line.Quantity * line.UnitCents, 0, MidpointRounding.AwayFromZero);

    /// <summary>
    /// Venda concluída (com o cliente, se houver, para o fiado), no formato que o aparelho sobe. Com <paramref name="voided"/>, o operador lança esse item por último e o
    /// cancela antes do pagamento (a remoção livre do último item, que fica no histórico da venda).
    /// </summary>
    public static (Guid SaleId, object Payload) Sale(
        TillState till, Guid session, DateTimeOffset at, Guid operatorId, IReadOnlyList<TillLine> lines, TillTender tender, Guid? customerId, bool offline = false, TillLine? voided = null)
    {
        var saleId = Guid.CreateVersion7();
        var events = new List<object> { Ev(saleId, "SaleStarted", at, new { operatorId }) };
        object Added(TillLine line, Guid lineId) => Ev(saleId, "LineAdded", at, new
        {
            line = new
            {
                lineId, itemId = line.ProductId, name = line.Name, unit = line.Unit, fractional = line.Fractional,
                quantity = line.Quantity.ToString("0.###", CultureInfo.InvariantCulture), unitCents = line.UnitCents, priceTableVersion = line.PriceVersion, code = line.Plu, note = line.Note,
            },
        });

        foreach (var line in lines)
        {
            events.Add(Added(line, Guid.CreateVersion7()));
        }

        if (voided is not null)
        {
            var lineId = Guid.CreateVersion7();
            events.Add(Added(voided, lineId));
            events.Add(Ev(saleId, "LineRemoved", at, new { lineId, reason = "last-item", operatorId }));
        }

        if (customerId is { } customer)
        {
            events.Add(Ev(saleId, "CustomerSet", at, new { customer = new { customerId = (Guid?)customer, documentId = (Guid?)null, documentKind = (string?)null } }));
        }

        var total = lines.Sum(LineCents);
        var received = tender.ReceivedCents ?? tender.AmountCents;
        var change = tender.ReceivedCents is null ? 0L : tender.ReceivedCents.Value - tender.AmountCents;
        events.Add(Ev(saleId, "PaymentStarted", at, new { operatorId, totalCents = total }));
        events.Add(Ev(saleId, "TenderCaptured", at, new
        {
            tender = new
            {
                tenderId = Guid.CreateVersion7(), partId = "main", status = "Captured", methodId = tender.MethodId, methodName = tender.MethodName, methodType = tender.MethodType,
                amountCents = tender.AmountCents, receivedCents = tender.ReceivedCents, changeCents = change, installments = tender.Installments, provider = (string?)null,
                acquirerId = (string?)null, cardBrand = tender.CardBrand, nsu = tender.Nsu, authorizationCode = (string?)null, txid = (string?)null, endToEndId = (string?)null,
                integration = "Manual", operatorAttested = true, needsReconciliation = false, note = (string?)null, confirmedBy = operatorId, at,
            },
        }));
        events.Add(Ev(saleId, "SaleCompleted", at, new { operatorId, totalCents = total, paidCents = total, changeCents = change }));
        _ = received;
        till.SaleSeq++;
        var number = till.Prefix + till.SaleSeq.ToString("000000", CultureInfo.InvariantCulture);
        var payload = new Dictionary<string, object?>
        {
            ["saleId"] = saleId, ["number"] = number, ["status"] = "completed", ["totalCents"] = total, ["changeCents"] = change, ["cashSessionId"] = session, ["events"] = events,
        };
        if (offline)
        {
            payload["offline"] = true;
        }

        return (saleId, payload);
    }

    public static object Open(TillState till, Guid session, DateTimeOffset at, Guid operatorId, long openingCents) =>
        new { type = "CashSessionOpened", sessionId = session, registerId = till.RegisterId, deviceEpoch = till.Epoch, operatorId, openingCents, openingMovementId = Guid.CreateVersion7(), at };

    public static object CashOut(Guid session, DateTimeOffset at, Guid operatorId, long amountCents, string reason) =>
        new { type = "CashOutRecorded", sessionId = session, movementId = Guid.CreateVersion7(), amountCents, reason, operatorId, aboveExpected = false, at };

    public static object CountStarted(Guid session, DateTimeOffset at, Guid operatorId) => new { type = "CashCountStarted", sessionId = session, operatorId, at };

    public static object Counted(Guid session, DateTimeOffset at, Guid operatorId, long keptCents, int salesCount, IReadOnlyList<(Guid MethodId, long CountedCents)> lines) =>
        new
        {
            type = "CashCounted", sessionId = session, countId = Guid.CreateVersion7(), operatorId, at, keptCents, depositMovementId = Guid.CreateVersion7(), salesCount,
            lines = lines.Select(l => new { methodId = (Guid?)l.MethodId, countedCents = l.CountedCents, denominations = (object?)null }).ToList(),
        };

    /// <summary>
    /// Os lotes de subida do dia, intercalando os caixas pelo tempo como os aparelhos reais sobem, mas sem nunca tirar um evento da ordem da cadeia do seu
    /// caixa: a chave de tempo de cada evento é o maior instante até ele na cadeia (um evento com seq maior nunca sobe antes de um com seq menor). Sobe a
    /// cada <paramref name="size"/> eventos do caixa ou no último; evento retido (sem rede) espera o próximo envio do mesmo caixa.
    /// </summary>
    public static IReadOnlyList<(int Register, IReadOnlyList<TillEvent> Batch)> Batches(IReadOnlyList<IReadOnlyList<(TillEvent Event, bool Held, bool Last)>> registers, int size)
    {
        var ordered = new List<(DateTimeOffset Key, int Register, long Seq, TillEvent Event, bool Held, bool Last)>();
        for (var r = 0; r < registers.Count; r++)
        {
            var key = DateTimeOffset.MinValue;
            foreach (var (e, held, last) in registers[r].OrderBy(x => x.Event.Input.Seq))
            {
                key = e.At > key ? e.At : key;
                ordered.Add((key, r, e.Input.Seq, e, held, last));
            }
        }

        var batches = new List<(int, IReadOnlyList<TillEvent>)>();
        var pending = registers.Select(_ => new List<TillEvent>()).ToArray();
        void Take(int register)
        {
            if (pending[register].Count > 0)
            {
                batches.Add((register, pending[register].ToList()));
                pending[register].Clear();
            }
        }

        foreach (var x in ordered.OrderBy(x => x.Key).ThenBy(x => x.Register).ThenBy(x => x.Seq))
        {
            pending[x.Register].Add(x.Event);
            if (!x.Held && (pending[x.Register].Count >= size || x.Last))
            {
                Take(x.Register);
            }
        }

        for (var r = 0; r < pending.Length; r++)
        {
            Take(r);
        }

        return batches;
    }

    /// <summary>
    /// O lote tem de continuar a cadeia exatamente de onde a ingestão parou (seq seguidos a partir do último aceito): um buraco é defeito do roteiro e para
    /// aqui, com a causa, em vez de virar quarentena "sequência quebrada" no servidor.
    /// </summary>
    public static IReadOnlyList<TillEvent> InChainOrder(TillState till, IReadOnlyList<TillEvent> events)
    {
        var ordered = events.OrderBy(e => e.Input.Seq).ToList();
        for (var i = 0; i < ordered.Count; i++)
        {
            var expected = till.Sent + 1 + i;
            if (ordered[i].Input.Seq != expected)
            {
                throw new InvalidOperationException(
                    $"Roteiro do varejo: o lote do caixa {till.RegisterNumber:00} pula a cadeia (esperado seq {expected}, veio {ordered[i].Input.Seq}): um evento selado ficou para trás.");
            }
        }

        return ordered;
    }

    /// <summary>Sobe os eventos na ordem da cadeia e recusa o que não for aceito (a venda concluída nunca deveria ser recusada).</summary>
    public static async Task<IReadOnlyList<PosSyncEventResult>> FlushAsync(PosEventIngestion ingestion, SyncDivergenceService divergences, TillState till, IReadOnlyList<TillEvent> events, Action<DateTimeOffset> advance, CancellationToken ct)
    {
        var results = new List<PosSyncEventResult>();
        foreach (var chunk in InChainOrder(till, events).Chunk(40))
        {
            advance(chunk.Max(e => e.At));
            var sent = await ingestion.IngestAsync(till.Identity, new PosSyncBatch(chunk.Select(e => e.Input).ToList()), TimeSpan.Zero, ct);
            if (sent.IsFailure)
            {
                throw new InvalidOperationException($"Roteiro do varejo: o caixa {till.RegisterNumber:00} recusou o lote: [{sent.Error!.Code}] {sent.Error.Message}");
            }

            results.AddRange(sent.Value.Results);
            if (sent.Value.Results.All(r => r.Outcome != DeviceEventOutcome.Quarantined))
            {
                till.Sent = chunk[^1].Input.Seq;
            }
        }

        var refused = results.Where(r => r.Outcome == DeviceEventOutcome.Quarantined).ToList();
        if (refused.Count > 0)
        {
            var why = await divergences.ListAsync(new SyncDivergenceFilter(null, null, till.StoreId, till.RegisterId), ct);
            var reasons = string.Join(" | ", why.Items.Where(d => d.Quarantined).Take(3).Select(d => $"{d.EventKind} seq {d.Seq}: {d.Summary}"));
            throw new InvalidOperationException($"Roteiro do varejo: {refused.Count} evento(s) do caixa {till.RegisterNumber:00} foram para a quarentena (primeiro seq {refused[0].Seq}). Motivos: {reasons}");
        }

        return results;
    }
}
