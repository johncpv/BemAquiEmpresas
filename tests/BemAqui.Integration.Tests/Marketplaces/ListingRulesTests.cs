using BemAqui.SharedKernel;
using BemAqui.Marketplaces.Application.Connectors;
using BemAqui.Marketplaces.Application.Listings;
using BemAqui.Marketplaces.Domain;
using FluentAssertions;

namespace BemAqui.Integration.Tests.Marketplaces;

/// <summary>MKT-00e1 CA 6, 7 e 10: as regras puras de anúncio (limpeza e corte do texto, link, dado inválido, vendedor e <c>raw_hash</c>), sem banco.</summary>
public class ListingRulesTests
{
    private static readonly string[] Hosts = ["canal.example.com"];
    private static readonly ListingImportOptions Options = new();

    private static ListingData Data(
        string id = "L1", string seller = "S1", string title = "Mesa de jantar", decimal? price = 10m, decimal? quantity = 5m, string? link = "https://produto.canal.example.com/L1",
        IReadOnlyList<ListingVariationData>? variations = null, string? sku = "SKU-1") =>
        new(id, seller, title, sku, null, ListingStatus.Active, ListingFulfillment.Seller, false, price, quantity, link, variations ?? []);

    [Theory]
    [InlineData("https://produto.canal.example.com/L1", true)]
    [InlineData("https://canal.example.com/L1", true)]
    [InlineData("http://canal.example.com/L1", false)]
    [InlineData("javascript:alert(1)", false)]
    [InlineData("data:text/html,<script>1</script>", false)]
    [InlineData("https://canal.example.com.evil.com/L1", false)]
    [InlineData("https://evilcanal.example.com/L1", false)]
    [InlineData("https://evil.com/?u=canal.example.com", false)]
    [InlineData("https://usuario:senha@canal.example.com/L1", false)]
    [InlineData("https://canal.example.com:8443/L1", false)]
    [InlineData("//canal.example.com/L1", false)]
    [InlineData("/L1", false)]
    [InlineData("https://canal.example.com/L 1", false)]
    [InlineData("https://canal.example.com/\nL1", false)]
    [InlineData("", false)]
    public void Link_so_vale_se_for_https_e_do_endereco_do_canal(string url, bool valid) =>
        (ListingText.SafeLink(url, Hosts) is not null).Should().Be(valid);

    [Fact]
    public void Link_sem_endereco_do_canal_declarado_nunca_vale() => ListingText.SafeLink("https://canal.example.com/L1", []).Should().BeNull();

    [Fact]
    public void Link_longo_demais_e_descartado() => ListingText.SafeLink("https://canal.example.com/" + new string('a', 400), Hosts).Should().BeNull();

    [Fact]
    public void Texto_perde_caractere_de_controle_e_invisivel_e_e_cortado_no_tamanho_da_coluna()
    {
        ListingText.Clean("Mesa\n\tde​ jantar‮", 200).Should().Be("Mesa de jantar");
        ListingText.Clean(new string('x', 500), ListingLimits.TitleMax)!.Length.Should().Be(ListingLimits.TitleMax);
        ListingText.Clean("   \n ", 10).Should().BeNull();
        ListingText.Clean("ab" + "\U0001F600", 3).Should().Be("ab", "o corte nunca parte um par substituto");
    }

    [Fact]
    public void Titulo_com_marcacao_e_guardado_como_texto_sem_ser_interpretado()
    {
        var result = ListingSanitizer.Sanitize(Data(title: "<script>alert(1)</script> Mesa"), "S1", Hosts, Options);
        result.Snapshot!.Title.Should().Be("<script>alert(1)</script> Mesa", "a tela mostra sempre como texto; o dado não é reescrito");
    }

    [Fact]
    public void Preco_ou_quantidade_negativos_recusam_o_item_e_nao_a_pagina()
    {
        var page = new ListingPage([Data("L1"), Data("L2", price: -1m), Data("L3", quantity: -5m), Data("L4")], null);
        var result = ListingSanitizer.SanitizePage(page, "S1", Hosts, 50, Options);
        result.Accepted.Select(a => a.ExternalId).Should().Equal("L1", "L4");
        result.Invalid.Should().Be(2);
    }

    [Fact]
    public void Id_fora_da_forma_titulo_vazio_e_variacao_invalida_recusam_o_item()
    {
        ListingSanitizer.Sanitize(Data(id: "../x"), "S1", Hosts, Options).Rejection.Should().Be(ListingRejection.Invalid);
        ListingSanitizer.Sanitize(Data(title: "  \n "), "S1", Hosts, Options).Rejection.Should().Be(ListingRejection.Invalid);
        var bad = new ListingVariationData("V 1", null, null, [], 1m, 1m);
        ListingSanitizer.Sanitize(Data(variations: [bad]), "S1", Hosts, Options).Rejection.Should().Be(ListingRejection.Invalid);
        var negative = new ListingVariationData("V1", null, null, [], -1m, 1m);
        ListingSanitizer.Sanitize(Data(variations: [negative]), "S1", Hosts, Options).Rejection.Should().Be(ListingRejection.Invalid);
        var twin = new ListingVariationData("V1", null, null, [], 1m, 1m);
        ListingSanitizer.Sanitize(Data(variations: [twin, twin]), "S1", Hosts, Options).Rejection.Should().Be(ListingRejection.Invalid, "variação repetida");
        ListingSanitizer.Sanitize(null, "S1", Hosts, Options).Rejection.Should().Be(ListingRejection.Invalid);
    }

    [Fact]
    public void Anuncio_de_outro_vendedor_e_descartado()
    {
        var result = ListingSanitizer.SanitizePage(new ListingPage([Data("L1", seller: "OUTRO"), Data("L2")], null), "S1", Hosts, 50, Options);
        result.Accepted.Should().ContainSingle().Which.ExternalId.Should().Be("L2");
        result.Foreign.Should().Be(1);
    }

    [Fact]
    public void Mil_atributos_sao_cortados_no_teto_e_cada_texto_no_tamanho_da_coluna()
    {
        var attributes = Enumerable.Range(0, 1000).Select(i => new ListingAttributeData("Atributo " + i, new string('v', 500))).ToList();
        var variation = new ListingVariationData("V1", null, null, attributes, 1m, 1m);
        var snapshot = ListingSanitizer.Sanitize(Data(variations: [variation]), "S1", Hosts, Options).Snapshot!;
        snapshot.Variations.Single().Attributes.Should().HaveCount(Options.MaxAttributesPerVariation)
            .And.OnlyContain(a => a.Value.Length == ListingLimits.AttributeValueMax);
    }

    [Fact]
    public void Pagina_maior_que_o_limite_do_conector_e_cortada_e_marcada()
    {
        var page = new ListingPage(Enumerable.Range(0, 80).Select(i => Data("L" + i)).ToList(), "proxima");
        var result = ListingSanitizer.SanitizePage(page, "S1", Hosts, 50, Options);
        result.Accepted.Should().HaveCount(50);
        result.Truncated.Should().BeTrue();
    }

    [Fact]
    public void Item_repetido_na_pagina_vale_o_primeiro()
    {
        var page = new ListingPage([Data("L1", title: "Primeiro"), Data("L1", title: "Segundo")], null);
        ListingSanitizer.SanitizePage(page, "S1", Hosts, 50, Options).Accepted.Should().ContainSingle().Which.Title.Should().Be("Primeiro");
    }

    [Fact]
    public void Preco_e_arredondado_para_duas_casas_e_quantidade_para_quatro()
    {
        var snapshot = ListingSanitizer.Sanitize(Data(price: 10.005m, quantity: 1.23456m), "S1", Hosts, Options).Snapshot!;
        snapshot.ChannelPrice.Should().Be(10.01m);
        snapshot.ChannelQuantity.Should().Be(1.2346m);
    }

    [Fact]
    public void Hash_depende_so_dos_campos_que_o_erp_usa_e_nao_da_ordem_das_variacoes()
    {
        var v1 = new ListingVariationData("V1", "A", null, [new ListingAttributeData("Cor", "Azul")], 1m, 1m);
        var v2 = new ListingVariationData("V2", "B", null, [new ListingAttributeData("Cor", "Verde")], 2m, 2m);
        var one = ListingSanitizer.Sanitize(Data(variations: [v1, v2]), "S1", Hosts, Options).Snapshot!.Hash();
        var swapped = ListingSanitizer.Sanitize(Data(variations: [v2, v1]), "S1", Hosts, Options).Snapshot!.Hash();
        var other = ListingSanitizer.Sanitize(Data(variations: [v1, v2], price: 11m), "S1", Hosts, Options).Snapshot!.Hash();
        swapped.Should().Be(one);
        other.Should().NotBe(one);
        one.Should().HaveLength(64);
    }

    [Fact]
    public void Dado_do_conector_so_vale_como_objeto_json_curto()
    {
        ListingText.SafeJsonObject("{\"a\":1}").Should().Be("{\"a\":1}");
        ListingText.SafeJsonObject("[1]").Should().BeNull();
        ListingText.SafeJsonObject("nao e json").Should().BeNull();
        ListingText.SafeJsonObject("{\"a\":\"" + new string('x', 3000) + "\"}").Should().BeNull();
    }

    [Theory]
    [InlineData("canal.example.com", true)]
    [InlineData("a.b-c.example.com", true)]
    [InlineData("Canal.example.com", false)]
    [InlineData("https://canal.example.com", false)]
    [InlineData("canal.example.com:443", false)]
    [InlineData("canal", false)]
    [InlineData("", false)]
    public void Endereco_do_canal_declarado_pelo_conector_e_dominio_em_minusculas(string host, bool valid) => ChannelValues.IsChannelHost(host).Should().Be(valid);

    [Fact]
    public void Aplicar_o_mesmo_anuncio_nao_muda_nada_e_o_que_sumiu_e_marcado_sem_apagar()
    {
        var snapshot = ListingSanitizer.Sanitize(Data(), "S1", Hosts, Options).Snapshot!;
        var t0 = new DateTimeOffset(2026, 12, 5, 10, 0, 0, TimeSpan.Zero);
        var listing = Listing.Create(Guid.NewGuid(), snapshot, snapshot.Hash(), isNew: false, t0);
        listing.Apply(snapshot, snapshot.Hash(), t0.AddHours(1)).Should().BeFalse("igual ao guardado: nada é gravado");
        listing.LastSeenAt.Should().Be(t0);

        listing.MarkRemoved(t0.AddDays(1));
        listing.RemovedAt.Should().NotBeNull();
        listing.Apply(snapshot, snapshot.Hash(), t0.AddDays(2)).Should().BeTrue("voltou: a marca sai");
        listing.RemovedAt.Should().BeNull();
    }

    [Fact]
    public void Variacao_que_some_do_anuncio_e_marcada_e_a_que_volta_perde_a_marca()
    {
        var v1 = new ListingVariationData("V1", null, null, [], 1m, 1m);
        var v2 = new ListingVariationData("V2", null, null, [], 2m, 2m);
        var both = ListingSanitizer.Sanitize(Data(variations: [v1, v2]), "S1", Hosts, Options).Snapshot!;
        var onlyOne = ListingSanitizer.Sanitize(Data(variations: [v1]), "S1", Hosts, Options).Snapshot!;
        var t0 = new DateTimeOffset(2026, 12, 5, 10, 0, 0, TimeSpan.Zero);
        var listing = Listing.Create(Guid.NewGuid(), both, both.Hash(), false, t0);
        listing.Apply(onlyOne, onlyOne.Hash(), t0.AddHours(1)).Should().BeTrue();
        listing.Variations.Single(v => v.ExternalId == "V2").RemovedAt.Should().NotBeNull();
        listing.Apply(both, both.Hash(), t0.AddHours(2)).Should().BeTrue();
        listing.Variations.Should().OnlyContain(v => v.RemovedAt == null).And.HaveCount(2);
    }

    private sealed class HostsConnector(IReadOnlyCollection<string> hosts, Uri? create) : IMarketplaceConnector
    {
        public string Channel => "hostsc";

        public string DisplayName => "Canal de endereços";

        public string RequiredModule => "partner_apps";

        public ConnectorCapabilities Capabilities => ConnectorCapabilities.None;

        public ConnectorLimits Limits { get; } = new(10, null, TimeSpan.FromHours(1), TimeSpan.FromSeconds(5), TimeSpan.FromDays(1), 10, "teste");

        public IReadOnlyCollection<string> ChannelHosts { get; } = hosts;
        // A fila não autoriza conta: os três membros da MKT-00b1 não são usados por este conector.
        public IReadOnlyCollection<string> AuthorizationHosts { get; } = [];
    
        public Uri BuildAuthorizationUrl(ChannelApp app, string state, string? pkceChallenge) => throw new NotSupportedException();
    
        public Task<ConnectorResult<ChannelTokens>> ExchangeCodeAsync(ChannelApp app, Secret code, Secret? pkceVerifier, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    
        public Task RevokeAsync(ChannelApp app, ChannelCall call, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task<ConnectorResult<ChannelTokens>> RefreshAsync(ChannelApp app, Secret refreshToken, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Uri? CreateListingUrl { get; } = create;

        public Task<ConnectorResult<SellerInfo>> GetSellerAsync(ChannelCall call, CancellationToken cancellationToken = default) =>
            Task.FromResult(ConnectorResult<SellerInfo>.Ok(new SellerInfo("S1", "Loja", null)));
    }

    [Fact]
    public void Registro_recusa_endereco_de_canal_mal_formado_e_link_de_criar_anuncio_fora_do_canal()
    {
        ConnectorRegistry.Validate([new HostsConnector(["canal.example.com"], new Uri("https://canal.example.com/anunciar"))]).Should().BeEmpty();
        ConnectorRegistry.Validate([new HostsConnector(["https://canal.example.com"], null)]).Should().ContainSingle().Which.Should().Contain("domínio");
        ConnectorRegistry.Validate([new HostsConnector(["canal.example.com"], new Uri("http://canal.example.com/anunciar"))]).Should().ContainSingle().Which.Should().Contain("criar anúncio");
        ConnectorRegistry.Validate([new HostsConnector(["canal.example.com"], new Uri("https://evil.example.org/anunciar"))]).Should().ContainSingle().Which.Should().Contain("criar anúncio");
    }

    [Fact]
    public void Texto_com_par_substituto_solto_etiqueta_ou_nulo_e_limpo()
    {
        ListingText.Clean("a\uD800b", 50).Should().Be("ab");
        ListingText.Clean("a\uDC00b", 50).Should().Be("ab");
        ListingText.Clean("a\0b", 50).Should().Be("a b");
        ListingText.Clean("a" + char.ConvertFromUtf32(0xE0041) + "b", 50).Should().Be("ab");
        ListingText.Clean("ok " + char.ConvertFromUtf32(0x1F600), 50).Should().Be("ok " + char.ConvertFromUtf32(0x1F600));
        ListingText.Clean("\uD800", 50).Should().BeNull();
    }

    [Theory]
    [InlineData("{\"a\":\"x\\u0000y\"}")]
    [InlineData("{\"a\":\"\\uD800\"}")]
    [InlineData("{\"a\":\"\\uDC00\"}")]
    [InlineData("{\"\\u0000\":1}")]
    public void Dado_do_conector_com_nulo_ou_par_substituto_solto_e_descartado(string json) => ListingText.SafeJsonObject(json).Should().BeNull();

    [Fact]
    public void Dado_do_conector_valido_continua_aceito()
    {
        ListingText.SafeJsonObject("{\"a\":\"\\uD83D\\uDE00\"}").Should().NotBeNull();
        ListingText.SafeJsonObject("{\"a\":1}").Should().Be("{\"a\":1}");
    }

    [Fact]
    public void Dominio_publico_de_dois_rotulos_nao_vale_como_endereco_do_canal()
    {
        ChannelValues.IsChannelHost("com.br").Should().BeFalse();
        ChannelValues.IsChannelHost("canal.com.br").Should().BeTrue();
        ChannelValues.IsChannelHost("canal.com").Should().BeTrue();
        ChannelValues.IsChannelHost("canal.example.com").Should().BeTrue();
    }

    [Fact]
    public async Task Conector_sem_o_grupo_de_anuncios_responde_nao_suportado_e_sem_enderecos()
    {
        IMarketplaceConnector connector = new HostsConnector([], null);
        connector.ChannelHosts.Should().BeEmpty();
        var call = new ChannelCall(new ChannelAccountRef(Guid.NewGuid(), "S1"), new FakeAuthenticator(), connector.Limits);
        var result = await connector.ListListingsAsync(call, null);
        result.IsSuccess.Should().BeFalse();
        ((ConnectorError.RejectedError)result.Error!).Code.Should().Be("listings_not_supported");
    }
}
