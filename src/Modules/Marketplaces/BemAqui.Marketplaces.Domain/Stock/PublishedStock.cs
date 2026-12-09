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
/// As colunas de preço chegam com a MKT-00h.
/// </summary>
public sealed class PublishedState : Entity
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

    public static PublishedState For(Guid linkId) => new() { LinkId = linkId };

    /// <summary>Grava o alvo e a situação calculados agora. Devolve <c>true</c> quando algo mudou.</summary>
    public bool SetStock(decimal? target, PublishedStockStatus status, PublishedStockSkipReason? reason, DateTimeOffset at)
    {
        if (target is < 0m)
        {
            throw new ArgumentOutOfRangeException(nameof(target), "O estoque publicado nunca é negativo.");
        }

        var changed = StockTarget != target || StockStatus != status || StockSkipReason != reason;
        if (status == PublishedStockStatus.Pending && (StockStatus != PublishedStockStatus.Pending || SendingSince is null))
        {
            SendingSince = at;
        }

        StockTarget = target;
        StockStatus = status;
        StockSkipReason = status == PublishedStockStatus.Skipped ? reason : null;
        StockCalculatedAt = at;
        return changed;
    }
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
