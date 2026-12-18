using System.Globalization;
using BemAqui.BuildingBlocks.Integration.Overview;

namespace BemAqui.BuildingBlocks.WhatsApp;

/// <summary>
/// Cartão "WhatsApp" da Central (ITG-02): o mesmo retrato da tela do WhatsApp (Conecta pronto e avisos ligados), sem telefone nem mensagem. ITG-05: o
/// checklist (Conecta autorizado a mandar WhatsApp, número ativado no Conecta, avisos ligados), todo derivado do dado, e a situação da conexão (suspensa
/// ou a autorização vencendo em 30 dias). Fonte por tenant: nada depende de quem pede.
/// </summary>
public sealed class WhatsAppIntegrationStatusSource(WhatsAppSettingsService settings, TimeProvider clock) : IIntegrationStatusSource
{
    private const string Link = "/app/configuracoes/integracoes/whatsapp";
    private const string ConectaLink = "/app/configuracoes/integracoes/conecta";

    /// <summary>Texto do passo "número ativado" enquanto nenhuma mensagem foi confirmada pelo Conecta (ITG-05).</summary>
    public const string NumberPendingNote = "O BemAqui confirma quando a primeira mensagem sair pelo Conecta.";

    public IReadOnlyList<string> Keys => [IntegrationCatalog.WhatsApp];

    public async Task<IReadOnlyList<IntegrationStatus>> StatusAsync(IntegrationStatusRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return [Status(await settings.CentralAsync(cancellationToken), clock.GetUtcNow())];
    }

    /// <summary>
    /// Regra do cartão: Conecta sem conexão, suspenso ou sem o escopo; pronto e desligado; ligado (com a autorização vencendo em 30 dias, alerta). Suspenso
    /// com os avisos ligados é crítico (decisão 2 do PO: as mensagens não saem); desligado, alerta.
    /// </summary>
    public static IntegrationStatus Status(WhatsAppCentralFacts facts, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(facts);
        var key = IntegrationCatalog.WhatsApp;
        var days = facts.ReconsentDueAt is { } due ? IntegrationOverviewRules.DaysLeft(due, now) : (int?)null;
        var expiring = facts.Ready && days <= IntegrationCatalog.ExpiringDays;
        var done = new Dictionary<string, bool?>
        {
            [IntegrationCatalog.WhatsAppConectaReady] = facts.Ready,
            [IntegrationCatalog.WhatsAppNumberActive] = facts.NumberConfirmed,
            [IntegrationCatalog.WhatsAppEnabled] = facts.Enabled && facts.Ready,
        };
        var notes = new Dictionary<string, string>();
        if (ReadyNote(facts, expiring ? days : null) is { } note)
        {
            notes[IntegrationCatalog.WhatsAppConectaReady] = note;
        }

        if (!facts.NumberConfirmed)
        {
            notes[IntegrationCatalog.WhatsAppNumberActive] = NumberPendingNote;
        }

        var steps = IntegrationCatalog.Steps(key, done, notes: notes);
        if (!facts.Ready)
        {
            var none = facts.Connection == "none";
            var suspended = facts.Connection == "suspended";
            var tone = suspended && facts.Enabled ? IntegrationTone.Critical : none && !facts.Enabled ? IntegrationTone.NotStarted : IntegrationTone.Warning;
            var label = none ? "Conecta não conectado" : suspended ? "Conecta suspenso" : "Conecta sem autorização";
            var next = (facts.NextStep ?? WhatsAppSettingsService.ConnectStep) + (facts.Enabled ? ": os avisos estão ligados, mas não saem." : ".");
            return new IntegrationStatus(key, tone, label, next, null,
                new IntegrationAction(none ? "Conectar o Conecta" : "Autorizar de novo", ConectaLink), steps, [], []);
        }

        if (!facts.Enabled)
        {
            return new IntegrationStatus(key, IntegrationTone.Info, "Desligado", "Ligue os avisos pelo WhatsApp para o cliente receber cobrança e pedido.", null,
                new IntegrationAction("Ligar avisos", Link), steps, [], []);
        }

        var summary = facts.SentToday == 1 ? "1 mensagem hoje" : facts.SentToday.ToString(CultureInfo.InvariantCulture) + " mensagens hoje";
        if (expiring)
        {
            var text = IntegrationOverviewRules.ExpiryText(days!.Value);
            return new IntegrationStatus(key, IntegrationTone.Warning, "Autorizar de novo: " + text,
                "A autorização do Conecta " + text + ". Autorize de novo para os avisos não pararem.", summary, new IntegrationAction("Autorizar de novo", ConectaLink), steps, [], []);
        }

        var nextStep = facts.NumberConfirmed
            ? "Os avisos saem pelo WhatsApp do Conecta."
            : "Os avisos estão ligados. Confira se o WhatsApp oficial está ativo no Conecta: o BemAqui confirma na primeira mensagem enviada.";
        return new IntegrationStatus(key, IntegrationTone.Ok, "Ligado", nextStep, summary, null, steps, [], []);
    }

    /// <summary>Situação da conexão no passo "Conecta autorizado a mandar WhatsApp": suspensa, sem o escopo ou o prazo de 30 dias.</summary>
    private static string? ReadyNote(WhatsAppCentralFacts facts, int? expiringDays) => facts.Connection switch
    {
        "suspended" => "Conexão do Conecta suspensa. Autorize de novo na página do Conecta.",
        "active" when !facts.Ready => WhatsAppSettingsService.ReauthorizeStep + ".",
        "active" when expiringDays is { } d => "A autorização do Conecta " + IntegrationOverviewRules.ExpiryText(d) + ".",
        _ => null,
    };
}
