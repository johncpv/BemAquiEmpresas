using System.Globalization;
using BemAqui.BuildingBlocks.Agenda;
using BemAqui.BuildingBlocks.Integration.Overview;

namespace BemAqui.Platform.Application.Releases;

/// <summary>
/// Pauta do Proprietário (ITG-02 CA 7, decisão 4 do PO): "Integrações paradas" para quem tem <c>settings.edit</c>, com uma linha por motivo (certificado do Inter
/// vencendo, liberação recusada ou suspensa, aviso de pagamento sem chegar), cada uma levando à tela que resolve. Só as integrações que podem parar
/// (<see cref="IntegrationDefinition.CanStall"/>) são calculadas; o A1 vencendo já tem a categoria do Fiscal (<c>fiscal.certificate_expiring</c>) e não repete aqui.
/// </summary>
public sealed class IntegrationsAgendaSource(IIntegrationOverviewService overview) : IAgendaSource
{
    public const string Stalled = "settings.integrations_stalled";

    /// <summary>Motivo que outra categoria da pauta já mostra.</summary>
    public const string FiscalCertificateStall = "fiscal_certificate";

    private const string Link = "/app/configuracoes/integracoes";

    private static readonly AgendaCategory[] Declared = [new(Stalled, "settings", "settings.edit", AgendaTier.Unblocks, "as integrações paradas")];

    public string Module => "settings";

    public IReadOnlyList<AgendaCategory> Categories => Declared;

    public async Task<IReadOnlyList<AgendaItem>> ItemsAsync(AgendaRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!request.Wants(Stalled))
        {
            return [];
        }

        var view = await overview.ForUserAsync(stallsOnly: true, cancellationToken);
        var stalls = view.Cards.SelectMany(c => c.Stalls).Where(s => s.Code != FiscalCertificateStall).ToList();
        if (stalls.Count == 0)
        {
            return [];
        }

        var title = stalls.Count == 1 ? "1 integração parada" : stalls.Count.ToString(CultureInfo.InvariantCulture) + " integrações paradas";
        var entries = stalls.Take(AgendaLimits.EntriesPerCategory).Select(s => new AgendaEntry(s.Title, s.Why, s.Link, null, null)).ToList();
        return [new AgendaItem(Stalled, title, "Sem resolver, a cobrança ou a nota deixa de sair.", Link, null, null, AgendaTier.Unblocks, stalls.Count, "Ver integrações", entries)];
    }
}
