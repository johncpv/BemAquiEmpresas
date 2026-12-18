using BemAqui.BuildingBlocks.Modules;

namespace BemAqui.BuildingBlocks.Integration.Overview;

/// <summary>
/// Catálogo das integrações da Central (ITG-02 CA 3), declarado em código como o <c>ModuleCatalog</c>, sem tabela: só o que existe (decisão 1 do PO). Integração
/// nova entra aqui, com a fonte no módulo dono e a seção "Passos na Central" na ajuda (um item por passo, na ordem; o teste de arquitetura confere).
/// Os checklists da ITG-03 a 05 acrescentam passos (os de fora ganham anotação lá); a ITG-06 gera o PDF a partir destes passos.
/// </summary>
public static class IntegrationCatalog
{
    public const string Inter = "inter";
    public const string Fiscal = "fiscal";
    public const string Conecta = ModuleCatalog.ConectaCode;
    public const string WhatsApp = "whatsapp";
    public const string PartnerApps = "partner_apps";
    public const string Channels = "marketplaces";
    public const string Events = "events";

    /// <summary>Título da seção da ajuda com o texto dos passos (CA 4).</summary>
    public const string StepsSection = "Passos na Central";

    /// <summary>Certificado "vencendo" (decisão 3 do PO): 30 dias, no Inter e no A1.</summary>
    public const int ExpiringDays = 30;

    /// <summary>Aviso de pagamento "sem chegar" (decisão 2 do PO): nenhum aviso em 3 dias úteis com boleto emitido no período.</summary>
    public const int SilentBusinessDays = 3;

    /// <summary>Pedido ao Inter (ITG-03, decisão 3 do PO): com 15 dias úteis sem aprovação, a tela sugere o texto pronto para cobrar o gerente (como no roteiro).</summary>
    public const int InterChaseBusinessDays = 15;

    /// <summary>Prazo que o Inter informa (até 30 dias úteis): passado, o passo vira alerta e entra na pauta de integrações paradas (decisão 5 do PO).</summary>
    public const int InterApprovalBusinessDays = 30;

    /// <summary>Passos de fora do Inter (ITG-03 CA 1), na ordem: pedir a integração, aguardar a aprovação, baixar certificado e chaves.</summary>
    public const string InterBankRequest = "bank_request";

    public const string InterBankApproval = "bank_approval";

    public const string InterBankFiles = "bank_files";

    /// <summary>
    /// Passos de fora do fiscal (ITG-04 CA 1), na ordem: certificado A1 comprado, respostas da contadora, dados da prefeitura para a NFS-e e CNAE do cartão
    /// CNPJ. Anotados com a data, sem prazo de espera (decisão 1 do PO: não há aprovação de terceiro com prazo).
    /// </summary>
    public const string FiscalCertificateBought = "certificate_a1";

    public const string FiscalAccountant = "accountant";

    public const string FiscalCityHall = "city_hall";

    public const string FiscalCnae = "cnae";

    /// <summary>Quem gera a chave do Emissor (ITG-04 CA 3, decisão 4 do PO).</summary>
    public const string BemAquiSupport = "o suporte do BemAqui";

    /// <summary>
    /// Passos do Conecta (ITG-05 CA 1), na ordem do roteiro: código de pareamento, conectar e autorizar. Todos de dentro, derivados da conexão (decisão 1
    /// do PO: sem anotação e sem tabela). O código é gerado fora, mas só a conexão prova que foi usado.
    /// </summary>
    public const string ConectaPairingCode = "pairing_code";

    public const string ConectaConnected = "connected";

    public const string ConectaAuthorized = "authorized";

    /// <summary>Passos do WhatsApp (ITG-05 CA 1): Conecta autorizado a mandar WhatsApp, número ativado no Conecta e avisos ligados.</summary>
    public const string WhatsAppConectaReady = "conecta_ready";

    public const string WhatsAppNumberActive = "number_active";

    public const string WhatsAppEnabled = "enabled";

    /// <summary>Quem gera o código de pareamento (ITG-05).</summary>
    public const string ConectaAdmin = "o administrador do Conecta";

    /// <summary>Quem ativa o número do WhatsApp oficial (ITG-05): a empresa, no cadastro do número no Conecta.</summary>
    public const string CompanyOnConecta = "a empresa, no Conecta";

    private static IntegrationStepDefinition Data(string code, string? who = null) => new(code, IntegrationStepOrigin.Data, who);

    private static IntegrationStepDefinition Outside(string code) => new(code, IntegrationStepOrigin.Outside);

    public static IReadOnlyList<IntegrationDefinition> All { get; } =
    [
        new(Inter, "finance", "Banco Inter", "/app/configuracoes/integracoes/inter", "configuracoes-integracoes-inter", ["settings.view", "finance.view"],
            [Outside(InterBankRequest), Outside(InterBankApproval), Outside(InterBankFiles), Data("account"), Data("credentials"), Data("test"), Data("release"),
                Data("payment_notice"), Data("billing_reviewed"), Data("first_slip")], CanStall: true),
        new(Fiscal, "fiscal", "Emissor fiscal e certificado A1", "/app/configuracoes/integracoes/emissor-fiscal", "configuracoes-integracoes-emissor-fiscal", ["settings.view"],
            [Outside(FiscalCertificateBought), Outside(FiscalAccountant), Outside(FiscalCityHall), Outside(FiscalCnae), Data("emitter_key", BemAquiSupport),
                Data("connection"), Data("settings_confirmed"), Data("certificate"), Data("tax_rules"), Data("release"), Data("production_on"), Data("first_invoice")],
            CanStall: true),
        new(Conecta, ModuleCatalog.ConectaCode, "Conecta", "/app/configuracoes/integracoes/conecta", "configuracoes-integracoes-conecta", ["settings.view", "conecta.view"],
            [Data(ConectaPairingCode, ConectaAdmin), Data(ConectaConnected), Data(ConectaAuthorized)]),
        new(WhatsApp, ModuleCatalog.ConectaCode, "WhatsApp", "/app/configuracoes/integracoes/whatsapp", "configuracoes-integracoes-whatsapp", ["settings.view"],
            [Data(WhatsAppConectaReady), Data(WhatsAppNumberActive, CompanyOnConecta), Data(WhatsAppEnabled)]),
        new(PartnerApps, "partner_apps", "Aplicativos parceiros", "/app/configuracoes/integracoes/aplicativos", "configuracoes-integracoes-aplicativos", ["partner_apps.view"],
            [Data("connected")]),
        new(Channels, "marketplaces", "Canais de venda", "/app/configuracoes/integracoes/canais", "integracoes-canais", ["marketplaces.view"],
            [Data("account")]),
        new(Events, "settings", "Eventos recebidos", "/app/configuracoes/integracoes/eventos", "configuracoes-integracoes-eventos", ["settings.view"], []),
    ];

    public static IntegrationDefinition? Find(string key) => All.FirstOrDefault(d => d.Key == key);

    /// <summary>Passo de fora declarado na integração (o que a ITG-03 deixa anotar).</summary>
    public static bool IsOutside(string key, string step) =>
        Find(key)?.Steps.Any(s => s.Origin == IntegrationStepOrigin.Outside && string.Equals(s.Code, step, StringComparison.Ordinal)) == true;

    /// <summary>
    /// Passos declarados com a situação de agora; o código fora do catálogo é erro da fonte. O passo de fora sem valor no dicionário fica nulo (a integração
    /// ainda não o anota); com valor, vem com a data anotada (<paramref name="doneOn"/>) e a espera do banco (<paramref name="waits"/>), se houver (ITG-03).
    /// ITG-04: quem faz vem do catálogo; quantos itens faltam (<paramref name="pending"/>) e a situação dita pela fonte (<paramref name="notes"/>), se houver.
    /// </summary>
    public static IReadOnlyList<IntegrationStepState> Steps(string key, IReadOnlyDictionary<string, bool?> done, IReadOnlyDictionary<string, DateOnly>? doneOn = null,
        IReadOnlyDictionary<string, IntegrationStepWait>? waits = null, IReadOnlyDictionary<string, int>? pending = null, IReadOnlyDictionary<string, string>? notes = null)
    {
        ArgumentNullException.ThrowIfNull(done);
        var definition = Find(key) ?? throw new ArgumentException("Integração fora do catálogo: " + key, nameof(key));
        return [.. definition.Steps.Select(s =>
        {
            var value = done.GetValueOrDefault(s.Code);
            return new IntegrationStepState(s.Code, s.Origin, value, value == true && doneOn?.TryGetValue(s.Code, out var on) == true ? on : null,
                value == false && waits?.TryGetValue(s.Code, out var wait) == true ? wait : null,
                s.Who, pending?.TryGetValue(s.Code, out var count) == true ? count : null, notes?.GetValueOrDefault(s.Code));
        })];
    }
}
