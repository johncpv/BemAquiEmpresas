using BemAqui.BuildingBlocks.Jobs;
using FluentAssertions;

namespace BemAqui.BuildingBlocks.Tests;

/// <summary>
/// 16/12/2026: a geração do ramo supermercado (~2,5 h) foi entregue de novo pelo Hangfire após 30 min (InvisibilityTimeout fixo), a primeira execução foi
/// abortada e a segunda bateu na trava do ramo. Com o timeout deslizante, o servidor vivo renova o job em execução; servidor morto devolve o job à fila em 30 min.
/// </summary>
public sealed class JobsStorageOptionsTests
{
    [Fact]
    public void Storage_usa_timeout_deslizante_e_devolve_job_de_servidor_morto_em_30_min()
    {
        var options = JobsServiceCollectionExtensions.StorageOptions(new JobsOptions { QueuePollSeconds = 2 });

        options.UseSlidingInvisibilityTimeout.Should().BeTrue();
        options.InvisibilityTimeout.Should().Be(TimeSpan.FromMinutes(30));
        options.QueuePollInterval.Should().Be(TimeSpan.FromSeconds(2));
        options.SchemaName.Should().Be(JobsServiceCollectionExtensions.Schema);
    }
}
