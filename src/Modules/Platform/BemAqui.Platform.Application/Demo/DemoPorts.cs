namespace BemAqui.Platform.Application.Demo;

/// <summary>
/// Cópia de banco inteiro para os ambientes de demonstração (DEMO-03, ADR 0063 §3): a única operação fora dos casos de uso, permitida pelo PO para o
/// modelo e a volta diária. Só entre bancos de tenants de demonstração; quem confere é o motor (DemoScripts) antes de chamar, e a implementação recusa banco que não é de demonstração.
/// </summary>
public interface IDemoDatabaseAdmin
{
    /// <summary>
    /// Recria <paramref name="target"/> como cópia de <paramref name="template"/> (<c>CREATE DATABASE … TEMPLATE</c>): derruba as conexões dos dois, apaga o
    /// alvo, copia, passa a posse dos objetos copiados para o dono do alvo e fecha o banco para o PUBLIC.
    /// </summary>
    Task CloneAsync(DemoDatabase template, DemoDatabase target, CancellationToken cancellationToken);

    /// <summary>Guarda uma cópia do banco (<c>&lt;banco&gt;_antes</c>, substituída a cada vez) antes de recarregar o laboratório (CA 14).</summary>
    Task KeepCopyAsync(DemoDatabase database, CancellationToken cancellationToken);

    /// <summary>Apaga o banco e o role de um modelo que vai ser refeito do zero (CA 8). Só <c>tenant_modelo_*</c>.</summary>
    Task DropModelAsync(DemoDatabase database, CancellationToken cancellationToken);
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
