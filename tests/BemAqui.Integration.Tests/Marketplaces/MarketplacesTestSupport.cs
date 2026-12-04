using BemAqui.Marketplaces.Application.Connectors;

namespace BemAqui.Integration.Tests.Marketplaces;

/// <summary>Autenticador de teste: só marca que foi aplicado (o conector nunca recebe o token cru).</summary>
internal sealed class FakeAuthenticator : IChannelAuthenticator
{
    public int Applied { get; private set; }

    public ValueTask ApplyAsync(HttpRequestMessage request, CancellationToken cancellationToken = default)
    {
        Applied++;
        return ValueTask.CompletedTask;
    }
}

/// <summary>
/// Conector de teste (MKT-00a CA 9 e 10): só existe nos projetos de teste e responde com dados montados. O <c>RequiredModule</c> é um código que já existe
/// no <c>ModuleCatalog</c> com <c>view</c> e <c>edit</c>, fora de todos os perfis, escolhido pelo teste; nenhum módulo "de teste" entra no catálogo.
/// O vendedor pedido define a resposta: <c>ok</c>, <c>html</c> (apelido de marcação), <c>huge</c> (apelido gigante), <c>slash</c> (id com barra) e <c>msg</c> (rejeitado com mensagem suja).
/// </summary>
internal sealed class TestConnector(string channel, string requiredModule, string displayName = "Canal de teste") : IMarketplaceConnector
{
    public string Channel { get; } = channel;

    public string DisplayName { get; } = displayName;

    public string RequiredModule { get; } = requiredModule;

    public ConnectorCapabilities Capabilities => ConnectorCapabilities.Variations | ConnectorCapabilities.Pkce;

    public ConnectorLimits Limits { get; } = new(
        CallsPerMinutePerAccount: 60,
        CallsPerMinutePerApp: 600,
        AccessLifetime: TimeSpan.FromHours(6),
        NoticeAnswerDeadline: TimeSpan.FromSeconds(5),
        MissedNoticeWindow: TimeSpan.FromDays(2),
        BatchSize: 50,
        Source: "teste: valores montados, sem canal real");

    public async Task<ConnectorResult<SellerInfo>> GetSellerAsync(ChannelCall call, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(call);
        await call.Authenticator.ApplyAsync(new HttpRequestMessage(), cancellationToken);
        ConnectorResult<SellerInfo> result = call.Account.SellerId switch
        {
            "html" => ConnectorResult<SellerInfo>.Ok(new SellerInfo("html", "<img src=x onerror=alert(1)>\n<b>Loja</b>", "normal")),
            "huge" => ConnectorResult<SellerInfo>.Ok(new SellerInfo("huge", new string('x', 5000), "normal")),
            "slash" => ConnectorResult<SellerInfo>.Ok(new SellerInfo("../admin/1", "Loja Teste", "normal")),
            "msg" => ConnectorResult<SellerInfo>.Fail(ConnectorError.Rejected("bad code!", "<html>\n<body>erro</body></html>")),
            "limited" => ConnectorResult<SellerInfo>.Fail(ConnectorError.RateLimited(ConnectorScope.App, TimeSpan.FromSeconds(30))),
            _ => ConnectorResult<SellerInfo>.Ok(new SellerInfo(call.Account.SellerId, "Loja Teste", "normal")),
        };
        return result;
    }
}
