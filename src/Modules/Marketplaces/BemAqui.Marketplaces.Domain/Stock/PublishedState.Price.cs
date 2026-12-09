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

    /// <summary>A queda de <paramref name="from"/> para <paramref name="to"/> passa do limite (em %)?</summary>
    public static bool IsDropHeld(decimal from, decimal to, int limitPercent) => from > 0m && to < from && (from - to) * 100m > from * limitPercent;
}

/// <summary>
/// As contas do preço publicado (MKT-00h): alvo = preço resolvido × quantidade por unidade vendida, em 2 casas (metade para cima, depois de multiplicar); mínimo =
/// mínimo do item × quantidade por unidade; abaixo quando o alvo é menor (<c>PriceFloor.IsBelow</c>: igual passa).
/// </summary>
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

    public bool IsPriceApproved => PriceApprovedAt is not null;

    /// <summary>Grava o que foi calculado agora: alvo, mínimo e versão da tabela.</summary>
    public void PriceCalculated(decimal? target, decimal? minimum, long? listVersion, DateTimeOffset at)
    {
        if (target is < 0m)
        {
            throw new ArgumentOutOfRangeException(nameof(target), "O preço publicado nunca é negativo.");
        }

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

    /// <summary>O canal aceitou o valor (ou já mostrava o alvo): "Em dia".</summary>
    public void PricePublishedAs(decimal value, DateTimeOffset at)
    {
        PricePublished = value;
        PricePublishedAt = at;
        PriceStatus = PublishedPriceStatus.InSync;
        PriceSkipReason = null;
        PriceMessage = null;
        PriceRejectCode = null;
        PriceRejectedHash = null;
        ClearPriceHold();
    }

    /// <summary>Retido pelo disjuntor (CA 16 e 17): nada sai até alguém com <c>marketplaces.approve</c> aprovar. A hora da primeira retenção fica.</summary>
    public void PriceHold(string cause, DateTimeOffset at)
    {
        PriceStatus = PublishedPriceStatus.Held;
        PriceSkipReason = null;
        PriceHeldCause = PriceCauses.IsKnown(cause) ? cause : PriceCauses.Event;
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
    public void PriceReject(string code, string message, string listingHash)
    {
        ArgumentNullException.ThrowIfNull(listingHash);
        PriceStatus = PublishedPriceStatus.RejectedByChannel;
        PriceRejectCode = code is { Length: > 0 and <= ChannelValues.ErrorCodeMax } && ChannelValues.IsExternalId(code) ? code : "rejected";
        PriceMessage = Clip(message);
        PriceRejectedHash = listingHash.Length <= 128 ? listingHash : listingHash[..128];
        ClearPriceApproval();
    }

    /// <summary>A recusa ainda vale para este alvo e este anúncio? (CA 18)</summary>
    public bool PriceRejectionHolds(decimal target, string listingHash) =>
        PriceStatus == PublishedPriceStatus.RejectedByChannel && PriceTarget == target && PriceRejectedHash == listingHash;

    /// <summary>"Reenviar preço": sai da falha ou da recusa e volta a "Aguardando envio".</summary>
    public void PriceResend()
    {
        PriceStatus = PublishedPriceStatus.Pending;
        PriceSkipReason = null;
        PriceMessage = null;
        PriceRejectCode = null;
        PriceRejectedHash = null;
        ClearPriceApproval();
    }

    private void ClearPriceHold()
    {
        PriceHeldCause = null;
        PriceHeldAt = null;
        ClearPriceApproval();
    }

    private void ClearPriceApproval()
    {
        PriceApprovedBy = null;
        PriceApprovedAt = null;
        PriceApprovedTarget = null;
    }
}
