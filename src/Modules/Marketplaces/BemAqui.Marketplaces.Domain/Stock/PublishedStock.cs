using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using BemAqui.SharedKernel;

namespace BemAqui.Marketplaces.Domain;

/// <summary>
/// Situação do estoque publicado de um vínculo (<c>published_states.stock_status</c>, modelo §2.3). Esta história (MKT-00g1) só grava <c>Pending</c> e
/// <c>Skipped</c>: quem envia, e portanto quem chega a <c>InSync</c>, <c>Held</c>, <c>Failed</c> e <c>RejectedByChannel</c>, é a MKT-00g2.
/// </summary>
public enum PublishedStockStatus
{
    InSync,
    Pending,
    Held,
    Failed,
    RejectedByChannel,
    Skipped,
}

/// <summary>
/// Por que o vínculo não tem estoque a enviar (<c>stock_skip_reason</c>): chave da conta desligada, envio desligado no vínculo (<c>Disabled</c>), anúncio atendido
/// pelo centro do canal (<c>ChannelFulfillment</c>, D-15) ou vínculo que não vale (<c>Unlinked</c>: pendência aberta).
/// </summary>
public enum PublishedStockSkipReason
{
    KeyOff,
    Paused,
    ChannelFulfillment,
    Unlinked,
    Disabled,

    /// <summary>A quantidade lida do canal não é um número válido (MKT-00g1 CA 19): fica fora do envio até haver leitura válida.</summary>
    Unread,
}

/// <summary>
/// O que o ERP calculou e o que o canal aceitou para um vínculo (<c>marketplaces.published_states</c>, modelo §2.3): uma linha por vínculo, <b>sem saldo</b> (o
/// disponível é sempre lido do Estoque na hora). Só ids e números, sem dado do comprador. Dado de máquina: não é auditado (a conta e o vínculo são).
/// As colunas de preço são da MKT-00h (<c>PublishedState.Price.cs</c>).
/// </summary>
public sealed partial class PublishedState : Entity, IConcurrencyVersioned
{
    public const string LinkIndex = "ux_published_states_link";

    public Guid LinkId { get; private set; }

    /// <summary>O alvo: o estoque publicado calculado agora (<c>numeric(18,4)</c>). Nulo = não há alvo (vínculo fora do envio).</summary>
    public decimal? StockTarget { get; private set; }

    /// <summary>O último aceito pelo canal (MKT-00g2).</summary>
    public decimal? StockPublished { get; private set; }

    public DateTimeOffset? StockPublishedAt { get; private set; }

    public PublishedStockStatus StockStatus { get; private set; } = PublishedStockStatus.Pending;

    public PublishedStockSkipReason? StockSkipReason { get; private set; }

    public DateTimeOffset StockCalculatedAt { get; private set; }

    /// <summary>Desde quando o vínculo recebe estoque (passou a <c>Pending</c> com a chave ligada). Conta o lote da janela de 24 h do disjuntor (S-4); fica gravado ao sair do envio.</summary>
    public DateTimeOffset? SendingSince { get; private set; }

    /// <summary>Causa da retenção pelo disjuntor (MKT-00g2 CA 15 e 16): um dos códigos de <see cref="StockCauses"/>.</summary>
    public string? StockHeldCause { get; private set; }

    public DateTimeOffset? StockHeldAt { get; private set; }

    /// <summary>Motivo curto da situação (MKT-00g2): "Aguardando importar os pedidos", a mensagem segura da recusa do canal ou da falha. Sem HTML, até 300 caracteres.</summary>
    public string? StockMessage { get; private set; }

    /// <summary>Impressão do anúncio quando o canal recusou o envio (CA 18): enquanto o anúncio não mudar, não se tenta de novo.</summary>
    public string? StockRejectedHash { get; private set; }

    /// <summary>Código neutro da recusa do canal (MKT-01d, revisão B1): diz se a recusa deixa de valer quando a origem do estoque escolhida na conta muda.</summary>
    public string? StockRejectCode { get; private set; }

    /// <summary>Quem aprovou o envio retido (CA 17): vale para a próxima execução, que recalcula o alvo na hora e passa pelo disjuntor uma vez.</summary>
    public Guid? StockApprovedBy { get; private set; }

    public DateTimeOffset? StockApprovedAt { get; private set; }

    /// <summary>
    /// O alvo que a pessoa aprovou (revisão de segurança, M1): a aprovação vale até ele. Se o alvo do momento passar dele, o vínculo é retido de novo; para baixo
    /// ou igual, segue.
    /// </summary>
    public decimal? StockApprovedTarget { get; private set; }

    /// <summary>Token de concorrência (<c>xmin</c>, revisão B3): duas escritas simultâneas na mesma linha não se sobrescrevem em silêncio.</summary>
    public uint Version { get; set; }

    /// <summary>A última correção da conferência (CA 13): "Corrigido pela conferência em {data}: o canal tinha 12, foi para 8".</summary>
    public DateTimeOffset? StockFixedAt { get; private set; }

    public decimal? StockFixedFrom { get; private set; }

    public decimal? StockFixedTo { get; private set; }

    public const int MessageMax = 300;

    public static PublishedState For(Guid linkId) => new() { LinkId = linkId };

    /// <summary>
    /// Grava o alvo e a situação calculados agora. Devolve <c>true</c> quando algo mudou. O <c>Pending</c> do cálculo (MKT-00g1) não apaga o que o envio decidiu
    /// (MKT-00g2): retido, falha e recusa ficam até o envio reavaliar, e "Em dia" fica enquanto o alvo for o publicado. <c>SendingSince</c> só anda quando o vínculo
    /// <b>passa a</b> receber estoque (vinha de fora do envio), nunca a cada recálculo.
    /// </summary>
    public bool SetStock(decimal? target, PublishedStockStatus status, PublishedStockSkipReason? reason, DateTimeOffset at)
    {
        if (target is < 0m)
        {
            throw new ArgumentOutOfRangeException(nameof(target), "O estoque publicado nunca é negativo.");
        }

        if (status == PublishedStockStatus.Pending
            && (StockStatus is PublishedStockStatus.Held or PublishedStockStatus.Failed or PublishedStockStatus.RejectedByChannel
                || (StockStatus == PublishedStockStatus.InSync && target == StockPublished)))
        {
            status = StockStatus;
        }

        var changed = StockTarget != target || StockStatus != status || StockSkipReason != reason;
        if (status != PublishedStockStatus.Skipped && (StockStatus == PublishedStockStatus.Skipped || SendingSince is null))
        {
            SendingSince = at;
        }

        if (status == PublishedStockStatus.Skipped)
        {
            ClearHold();
            StockMessage = null;
        }

        StockTarget = target;
        StockStatus = status;
        StockSkipReason = status == PublishedStockStatus.Skipped ? reason : null;
        StockCalculatedAt = at;
        return changed;
    }

    /// <summary>O alvo recalculado na hora do envio (MKT-00g2: nunca se confia no alvo gravado).</summary>
    public void Recalculated(decimal target, DateTimeOffset at)
    {
        if (target < 0m)
        {
            throw new ArgumentOutOfRangeException(nameof(target), "O estoque publicado nunca é negativo.");
        }

        if (StockStatus == PublishedStockStatus.Held && StockTarget != target)
        {
            // Revisão A1 da MKT-00h: o retido mudou de valor; "Aprovar todos" de uma lista anterior não o cobre.
            StockHeldAt = at;
        }

        StockTarget = target;
        StockCalculatedAt = at;
    }

    /// <summary>O canal aceitou o valor absoluto (CA 6), ou já mostrava o alvo: "Em dia".</summary>
    public void Published(decimal value, DateTimeOffset at)
    {
        StockPublished = value;
        StockPublishedAt = at;
        StockStatus = PublishedStockStatus.InSync;
        StockSkipReason = null;
        StockMessage = null;
        StockRejectedHash = null;
        StockRejectCode = null;
        ClearHold();
    }

    /// <summary>Retido pelo disjuntor (CA 15 e 16): nada sai até alguém com <c>marketplaces.approve</c> aprovar. A hora da primeira retenção fica.</summary>
    public void Hold(string cause, DateTimeOffset at)
    {
        StockStatus = PublishedStockStatus.Held;
        StockHeldCause = StockCauses.IsKnown(cause) ? cause : StockCauses.Event;
        StockHeldAt ??= at;
        StockMessage = null;
        ClearApproval();
    }

    /// <summary>
    /// Aprovado (CA 17): volta a "Aguardando envio" e a próxima execução passa pelo disjuntor de alta com o valor do momento, <b>até o alvo aprovado</b>
    /// (<paramref name="target"/>, revisão M1). A aprovação não dispensa a espera pelos pedidos (CA 12).
    /// </summary>
    public void Approve(Guid by, DateTimeOffset at, decimal? target)
    {
        StockStatus = PublishedStockStatus.Pending;
        // Sai da lista de retidos: se for retido de novo, é uma retenção nova, com a hora nova (o corte do "Aprovar todos", revisão B6, depende dela).
        StockHeldCause = null;
        StockHeldAt = null;
        StockApprovedBy = by;
        StockApprovedAt = at;
        StockApprovedTarget = target;
        StockMessage = null;
    }

    /// <summary>A aprovação cobre este alvo? Acima do aprovado (ou sem alvo aprovado gravado), não: retém de novo (revisão M1).</summary>
    public bool ApprovalCovers(decimal target) => IsApproved && StockApprovedTarget is { } approved && target <= approved;

    /// <summary>Espera sem chamar o canal (CA 12: "Aguardando importar os pedidos").</summary>
    public void Wait(string message)
    {
        StockStatus = PublishedStockStatus.Pending;
        StockMessage = Clip(message);
    }

    /// <summary>Esgotou as tentativas (CA 18): "Erro: motivo curto", com "Reenviar estoque".</summary>
    public void Fail(string message)
    {
        StockStatus = PublishedStockStatus.Failed;
        StockMessage = Clip(message);
        ClearApproval();
    }

    /// <summary>O canal recusou o anúncio (pausado, encerrado, em revisão): não repete enquanto o anúncio não mudar (CA 18).</summary>
    public void Reject(string message, string listingHash, string? code = null)
    {
        ArgumentNullException.ThrowIfNull(listingHash);
        StockStatus = PublishedStockStatus.RejectedByChannel;
        StockMessage = Clip(message);
        StockRejectedHash = listingHash.Length <= 128 ? listingHash : listingHash[..128];
        StockRejectCode = code is { Length: > 0 and <= ChannelValues.ErrorCodeMax } && ChannelValues.IsExternalId(code) ? code : null;
        ClearApproval();
    }

    /// <summary>"Reenviar estoque" (CA 18): sai da falha ou da recusa e volta a "Aguardando envio".</summary>
    public void Resend()
    {
        StockStatus = PublishedStockStatus.Pending;
        StockMessage = null;
        StockRejectedHash = null;
        StockRejectCode = null;
        ClearApproval();
    }

    /// <summary>A conferência achou o canal diferente do publicado e corrigiu (CA 13).</summary>
    public void Fixed(decimal from, decimal to, DateTimeOffset at)
    {
        StockFixedAt = at;
        StockFixedFrom = from;
        StockFixedTo = to;
    }

    public bool IsApproved => StockApprovedAt is not null;

    private void ClearHold()
    {
        StockHeldCause = null;
        StockHeldAt = null;
        ClearApproval();
    }

    private void ClearApproval()
    {
        StockApprovedBy = null;
        StockApprovedAt = null;
        StockApprovedTarget = null;
    }

    private static string? Clip(string? text) => string.IsNullOrEmpty(text) ? null : text.Length <= MessageMax ? text : text[..MessageMax];
}

/// <summary>A causa de um conjunto de envios (MKT-00g2, glossário): movimento de estoque, conferência, mudança de parâmetro, vínculos em lote ou o local inteiro.</summary>
public static class StockCauses
{
    public const string Event = "Event";
    public const string Sweep = "Sweep";
    public const string Parameters = "Parameters";
    public const string Links = "Links";
    public const string Bulk = "Bulk";
    public const string Burst = "Burst";
    public const string Manual = "Manual";
    public const int Max = 16;

    public static IReadOnlyList<string> All { get; } = [Event, Sweep, Parameters, Links, Bulk, Burst, Manual];

    public static bool IsKnown(string? cause) => cause is not null && All.Contains(cause);

    /// <summary>O texto da causa na tela ("Retidos").</summary>
    public static string Label(string? cause) => cause switch
    {
        Sweep => "Conferência",
        Parameters => "Mudança de parâmetro",
        Links => "Vínculos em lote",
        Bulk => "Muitos saldos do local mudaram juntos",
        Burst => "Muitos envios em pouco tempo",
        Manual => "Reenvio pedido por pessoa",
        _ => "Movimento de estoque",
    };
}

/// <summary>
/// Disjuntor de publicação (S-4, MKT-00g2 CA 15 e 16): <b>subir é a direção perigosa</b>. Uma alta acima do limite da conta (em unidades ou em proporção) é
/// retida; queda nunca é retida pela regra da alta. A proporção só vale a partir de um piso de unidades (de 1 para 3 não é "estoque estranho").
/// </summary>
public static class PublishBreaker
{
    public const int DefaultRiseUnits = 50;
    public const decimal DefaultRiseFactor = 2m;
    public const int DefaultBatchLimit = 50;

    /// <summary>A alta de <paramref name="from"/> para <paramref name="to"/> passa do limite da conta?</summary>
    public static bool IsRiseHeld(decimal from, decimal to, int riseUnits, decimal riseFactor, int factorFloorUnits)
    {
        if (to <= from)
        {
            return false;
        }

        var rise = to - from;
        if (rise > riseUnits)
        {
            return true;
        }

        return rise >= factorFloorUnits && to > from * riseFactor;
    }
}

/// <summary>
/// Índice de item de estoque para vínculo (<c>marketplaces.link_stock_items</c>, MKT-00g2): o item do produto vinculado, ou cada componente de estoque do kit.
/// Responde ao interesse do Estoque e acha os vínculos pelo item do aviso. Tabela de apoio, recomposta pelo módulo; o item é só um id (ADR 0006).
/// </summary>
public sealed class LinkStockItem
{
    public Guid LinkId { get; private set; }

    public Guid ItemId { get; private set; }

    public Guid AccountId { get; private set; }

    public static LinkStockItem Of(Guid linkId, Guid itemId, Guid accountId) => new() { LinkId = linkId, ItemId = itemId, AccountId = accountId };
}

/// <summary>O que aconteceu num envio de estoque (histórico do anúncio).</summary>
public static class StockSendOutcomes
{
    public const string Sent = "Sent";
    public const string Fixed = "Fixed";
    public const string Held = "Held";
    public const string Approved = "Approved";
    public const string Discarded = "Discarded";
    public const string Failed = "Failed";
    public const string Rejected = "Rejected";
    public const string Resent = "Resent";
    public const int Max = 16;
}

/// <summary>
/// Histórico de envios de estoque do anúncio (<c>marketplaces.stock_send_logs</c>, MKT-00g2 CA 21): enviado, corrigido pela conferência, retido, aprovado,
/// descartado, falha e recusa, com o que o canal tinha e o valor. Só ids e números, sem dado do comprador (CA 20). Expurgado com a fila.
/// </summary>
public sealed class StockSendLog : Entity
{
    public Guid AccountId { get; private set; }

    public Guid LinkId { get; private set; }

    public DateTimeOffset At { get; private set; }

    public string Outcome { get; private set; } = string.Empty;

    public string Cause { get; private set; } = StockCauses.Event;

    public decimal? FromQuantity { get; private set; }

    public decimal? ToQuantity { get; private set; }

    public Guid? UserId { get; private set; }

    /// <summary>Do aviso do movimento à chamada, em milissegundos (CA 8). Só nos envios nascidos de movimento.</summary>
    public int? LatencyMs { get; private set; }

    /// <summary>De que envio é a linha (MKT-00h): <see cref="SendLogKinds.Stock"/> (quantidades) ou <see cref="SendLogKinds.Price"/> (valores em R$, 2 casas).</summary>
    public string Kind { get; private set; } = SendLogKinds.Stock;

    public static StockSendLog Of(
        Guid accountId, Guid linkId, DateTimeOffset at, string outcome, string cause, decimal? from, decimal? to, Guid? userId = null, int? latencyMs = null) => new()
        {
            AccountId = accountId, LinkId = linkId, At = at, Outcome = outcome, Cause = StockCauses.IsKnown(cause) ? cause : StockCauses.Event, FromQuantity = from,
            ToQuantity = to, UserId = userId, LatencyMs = latencyMs,
        };

    /// <summary>Linha do envio de preço (MKT-00h): o mesmo histórico do estoque, com o tipo <see cref="SendLogKinds.Price"/> e a causa do preço.</summary>
    public static StockSendLog OfPrice(Guid accountId, Guid linkId, DateTimeOffset at, string outcome, string cause, decimal? from, decimal? to, Guid? userId = null) => new()
    {
        AccountId = accountId, LinkId = linkId, At = at, Outcome = outcome, Cause = PriceCauses.IsKnown(cause) ? cause : PriceCauses.Event, FromQuantity = from,
        ToQuantity = to, UserId = userId, Kind = SendLogKinds.Price,
    };
}

/// <summary>O tipo da linha do histórico de envios (MKT-00h): estoque ou preço. Texto conferido no domínio, sem <c>CHECK</c> fechado.</summary>
public static class SendLogKinds
{
    public const string Stock = "stock";
    public const string Price = "price";
    public const int Max = 8;
}

/// <summary>
/// Reserva de segurança de um produto na conta (<c>marketplaces.safety_stock_overrides</c>, modelo §2.1): vence a da conta. <b>Só unidades</b> (U-12), inteiro maior
/// ou igual a zero, guardado em <c>numeric(18,4)</c>. Único por (conta, produto); o produto é só um id (ADR 0006). Auditada com antes e depois.
/// </summary>
[DocumentName("Reserva de segurança por produto")]
public sealed class SafetyStockOverride : Entity, IAuditable
{
    public const string AccountProductIndex = "ux_safety_stock_overrides_account_product";

    public Guid AccountId { get; private set; }

    public Guid ProductId { get; private set; }

    public decimal Units { get; private set; }

    public static SafetyStockOverride Create(Guid accountId, Guid productId, decimal units)
    {
        if (!PublishedStockMath.IsValidSafety(units))
        {
            throw new ArgumentOutOfRangeException(nameof(units), PublishedStockMath.SafetyMessage);
        }

        return new SafetyStockOverride { AccountId = accountId, ProductId = productId, Units = units };
    }

    public bool SetUnits(decimal units)
    {
        if (!PublishedStockMath.IsValidSafety(units))
        {
            throw new ArgumentOutOfRangeException(nameof(units), PublishedStockMath.SafetyMessage);
        }

        if (Units == units)
        {
            return false;
        }

        Units = units;
        return true;
    }
}

/// <summary>
/// A conta do estoque publicado (fluxos §10.1): <c>piso( max(0, disponível − reserva de segurança) ÷ quantidade por unidade vendida )</c>. O disponível é o do local
/// da conta (físico − reservado), ou, para o kit, os kits inteiros pelo menor componente (<c>KitStock.Available</c>). Nunca negativo, nunca fracionário.
/// </summary>
public static class PublishedStockMath
{
    /// <summary>Teto técnico da reserva de segurança (unidades).</summary>
    public const decimal SafetyMax = 1_000_000m;

    public const string SafetyMessage = "A reserva de segurança é um número inteiro de unidades, 0 ou mais.";

    public static bool IsValidSafety(decimal units) => units >= 0m && units <= SafetyMax && decimal.Truncate(units) == units;

    public static decimal Target(decimal available, decimal safety, int unitsPerSale)
    {
        if (unitsPerSale < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(unitsPerSale), "A quantidade por unidade vendida é 1 ou mais.");
        }

        var free = Math.Max(0m, available - Math.Max(0m, safety));
        return Math.Floor(free / unitsPerSale);
    }
}

/// <summary>Resposta a "Outro sistema atualiza o estoque desta conta? Desligue lá antes de ligar aqui." (CA 15), gravada na conta e na auditoria.</summary>
public static class OtherSystemAnswers
{
    public const string No = "No";
    public const string YesDisabled = "YesDisabled";
    public const string Unknown = "Unknown";
    public const int Max = 16;

    public static bool IsKnown(string? answer) => answer is No or YesDisabled or Unknown;
}

/// <summary>Grupos da prévia ao ligar "Enviar estoque" (CA 12 e 19), na ordem da tela.</summary>
public static class StockPreviewGroups
{
    public const string ToZero = "ToZero";
    public const string DropHalf = "DropHalf";
    public const string Drop = "Drop";
    public const string Rise = "Rise";
    public const string Same = "Same";
    public const string Unread = "Unread";
    public const string Excluded = "Excluded";

    public static IReadOnlyList<string> All { get; } = [ToZero, DropHalf, Drop, Rise, Same, Unread, Excluded];

    /// <summary>Teto da quantidade que o canal mostra para ser lida como número (acima disso é "Não lido", CA 19).</summary>
    public const decimal ChannelQuantityMax = 1_000_000m;

    /// <summary>
    /// A quantidade "No canal hoje" vem de fora e não é confiável (CA 19): nula, negativa, fracionária ou acima do teto é "Não lido" e nunca entra em "ficam iguais".
    /// </summary>
    public static bool IsReadable(decimal? channelQuantity) =>
        channelQuantity is { } q && q >= 0m && q <= ChannelQuantityMax && decimal.Truncate(q) == q;

    /// <summary>
    /// O grupo de um anúncio que entra no envio: vai a zero (o canal tem e o alvo é zero), cai mais que o corte (padrão: metade), cai, sobe, fica igual, ou "Não lido".
    /// </summary>
    public static string Classify(decimal? channelQuantity, decimal target, int dropPercent = 50)
    {
        if (!IsReadable(channelQuantity))
        {
            return Unread;
        }

        var current = channelQuantity!.Value;
        if (target == current)
        {
            return Same;
        }

        if (target > current)
        {
            return Rise;
        }

        if (target == 0m)
        {
            return ToZero;
        }

        return (current - target) * 100m > current * dropPercent ? DropHalf : Drop;
    }

    /// <summary>
    /// O identificador da prévia: o SHA-256 da conta, do que foi pedido (o parâmetro em simulação) e de cada linha (vínculo, alvo, leitura do canal e grupo). Se
    /// qualquer alvo ou leitura muda, o identificador muda (CA 14); a conta faz parte dele, então a prévia de uma conta nunca confirma a de outra (CA 18).
    /// </summary>
    public static string Token(Guid accountId, string scenario, IEnumerable<(string Key, string Group, decimal? Target, decimal? ChannelQuantity)> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        var text = new StringBuilder().Append(accountId.ToString("N")).Append('|').Append(scenario);
        foreach (var line in lines.OrderBy(l => l.Key, StringComparer.Ordinal))
        {
            text.Append('\n').Append(line.Key).Append('|').Append(line.Group).Append('|').Append(Num(line.Target)).Append('|').Append(Num(line.ChannelQuantity));
        }

        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())));
    }

    private static string Num(decimal? value) => value?.ToString("0.####", CultureInfo.InvariantCulture) ?? "-";
}
