using System.Globalization;
using BemAqui.BuildingBlocks.Integration.Overview;

namespace BemAqui.Marketplaces.Application;

/// <summary>
/// Cartão "Canais de venda" da Central (ITG-02): uma linha por conta de canal não desconectada (nome do canal e da conta, sem o id do vendedor) e o tom mais
/// grave: acesso vencido é crítico (os pedidos param), pausada é alerta.
/// </summary>
public sealed class ChannelsIntegrationStatusSource(ChannelAccountService accounts) : IIntegrationStatusSource
{
    public const string AccountsLink = "/app/canais/contas";

    public IReadOnlyList<string> Keys { get; } = [IntegrationCatalog.Channels];

    public async Task<IReadOnlyList<IntegrationStatus>> StatusAsync(IntegrationStatusRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var list = await accounts.ListAsync(cancellationToken);
        return [Status([.. list.Where(a => a.Status != "Disconnected").Select(a => (a.ChannelName + " · " + a.Name, a.Status))])];
    }

    public static IntegrationStatus Status(IReadOnlyList<(string Name, string Status)> accounts)
    {
        ArgumentNullException.ThrowIfNull(accounts);
        var key = IntegrationCatalog.Channels;
        var connected = accounts.Count(a => a.Status == "Connected");
        var steps = IntegrationCatalog.Steps(key, new Dictionary<string, bool?> { ["account"] = connected > 0 });
        if (accounts.Count == 0)
        {
            return new IntegrationStatus(key, IntegrationTone.NotStarted, "Nenhuma conta conectada", "Conecte a conta de vendedor do marketplace para trazer os pedidos.", null,
                new IntegrationAction("Conectar conta", AccountsLink), steps, [], []);
        }

        var items = accounts.Select(a => a.Status switch
        {
            "Connected" => new IntegrationItem(a.Name, IntegrationTone.Ok, "Conectada", null, AccountsLink, []),
            "AccessExpired" => new IntegrationItem(a.Name, IntegrationTone.Critical, "Acesso vencido", "Autorize de novo: os pedidos deste canal pararam de chegar.", AccountsLink, []),
            "Paused" => new IntegrationItem(a.Name, IntegrationTone.Warning, "Pausada", "A conta está pausada: retome para voltar a receber pedidos.", AccountsLink, []),
            _ => new IntegrationItem(a.Name, IntegrationTone.Info, a.Status, null, AccountsLink, []),
        }).ToList();
        var tone = IntegrationOverviewRules.Worst(items.Select(i => i.Tone));
        var worst = items.OrderBy(i => (int)i.Tone).First();
        var summary = accounts.Count == 1 ? "1 conta" : accounts.Count.ToString(CultureInfo.InvariantCulture) + " contas";
        return tone == IntegrationTone.Ok
            ? new IntegrationStatus(key, tone, "Conectado", "Pedidos, estoque e preço sincronizando com os canais.", summary, null, steps, items, [])
            : new IntegrationStatus(key, tone, worst.Label, worst.Name + ": " + worst.Detail, summary, new IntegrationAction("Ver contas", AccountsLink), steps, items, []);
    }
}
