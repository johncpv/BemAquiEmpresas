using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace BemAqui.Architecture.Tests;

/// <summary>
/// Regras do módulo Canais de venda (MKT-00a, ADR 0060): o conector traduz e não decide, nada de um canal fora da pasta do conector, o contrato nunca
/// recebe o token em texto e as tabelas de catálogo da plataforma ficam no módulo de plataforma. Funções puras sobre texto e tipos, para o teste provar
/// que a regra acusa o caso ruim além de passar no código de verdade.
/// </summary>
internal static partial class MarketplacesRules
{
    public const string ModuleFolder = "src/Modules/Marketplaces";

    /// <summary>SHA-256 do nome normalizado de cada canal conhecido (o repositório é público: nunca o nome, só o hash; mesmo critério do <c>PartnerNameRulesTests</c>).</summary>
    private static readonly HashSet<string> ChannelHashes = new(StringComparer.Ordinal)
    {
        "3533357281e07e1c1a48d3834a7e0edec6950831b6bb473021b7107886102941",
        "f9dc1bb6b2d8a86e1a62e1ae8de1a73bd65ec663943b487fca2ab780b313ac1a",
        "cbc62794911ff31b2864ecd3dbbbee7ebcb7ea41c5a42e2cba377f3cfdb42811",
        "5b73f4f420ab59a568845204d58a5c8b7792e8ed42543a8a91b10cb271a9a0ad",
        "77688750687b8f852cdf9fdaa23e5dcf38f0d0a041f62e4313cc60e78244ac27",
        "d0c86afe0a9e406763b05652c11e19587e222250b927a62c1f02ca8f17ca40a3",
        "a9aa319f40ddff4ac76b45ddaf23cdba3b89d073829d3cfb308dd38cb2aa4b8a",
        "56089dd0e1dfd48e02d1ac72ae6f66ba8eaed2154fb6b0843b28afda6dd935af",
        "0be4941a2399a3080ea8918c5031280220e37b41798736c693a85ccba1214db7",
    };

    private static readonly string[] SecretParameterHints = ["token", "secret", "credential", "password", "bearer", "apikey"];

    /// <summary>
    /// Chamadas sem conta autenticada: a troca do código (MKT-00b1), a renovação (MKT-00b2) e o acesso do dono do aplicativo (MKT-01b2) levam o <c>ChannelApp</c>,
    /// cujo autenticador aplica a credencial do aplicativo.
    /// </summary>
    public static readonly IReadOnlySet<string> UnauthenticatedCalls = new HashSet<string>(StringComparer.Ordinal) { "ExchangeCodeAsync", "RefreshAsync", "RequestAppAccessAsync" };

    /// <summary>A única peça do módulo que lê segredo (MKT-00b1 CA 7, A-3): o serviço de tokens.</summary>
    public const string TokenStoreFile = "BemAqui.Marketplaces.Application/ChannelTokenStore.cs";

    /// <summary>A conferência dos avisos perdidos por aplicativo (MKT-01b2): chama o conector fora da fila de contas, porque não é de conta nenhuma.</summary>
    public const string AppMissedNoticesFile = "BemAqui.Marketplaces.Application/Notices/AppMissedNotices.cs";

    /// <summary>O job de plataforma do cache de categorias (MKT-06b, R-07): chama o conector com o acesso do aplicativo, fora da fila de contas, e é o único escritor do cache.</summary>
    public const string ChannelCategoryRefreshFile = "BemAqui.Marketplaces.Application/Listings/ChannelCategoryRefresh.cs";

    /// <summary>
    /// O cache de categorias é da plataforma (MKT-06b CA 1 e 2, R-07): o escritor só é citado pelo job de plataforma, pela implementação e pelo registro; e o job
    /// não abre banco de empresa (nada de IMarketplacesDb, TenantDbContext ou ITenantScopeFactory).
    /// </summary>
    public static IReadOnlyList<string> ChannelCategoryCacheViolations(IEnumerable<(string File, string Source)> files)
    {
        string[] writers = [ChannelCategoryRefreshFile, "Platform/BemAqui.Platform.Application/Marketplaces/ChannelCategoryCacheWriter.cs",
            "Platform/BemAqui.Platform.Infrastructure/Marketplaces/MarketplaceCatalogSetup.cs", "Platform/BemAqui.Platform.Contracts/IChannelCategories.cs"];
        var problems = new List<string>();
        foreach (var (file, source) in files)
        {
            var path = file.Replace('\\', '/');
            if (source.Contains("IChannelCategoryCacheWriter", StringComparison.Ordinal) && !writers.Any(w => path.EndsWith(w, StringComparison.Ordinal)))
            {
                problems.Add(file + ": só o job de plataforma escreve o cache de categorias");
            }

            if (path.EndsWith(ChannelCategoryRefreshFile, StringComparison.Ordinal)
                && new[] { "IMarketplacesDb", "TenantDbContext", "ITenantScopeFactory" }.FirstOrDefault(w => source.Contains(w, StringComparison.Ordinal)) is { } tenant)
            {
                problems.Add(file + ": o job de plataforma não abre banco de empresa (" + tenant + ")");
            }
        }

        return problems;
    }

    private static readonly string[] SecretReaders = ["ISecretProtector", "IMarketplaceAppCredentials", "SecretKind.MarketplaceToken", "SecretKind.MarketplaceRefreshToken", "SecretKind.MarketplaceAppCredentials"];

    /// <summary>Segredo lido fora do serviço de tokens: <c>ISecretProtector</c>, o segredo do aplicativo ou o tipo de segredo do token em outro arquivo do módulo.</summary>
    public static IReadOnlyList<string> SecretReaderViolations(IEnumerable<(string File, string Source)> files) =>
        files.Where(f => !f.File.EndsWith(TokenStoreFile, StringComparison.Ordinal) && SecretReaders.Any(r => f.Source.Contains(r, StringComparison.Ordinal)))
            .Select(f => f.File + ": só o ChannelTokenStore lê token e segredo do aplicativo").ToList();

    public static string Hash(string word) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(word)));

    /// <summary>Pasta do conector: nenhum tipo referencia <c>DbContext</c>, <c>ISecretProtector</c>, o banco do módulo nem o contrato (ou outra camada) de outro módulo.</summary>
    public static IReadOnlyList<string> ConnectorFolderViolations(IEnumerable<(string File, string Source)> files)
    {
        var problems = new List<string>();
        foreach (var (file, source) in files)
        {
            if (DbContextPattern().IsMatch(source) || source.Contains("IMarketplacesDb", StringComparison.Ordinal))
            {
                problems.Add(file + ": o conector não acessa o banco");
            }

            if (source.Contains("ISecretProtector", StringComparison.Ordinal))
            {
                problems.Add(file + ": o conector não lê segredo (o autenticador aplica a credencial)");
            }

            foreach (Match match in OtherModuleUsing().Matches(source))
            {
                if (match.Groups["module"].Value is not ("Marketplaces" or "BuildingBlocks" or "SharedKernel"))
                {
                    problems.Add(file + ": o conector não referencia o módulo " + match.Groups["module"].Value);
                }
            }
        }

        return problems;
    }

    /// <summary>Nome de canal fora da pasta do conector (e do catálogo de módulos, que não entra na varredura).</summary>
    public static IReadOnlyList<string> ChannelNameViolations(IEnumerable<(string File, string Source)> files)
    {
        var problems = new List<string>();
        foreach (var (file, source) in files)
        {
            var lineNumber = 0;
            foreach (var line in source.Split('\n'))
            {
                lineNumber++;
                if (PartnerNameRulesTests.Words(line).Any(w => ChannelHashes.Contains(Hash(w))))
                {
                    problems.Add(file + ":" + lineNumber);
                }
            }
        }

        return problems;
    }

    /// <summary>Contrato do conector: nenhum parâmetro <c>string</c> com cara de credencial e toda chamada que devolve resultado do conector recebe um <c>ChannelCall</c>.</summary>
    public static IReadOnlyList<string> ContractViolations(Type contract)
    {
        var problems = new List<string>();
        foreach (var method in contract.GetMethods(BindingFlags.Public | BindingFlags.Instance))
        {
            foreach (var parameter in method.GetParameters())
            {
                if (parameter.ParameterType == typeof(string) && SecretParameterHints.Any(h => parameter.Name!.Contains(h, StringComparison.OrdinalIgnoreCase)))
                {
                    problems.Add($"{contract.Name}.{method.Name}({parameter.Name}): o token não passa em texto; a chamada leva o IChannelAuthenticator");
                }
            }

            var returnsResult = method.ReturnType.IsGenericType && method.ReturnType.GetGenericArguments().Any(a => a.IsGenericType && a.Name.StartsWith("ConnectorResult", StringComparison.Ordinal));
            var takesCall = method.GetParameters().Any(p => p.ParameterType.Name == "ChannelCall");
            if (returnsResult && !takesCall && !UnauthenticatedCalls.Contains(method.Name))
            {
                problems.Add($"{contract.Name}.{method.Name}: toda chamada autenticada recebe um ChannelCall (com o autenticador)");
            }
        }

        return problems;
    }

    /// <summary>Tabela do catálogo da plataforma (<c>catalog.*</c>) fora do módulo de plataforma: <c>ToTable(..., "catalog")</c>, esquema padrão ou SQL cru nas tabelas de canal.</summary>
    public static IReadOnlyList<string> CatalogTableViolations(IEnumerable<(string File, string Source)> files) =>
        files.Where(f => CatalogTable().IsMatch(f.Source)).Select(f => f.File + ": tabela de catálogo da plataforma só no módulo de plataforma").ToList();


    /// <summary>
    /// Quem chama o conector (MKT-00d1 CA 22): só a pasta do conector, o executor da fila (<c>SyncRunner</c> e os <c>*Executor</c> de cada tipo de pedido, registrados pela
    /// história dona) e o fluxo de autorização. Tela, endpoint, consumidor de evento e módulo de fora não citam o conector nem o registro: tudo passa pela fila.
    /// </summary>
    public static IReadOnlyList<string> DirectConnectorUseViolations(IEnumerable<(string File, string Source)> files) =>
        files.Where(f => ConnectorUse().IsMatch(f.Source) && !IsConnectorCaller(f.File))
            .Select(f => f.File + ": só o executor da fila e o fluxo de autorização chamam o conector; o resto enfileira um pedido (ISyncQueue)").ToList();

    private static bool IsConnectorCaller(string file)
    {
        var name = Path.GetFileName(file);
        var path = file.Replace('\\', '/');
        // Só vale dentro do módulo: arquivo de outro módulo com o mesmo nome (SyncRunner.cs, *Executor.cs, *Authorization*) não ganha a exceção.
        if (!path.Contains("src/Modules/Marketplaces/", StringComparison.Ordinal))
        {
            return false;
        }

        // AppMissedNoticesFile (MKT-01b2): pelo caminho completo, como o TokenStoreFile; outro arquivo com o mesmo nome não ganha a exceção.
        return path.Contains("/Connectors/", StringComparison.Ordinal) || name is "SyncRunner.cs" or "QueueContracts.cs" or "MarketplacesInfrastructure.cs"
            || path.EndsWith(AppMissedNoticesFile, StringComparison.Ordinal) || path.EndsWith(ChannelCategoryRefreshFile, StringComparison.Ordinal)
            || name.EndsWith("Executor.cs", StringComparison.Ordinal) || name.Contains("Authorization", StringComparison.Ordinal) || path.Contains("/Authorization/", StringComparison.Ordinal);
    }

    /// <summary>
    /// O Resultado do canal só lê e não calcula margem de venda (MKT-00n CA 4 e 20, A-8): o serviço e as contas dele não leem linha de venda nem custo unitário, não
    /// gravam (nada de <c>SaveChangesAsync</c>, <c>ExecuteUpdate</c> ou <c>ExecuteDelete</c>), não multiplicam custo por quantidade e não citam contrato de escrita de outro
    /// módulo (pedido pago fora, título, estoque, preço).
    /// </summary>
    public static IReadOnlyList<string> ChannelResultViolations(IEnumerable<(string File, string Source)> files)
    {
        string[] forbidden = ["UnitCost", "SaleLines", "Quantity *", "* l.Quantity", "SaveChangesAsync", "ExecuteUpdate", "ExecuteDelete", "IExternallyPaidOrders",
            "IChannelReceivables", "IStockMovements", "IReceivable", "IPriceList", "IPricing"];
        return files.SelectMany(f => forbidden.Where(w => f.Source.Contains(w, StringComparison.Ordinal))
            .Select(w => f.File + ": o Resultado do canal só lê a margem pelo contrato do Vendas e não grava (" + w + ")")).ToList();
    }

    [GeneratedRegex(@"\bIMarketplaceConnector\b|\bConnectorRegistry\b")]
    private static partial Regex ConnectorUse();

    [GeneratedRegex(@"DbContext\b|\bDbSet<")]
    private static partial Regex DbContextPattern();

    [GeneratedRegex(@"using\s+BemAqui\.(?<module>[A-Za-z]+)\.[A-Za-z.]+\s*;")]
    private static partial Regex OtherModuleUsing();

    [GeneratedRegex(@"ToTable\([^)]*""catalog""\s*[,)]|HasDefaultSchema\(""catalog""\)|catalog\.marketplace_")]
    private static partial Regex CatalogTable();
}
