namespace BemAqui.Marketplaces.Domain;

/// <summary>
/// Tópicos neutros dos avisos do canal (MKT-00c2): o conector traduz o tópico do canal para um destes; o núcleo nunca vê o nome do tópico do canal. Na tela
/// cada um vira o assunto em português ("Pedido", "Anúncio", "Envio"...). Tópico fora da lista torna o aviso ilegível.
/// </summary>
public static class ChannelNoticeTopics
{
    public const string Order = "order";
    public const string Listing = "listing";
    public const string Shipment = "shipment";
    public const string Payment = "payment";
    public const string Claim = "claim";
    public const string Question = "question";

    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.Ordinal) { Order, Listing, Shipment, Payment, Claim, Question };

    public static bool IsTopic(string? value) => value is not null && All.Contains(value);
}

/// <summary>
/// Regras de forma do id do recurso de um aviso (MKT-00c2 CA 8, S-2): além do formato que o conector declara por tópico, o núcleo exige no máximo
/// <see cref="ResourceIdMax"/> caracteres e só letras, dígitos, hífen e sublinhado. Endereço, <c>..</c>, barra, dois-pontos ou espaço tornam o aviso ilegível;
/// o recurso nunca é usado como endereço.
/// </summary>
public static class ChannelNoticeValues
{
    public const int ResourceIdMax = 64;

    public static bool IsResourceId(string? value) =>
        value is { Length: > 0 and <= ResourceIdMax } && value.All(c => c is (>= 'a' and <= 'z') or (>= 'A' and <= 'Z') or (>= '0' and <= '9') or '-' or '_');
}
