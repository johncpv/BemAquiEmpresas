using System.Runtime.CompilerServices;

namespace BemAqui.Integration.Tests;

/// <summary>
/// Os testes de integração sobem vários hosts no mesmo processo, e cada host bloqueia threads na partida (migração, catálogo, Hangfire, mapa de
/// rotas com mais de mil endpoints). Com o mínimo padrão (um por núcleo), o pool só injeta uma thread nova a cada meio segundo: várias partidas
/// juntas esgotavam o pool e o primeiro request de um teste ficava parado por mais de 100 s (o timeout do HttpClient). Com o mínimo alto, as
/// threads já existem quando faltam, e o travamento não acontece.
/// </summary>
internal static class ThreadPoolSetup
{
    [ModuleInitializer]
    internal static void Init()
    {
        ThreadPool.GetMinThreads(out var worker, out var io);
        ThreadPool.SetMinThreads(Math.Max(worker, 256), Math.Max(io, 256));
    }
}
