using System.Diagnostics;
using BemAqui.BuildingBlocks.Security;
using BemAqui.BuildingBlocks.Tenancy;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace BemAqui.Integration.Tests;

/// <summary>
/// Grafo de dependências do Host (ADR 0009, adendo de 13/12/2026). De 09/12 a 13/12 o CI travou até o limite de 6 h por um ciclo que
/// o contêiner não detecta, porque passa por um registro de fábrica: <c>ISyncQueue</c> (fábrica) → <c>SyncKindCatalog</c> → executores →
/// <c>FetchOrderExecutor</c> → <c>ChannelOrderCancellation</c> → <c>ISyncQueue</c>. A regra: dependência que fecharia um ciclo é
/// resolvida na hora do uso (<c>IServiceProvider</c>), e este teste pega quem esquecer.
/// <para>
/// Como funciona: copia os registros reais do Host (depois de toda a composição) para um contêiner à parte, em que cada registro passa
/// por um guarda. O guarda guarda a pilha de resolução da thread; registro que reaparece na própria pilha é ciclo, e o teste falha na
/// hora com a cadeia, sem recursão (que derrubaria o processo com StackOverflow) nem trava. Cada serviço é resolvido num escopo próprio,
/// já com tenant e HttpContext, numa thread dedicada com tempo limite: trava sem ciclo (sync-over-async numa fábrica) falha com o nome.
/// </para>
/// <para>
/// O que fica de fora, e por quê:
/// <list type="bullet">
/// <item>Genéricos abertos (<c>ILogger&lt;&gt;</c>, <c>IOptions&lt;&gt;</c>...): só existem fechados, e os fechados em uso entram pelos
/// construtores dos serviços que os pedem.</item>
/// <item>Instâncias prontas (<c>AddSingleton(objeto)</c>): não resolvem nada, não podem fechar ciclo.</item>
/// <item>Serviço só do framework (tipo e implementação fora dos assemblies <c>BemAqui.*</c>, ex.: <c>AuthorizationPolicyCache</c>, que lê os
/// endpoints do Host original e travou no CI por disputa com ele) não é alvo direto: um ciclo nosso aparece ao resolver o nosso serviço, e o
/// guarda continua valendo para o framework no meio da cadeia.</item>
/// <item>Serviço que lança exceção ao ser criado fora de um request de verdade (cabeçalho, usuário autenticado, banco do tenant
/// existente): a falha é anotada na saída do teste e não reprova. O tenant e o HttpContext de mentira existem para que o máximo
/// de serviços chegue ao fim da cadeia, onde um ciclo apareceria.</item>
/// </list>
/// </para>
/// </summary>
[Collection(PostgresTestGroup.Name)]
public class DependencyGraphTests(PostgresFixture postgres)
{
    private static readonly TimeSpan PerServiceTimeout = TimeSpan.FromSeconds(30);

    [Fact]
    public async Task Todo_servico_registrado_resolve_num_escopo_sem_ciclo_nem_trava()
    {
        var (host, descriptors) = await HostRegistrationsAsync("di_grafo");
        await using var hostLifetime = host; // vivo até o fim: IHost e afins apontam para o Host original
        var guard = new ResolutionGuard();
        IServiceCollection services = new ServiceCollection();
        foreach (var descriptor in descriptors)
        {
            services.Add(guard.Wrap(descriptor));
        }

        var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = false, ValidateOnBuild = false });
        var tenant = FakeTenant(provider);
        var targets = descriptors
            .Where(d => !d.ServiceType.IsGenericTypeDefinition && IsOurs(d))
            .Select(d => (d.ServiceType, Key: d.IsKeyedService ? d.ServiceKey : null, d.IsKeyedService))
            .Distinct()
            .ToList();

        var failures = new List<string>();
        var skipped = new List<string>();
        var watch = Stopwatch.StartNew();
        foreach (var (serviceType, key, keyed) in targets)
        {
            var name = Name(serviceType) + (keyed ? $" [chave {key}]" : string.Empty);
            var outcome = await ResolveAsync(provider, tenant, guard, serviceType, key, keyed);
            if (outcome.Failure is not null)
            {
                failures.Add($"{name}: {outcome.Failure}");
                if (outcome.TimedOut)
                {
                    break; // a thread presa pode segurar a trava de um singleton: o resto viraria trava em cascata
                }
            }
            else if (outcome.Skipped is not null)
            {
                skipped.Add($"{name}: {outcome.Skipped}");
            }
        }

        failures.AddRange(guard.Cycles.Where(c => !failures.Any(f => f.Contains(c, StringComparison.Ordinal))).Select(c => "ciclo (exceção engolida no caminho): " + c));
        Log($"{targets.Count} serviços em {watch.Elapsed.TotalSeconds:0.0} s; {skipped.Count} não montam fora de um request (não reprovam):");
        foreach (var line in skipped)
        {
            Log("  " + line);
        }

        _ = Task.Run(() => provider.DisposeAsync().AsTask()); // singleton de mentira não pode segurar o teste no descarte

        failures.Should().BeEmpty("dependência circular via fábrica trava a resolução: resolva na hora do uso (IServiceProvider)");
    }

    [Fact]
    public async Task Grafo_passa_na_validacao_da_subida_em_Development()
    {
        // Program.cs liga ValidateOnBuild e ValidateScopes em Development: dependência ausente, ciclo por construtor e serviço com
        // escopo dentro de singleton derrubam a subida. Aqui a mesma validação roda sobre os registros reais, para o CI pegar antes.
        var (host, descriptors) = await HostRegistrationsAsync("di_valida");
        await using var hostLifetime = host;
        IServiceCollection services = new ServiceCollection();
        foreach (var descriptor in descriptors)
        {
            services.Add(descriptor);
        }

        var watch = Stopwatch.StartNew();
        var build = () => services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        var provider = build.Should().NotThrow().Subject;
        Log($"ValidateOnBuild + ValidateScopes: {descriptors.Count} registros validados em {watch.ElapsedMilliseconds} ms.");
        _ = Task.Run(() => provider.DisposeAsync().AsTask());
    }

    private async Task<(IAsyncDisposable Host, List<ServiceDescriptor> Descriptors)> HostRegistrationsAsync(string prefix)
    {
        List<ServiceDescriptor>? captured = null;
        var db = await postgres.CreateDatabaseAsync(prefix);
        var factory = HostSmokeTests.Factory(db).WithWebHostBuilder(b => b.ConfigureTestServices(s => captured = [.. s]));
        _ = factory.Services; // compõe o Host de verdade (todos os módulos e os ajustes de teste)
        return (factory, captured!);
    }

    private static ResolvedTenant FakeTenant(IServiceProvider provider)
    {
        var id = Guid.CreateVersion7();
        using var scope = provider.CreateScope();
        var cipher = scope.ServiceProvider.GetRequiredService<ISecretProtector>().Protect(
            SecretScope.ForTenant(id), SecretKind.TenantConnection, new BemAqui.SharedKernel.Secret("Host=127.0.0.1;Port=1;Database=di_grafo;Username=x;Password=x"));
        return new ResolvedTenant(new TenantInfo(id, "di-grafo", TenantStatus.Active), "Grafo DI", null, "di-grafo.localhost", cipher) { Kind = BemAqui.SharedKernel.TenantKind.Live };
    }

    private static async Task<Outcome> ResolveAsync(ServiceProvider provider, ResolvedTenant tenant, ResolutionGuard guard, Type serviceType, object? key, bool keyed)
    {
        var done = new TaskCompletionSource<Outcome>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            guard.Begin();
            try
            {
                using var scope = provider.CreateScope();
                var sp = scope.ServiceProvider;
                sp.GetRequiredService<TenantContextHolder>().Set(tenant);
                if (sp.GetService<IHttpContextAccessor>() is { } accessor)
                {
                    accessor.HttpContext = new DefaultHttpContext { RequestServices = sp };
                }

                var enumerable = typeof(IEnumerable<>).MakeGenericType(serviceType);
                _ = keyed ? sp.GetKeyedServices(serviceType, key).ToList() : sp.GetService(enumerable);
                done.TrySetResult(Outcome.Ok);
            }
            catch (Exception ex)
            {
                done.TrySetResult(ResolutionGuard.CycleIn(ex) is { } cycle ? Outcome.Fail(cycle) : Outcome.Skip(Innermost(ex)));
            }
        }, maxStackSize: 4 * 1024 * 1024) { IsBackground = true, Name = "di-grafo" };
        thread.Start();

        try
        {
            return await done.Task.WaitAsync(PerServiceTimeout);
        }
        catch (TimeoutException)
        {
            return Outcome.Hang($"travou por mais de {PerServiceTimeout.TotalSeconds:0} s; pilha de resolução: {guard.LiveChain()}");
        }
    }

    private static bool IsOurs(ServiceDescriptor d)
    {
        var implementation = d.IsKeyedService ? d.KeyedImplementationType : d.ImplementationType;
        return IsOurs(d.ServiceType) || (implementation is not null && IsOurs(implementation)) || IsFactoryOurs(d);
    }

    private static bool IsOurs(Type type) => type.Assembly.GetName().Name?.StartsWith("BemAqui", StringComparison.Ordinal) == true;

    // Registro por fábrica escrito no nosso código (lambda num assembly BemAqui.*), mesmo para tipo do framework.
    private static bool IsFactoryOurs(ServiceDescriptor d) =>
        (d.IsKeyedService ? d.KeyedImplementationFactory?.Method : d.ImplementationFactory?.Method)?.DeclaringType is { } declaring && IsOurs(declaring);

    private static string Innermost(Exception ex)
    {
        while (ex.InnerException is not null)
        {
            ex = ex.InnerException;
        }

        var message = ex.Message.ReplaceLineEndings(" ");
        return $"{ex.GetType().Name}: {(message.Length > 160 ? message[..160] + "…" : message)}";
    }

    internal static string Name(Type type) =>
        type.IsGenericType && type.Name.Contains('`', StringComparison.Ordinal) ? $"{type.Name[..type.Name.IndexOf('`', StringComparison.Ordinal)]}<{string.Join(", ", type.GetGenericArguments().Select(Name))}>" : type.Name;

    private static void Log(string text) => TestContext.Current.TestOutputHelper?.WriteLine(text);

    private sealed record Outcome(string? Failure, string? Skipped, bool TimedOut)
    {
        public static readonly Outcome Ok = new(null, null, false);

        public static Outcome Fail(string reason) => new(reason, null, false);

        public static Outcome Hang(string reason) => new(reason, null, true);

        public static Outcome Skip(string reason) => new(null, reason, false);
    }
}

/// <summary>
/// Envolve cada registro numa fábrica que empilha o registro durante a criação. Registro que reaparece na pilha da própria thread é
/// ciclo: lança <see cref="DependencyCycleException"/> com a cadeia, antes de recursar.
/// </summary>
internal sealed class ResolutionGuard
{
    private const int MaxDepth = 200;

    [ThreadStatic]
    private static List<ServiceDescriptor>? _stack;

    private readonly Lock _gate = new();
    private List<ServiceDescriptor>? _live;

    public List<string> Cycles { get; } = [];

    public void Begin()
    {
        _stack = [];
        lock (_gate)
        {
            _live = _stack;
        }
    }

    public string LiveChain()
    {
        lock (_gate)
        {
            return _live is null ? "(vazia)" : Chain(_live.ToList(), null);
        }
    }

    public static string? CycleIn(Exception? ex)
    {
        for (; ex is not null; ex = ex.InnerException)
        {
            if (ex is DependencyCycleException cycle)
            {
                return cycle.Message;
            }

            if (ex is AggregateException aggregate && aggregate.InnerExceptions.Select(CycleIn).FirstOrDefault(c => c is not null) is { } inner)
            {
                return inner;
            }
        }

        return null;
    }

    public ServiceDescriptor Wrap(ServiceDescriptor d)
    {
        if (d.ServiceType.IsGenericTypeDefinition)
        {
            return d;
        }

        if (d.IsKeyedService)
        {
            if (d.KeyedImplementationInstance is not null)
            {
                return d;
            }

            var keyedFactory = d.KeyedImplementationFactory;
            var keyedType = d.KeyedImplementationType;
            return new ServiceDescriptor(d.ServiceType, d.ServiceKey,
                (sp, key) => Enter(d, () => keyedFactory is not null ? keyedFactory(sp, key)
                    : key is null ? ActivatorUtilities.CreateInstance(sp, keyedType!) : ActivatorUtilities.CreateInstance(sp, keyedType!, key)), d.Lifetime);
        }

        if (d.ImplementationInstance is not null)
        {
            return d;
        }

        var factory = d.ImplementationFactory;
        var type = d.ImplementationType;
        return new ServiceDescriptor(d.ServiceType, sp => Enter(d, () => factory is not null ? factory(sp) : ActivatorUtilities.CreateInstance(sp, type!)), d.Lifetime);
    }

    private object Enter(ServiceDescriptor descriptor, Func<object> create)
    {
        var stack = _stack ??= [];
        if (stack.Contains(descriptor) || stack.Count >= MaxDepth)
        {
            var chain = Chain(stack, descriptor);
            lock (_gate)
            {
                Cycles.Add(chain);
            }

            throw new DependencyCycleException(chain);
        }

        stack.Add(descriptor);
        try
        {
            return create();
        }
        finally
        {
            stack.RemoveAt(stack.Count - 1);
        }
    }

    private static string Chain(List<ServiceDescriptor> stack, ServiceDescriptor? closing)
    {
        var nodes = stack.Select(Node);
        return string.Join(" → ", closing is null ? nodes : nodes.Append(Node(closing)));
    }

    private static string Node(ServiceDescriptor d)
    {
        var implementation = d.IsKeyedService ? d.KeyedImplementationType : d.ImplementationType;
        var factory = (d.IsKeyedService ? (object?)d.KeyedImplementationFactory : d.ImplementationFactory) is not null;
        var name = DependencyGraphTests.Name(d.ServiceType);
        return implementation is not null && implementation != d.ServiceType ? $"{name} ({DependencyGraphTests.Name(implementation)})"
            : factory ? $"{name} (fábrica)" : name;
    }
}

internal sealed class DependencyCycleException(string chain) : InvalidOperationException("dependência circular: " + chain);
