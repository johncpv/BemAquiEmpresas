using BemAqui.Marketplaces.Application.Connectors;
using FluentAssertions;

namespace BemAqui.Architecture.Tests;

/// <summary>MKT-00a CA 2, 8, 10 e 11 e "mão única": as regras do módulo Canais de venda, no código de verdade e com o caso que cada regra acusa.</summary>
public class MarketplacesRulesTests
{
    private static string Root => Path.Combine(Solution.RootDirectory, MarketplacesRules.ModuleFolder.Replace('/', Path.DirectorySeparatorChar));

    private static IEnumerable<(string File, string Source)> Sources(string folder, Func<string, bool>? filter = null) =>
        Directory.Exists(folder)
            ? Directory.EnumerateFiles(folder, "*.cs", SearchOption.AllDirectories)
                .Where(f => !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar, StringComparison.Ordinal)
                    && !f.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                .Where(f => filter is null || filter(f.Replace('\\', '/')))
                .Select(f => (Path.GetRelativePath(Solution.RootDirectory, f).Replace('\\', '/'), File.ReadAllText(f)))
            : [];

    [Fact]
    public void Nenhum_modulo_referencia_Marketplaces_Contracts_mao_unica() =>
        Solution.Projects.Where(p => p.Module != "Marketplaces" && p.ProjectReferences.Contains("BemAqui.Marketplaces.Contracts"))
            .Select(p => p.Name).Should().BeEmpty("o que os outros módulos precisam saber chega por evento (ADR 0060 §1)");

    [Fact]
    public void Contracts_do_modulo_so_conhece_o_SharedKernel() =>
        Solution.Projects.Single(p => p.Name == "BemAqui.Marketplaces.Contracts").ProjectReferences.Should().BeEquivalentTo("BemAqui.SharedKernel");

    [Fact]
    public void Contrato_do_conector_nao_recebe_token_em_texto_e_toda_chamada_leva_autenticador() =>
        MarketplacesRules.ContractViolations(typeof(IMarketplaceConnector)).Should().BeEmpty();

    /// <summary>
    /// MKT-06c CA 7 (R-02): foto vai ao canal só pelos bytes. Nenhuma operação de foto do contrato recebe endereço (<see cref="Uri"/> ou texto com "url"), a
    /// resposta não traz endereço, e a ficha (pasta Listings) não lê o armazenamento nem baixa nada: o arquivo vem só pelo contrato do Catálogo.
    /// </summary>
    [Fact]
    public void Foto_vai_ao_canal_so_pelos_bytes_sem_endereco_e_o_arquivo_vem_pelo_Catalogo()
    {
        var pictures = typeof(IMarketplaceConnector).GetMethods().Where(m => m.Name.Contains("Picture", StringComparison.Ordinal)).ToList();
        pictures.Should().NotBeEmpty();
        pictures.SelectMany(m => m.GetParameters()).Should()
            .NotContain(p => p.ParameterType == typeof(Uri) || p.Name!.Contains("url", StringComparison.OrdinalIgnoreCase) || p.Name!.Contains("address", StringComparison.OrdinalIgnoreCase));
        pictures.Should().OnlyContain(m => m.GetParameters().Any(p => p.ParameterType == typeof(ReadOnlyMemory<byte>)));
        typeof(ChannelPictureData).GetProperties().Should().NotContain(p => p.PropertyType == typeof(Uri) || p.Name.Contains("Url", StringComparison.Ordinal));
        Sources(Path.Combine(Root, "BemAqui.Marketplaces.Application", "Listings"))
            .Where(f => f.Source.Contains("IFileStorage", StringComparison.Ordinal) || f.Source.Contains("AttachmentService", StringComparison.Ordinal)
                || f.Source.Contains("HttpClient", StringComparison.Ordinal))
            .Select(f => f.File).Should().BeEmpty("a foto é lida só pelo IProductPhotos (limpa, do produto da ficha) e nada é baixado de endereço");
    }

    /// <summary>
    /// MKT-06i (P6-13): a adoção guarda as fotos só por referência (ids no canal). Nenhum arquivo da adoção baixa imagem, lê foto do produto, sobe foto ao canal
    /// ou lê endereço de imagem da resposta.
    /// </summary>
    [Fact]
    public void Adocao_nao_baixa_nem_envia_imagem()
    {
        var files = Sources(Root, f => f.Contains("/ListingAdopt", StringComparison.Ordinal) || f.EndsWith("/MarketplacesAdoptionEndpoints.cs", StringComparison.Ordinal)
            || f.EndsWith(".Adoption.cs", StringComparison.Ordinal)).ToList();
        files.Should().HaveCountGreaterThanOrEqualTo(5);
        string[] forbidden = ["HttpClient", "IProductPhotos", "UploadPictureAsync", "secure_url", "\"url\"", "GetByteArrayAsync", "IFileStorage"];
        files.Where(f => forbidden.Any(w => f.Source.Contains(w, StringComparison.Ordinal))).Select(f => f.File).Should().BeEmpty("a adoção não baixa nem envia imagem");
    }

    [Fact]
    public void Regra_do_contrato_acusa_token_em_texto_e_chamada_sem_autenticador()
    {
        MarketplacesRules.ContractViolations(typeof(IBadConnector)).Should().HaveCount(3)
            .And.Contain(p => p.Contains("accessToken", StringComparison.Ordinal))
            .And.Contain(p => p.Contains("toda chamada autenticada", StringComparison.Ordinal));
    }

    [Fact]
    public void So_o_servico_de_tokens_le_token_e_segredo_do_aplicativo()
    {
        MarketplacesRules.SecretReaderViolations(Sources(Root)).Should().BeEmpty();
        MarketplacesRules.SecretReaderViolations([("A/X.cs", "class X(ISecretProtector p) {}"), ("A/Y.cs", "class Y(IMarketplaceAppCredentials c) {}"), ("src/Modules/Marketplaces/" + MarketplacesRules.TokenStoreFile, "class S(ISecretProtector p) {}")])
            .Should().HaveCount(2);
    }

    [Fact]
    public void Pasta_do_conector_nao_acessa_banco_segredo_nem_outro_modulo() =>
        MarketplacesRules.ConnectorFolderViolations(Sources(Path.Combine(Root, "BemAqui.Marketplaces.Infrastructure", "Connectors"))).Should().BeEmpty();

    [Fact]
    public void Regra_da_pasta_do_conector_acusa_banco_segredo_e_outro_modulo()
    {
        var violations = MarketplacesRules.ConnectorFolderViolations(
        [
            ("A.cs", "using BemAqui.Sales.Contracts; class A(TenantDbContext db) {}"),
            ("B.cs", "class B(ISecretProtector protector) {}"),
            ("C.cs", "using BemAqui.Marketplaces.Application.Connectors; class C(IMarketplacesDb db) {}"),
            ("D.cs", "using BemAqui.Marketplaces.Application.Connectors; using BemAqui.BuildingBlocks.Webhooks; class D {}"),
        ]);
        violations.Should().HaveCount(4)
            .And.Contain(v => v.StartsWith("A.cs", StringComparison.Ordinal) && v.Contains("módulo Sales", StringComparison.Ordinal))
            .And.Contain(v => v.StartsWith("B.cs", StringComparison.Ordinal))
            .And.Contain(v => v.StartsWith("C.cs", StringComparison.Ordinal));
        violations.Should().NotContain(v => v.StartsWith("D.cs", StringComparison.Ordinal));
    }

    [Fact]
    public void Nome_de_canal_so_na_pasta_do_conector_e_no_catalogo_de_modulos() =>
        MarketplacesRules.ChannelNameViolations(Sources(Root, f => !f.Contains("/Connectors/", StringComparison.Ordinal))).Should().BeEmpty();

    [Fact]
    public void Regra_do_nome_de_canal_acusa_o_nome_em_qualquer_forma()
    {
        // O nome é montado em pedaços: o repositório é público e o teste não guarda o nome por extenso.
        var name = string.Concat("mercado", "livre");
        var pascal = string.Concat("Mercado", "Livre");
        var spaced = string.Concat("Mercado", " ", "Livre");
        MarketplacesRules.ChannelNameViolations([("A.cs", "var a = \"" + name + "\";"), ("B.cs", "class " + pascal + "Connector {}"), ("C.cs", "// " + spaced + "\n// ok")])
            .Should().BeEquivalentTo("A.cs:1", "B.cs:1", "C.cs:1");
        MarketplacesRules.ChannelNameViolations([("D.cs", "class Connector { /* canal de teste */ }")]).Should().BeEmpty();
    }

    [Fact]
    public void Tabela_de_catalogo_da_plataforma_so_no_modulo_de_plataforma()
    {
        var outsidePlatform = Sources(Path.Combine(Solution.RootDirectory, "src"), f => !f.Contains("/Modules/Platform/", StringComparison.Ordinal) && !f.Contains("/Migrations/", StringComparison.Ordinal));
        MarketplacesRules.CatalogTableViolations(outsidePlatform).Should().BeEmpty();
        MarketplacesRules.CatalogTableViolations([("X.cs", "b.ToTable(\"marketplace_apps\", \"catalog\");"), ("Y.cs", "FromSql(\"select * from catalog.marketplace_sellers\")"), ("Z.cs", "b.ToTable(\"channel_accounts\", \"marketplaces\");")])
            .Should().HaveCount(2);
    }

    [Fact]
    public void Conector_so_existe_na_infraestrutura_de_marketplaces_e_o_Host_nao_registra_nenhum()
    {
        // Decisão do PO em 07/12/2026 (MKT-01a, primeiro conector real): conector de canal só na Infrastructure de Marketplaces, em *.Connectors.*.
        var implementations = Solution.Assemblies.SelectMany(a => a.GetTypes()).Where(t => t is { IsAbstract: false, IsInterface: false } && typeof(IMarketplaceConnector).IsAssignableFrom(t)).Select(t => t.FullName!).ToList();
        implementations.Should().OnlyContain(t => t.StartsWith("BemAqui.Marketplaces.Infrastructure.Connectors.", StringComparison.Ordinal),
            "conector de canal só existe na Infrastructure de Marketplaces (pasta Connectors); o de teste mora em tests/");
        Sources(Path.Combine(Solution.RootDirectory, "src", "Host")).Where(f => f.Source.Contains("IMarketplaceConnector", StringComparison.Ordinal)).Should().BeEmpty();
    }


    [Fact]
    public void So_o_executor_da_fila_e_o_fluxo_de_autorizacao_chamam_o_conector() =>
        MarketplacesRules.DirectConnectorUseViolations(Sources(Path.Combine(Solution.RootDirectory, "src"))).Should().BeEmpty();

    [Fact]
    public void Cache_de_categorias_so_e_escrito_pelo_job_de_plataforma_que_nao_abre_banco_de_empresa()
    {
        MarketplacesRules.ChannelCategoryCacheViolations(Sources(Path.Combine(Solution.RootDirectory, "src"))).Should().BeEmpty();
        MarketplacesRules.ChannelCategoryCacheViolations(
        [
            ("src/Modules/Marketplaces/BemAqui.Marketplaces.Application/Listings/ListingSpecService.cs", "class S(IChannelCategoryCacheWriter w) {}"),
            ("src/Modules/Marketplaces/BemAqui.Marketplaces.Application/Listings/ChannelCategoryRefresh.cs", "class R(IChannelCategoryCacheWriter w, IMarketplacesDb db) {}"),
        ]).Should().HaveCount(2);
    }

    [Fact]
    public void Regra_da_chamada_direta_acusa_tela_endpoint_e_consumidor()
    {
        MarketplacesRules.DirectConnectorUseViolations(
        [
            ("src/Modules/Marketplaces/BemAqui.Marketplaces.Endpoints/OrdersEndpoints.cs", "class E(IMarketplaceConnector connector) {}"),
            ("src/Modules/Sales/BemAqui.Sales.Application/OnOrder.cs", "class C(ConnectorRegistry registry) {}"),
            ("src/Modules/Marketplaces/BemAqui.Marketplaces.Application/Queue/SyncRunner.cs", "class R(ConnectorRegistry registry) {}"),
            ("src/Modules/Marketplaces/BemAqui.Marketplaces.Application/Stock/PublishStockExecutor.cs", "class P { IMarketplaceConnector c; }"),
            ("src/Modules/Marketplaces/BemAqui.Marketplaces.Infrastructure/Connectors/X.cs", "class X : IMarketplaceConnector {}"),
            ("src/Modules/Sales/BemAqui.Sales.Application/Queue/SyncRunner.cs", "class R(ConnectorRegistry registry) {}"),
            ("src/Modules/Sales/BemAqui.Sales.Application/ShopExecutor.cs", "class S { IMarketplaceConnector c; }"),
        ]).Should().HaveCount(4).And.OnlyContain(v => v.Contains("Endpoints", StringComparison.Ordinal) || v.Contains("Sales", StringComparison.Ordinal));
    }

    /// <summary>MKT-00n CA 4 e 20: o serviço de resultado só usa contratos de leitura e não calcula margem de venda (o consumidor do imposto e o parâmetro gravam à parte).</summary>
    [Fact]
    public void Resultado_do_canal_so_le_e_nao_calcula_margem_de_venda()
    {
        var results = Sources(Path.Combine(Root, "BemAqui.Marketplaces.Application", "Results"),
            f => !f.EndsWith("ChannelInvoiceTaxConsumer.cs", StringComparison.Ordinal) && !f.EndsWith("ChannelEstimatedTaxService.cs", StringComparison.Ordinal)).ToList();
        results.Should().HaveCountGreaterThanOrEqualTo(3);
        MarketplacesRules.ChannelResultViolations(results).Should().BeEmpty();
        MarketplacesRules.ChannelResultViolations(
        [
            ("A.cs", "var cost = lines.Sum(l => l.UnitCost * l.Quantity);"),
            ("B.cs", "await db.SaveChangesAsync(ct);"),
            ("C.cs", "class C(IExternallyPaidOrders orders) {}"),
        ]).Should().HaveCount(4);
    }

    [Fact]
    public void CI_tem_o_bloco_canais_e_o_resto_o_exclui_para_nenhum_teste_rodar_em_dois_blocos()
    {
        var workflow = File.ReadAllText(Path.Combine(Solution.RootDirectory, ".github", "workflows", "ci.yml"));
        const string Namespace = "BemAqui.Integration.Tests.Marketplaces*";
        workflow.Should().Contain("- name: canais");
        workflow.Should().Contain($"--filter-namespace \"{Namespace}\"");
        workflow.Should().Contain($"--filter-not-namespace \"{Namespace}\"", "o bloco \"resto\" pega tudo que os outros excluem (MKT-00a CA 3, A-13)");
        workflow.Split($"--filter-namespace \"{Namespace}\"").Length.Should().Be(2, "o namespace do módulo está em um bloco só");
    }

    /// <summary>
    /// MKT-00o CA 11 (revisão §7, ADR 0060 §1): todo job recorrente de Canais de venda confere o módulo antes de enfileirar, com <b>uma</b> exceção: a eliminação
    /// do dado do comprador, que só apaga, nunca chama o canal e precisa rodar com o módulo desligado.
    /// </summary>
    [Fact]
    public void So_a_eliminacao_do_dado_do_comprador_roda_sem_conferir_o_modulo()
    {
        var jobs = Solution.Assemblies.Where(a => a.GetName().Name!.StartsWith("BemAqui.Marketplaces.", StringComparison.Ordinal)).SelectMany(a => a.GetTypes())
            .Where(t => t is { IsAbstract: false, BaseType.IsGenericType: true } && t.BaseType.GetGenericTypeDefinition() == typeof(BemAqui.BuildingBlocks.Jobs.GlobalRecurringJob<,>))
            .ToList();
        jobs.Should().NotBeEmpty();
        var withoutCheck = jobs.Where(t => t.GetMethod("ShouldEnqueueAsync", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.DeclaringType != t)
            .Select(t => t.Name).ToList();
        withoutCheck.Should().Equal([nameof(BemAqui.Marketplaces.Application.Orders.BuyerDataPurgeRecurringJob)], "a eliminação é a única exceção à regra módulo desligado, nenhum job roda");
    }

    /// <summary>MKT-00o, revisão B6: só a eliminação do dado do comprador roda com a empresa suspensa (prazo legal); nenhuma outra rotina, de nenhum módulo.</summary>
    [Fact]
    public void So_a_eliminacao_do_dado_do_comprador_roda_com_a_empresa_suspensa()
    {
        const System.Reflection.BindingFlags Flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        var types = Solution.Assemblies.Where(a => a.GetName().Name!.StartsWith("BemAqui.", StringComparison.Ordinal)).SelectMany(a => a.GetTypes()).Where(t => !t.IsAbstract).ToList();
        static bool Derives(Type t, Type open)
        {
            for (var b = t.BaseType; b is not null; b = b.BaseType)
            {
                if (b.IsGenericType && b.GetGenericTypeDefinition() == open)
                {
                    return true;
                }
            }

            return false;
        }

        types.Where(t => Derives(t, typeof(BemAqui.BuildingBlocks.Jobs.TenantJob<>)) && t.GetProperty("RunsWhenSuspended", Flags)!.DeclaringType == t).Select(t => t.Name)
            .Should().Equal([nameof(BemAqui.Marketplaces.Application.Orders.BuyerDataPurgeJob)]);
        types.Where(t => Derives(t, typeof(BemAqui.BuildingBlocks.Jobs.GlobalRecurringJob<,>)) && t.GetProperty("IncludesSuspended", Flags)!.DeclaringType == t).Select(t => t.Name)
            .Should().Equal([nameof(BemAqui.Marketplaces.Application.Orders.BuyerDataPurgeRecurringJob)]);
    }

    /// <summary>MKT-00o CA 2: a tela de grupos usa o espelho dos grupos sugeridos pelo seed; chave, nome e permissões iguais aos do <c>ModuleCatalog</c>.</summary>
    [Fact]
    public void Grupos_sugeridos_da_tela_sao_os_do_catalogo()
    {
        var text = File.ReadAllText(Path.Combine(Solution.RootDirectory, "src", "Web", "src", "pages", "access", "suggestedGroups.ts"));
        foreach (var group in BemAqui.BuildingBlocks.Modules.ModuleCatalog.SuggestedGroups)
        {
            text.Should().Contain($"key: '{group.Key}'").And.Contain($"name: '{group.Name}'").And.Contain(group.Description);
            text.Should().Contain("permissions: [" + string.Join(", ", group.Permissions.Select(p => $"'{p}'")) + "]");
        }
    }

    /// <summary>Contrato ruim para provar que a regra acusa: token em texto e chamada sem autenticador.</summary>
    private interface IBadConnector
    {
        Task<ConnectorResult<SellerInfo>> GetSellerAsync(string accessToken);

        Task<ConnectorResult<SellerInfo>> OtherAsync(ChannelCall call);

        Task<ConnectorResult<SellerInfo>> NoCallAsync(Guid id);
    }
}
