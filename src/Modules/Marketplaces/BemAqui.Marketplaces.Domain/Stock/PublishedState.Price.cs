namespace BemAqui.Marketplaces.Domain;

/// <summary>
/// Situação do preço publicado de um vínculo (<c>published_states.price_status</c>, MKT-00h, modelo §2.3). <c>BelowMinimum</c>: o alvo ficou abaixo do mínimo e o canal
/// não é chamado. <c>Skipped</c>: sem preço mínimo, sem preço na tabela, vínculo com pendência ou envio descartado (o motivo em <c>price_skip_reason</c>).
/// <c>RejectedByChannel</c> é estado, não falha.
/// </summary>
public enum PublishedPriceStatus
{
    InSync,
    Pending,
    Held,
    Failed,
    RejectedByChannel,
    BelowMinimum,
    Skipped,
}

/// <summary>Por que o preço não foi publicado (<c>price_skip_reason</c>, MKT-00h): texto conferido no domínio, sem <c>CHECK</c> fechado.</summary>
public static class PriceSkipReasons
{
    /// <summary>Produto sem preço mínimo cadastrado (S-4): o preço não é publicado.</summary>
    public const string NoMinimumPrice = "NoMinimumPrice";

    /// <summary>Produto sem preço em nenhuma tabela do contexto (CA 12).</summary>
    public const string NoPrice = "NoPrice";

    /// <summary>Vínculo com pendência aberta: fica fora do envio até a pendência sair.</summary>
    public const string LinkIssue = "LinkIssue";

    /// <summary>O envio retido foi descartado por quem aprova: o anúncio fica com o publicado até o alvo mudar.</summary>
    public const string Discarded = "Discarded";

    /// <summary>A tabela da conta está inativa ou fora da vigência hoje (revisão A3): nada sai e nunca vale a tabela padrão no lugar.</summary>
    public const string PriceListUnavailable = "PriceListUnavailable";

    public const int Max = 24;
}

/// <summary>A causa de um envio de preço (MKT-00h): preço de um produto, tabela reprecificada, troca de parâmetro, conferência ou pedido de pessoa.</summary>
public static class PriceCauses
{
    public const string Event = "PriceEvent";
    public const string Repriced = "Repriced";
    public const string Parameters = "PriceParams";
    public const string Sweep = "PriceSweep";
    public const string Manual = "PriceManual";

    public static IReadOnlyList<string> All { get; } = [Event, Repriced, Parameters, Sweep, Manual];

    public static bool IsKnown(string? cause) => cause is not null && All.Contains(cause);

    /// <summary>O texto da causa na tela ("Retidos").</summary>
    public static string Label(string? cause) => cause switch
    {
        Repriced => "Tabela reprecificada",
        Parameters => "Troca da tabela da conta",
        Sweep => "Conferência (vigência de promoção ou mínimo)",
        Manual => "Reenvio pedido por pessoa",
        _ => "Preço do produto mudou",
    };
}

/// <summary>
/// Disjuntor de preço (S-4, MKT-00h CA 16 e 17): <b>cair é a direção perigosa</b>. Queda acima do limite da conta (em %) fica retida; alta nunca é retida.
/// </summary>
public static class PriceBreaker
{
    public const int DefaultDropPercent = 20;

    /// <summary>Teto do limite de queda (revisão B4): nunca acima de 90%, qualquer que seja a configuração.</summary>
    public const int MaxDropPercent = 90;

    /// <summary>
    /// A janela da memória do disjuntor (MKT-00h2): a queda é medida contra o maior preço publicado nas últimas 24 h, então quedas pequenas seguidas somam.
    /// </summary>
    public static readonly TimeSpan PeakWindow = TimeSpan.FromHours(24);

    /// <summary>Por quanto tempo a recusa do canal vale antes de tentar de novo (revisão M5).</summary>
    public static readonly TimeSpan RejectionHolds = TimeSpan.FromHours(24);

    /// <summary>A queda de <paramref name="from"/> para <paramref name="to"/> passa do limite (em %)?</summary>
    public static bool IsDropHeld(decimal from, decimal to, int limitPercent) => from > 0m && to < from && (from - to) * 100m > from * limitPercent;
}

/// <summary>
/// As contas do preço publicado (MKT-00h): alvo = preço resolvido × quantidade por unidade vendida, em 2 casas (metade para cima, depois de multiplicar); mínimo =
/// mínimo do item × quantidade por unidade; abaixo quando o alvo é menor (<c>PriceFloor.IsBelow</c>: igual passa).
/// </summary>
/// <summary>Por que o preço ficou retido (revisão A2): queda acima do limite ou da prévia (<c>Drop</c>) ou lote acima do limite da conta (<c>Batch</c>). Só a aprovação libera.</summary>
public static class PriceHeldKinds
{
    public const string Drop = "Drop";
    public const string Batch = "Batch";
    public const int Max = 8;
}

public static class PublishedPriceMath
{
    /// <summary>Teto do preço que o canal devolve para ser lido como número válido (CA 20).</summary>
    public const decimal ChannelPriceMax = 10_000_000m;

    public static decimal Target(decimal price, int unitsPerSale)
    {
        if (unitsPerSale < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(unitsPerSale), "A quantidade por unidade vendida é 1 ou mais.");
        }

        return Math.Round(price * unitsPerSale, 2, MidpointRounding.AwayFromZero);
    }

    public static decimal Minimum(decimal minimum, int unitsPerSale) => minimum * Math.Max(1, unitsPerSale);

    /// <summary>O mínimo como a tela mostra: arredondado para cima no centavo (nunca mostra um mínimo menor que o de verdade).</summary>
    public static decimal MinimumShown(decimal minimum) => Math.Ceiling(minimum * 100m) / 100m;

    /// <summary>O preço que vem do canal não é confiável (CA 20): negativo, com mais de 2 casas ou acima do teto é descartado.</summary>
    public static bool IsReadable(decimal? price) => price is { } p && p >= 0m && p <= ChannelPriceMax && decimal.Round(p, 2) == p;

    /// <summary>Variação em % do publicado para o alvo (−32 = caiu 32%), para a tela dos retidos.</summary>
    public static decimal? ChangePercent(decimal? from, decimal? to) =>
        from is { } f && f > 0m && to is { } t ? Math.Round((t - f) * 100m / f, 0, MidpointRounding.AwayFromZero) : null;
}

/// <summary>As colunas de preço de <c>published_states</c> (MKT-00h, modelo §2.3): o alvo, o publicado, o mínimo, a versão da tabela, a retenção e a recusa.</summary>
public sealed partial class PublishedState
{
    /// <summary>O alvo do preço (<c>numeric(18,2)</c>): o preço resolvido × quantidade por unidade vendida. Nulo = sem preço na tabela.</summary>
    public decimal? PriceTarget { get; private set; }

    /// <summary>O último preço aceito pelo canal.</summary>
    public decimal? PricePublished { get; private set; }

    public DateTimeOffset? PricePublishedAt { get; private set; }

    /// <summary>Nulo = o preço deste vínculo nunca foi calculado.</summary>
    public PublishedPriceStatus? PriceStatus { get; private set; }

    public string? PriceSkipReason { get; private set; }

    /// <summary>O mínimo no momento (mínimo do item × quantidade por unidade), para a tela e o alerta.</summary>
    public decimal? PriceMinimum { get; private set; }

    /// <summary>A versão da tabela usada no cálculo (CA 9).</summary>
    public long? PriceListVersion { get; private set; }

    public DateTimeOffset? PriceCalculatedAt { get; private set; }

    public string? PriceHeldCause { get; private set; }

    public DateTimeOffset? PriceHeldAt { get; private set; }

    /// <summary>Retido por queda ou por lote (<see cref="PriceHeldKinds"/>).</summary>
    public string? PriceHeldKind { get; private set; }

    /// <summary>O alvo veio de uma promoção (revisão B2): a prévia e "Retidos" mostram a origem.</summary>
    public bool PriceFromPromotion { get; private set; }

    /// <summary>Quando o canal recusou (revisão M5): a recusa vale 24 h.</summary>
    public DateTimeOffset? PriceRejectedAt { get; private set; }

    public Guid? PriceApprovedBy { get; private set; }

    public DateTimeOffset? PriceApprovedAt { get; private set; }

    /// <summary>O alvo aprovado: a aprovação vale até ele. Uma queda para abaixo dele é retida de novo (como a MKT-00g2, revisão M1, na direção do preço).</summary>
    public decimal? PriceApprovedTarget { get; private set; }

    /// <summary>Código do motivo da recusa do canal (até 40, só letras, dígitos e <c>_ - .</c>).</summary>
    public string? PriceRejectCode { get; private set; }

    /// <summary>A mensagem segura da recusa ou da falha (sem HTML, até 300).</summary>
    public string? PriceMessage { get; private set; }

    /// <summary>Impressão do anúncio na recusa: enquanto o anúncio e o alvo não mudarem, não se tenta de novo (CA 18).</summary>
    public string? PriceRejectedHash { get; private set; }

    /// <summary>
    /// A memória do disjuntor (MKT-00h2): o maior preço publicado antes das quedas recentes e a hora da <b>última queda</b> (revisão A1): vale por 24 h
    /// (<see cref="PriceBreaker.PeakWindow"/>) depois da última queda, não depois de o maior ter saído. Só isso, nenhum histórico de valores.
    /// </summary>
    public decimal? PricePeak { get; private set; }

    /// <summary>A hora da última queda publicada (ou da última alta, quando ela virou o maior).</summary>
    public DateTimeOffset? PricePeakAt { get; private set; }

    public bool IsPriceApproved => PriceApprovedAt is not null;

    /// <summary>O maior publicado da janela, se ainda vale em <paramref name="now"/> (MKT-00h2 CA 1).</summary>
    public decimal? PricePeakAsOf(DateTimeOffset now) => PricePeak is { } peak && PricePeakAt is { } at && now - at < PriceBreaker.PeakWindow ? peak : null;

    /// <summary>
    /// A base da queda (revisão M3 e MKT-00h2 CA 1): o maior entre o publicado, o lido no canal e o maior publicado nas últimas 24 h. Nulo = sem base nenhuma.
    /// </summary>
    public decimal? PriceReference(decimal? channelRead, DateTimeOffset now)
    {
        decimal? reference = null;
        foreach (var value in new[] { PricePublished, channelRead, PricePeakAsOf(now) })
        {
            if (value is { } v && (reference is null || v > reference))
            {
                reference = v;
            }
        }

        return reference;
    }

    /// <summary>Grava o que foi calculado agora: alvo, mínimo e versão da tabela.</summary>
    public void PriceCalculated(decimal? target, decimal? minimum, long? listVersion, DateTimeOffset at, bool fromPromotion = false)
    {
        if (target is < 0m)
        {
            throw new ArgumentOutOfRangeException(nameof(target), "O preço publicado nunca é negativo.");
        }

        if (PriceStatus == PublishedPriceStatus.Held && PriceTarget != target)
        {
            // Revisão A1: o retido mudou de valor; "Aprovar todos" de uma lista anterior não o cobre.
            PriceHeldAt = at;
        }

        PriceFromPromotion = fromPromotion;
        PriceTarget = target;
        PriceMinimum = minimum is { } m ? PublishedPriceMath.MinimumShown(m) : null;
        PriceListVersion = listVersion;
        PriceCalculatedAt = at;
    }

    /// <summary>"Aguardando envio": chave desligada, conta pausada ou com acesso vencido (CA 8). Retido, falha e recusa ficam até o envio reavaliar.</summary>
    public void PricePending()
    {
        if (PriceStatus is PublishedPriceStatus.Held or PublishedPriceStatus.Failed or PublishedPriceStatus.RejectedByChannel)
        {
            return;
        }

        PriceStatus = PricePublished is { } p && p == PriceTarget ? PublishedPriceStatus.InSync : PublishedPriceStatus.Pending;
        PriceSkipReason = null;
    }

    /// <summary>Fora do envio de preço, com o motivo (<see cref="PriceSkipReasons"/>): o canal fica com o que tinha.</summary>
    public void PriceSkip(string reason)
    {
        PriceStatus = PublishedPriceStatus.Skipped;
        PriceSkipReason = reason;
        PriceMessage = null;
        ClearPriceHold();
    }

    /// <summary>O alvo ficou abaixo do mínimo (CA 10): o canal não é chamado, o anúncio fica com o preço que tinha.</summary>
    public void PriceBelowMinimum()
    {
        PriceStatus = PublishedPriceStatus.BelowMinimum;
        PriceSkipReason = null;
        PriceMessage = null;
        ClearPriceHold();
    }

    /// <summary>
    /// O canal aceitou o valor (ou já mostrava o alvo): "Em dia". <paramref name="approvedDrop"/> (revisão M1): o valor era uma queda contra a base e uma aprovação
    /// o cobria; só aí a memória do disjuntor recomeça no valor publicado (quem aprovou assumiu a queda).
    /// </summary>
    public void PricePublishedAs(decimal value, DateTimeOffset at, bool approvedDrop = false)
    {
        RememberPeak(value, at, approvedDrop);
        PricePublished = value;
        PricePublishedAt = at;
        PriceStatus = PublishedPriceStatus.InSync;
        PriceSkipReason = null;
        PriceMessage = null;
        PriceRejectCode = null;
        PriceRejectedHash = null;
        PriceRejectedAt = null;
        ClearPriceHold();
    }

    /// <summary>Retido pelo disjuntor (CA 16 e 17): nada sai até alguém com <c>marketplaces.approve</c> aprovar. A hora da primeira retenção fica.</summary>
    public void PriceHold(string cause, string kind, DateTimeOffset at)
    {
        var wasHeld = PriceStatus == PublishedPriceStatus.Held;
        PriceStatus = PublishedPriceStatus.Held;
        PriceSkipReason = null;
        PriceHeldCause = wasHeld && PriceHeldCause is not null ? PriceHeldCause : PriceCauses.IsKnown(cause) ? cause : PriceCauses.Event;
        PriceHeldKind = wasHeld && PriceHeldKind == PriceHeldKinds.Drop ? PriceHeldKind : kind is PriceHeldKinds.Drop or PriceHeldKinds.Batch ? kind : PriceHeldKinds.Drop;
        PriceHeldAt ??= at;
        PriceMessage = null;
        ClearPriceApproval();
    }

    /// <summary>Aprovado (CA 17): volta a "Aguardando envio"; a execução recalcula o alvo e confere o mínimo de novo, e vale até o alvo aprovado.</summary>
    public void PriceApprove(Guid by, DateTimeOffset at, decimal? target)
    {
        PriceStatus = PublishedPriceStatus.Pending;
        PriceHeldCause = null;
        PriceHeldAt = null;
        PriceHeldKind = null;
        PriceApprovedBy = by;
        PriceApprovedAt = at;
        PriceApprovedTarget = target;
        PriceMessage = null;
    }

    /// <summary>A aprovação cobre este alvo? Abaixo do aprovado (ou sem alvo aprovado), não: retém de novo.</summary>
    public bool PriceApprovalCovers(decimal target) => IsPriceApproved && PriceApprovedTarget is { } approved && target >= approved;

    /// <summary>Descartado em "Retidos": o anúncio fica com o publicado; volta ao envio quando o alvo mudar.</summary>
    public void PriceDiscard() => PriceSkip(PriceSkipReasons.Discarded);

    /// <summary>Esgotou as tentativas: "Erro", com "Reenviar preço".</summary>
    public void PriceFail(string message)
    {
        PriceStatus = PublishedPriceStatus.Failed;
        PriceMessage = Clip(message);
        ClearPriceApproval();
    }

    /// <summary>"Recusado pelo canal" (CA 18): estado, não falha. Só volta a tentar quando o alvo ou o anúncio mudar, ou com "Reenviar preço".</summary>
    public void PriceReject(string code, string message, string listingHash, DateTimeOffset at)
    {
        PriceRejectedAt = at;
        ArgumentNullException.ThrowIfNull(listingHash);
        PriceStatus = PublishedPriceStatus.RejectedByChannel;
        PriceRejectCode = code is { Length: > 0 and <= ChannelValues.ErrorCodeMax } && ChannelValues.IsExternalId(code) ? code : "rejected";
        PriceMessage = Clip(message);
        PriceRejectedHash = listingHash.Length <= 128 ? listingHash : listingHash[..128];
        ClearPriceApproval();
    }

    /// <summary>A recusa ainda vale para este alvo e este anúncio? (CA 18)</summary>
    public bool PriceRejectionHolds(decimal target, string listingHash, DateTimeOffset now) =>
        PriceStatus == PublishedPriceStatus.RejectedByChannel && PriceTarget == target && PriceRejectedHash == listingHash
        && PriceRejectedAt is { } at && now - at < PriceBreaker.RejectionHolds;

    /// <summary>Retido sem aprovação continua retido, qualquer que seja a causa nova (revisão A2): só "Aprovar" ou "Descartar" o tiram de lá.</summary>
    public bool IsPriceHeldUnapproved => PriceStatus == PublishedPriceStatus.Held;

    /// <summary>Desligar "Enviar preço" apaga as aprovações (revisão B3): ligar de novo pede nova conferência.</summary>
    public void PriceForgetApproval() => ClearPriceApproval();

    /// <summary>"Reenviar preço": sai da falha ou da recusa e volta a "Aguardando envio".</summary>
    public void PriceResend()
    {
        PriceStatus = PublishedPriceStatus.Pending;
        PriceSkipReason = null;
        PriceMessage = null;
        PriceRejectCode = null;
        PriceRejectedHash = null;
        PriceRejectedAt = null;
        ClearPriceApproval();
    }

    /// <summary>
    /// Atualiza a memória do disjuntor com o valor publicado agora (MKT-00h2, revisão A1). Em toda queda (abaixo do publicado ou do maior ainda válido), a memória
    /// guarda o maior entre os dois e a hora <b>desta</b> queda: o publicado substituído nunca sai da memória, e ela vence 24 h depois da última queda. Assim um
    /// preço estável há dias (ou de linha anterior à MKT-00h2) ainda conta quando cai duas vezes seguidas. Alta (ou igual) vira o novo maior. Queda coberta por
    /// aprovação (<paramref name="approvedDrop"/>, revisão M1) recomeça a memória no valor publicado.
    /// </summary>
    private void RememberPeak(decimal value, DateTimeOffset at, bool approvedDrop)
    {
        if (approvedDrop)
        {
            PricePeak = value;
            PricePeakAt = at;
            return;
        }

        if (PricePublished == value)
        {
            // Nada mudou no canal: a memória não se renova (senão uma releitura igual a cada hora a prenderia para sempre).
            return;
        }

        var top = PricePeakAsOf(at);
        if (PricePublished is { } previous && (top is null || previous > top))
        {
            top = previous;
        }

        if (top is not { } t || value >= t)
        {
            // Alta acima do maior (ou sem memória): o valor novo é o maior.
            PricePeak = value;
            PricePeakAt = at;
        }
        else if (PricePublished is not { } published || value < published)
        {
            // Queda: guarda o maior e renova a hora (vence 24 h depois desta queda).
            PricePeak = t;
            PricePeakAt = at;
        }

        // Alta que fica abaixo do maior ainda válido: a memória segue como estava (a hora é a da última queda).
    }

    private void ClearPriceHold()
    {
        PriceHeldCause = null;
        PriceHeldAt = null;
        PriceHeldKind = null;
        ClearPriceApproval();
    }

    private void ClearPriceApproval()
    {
        PriceApprovedBy = null;
        PriceApprovedAt = null;
        PriceApprovedTarget = null;
    }
}
