using System.Globalization;
using BemAqui.BuildingBlocks.Integration.Overview;

namespace BemAqui.BuildingBlocks.WhatsApp;

/// <summary>
/// Cartão "WhatsApp" da Central (ITG-02): o mesmo retrato da tela do WhatsApp (Conecta pronto e avisos ligados), sem telefone nem mensagem.
/// </summary>
public sealed class WhatsAppIntegrationStatusSource(WhatsAppSettingsService settings) : IIntegrationStatusSource
{
    private const string Link = "/app/configuracoes/integracoes/whatsapp";

    public IReadOnlyList<string> Keys { get; } = [IntegrationCatalog.WhatsApp];

    public async Task<IReadOnlyList<IntegrationStatus>> StatusAsync(IntegrationStatusRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var view = await settings.GetAsync(cancellationToken);
        return [Status(view.Enabled, view.Connection, view.Ready, view.NextStep, view.SentToday)];
    }

    /// <summary>Regra do cartão: Conecta sem conexão, suspenso ou sem o escopo; pronto e desligado; ligado.</summary>
    public static IntegrationStatus Status(bool enabled, string connection, bool ready, string? nextStep, int sentToday)
    {
        var steps = IntegrationCatalog.Steps(IntegrationCatalog.WhatsApp, new Dictionary<string, bool?> { ["conecta_ready"] = ready, ["enabled"] = enabled && ready });
        if (!ready)
        {
            var none = connection == "none";
            var tone = enabled ? IntegrationTone.Warning : none ? IntegrationTone.NotStarted : IntegrationTone.Warning;
            var label = none ? "Conecta não conectado" : "Conecta sem autorização";
            var next = (nextStep ?? WhatsAppSettingsService.ConnectStep) + (enabled ? ": os avisos estão ligados, mas não saem." : ".");
            return new IntegrationStatus(IntegrationCatalog.WhatsApp, tone, label, next, null,
                new IntegrationAction(none ? "Conectar o Conecta" : "Autorizar de novo", "/app/configuracoes/integracoes/conecta"), steps, [], []);
        }

        if (!enabled)
        {
            return new IntegrationStatus(IntegrationCatalog.WhatsApp, IntegrationTone.Info, "Desligado", "Ligue os avisos pelo WhatsApp para o cliente receber cobrança e pedido.", null,
                new IntegrationAction("Ligar avisos", Link), steps, [], []);
        }

        var summary = sentToday == 1 ? "1 mensagem hoje" : sentToday.ToString(CultureInfo.InvariantCulture) + " mensagens hoje";
        return new IntegrationStatus(IntegrationCatalog.WhatsApp, IntegrationTone.Ok, "Ligado", "Os avisos saem pelo WhatsApp do Conecta.", summary, null, steps, [], []);
    }
}
