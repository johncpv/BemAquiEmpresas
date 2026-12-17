using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using BemAqui.SharedKernel;

namespace BemAqui.Marketplaces.Domain;

/// <summary>Aba da grade do lote (MKT-06g CA 3): Prontas · Com pendência · Categoria a conferir · Publicadas · Com erro (e "A caminho" enquanto publica).</summary>
public enum ListingBatchTab
{
    Ready,
    Pending,
    CategoryCheck,
    Sending,
    Published,
    Failed,
}

/// <summary>A prévia agrupada do lote (CA 5): quantos, preço médio, quantos com quanto sobra abaixo de 10% (só com <c>sales.view_cost</c>) e unidades no canal.</summary>
public sealed record ListingBatchSummary(int Count, decimal? AveragePrice, int? LowLeftover, int Units);

/// <summary>Quantos vão agora e quantos ficam para depois pelos tetos (CA 5): o teto por envio, o que sobra do teto do dia e o motivo de quem fica.</summary>
public sealed record ListingBatchSplit(int Now, int Later, bool DayCapReached, int Listings = 0);

/// <summary>Regras puras do lote de publicação (MKT-06g, P6-07): tetos, prévia agrupada, abas e o "Sugerida: confira".</summary>
public static class ListingBatchRules
{
    public const int DefaultPerSend = 50;
    public const int DefaultPerDay = 200;

    /// <summary>Quanto sobra abaixo disto (%) entra na contagem de atenção da prévia agrupada ("2 com quanto sobra abaixo de 10%").</summary>
    public const decimal LowLeftoverPercent = 10m;

    public const string SuggestedCode = "category_suggested";
    public const string DayCapCode = "publish_day_cap";
    public const string OverBatchCode = "publish_over_batch";
    public const string SendCapCode = "publish_send_cap";

    /// <summary>Sem andamento do job do lote há mais disto (última atividade, não a criação), o lote está parado e a tela oferece "Retomar" (revisão B2).</summary>
    public static readonly TimeSpan StallAfter = TimeSpan.FromMinutes(15);

    /// <summary>A janela do teto do dia e do disjuntor de lote: 24 horas corridas, como no estoque e na 06f.</summary>
    public static readonly TimeSpan Window = TimeSpan.FromHours(24);

    /// <summary>CA 4: a categoria "Sugerida: confira" é pendência: a ficha não fica "Pronta" até alguém aceitar ou trocar.</summary>
    public static readonly DraftIssue SuggestedIssue = new("category", SuggestedCode, "Categoria sugerida pelo canal: confira antes de publicar.",
        ListingSpecIssues.Actions.ChooseCategory, "Conferir a categoria");

    public static IReadOnlyList<DraftIssue> Issues(bool categorySuggested) => categorySuggested ? [SuggestedIssue] : [];

    /// <summary>
    /// CA 5: das <paramref name="ready"/> fichas, quantas vão agora: no máximo o teto por envio e o que sobra do teto do dia (publicadas nas últimas 24 h, também
    /// uma a uma). As outras ficam prontas para o envio seguinte.
    /// </summary>
    public static ListingBatchSplit Split(int ready, int perSend, int perDay, int sentInWindow)
    {
        var room = Math.Max(0, perDay - Math.Max(0, sentInWindow));
        var now = Math.Max(0, Math.Min(ready, Math.Min(perSend, room)));
        return new ListingBatchSplit(now, Math.Max(0, ready - now), ready > now && room < Math.Min(ready, perSend), now);
    }

    /// <summary>
    /// CA 5 com o peso de cada ficha (revisão M2): os tetos contam <b>anúncios</b>, e a ficha de grade no formato um anúncio por variação pesa as variações
    /// marcadas. Na ordem, vão as fichas que cabem no teto por envio e no que sobra do dia (a que não cabe fica para o próximo envio; nunca vai pela metade).
    /// <c>Now</c> e <c>Later</c> contam fichas; <c>Listings</c>, os anúncios que vão agora.
    /// </summary>
    public static ListingBatchSplit Split(IReadOnlyList<int> weights, int perSend, int perDay, int sentInWindow, out bool[] chosen)
    {
        ArgumentNullException.ThrowIfNull(weights);
        var room = Math.Max(0, perDay - Math.Max(0, sentInWindow));
        var limit = Math.Min(perSend, room);
        chosen = new bool[weights.Count];
        var used = 0;
        var count = 0;
        for (var i = 0; i < weights.Count; i++)
        {
            var w = Math.Max(1, weights[i]);
            if (used + w <= limit)
            {
                chosen[i] = true;
                used += w;
                count++;
            }
        }

        var total = weights.Sum(w => Math.Max(1, w));
        return new ListingBatchSplit(count, weights.Count - count, count < weights.Count && room < Math.Min(total, perSend), used);
    }

    /// <summary>Quantos anúncios a ficha cria (revisão M2): a de grade no formato um anúncio por variação, um por variação marcada; as outras, um.</summary>
    public static int Weight(bool hasGrade, VariationShape? shape, int selectedVariations) =>
        hasGrade && shape == VariationShape.ListingPerVariation ? Math.Max(1, selectedVariations) : 1;

    /// <summary>O lote "Criando fichas" está parado (revisão B2) quando a última atividade (o último trecho gravado pelo job ou a última ficha criada) passou de <see cref="StallAfter"/>.</summary>
    public static bool IsStalled(ListingBatchState state, DateTimeOffset lastActivity, DateTimeOffset now) => state == ListingBatchState.Creating && now - lastActivity > StallAfter;

    /// <summary>O texto do botão (CA 5): "Publicar 37 prontos", "Publicar 50 agora; 12 ficam para amanhã" ou o teto do dia atingido.</summary>
    public static string ButtonLabel(ListingBatchSplit split)
    {
        ArgumentNullException.ThrowIfNull(split);
        if (split.Now == 0)
        {
            return split.Later == 0 ? "Nada pronto para publicar" : "Teto do dia atingido: publique amanhã";
        }

        var now = split.Now.ToString(CultureInfo.InvariantCulture);
        if (split.Later == 0)
        {
            return split.Now == 1 ? "Publicar 1 pronto" : $"Publicar {now} prontos";
        }

        var later = split.Later.ToString(CultureInfo.InvariantCulture);
        return split.DayCapReached
            ? $"Publicar {now} agora; {later} {(split.Later == 1 ? "fica" : "ficam")} para amanhã"
            : $"Publicar {now} agora; {later} {(split.Later == 1 ? "fica" : "ficam")} para o próximo envio";
    }

    /// <summary>A prévia agrupada (CA 5): preço médio arredondado a centavos; quanto sobra só quando a pessoa vê custo (nulo sem <c>sales.view_cost</c>).</summary>
    public static ListingBatchSummary Summarize(IReadOnlyCollection<(decimal Price, decimal? LeftoverPercent, int Quantity)> rows, bool canSeeCost)
    {
        ArgumentNullException.ThrowIfNull(rows);
        if (rows.Count == 0)
        {
            return new ListingBatchSummary(0, null, canSeeCost ? 0 : null, 0);
        }

        var average = decimal.Round(rows.Sum(r => r.Price) / rows.Count, 2, MidpointRounding.AwayFromZero);
        int? low = canSeeCost ? rows.Count(r => r.LeftoverPercent is { } p && p < LowLeftoverPercent) : null;
        return new ListingBatchSummary(rows.Count, average, low, rows.Sum(r => Math.Max(0, r.Quantity)));
    }

    /// <summary>A frase da prévia (CA 5): "37 anúncios · preço médio R$ 84,30 · 2 com quanto sobra abaixo de 10% · 412 unidades no canal".</summary>
    public static string SummaryText(ListingBatchSummary summary)
    {
        ArgumentNullException.ThrowIfNull(summary);
        var pt = CultureInfo.GetCultureInfo("pt-BR");
        var parts = new List<string> { summary.Count == 1 ? "1 anúncio" : $"{summary.Count.ToString(pt)} anúncios" };
        if (summary.AveragePrice is { } avg)
        {
            parts.Add("preço médio R$ " + avg.ToString("N2", pt));
        }

        if (summary.LowLeftover is { } low)
        {
            parts.Add($"{low.ToString(pt)} com quanto sobra abaixo de 10%");
        }

        parts.Add(summary.Units == 1 ? "1 unidade no canal" : $"{summary.Units.ToString(pt)} unidades no canal");
        return string.Join(" · ", parts);
    }

    /// <summary>A versão da prévia do lote: muda quando qualquer ficha pronta muda (a prévia de cada uma) ou entra e sai da seleção.</summary>
    public static string PreviewVersion(IEnumerable<(Guid DraftId, string PreviewVersion)> ready)
    {
        ArgumentNullException.ThrowIfNull(ready);
        var text = string.Join('|', ready.OrderBy(r => r.DraftId).Select(r => r.DraftId.ToString("N") + ":" + r.PreviewVersion));
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..32];
    }

    /// <summary>A aba da ficha na grade (CA 3): sugerida vem antes de "Com pendência" (é o que a pessoa precisa conferir).</summary>
    public static ListingBatchTab Tab(ListingDraftStatus status, int openIssues, bool categorySuggested) => status switch
    {
        ListingDraftStatus.Published or ListingDraftStatus.UnderReview => ListingBatchTab.Published,
        ListingDraftStatus.Rejected or ListingDraftStatus.Failed or ListingDraftStatus.Closed => ListingBatchTab.Failed,
        ListingDraftStatus.Publishing or ListingDraftStatus.Checking => ListingBatchTab.Sending,
        _ when categorySuggested => ListingBatchTab.CategoryCheck,
        ListingDraftStatus.Ready when openIssues == 0 => ListingBatchTab.Ready,
        _ => ListingBatchTab.Pending,
    };

    public static string TabLabel(ListingBatchTab tab) => tab switch
    {
        ListingBatchTab.Ready => "Prontas",
        ListingBatchTab.Pending => "Com pendência",
        ListingBatchTab.CategoryCheck => "Categoria a conferir",
        ListingBatchTab.Sending => "A caminho",
        ListingBatchTab.Published => "Publicadas",
        _ => "Com erro",
    };

    /// <summary>O resultado (CA 8): "34 publicados · 2 em revisão no canal · 1 reprovado".</summary>
    public static string ResultText(int published, int underReview, int rejected, int failed)
    {
        var parts = new List<string> { published == 1 ? "1 publicado" : $"{published} publicados" };
        if (underReview > 0)
        {
            parts.Add($"{underReview} em revisão no canal");
        }

        if (rejected > 0)
        {
            parts.Add(rejected == 1 ? "1 reprovado" : $"{rejected} reprovados");
        }

        if (failed > 0)
        {
            parts.Add(failed == 1 ? "1 com erro" : $"{failed} com erro");
        }

        return string.Join(" · ", parts);
    }
}

/// <summary>Situação do lote (MKT-06g CA 1): criando as fichas (job) ou aberto para revisar e publicar.</summary>
public enum ListingBatchState
{
    Creating,
    Open,
}

/// <summary>Um produto que ficou fora do lote (CA 1) e o motivo ("Já tem ficha aberta nesta conta").</summary>
public sealed record ListingBatchSkip(Guid ProductId, string Reason);

/// <summary>
/// Lote de publicação (<c>marketplaces.listing_batches</c>, MKT-06g): a seleção de produtos de uma conta que vira fichas de uma vez, com quem criou, os filtros, o
/// tipo de anúncio escolhido para todas e o que ficou de fora. Os envios ficam em <see cref="ListingBatchSend"/>. Auditado; nunca apagado.
/// </summary>
[DocumentName("Lote de publicação")]
public sealed class ListingBatch : Entity, IAuditable, IConcurrencyVersioned
{
    public const int FiltersMaxLength = 1000;
    public const int SkippedMaxLength = 40000;

    public Guid AccountId { get; private set; }

    /// <summary>Os filtros da seleção (JSON simples, só para o histórico: categoria, marca e as marcas "sem anúncio", "com estoque" e "com fotos").</summary>
    public string? Filters { get; private set; }

    public string? ListingType { get; private set; }

    public Guid[] ProductIds { get; private set; } = [];

    public ListingBatchState State { get; private set; }

    /// <summary>Quantas fichas o job criou e os produtos pulados com o motivo (JSON).</summary>
    public int Created { get; private set; }

    public string? Skipped { get; private set; }

    /// <summary>Até onde o job chegou na lista (retoma do ponto, sem criar em dobro).</summary>
    [NotAudited]
    public int Processed { get; private set; }

    /// <summary>Quando o job gravou o último trecho (revisão B2): "parado" conta da última atividade, não da criação do lote. Marca técnica, fora da auditoria.</summary>
    [NotAudited]
    public DateTimeOffset? ProgressAt { get; private set; }

    public Guid? CreatedBy { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset? FilledAt { get; private set; }

    public uint Version { get; set; }

    public static ListingBatch Create(Guid accountId, IReadOnlyCollection<Guid> productIds, string? listingType, string? filters, Guid? by, DateTimeOffset at) => new()
    {
        AccountId = accountId, ProductIds = productIds.Distinct().ToArray(), ListingType = ListingDraftText.Line(listingType, ListingDraftLimits.ListingTypeMax),
        Filters = filters is { Length: > FiltersMaxLength } ? filters[..FiltersMaxLength] : filters, State = ListingBatchState.Creating, CreatedBy = by, CreatedAt = at,
    };

    /// <summary>O job andou: <paramref name="processed"/> produtos vistos, <paramref name="created"/> fichas novas e os pulados até agora.</summary>
    public void Progress(int processed, int created, string? skipped, DateTimeOffset at)
    {
        ProgressAt = at;
        Processed = Math.Clamp(processed, 0, ProductIds.Length);
        Created = created;
        Skipped = skipped is { Length: > SkippedMaxLength } ? Skipped : skipped;
    }

    /// <summary>Todas as fichas criadas: o lote abre para revisar.</summary>
    public void Filled(DateTimeOffset at)
    {
        State = ListingBatchState.Open;
        Processed = ProductIds.Length;
        FilledAt = at;
    }
}

/// <summary>
/// Um envio do lote (<c>marketplaces.listing_batch_sends</c>, MKT-06g CA 5, 6 e 10): as fichas confirmadas, quem confirmou, a prévia agrupada vista (JSON) e a
/// versão dela, e a situação (na fila; retido para aprovação acima do limite de lote; aprovado; recusado; expirado). Auditado; nunca apagado.
/// </summary>
[DocumentName("Envio do lote de publicação")]
public sealed class ListingBatchSend : Entity, IAuditable, IConcurrencyVersioned
{
    public const int PreviewMaxLength = 2000;

    public Guid BatchId { get; private set; }

    public Guid AccountId { get; private set; }

    public Guid[] DraftIds { get; private set; } = [];

    public ListingStatusRequestState State { get; private set; }

    /// <summary>A prévia agrupada que quem confirmou viu (JSON da <see cref="ListingBatchSummary"/>).</summary>
    public string Preview { get; private set; } = string.Empty;

    public string PreviewVersion { get; private set; } = string.Empty;

    /// <summary>Quantas fichas foram de fato para a fila (no envio ou na aprovação).</summary>
    public int Sent { get; private set; }

    public Guid? RequestedBy { get; private set; }

    public DateTimeOffset RequestedAt { get; private set; }

    public Guid? DecidedBy { get; private set; }

    public DateTimeOffset? DecidedAt { get; private set; }

    public uint Version { get; set; }

    public static ListingBatchSend Create(
        Guid batchId, Guid accountId, IReadOnlyCollection<Guid> draftIds, bool held, string preview, string previewVersion, Guid? by, DateTimeOffset at) => new()
    {
        BatchId = batchId, AccountId = accountId, DraftIds = draftIds.Distinct().ToArray(),
        State = held ? ListingStatusRequestState.Held : ListingStatusRequestState.Queued,
        Preview = preview.Length > PreviewMaxLength ? preview[..PreviewMaxLength] : preview, PreviewVersion = previewVersion, RequestedBy = by, RequestedAt = at,
    };

    public void MarkSent(int sent) => Sent = Math.Max(0, sent);

    /// <summary>Retido há mais de 7 dias (como o pedido de situação da 06f) ou já marcado como expirado.</summary>
    public bool IsExpired(DateTimeOffset now) =>
        State == ListingStatusRequestState.Expired || (State == ListingStatusRequestState.Held && now - RequestedAt > ListingStatusRequest.ExpiresAfter);

    /// <summary>
    /// Aprovar ou descartar o envio retido (CA 6): só o retido; quem pediu não aprova o próprio lote (403 <c>self_approval</c>); o retido há mais de 7 dias expira
    /// (gravado por quem chamou). Descartar vale para qualquer um com a ação.
    /// </summary>
    public Result Decide(bool approve, Guid? by, DateTimeOffset at)
    {
        if (State != ListingStatusRequestState.Held)
        {
            return Error.Conflict(ListingStatusRules.InvalidCode, State == ListingStatusRequestState.Expired
                ? "O lote expirou: ficou mais de 7 dias sem aprovação. Confirme de novo." : "Este lote não está aguardando aprovação.");
        }

        if (approve && IsExpired(at))
        {
            State = ListingStatusRequestState.Expired;
            return Error.Conflict(ListingStatusRequest.ExpiredCode, "O lote expirou: ficou mais de 7 dias sem aprovação. Confirme de novo.");
        }

        if (approve && by is not null && by == RequestedBy)
        {
            return Error.Forbidden(ListingStatusRequest.SelfApprovalCode, "Quem pediu não aprova o próprio lote: outra pessoa com Aprovar confirma.");
        }

        State = approve ? ListingStatusRequestState.Approved : ListingStatusRequestState.Refused;
        DecidedBy = by;
        DecidedAt = at;
        return Result.Success();
    }
}
