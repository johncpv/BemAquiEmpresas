using BemAqui.SharedKernel;

namespace BemAqui.Marketplaces.Domain;

/// <summary>
/// Parâmetros dos pedidos dos canais, por empresa (<c>marketplaces.order_settings</c>, uma linha só; MKT-00j2 CA 9 e 10). "Usar produto genérico em linha sem
/// vínculo" nasce <b>desligado</b>; ligado, exige o produto (serviço, sem estoque: a linha não reserva nem baixa) e mesmo assim só age com clique e confirmação.
/// O aviso de prazo diz quantas horas antes do "Despachar até" o pedido "Aguardando vínculo" vira alerta crítico. Auditado com antes e depois.
/// </summary>
[DocumentName("Parâmetros dos pedidos dos canais")]
public sealed class ChannelOrderSettings : Entity, IAuditable, IConcurrencyVersioned
{
    public const string SingletonKey = "default";
    public const int DefaultDeadlineWarningHours = 24;
    public const int MinDeadlineWarningHours = 1;
    public const int MaxDeadlineWarningHours = 168;

    /// <summary>Chave fixa (índice único): a empresa tem uma linha só.</summary>
    public string Key { get; private set; } = SingletonKey;

    public bool GenericProductEnabled { get; private set; }

    public Guid? GenericProductId { get; private set; }

    public int DeadlineWarningHours { get; private set; } = DefaultDeadlineWarningHours;

    public Guid? UpdatedBy { get; private set; }

    public DateTimeOffset? UpdatedAt { get; private set; }

    public uint Version { get; set; }

    public static ChannelOrderSettings Default() => new();

    public Result Update(bool genericEnabled, Guid? genericProductId, int deadlineWarningHours, Guid by, DateTimeOffset at)
    {
        var fields = new Dictionary<string, string[]>(StringComparer.Ordinal);
        if (genericEnabled && genericProductId is null)
        {
            fields["genericProductId"] = ["Escolha o produto genérico para ligar a opção."];
        }

        if (deadlineWarningHours is < MinDeadlineWarningHours or > MaxDeadlineWarningHours)
        {
            fields["deadlineWarningHours"] = ["Informe de 1 a 168 horas."];
        }

        if (fields.Count > 0)
        {
            return Error.Validation(Error.Codes.Validation, "Confira os parâmetros dos pedidos dos canais.", fields);
        }

        GenericProductEnabled = genericEnabled;
        GenericProductId = genericProductId;
        DeadlineWarningHours = deadlineWarningHours;
        UpdatedBy = by;
        UpdatedAt = at;
        return Result.Success();
    }
}
