using System.Globalization;
using BemAqui.BuildingBlocks.Integration.Overview;

namespace BemAqui.Identity.Application.ConnectedApps;

/// <summary>
/// Cartões "Conecta" e "Aplicativos parceiros" da Central (ITG-02): a mesma lista da pílula Aplicativos (filtrada no servidor por quem pede, INT-06b CA 2), só
/// com a situação da conexão e o prazo de autorizar de novo. Sem segredo, endereço de retorno nem quem autorizou.
/// </summary>
public sealed class ConnectedAppsIntegrationStatusSource(AppConnectService apps, TimeProvider clock) : IIntegrationStatusSource
{
    private const string ConectaLink = "/app/configuracoes/integracoes/conecta";
    private const string AppsLink = "/app/configuracoes/integracoes/aplicativos";

    public IReadOnlyList<string> Keys => [IntegrationCatalog.Conecta, IntegrationCatalog.PartnerApps];

    /// <summary>A lista vem filtrada pela permissão de quem pede (INT-06b CA 2): cache por usuário.</summary>
    public bool UserScoped => true;

    public async Task<IReadOnlyList<IntegrationStatus>> StatusAsync(IntegrationStatusRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var list = await apps.ListForReadAsync(request.UserId, cancellationToken);
        var now = clock.GetUtcNow();
        var result = new List<IntegrationStatus>();
        if (request.Wants(IntegrationCatalog.Conecta))
        {
            result.Add(Conecta(list.FirstOrDefault(a => a.Kind == ConnectedAppListItem.FirstParty)?.Connection, now));
        }

        if (request.Wants(IntegrationCatalog.PartnerApps))
        {
            result.Add(Partners([.. list.Where(a => a.Kind == ConnectedAppListItem.Partner)], now));
        }

        return result;
    }

    /// <summary>Conexão do Conecta: sem conexão, ativa (com o prazo de autorizar de novo), suspensa ou desconectada.</summary>
    public static IntegrationStatus Conecta(AppConnectionView? connection, DateTimeOffset now)
    {
        var key = IntegrationCatalog.Conecta;
        var steps = IntegrationCatalog.Steps(key, new Dictionary<string, bool?> { ["connected"] = connection?.Status == "Active" });
        var (tone, label, next, action) = Connection(connection, now, ConectaLink);
        return new IntegrationStatus(key, tone, label, next, null, action, steps, [], []);
    }

    /// <summary>Aplicativos parceiros visíveis a quem pede: uma linha por aplicativo; o cartão fica com o tom mais grave.</summary>
    public static IntegrationStatus Partners(IReadOnlyList<ConnectedAppListItem> partners, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(partners);
        var key = IntegrationCatalog.PartnerApps;
        var connected = partners.Count(p => p.Connection?.Status == "Active");
        var steps = IntegrationCatalog.Steps(key, new Dictionary<string, bool?> { ["connected"] = connected > 0 });
        if (partners.Count == 0)
        {
            return new IntegrationStatus(key, IntegrationTone.Info, "Nenhum aplicativo disponível", "Nenhum aplicativo parceiro foi liberado para esta empresa ainda.", null, null, steps, [], []);
        }

        var items = partners.Select(p =>
        {
            var (tone, label, next, _) = Connection(p.Connection, now, p.Path);
            return new IntegrationItem(p.Name, tone, label, next, BuildingBlocks.Agenda.AgendaText.IsAppLink(p.Path) ? p.Path : AppsLink, []);
        }).ToList();
        var worst = items.OrderBy(i => (int)i.Tone).First();
        var summary = connected == 1 ? "1 aplicativo conectado" : connected.ToString(CultureInfo.InvariantCulture) + " aplicativos conectados";
        var cardTone = IntegrationOverviewRules.Worst(items.Select(i => i.Tone));
        var nextStep = cardTone == IntegrationTone.Ok ? "Aplicativos conectados e funcionando." : worst.Name + ": " + worst.Detail;
        return new IntegrationStatus(key, cardTone, partners.Count == 1 ? worst.Label : summary, nextStep, partners.Count == 1 ? null : summary,
            new IntegrationAction("Ver aplicativos", AppsLink), steps, items, []);
    }

    private static (IntegrationTone Tone, string Label, string Next, IntegrationAction? Action) Connection(AppConnectionView? connection, DateTimeOffset now, string link)
    {
        if (connection is null)
        {
            return (IntegrationTone.NotStarted, "Não conectado", "Gere o código de pareamento no aplicativo e conecte.", new IntegrationAction("Conectar", link));
        }

        switch (connection.Status)
        {
            case "Active":
            {
                var days = (int)Math.Floor((connection.ReconsentDueAt - now).TotalDays);
                return days <= IntegrationCatalog.ExpiringDays
                    ? (IntegrationTone.Warning, "Autorizar de novo: " + IntegrationOverviewRules.ExpiryText(days), "A autorização " + IntegrationOverviewRules.ExpiryText(days) + ". Autorize de novo para não parar.",
                        new IntegrationAction("Autorizar de novo", link))
                    : (IntegrationTone.Ok, "Conectado", "Conectado e autorizado.", null);
            }

            case "Suspended":
                return (IntegrationTone.Warning, "Suspensa", connection.ReasonText, new IntegrationAction("Autorizar de novo", link));
            default:
                return (connection.Reason == "CredentialReuse" ? IntegrationTone.Critical : IntegrationTone.NotStarted, "Desconectado", "Desconectado. Conecte de novo em Aplicativos.",
                    new IntegrationAction("Conectar", link));
        }
    }
}
