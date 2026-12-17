using BemAqui.Platform.Application.Demo;

namespace BemAqui.DemoScripts;

/// <summary>
/// Trava do ramo com a limpeza das órfãs (16/12/2026): quem consegue a trava do banco é o único rodando no ramo (ela cai com a conexão quando o processo morre
/// ou a operação termina), então toda execução do ramo ainda "em andamento" é de um processo que não existe mais (job abortado pelo Hangfire, API reiniciada
/// no deploy) e vira falha "interrompida". Duas execuções ao mesmo tempo continuam recusadas: a segunda não consegue a trava.
/// </summary>
internal static class DemoBranchLockExtensions
{
    public static async Task<IAsyncDisposable?> AcquireAsync(this IDemoBranchLock locks, IDemoCatalog catalog, string branch, TimeProvider clock,
        CancellationToken cancellationToken)
    {
        var held = await locks.TryAcquireAsync(branch, cancellationToken);
        if (held is null)
        {
            return null;
        }

        try
        {
            await catalog.CloseOrphanRunsAsync(branch, clock.GetUtcNow(), cancellationToken);
            return held;
        }
        catch
        {
            await held.DisposeAsync();
            throw;
        }
    }
}
