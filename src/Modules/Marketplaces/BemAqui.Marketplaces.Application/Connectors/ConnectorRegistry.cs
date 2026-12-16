using BemAqui.BuildingBlocks.Modules;
using BemAqui.BuildingBlocks.Tenancy;
using BemAqui.Marketplaces.Domain;
using BemAqui.SharedKernel;

namespace BemAqui.Marketplaces.Application.Connectors;

/// <summary>
/// Registro de conectores (MKT-00a CA 6 e 10): um por canal, conferido na subida. Dois do mesmo canal, código fora de <c>^[a-z][a-z0-9]{1,31}$</c> ou
/// <c>RequiredModule</c> que não existe no <c>ModuleCatalog</c> com <c>view</c> e <c>edit</c>, ou que esteja em algum perfil de negócio, derrubam a
/// subida com o motivo. O build publicado desta história não registra conector algum; o de teste só existe nos projetos de teste.
/// </summary>
public sealed class ConnectorRegistry
{
    private readonly Dictionary<string, IMarketplaceConnector> _byChannel;

    public ConnectorRegistry(IEnumerable<IMarketplaceConnector> connectors)
    {
        ArgumentNullException.ThrowIfNull(connectors);
        var list = connectors.ToList();
        var problems = Validate(list);
        if (problems.Count > 0)
        {
            throw new InvalidOperationException("Conectores de canal inválidos: " + string.Join(" ", problems));
        }

        _byChannel = list.ToDictionary(c => c.Channel, StringComparer.Ordinal);
    }

    public IReadOnlyCollection<IMarketplaceConnector> Connectors => _byChannel.Values;

    public IMarketplaceConnector? Find(string channel) => _byChannel.GetValueOrDefault(channel);

    /// <summary>Os motivos de recusa, um por problema (vazio = registro válido). Separado do construtor para o teste ver cada motivo.</summary>
    public static IReadOnlyList<string> Validate(IReadOnlyCollection<IMarketplaceConnector> connectors)
    {
        ArgumentNullException.ThrowIfNull(connectors);
        var problems = new List<string>();
        foreach (var duplicate in connectors.GroupBy(c => c.Channel, StringComparer.Ordinal).Where(g => g.Count() > 1))
        {
            problems.Add($"O canal \"{duplicate.Key}\" tem mais de um conector.");
        }

        foreach (var connector in connectors)
        {
            if (!ChannelValues.IsChannelCode(connector.Channel))
            {
                problems.Add($"O código de canal \"{connector.Channel}\" não segue ^[a-z][a-z0-9]{{1,31}}$.");
            }

            if (string.IsNullOrWhiteSpace(connector.DisplayName))
            {
                problems.Add($"O conector \"{connector.Channel}\" não tem nome para a tela.");
            }

            var module = ModuleCatalog.Find(connector.RequiredModule ?? string.Empty);
            if (module is null)
            {
                problems.Add($"O módulo \"{connector.RequiredModule}\" do canal \"{connector.Channel}\" não existe no catálogo.");
            }
            else if (!module.HasAction(StandardActions.View) || !module.HasAction(StandardActions.Edit))
            {
                problems.Add($"O módulo \"{module.Code}\" do canal \"{connector.Channel}\" precisa ter view e edit (o dono de um provedor de avisos exige as duas).");
            }
            else if (BusinessProfileCatalog.All.Any(p => p.Modules.Contains(module.Code)))
            {
                problems.Add($"O módulo \"{module.Code}\" do canal \"{connector.Channel}\" está em um perfil de negócio; módulo de canal fica fora de todos os perfis.");
            }

            if (connector.Limits is null)
            {
                problems.Add($"O conector \"{connector.Channel}\" não declara os limites.");
            }

            foreach (var host in connector.ChannelHosts ?? [])
            {
                if (!ChannelValues.IsChannelHost(host))
                {
                    problems.Add($"O endereço \"{host}\" do canal \"{connector.Channel}\" precisa ser um domínio em minúsculas, sem esquema nem porta.");
                }
            }

            if (connector.CreateListingUrl is { } createUrl
                && ListingText.SafeLink(createUrl.AbsoluteUri, connector.ChannelHosts ?? []) is null)
            {
                problems.Add($"O endereço de criar anúncio do canal \"{connector.Channel}\" precisa ser https e de um endereço do canal.");
            }

            // MKT-00c2 CA 8: o formato do id do recurso por tópico é do conector, mas o núcleo exige tópico neutro e expressão ancorada que compila.
            foreach (var (topic, format) in connector.NoticeResourceFormats ?? new Dictionary<string, string>())
            {
                if (!ChannelNoticeTopics.IsTopic(topic))
                {
                    problems.Add($"O tópico de aviso \"{topic}\" do canal \"{connector.Channel}\" não é um tópico neutro conhecido.");
                }
                else if (!ChannelNoticeReader.IsValidFormat(format))
                {
                    problems.Add($"O formato do recurso do tópico \"{topic}\" do canal \"{connector.Channel}\" precisa ser uma expressão ancorada (^…$) válida.");
                }
            }
        }

        return problems;
    }
}

/// <summary>
/// Resolve o conector de um canal <b>para o tenant da requisição</b>: com o módulo base <c>marketplaces</c> desligado, ou com o módulo do canal
/// (<c>RequiredModule</c>) desligado, não resolve (403 <c>module_not_released</c>); o "nada muda" da varredura única depende disto.
/// </summary>
public sealed class ConnectorResolver(ConnectorRegistry registry, TenantContextHolder tenant)
{
    public const string BaseModule = "marketplaces";

    public Result<IMarketplaceConnector> Resolve(string channel)
    {
        if (tenant.Resolved is not { } resolved || !resolved.IsReleased(BaseModule) || registry.Find(channel) is not { } connector || !resolved.IsReleased(connector.RequiredModule))
        {
            return Error.Forbidden(Error.Codes.ModuleNotReleased, BemAqui.BuildingBlocks.Web.ModuleEndpoints.NotReleasedMessage);
        }

        // MKT-01a (SandboxEffects "canais-de-venda", barrada): o canal não tem ambiente de teste e a conta conectada seria real. Empresa de teste não resolve.
        if (resolved.IsSandbox)
        {
            return BemAqui.BuildingBlocks.Sandbox.SandboxErrors.LiveOnly("Os canais de venda não funcionam no ambiente de teste: a conta do canal seria a real.");
        }

        // DEMO-02 CA 7: conta real de canal nunca em demonstração (o usuário de teste do canal liga numa entrega seguinte). Falha fechada: só empresa real resolve.
        if (!BemAqui.BuildingBlocks.Sandbox.SandboxEffects.IsLive(resolved))
        {
            return BemAqui.BuildingBlocks.Sandbox.SandboxErrors.LiveOnly(BemAqui.BuildingBlocks.Demo.DemoErrors.ChannelMessage);
        }

        return Result<IMarketplaceConnector>.Success(connector);
    }

    /// <summary>
    /// O módulo do canal está liberado para o tenant? Canal sem conector registrado conta como não liberado. Empresa de teste nunca: a saída para o canal é
    /// barrada no ambiente de teste (<c>SandboxEffects</c>, "canais-de-venda"), e renovação, fila e desconexão passam por aqui (MKT-01a, revisão de segurança B2).
    /// </summary>
    public bool IsChannelReleased(string channel) =>
        BemAqui.BuildingBlocks.Sandbox.SandboxEffects.IsLive(tenant.Resolved) && tenant.Resolved is { } resolved && registry.Find(channel) is { } connector && resolved.IsReleased(connector.RequiredModule);

    /// <summary>O canal guarda os avisos que não conseguiu entregar e deixa consultar (MKT-01b): só então a conferência dos perdidos roda para as contas dele.</summary>
    public bool SupportsMissedNotices(string channel) => registry.Find(channel)?.Capabilities.HasFlag(ConnectorCapabilities.MissedNotifications) == true;

    /// <summary>De quanto em quanto tempo a conferência dos perdidos roda para o canal (o número é do conector); nulo sem conector.</summary>
    public TimeSpan? MissedNoticeIntervalOf(string channel) => registry.Find(channel)?.Limits?.MissedNoticeInterval;

    /// <summary>MKT-01d: o canal tem anúncio com estoque por origem (a conta ganha o parâmetro "Origem do estoque").</summary>
    public bool SupportsStockByOrigin(string channel) => registry.Find(channel)?.Capabilities.HasFlag(ConnectorCapabilities.StockByOrigin) == true;

    /// <summary>MKT-06a: o canal publica anúncio pelo sistema (capability <c>ListingPublish</c>)? Sem ela, não nasce ficha e a tela não oferece "Publicar".</summary>
    public bool SupportsPublish(string channel) => registry.Find(channel)?.Capabilities.HasFlag(ConnectorCapabilities.ListingPublish) == true;

    /// <summary>MKT-06f: o canal recebe alterações do anúncio publicado pelo sistema (capability <c>ListingEdit</c>)?</summary>
    public bool SupportsEdit(string channel) => registry.Find(channel)?.Capabilities.HasFlag(ConnectorCapabilities.ListingEdit) == true;

    /// <summary>MKT-06f: o canal pausa, reativa e encerra anúncio pelo sistema (capability <c>ListingStatus</c>)?</summary>
    public bool SupportsStatus(string channel) => registry.Find(channel)?.Capabilities.HasFlag(ConnectorCapabilities.ListingStatus) == true;

    /// <summary>MKT-06f: a impressão digital do conteúdo pelo conector do canal (sem conector, a neutra).</summary>
    public string ContentHashOf(string channel, BemAqui.Marketplaces.Domain.ListingContent content) =>
        registry.Find(channel)?.ContentHash(content) ?? BemAqui.Marketplaces.Domain.ListingContentRules.Hash(content);

    /// <summary>MKT-06e: o canal tem anúncio com variações (capability <c>Variations</c>)? Sem ela, produto com grade não ganha ficha.</summary>
    public bool SupportsVariations(string channel) => registry.Find(channel)?.Capabilities.HasFlag(ConnectorCapabilities.Variations) == true;

    /// <summary>MKT-06e: os números do canal para variações (R-18); sem conector, o canal não diz.</summary>
    public VariationPublishRules VariationRulesOf(string channel) => registry.Find(channel)?.VariationRules ?? VariationPublishRules.None;

    /// <summary>MKT-06b: as regras de ficha técnica que o conector declara (sem conector: o canal não tem categoria).</summary>
    public ListingSpecRules SpecRulesOf(string channel) => registry.Find(channel)?.SpecRules ?? ListingSpecRules.None;

    /// <summary>
    /// MKT-06c: as regras de fotos e descrição do conector. Sem a capability <c>PictureUpload</c> (ou com tamanho de arquivo acima do teto do núcleo) a ficha não
    /// tem fotos pelo sistema; a descrição continua.
    /// </summary>
    public ListingMediaRules MediaRulesOf(string channel)
    {
        var connector = registry.Find(channel);
        var rules = connector?.MediaRules ?? ListingMediaRules.None;
        return connector is not null && connector.Capabilities.HasFlag(ConnectorCapabilities.PictureUpload) && rules.MaxPictureBytes <= ListingMediaLimits.MaxPictureBytesCeiling
            ? rules
            : rules.WithoutPictures();
    }

    /// <summary>MKT-06b: o canal sugere a categoria pelo título (capability <c>CategoryPredict</c>)?</summary>
    public bool SupportsCategoryPredict(string channel) => registry.Find(channel)?.Capabilities.HasFlag(ConnectorCapabilities.CategoryPredict) == true;

    /// <summary>MKT-06b: o canal confere a ficha sem publicar (capability <c>ListingValidate</c>)?</summary>
    public bool SupportsListingValidate(string channel) => registry.Find(channel)?.Capabilities.HasFlag(ConnectorCapabilities.ListingValidate) == true;

    /// <summary>MKT-01d: o conector do canal confere a forma do parâmetro; sem conector, nada vale.</summary>
    public bool IsValidSetting(string channel, string key, string value) => registry.Find(channel)?.IsValidSetting(key, value) == true;

    /// <summary>Nome do canal para a tela; sem conector registrado, o próprio código.</summary>
    /// <summary>MKT-00p: o canal recebe o XML da nota (capability <c>InvoiceUpload</c>)? Sem ela, a nota do pedido fica "não precisa".</summary>
    public bool ReceivesInvoice(string channel) => registry.Find(channel)?.Capabilities.HasFlag(ConnectorCapabilities.InvoiceUpload) == true;

    public string NameOf(string channel) => registry.Find(channel)?.DisplayName ?? channel;

    /// <summary>Endereços do canal para links (S-11); vazio se o canal não tem conector.</summary>
    public IReadOnlyCollection<string> ChannelHostsOf(string channel) => registry.Find(channel)?.ChannelHosts ?? [];

    /// <summary>Endereço para criar anúncio no canal (U-15), já conferido no registro; nulo se não houver.</summary>
    public string? CreateListingUrlOf(string channel) => registry.Find(channel)?.CreateListingUrl?.AbsoluteUri;

    /// <summary>
    /// MKT-00j2 CA 13: o endereço do pedido no painel do canal, pelo modelo do conector (<c>{order}</c> trocado pelo id, escapado). Só <c>https</c> e num host do
    /// canal (<see cref="ChannelHostsOf"/>); fora disso, nulo (a tela não mostra a saída).
    /// </summary>
    public string? OrderPanelUrlOf(string channel, string orderId)
    {
        var connector = registry.Find(channel);
        if (connector?.OrderPanelUrlTemplate is not { } template || !template.Contains("{order}", StringComparison.Ordinal) || !ChannelValues.IsExternalId(orderId))
        {
            return null;
        }

        return ListingText.SafeLink(template.Replace("{order}", Uri.EscapeDataString(orderId), StringComparison.Ordinal), connector.ChannelHosts ?? []);
    }

    /// <summary>
    /// MKT-01e (revisão B4): o endereço do pedido do espelho no painel do canal. Quando o conector mostra outro número para o espelho (o carrinho do Mercado Livre
    /// é o número do pacote), é ele que vai no endereço; senão, o pedido que a releitura usa (<paramref name="fetchKey"/>).
    /// </summary>
    public string? OrderPanelUrlOf(string channel, string externalId, string fetchKey)
    {
        var number = DisplayOrderNumberOf(channel, externalId);
        return OrderPanelUrlOf(channel, number != externalId ? number : fetchKey);
    }

    /// <summary>MKT-01e CA 23: a sigla do canal para o selo do pedido (até 8 caracteres, sem controle); nula sem conector ou fora da forma.</summary>
    public string? ShortNameOf(string channel) =>
        registry.Find(channel)?.ShortName is { Length: > 0 and <= 8 } name && ChannelValues.IsLabel(name) ? name : null;

    /// <summary>MKT-01e CA 10: o número do pedido como o lojista o vê no canal; sem conector ou com resposta fora da forma, a própria chave.</summary>
    public string DisplayOrderNumberOf(string channel, string externalId) =>
        registry.Find(channel)?.DisplayOrderNumber(externalId) is { } number && ChannelValues.IsExternalId(number) ? number : externalId;

    /// <summary>MKT-01i CA 13: o nome do motivo da ocorrência em português, pelo conector; nulo sem conector, sem código ou fora da forma.</summary>
    public string? IncidentReasonNameOf(string channel, string? code) =>
        code is null ? null : registry.Find(channel)?.IncidentReasonName(code) is { } name && ChannelValues.IsLabel(name) ? name : null;

    /// <summary>MKT-01i CA 13: o nome do resultado ou do andamento da ocorrência em português, pelo conector; nulo sem conector, sem código ou fora da forma.</summary>
    public string? IncidentOutcomeNameOf(string channel, string? code) =>
        code is null ? null : registry.Find(channel)?.IncidentOutcomeName(code) is { } name && ChannelValues.IsLabel(name) ? name : null;

    /// <summary>MKT-01i: a janela da varredura de ocorrências do canal; zero quando o canal não informa ocorrências.</summary>
    public TimeSpan IncidentWindowOf(string channel) => registry.Find(channel)?.Limits?.IncidentWindow ?? TimeSpan.Zero;

    /// <summary>MKT-01f CA 3: quanto esperar o canal aceitar a nota entregue antes do alerta; zero, sem alerta.</summary>
    public TimeSpan InvoiceAcceptanceWaitOf(string channel) => registry.Find(channel)?.Limits?.InvoiceAcceptanceWait ?? TimeSpan.Zero;

    /// <summary>MKT-01i: de quanto em quanto tempo a varredura de ocorrências recomeça para a conta.</summary>
    public TimeSpan IncidentSweepIntervalOf(string channel) => registry.Find(channel)?.Limits?.IncidentSweepInterval ?? TimeSpan.FromHours(4);

    /// <summary>MKT-01e CA 23: o nome do modo de envio em português, pelo conector; nulo sem conector, sem modo ou fora da forma.</summary>
    public string? ShipmentModeNameOf(string channel, string? mode) =>
        mode is null ? null : registry.Find(channel)?.ShipmentModeName(mode) is { } name && ChannelValues.IsLabel(name) ? name : null;
}
