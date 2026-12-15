using System.Reflection;
using BemAqui.BuildingBlocks.Messaging;
using BemAqui.Host;
using BemAqui.SharedKernel;
using FluentAssertions;

namespace BemAqui.Architecture.Tests;

/// <summary>
/// Todo evento de integração publicado precisa estar no <see cref="IntegrationEventRegistry"/> do Host; senão o OutboxProcessor responde
/// "Tipo de evento não registrado" e a mensagem vai à dead-letter depois de MaxAttempts. Evento sem consumidor entra com <c>AddEvent</c>.
/// </summary>
public class IntegrationEventRegistrationTests
{
    [Fact]
    public void Todo_evento_de_integracao_esta_registrado_no_Host()
    {
        var registry = new IntegrationEventRegistry();
        HostEvents.Register(registry);

        var missing = LoadBemAquiAssemblies(typeof(HostEvents).Assembly)
            .SelectMany(SafeTypes)
            .Where(t => t is { IsClass: true, IsAbstract: false } && typeof(IIntegrationEvent).IsAssignableFrom(t))
            .Where(t => !registry.TryGet(IntegrationEventRegistry.NameOf(t), out _))
            .Select(t => t.FullName)
            .Order()
            .ToList();

        missing.Should().BeEmpty("evento publicado sem registro vai à dead-letter; registre com .AddEvent<T>() em HostEvents.cs");
    }

    private static IEnumerable<Type> SafeTypes(Assembly assembly)
    {
        try
        {
            return assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException ex)
        {
            return ex.Types.Where(t => t is not null)!;
        }
    }

    private static List<Assembly> LoadBemAquiAssemblies(Assembly root)
    {
        var seen = new Dictionary<string, Assembly>(StringComparer.Ordinal);
        var queue = new Queue<Assembly>();
        queue.Enqueue(root);
        while (queue.Count > 0)
        {
            var assembly = queue.Dequeue();
            if (assembly.GetName().Name is not { } name || !name.StartsWith("BemAqui.", StringComparison.Ordinal) || !seen.TryAdd(name, assembly))
            {
                continue;
            }

            foreach (var reference in assembly.GetReferencedAssemblies().Where(r => r.Name!.StartsWith("BemAqui.", StringComparison.Ordinal)))
            {
                queue.Enqueue(Assembly.Load(reference));
            }
        }

        return [.. seen.Values];
    }
}
