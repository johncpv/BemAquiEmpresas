namespace BemAqui.Platform.Application.Demo;

/// <summary>
/// Cópia de banco inteiro para os ambientes de demonstração (DEMO-03, ADR 0063 §3): a única operação fora dos casos de uso, permitida pelo PO para o
/// modelo e a volta diária. Só entre bancos de tenants de demonstração; quem confere é o motor (DemoScripts) antes de chamar, e a implementação recusa banco que não é de demonstração.
/// </summary>
public interface IDemoDatabaseAdmin
{
    /// <summary>
    /// Há a connection string do role <c>bemaqui_demo_admin</c> (<c>ConnectionStrings:DemoAdmin</c>, B1). Sem ela a demonstração não roda: motor, volta diária
    /// e ações respondem erro antes de tocar em qualquer banco.
    /// </summary>
    bool IsConfigured { get; }

    /// <summary>
    /// Troca <paramref name="target"/> por uma cópia de <paramref name="template"/> sem apagar antes (M2): copia para <c>&lt;alvo&gt;_novo</c>
    /// (<c>CREATE DATABASE … TEMPLATE</c>), passa a posse dos objetos copiados para o dono do alvo e só então troca os nomes. O banco atual vira
    /// <c>&lt;alvo&gt;_antes</c> quando <paramref name="keepPrevious"/> (laboratório, CA 14: a cópia anterior é substituída) ou <c>&lt;alvo&gt;_velho</c>,
    /// apagado no fim (vitrine). Falhou antes da troca, o alvo continua intacto.
    /// </summary>
    Task CloneAsync(DemoDatabase template, DemoDatabase target, bool keepPrevious, CancellationToken cancellationToken);

    /// <summary>
    /// Apaga os bancos de um modelo que vai ser refeito do zero (CA 8). Só <c>tenant_modelo_*</c>. O role fica: o provisionamento de novo só alinha a senha
    /// dele, e o <c>bemaqui_demo_admin</c> não tem CREATEROLE.
    /// </summary>
    Task DropModelAsync(DemoDatabase database, CancellationToken cancellationToken);
}

/// <summary>
/// Trava por ramo (M1): gerar, avançar, restaurar e recarregar nunca rodam ao mesmo tempo no mesmo ramo. <c>pg_try_advisory_lock</c> segurado numa conexão
/// aberta durante a operação. Não é reentrante: o motor pega a trava nas entradas públicas e as etapas internas (avançar que refaz o modelo, madrugada que
/// avança e restaura) rodam com ela já segura.
/// </summary>
public interface IDemoBranchLock
{
    /// <summary>A trava do ramo, ou null se outra operação está com ela.</summary>
    Task<IAsyncDisposable?> TryAcquireAsync(string branch, CancellationToken cancellationToken);
}

/// <summary>Banco e role dono, como estão na connection string do tenant no catálogo.</summary>
public sealed record DemoDatabase(string Name, string Owner);

/// <summary>Catálogo visto pelo motor de demonstração (DEMO-03): só lê e grava tenants de demonstração; o resto devolve null.</summary>
public interface IDemoCatalog
{
    /// <summary>Tenant de demonstração pela chave; null se não existe ou não é de demonstração (konebras, empresa de teste: null).</summary>
    Task<Domain.Tenant?> FindDemoAsync(string key, CancellationToken cancellationToken);

    /// <summary>Tenant de demonstração pelo id (jobs recebem o tenantId); null se não é de demonstração.</summary>
    Task<Domain.Tenant?> FindDemoAsync(Guid tenantId, CancellationToken cancellationToken);

    /// <summary>Os tenants de demonstração (para a tela e para a madrugada), por ramo e papel.</summary>
    Task<IReadOnlyList<Domain.Tenant>> DemoTenantsAsync(CancellationToken cancellationToken);

    /// <summary>Banco e dono do tenant de demonstração, lidos da connection string protegida.</summary>
    DemoDatabase DatabaseOf(Domain.Tenant tenant);

    Task<Domain.DemoModel?> ModelAsync(Guid tenantId, CancellationToken cancellationToken);

    void Add(Domain.DemoModel model);

    /// <summary>Tira do catálogo um tenant-modelo que vai ser refeito do zero (CA 8). Só papel <c>Model</c>; vitrine e laboratório, nunca.</summary>
    void RemoveModel(Domain.Tenant model);

    void Add(Domain.DemoRun run);

    Task<IReadOnlyList<Domain.DemoRun>> RecentRunsAsync(int take, CancellationToken cancellationToken);

    /// <summary>A última execução de um tipo no tenant (o laboratório não recarrega de novo sobre uma recarga que falhou, M2).</summary>
    Task<Domain.DemoRun?> LastRunAsync(Guid tenantId, Domain.DemoRunKind kind, CancellationToken cancellationToken);

    /// <summary>
    /// Há execução em andamento em algum tenant do ramo (M1: a ação responde 409). Conta só as com sinal de vida (etapa, ou o início) depois de
    /// <paramref name="since"/>, para uma execução que morreu com o processo não travar o ramo (a trava do banco cai junto com a conexão).
    /// </summary>
    Task<bool> BranchBusyAsync(string branch, DateTimeOffset since, CancellationToken cancellationToken);

    /// <summary>
    /// Marca como falha "interrompida" toda execução do ramo ainda em andamento. Só com a trava do ramo segura (aí nenhuma delas tem processo vivo).
    /// Devolve quantas fechou.
    /// </summary>
    Task<int> CloseOrphanRunsAsync(string branch, DateTimeOffset now, CancellationToken cancellationToken);

    Task<IReadOnlyList<Domain.DemoModel>> ModelsAsync(CancellationToken cancellationToken);

    Task SaveAsync(CancellationToken cancellationToken);
}

/// <summary>
/// Ações manuais da Plataforma nos ambientes de demonstração (DEMO-03 CA 14 e 15; pedido do PO de 15/12/2026): só enfileiram o job do motor (implementado
/// em <c>BemAqui.DemoScripts</c>). A tela confirma pela chave digitada; o endpoint grava a auditoria.
/// </summary>
public interface IDemoActions
{
    /// <summary>"Restaurar a vitrine agora": só tenant de papel vitrine.</summary>
    Task<SharedKernel.Result> RestoreShowcaseAsync(string key, string confirmation, string requestedBy, CancellationToken cancellationToken);

    /// <summary>"Recarregar do modelo" (D10): só tenant de papel laboratório; guarda antes a cópia do banco.</summary>
    Task<SharedKernel.Result> ReloadLabAsync(string key, string confirmation, string requestedBy, CancellationToken cancellationToken);
}
