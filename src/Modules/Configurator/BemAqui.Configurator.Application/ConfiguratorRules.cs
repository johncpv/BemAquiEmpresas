using BemAqui.SharedKernel;

namespace BemAqui.Configurator.Application;

/// <summary>Erros e textos do cadastro do configurador (PT-BR, códigos estáveis para o front).</summary>
public static class ConfiguratorRules
{
    public const string CodeIndex = "ux_configurators_code";
    public const string ReleasedIndex = "ux_configurator_revisions_released";
    public const string DraftIndex = "ux_configurator_revisions_draft";
    public const string RevisionIndex = "ux_configurator_revisions_number";
    public const string TableKeyIndex = "ux_configurator_tables_key";
    public const string EngineCheckIndex = "ux_engine_checks_revision_version";
    public const string EngineCheckStateIndex = "ux_engine_check_state_single";

    public const string DefaultNotice =
        "Resultado calculado pelas regras cadastradas pela empresa, como sugestão para validação técnica. Não substitui o projeto, a responsabilidade técnica nem a ART.";

    public static Error NotFound() => Error.NotFound("configurator_not_found", "Configurador não encontrado.");

    public static Error NotDraft() => Error.Conflict("revision_not_draft", "A revisão liberada não muda. Para mudar, use \"Revisar\".");

    public static Error Stale() => Error.Conflict("concurrency_conflict", "Outra pessoa alterou o configurador desde que você abriu. Veja o que mudou ou recarregue.");

    public static Error CodeExists() => Error.Conflict("configurator_code_exists", "Já existe um configurador com este código.");

    public static Error Invalid(string field, string message) =>
        Error.Validation("validation", message, new Dictionary<string, string[]> { [field] = [message] });
}

/// <summary>Limite de taxa do "Salvar rascunho" (CA 36, revisão A-3): por tenant, usuário e rota; o padrão é de 20 por minuto.</summary>
public sealed class ConfiguratorSaveOptions
{
    public const string Section = "Configurator:Save";

    public int PermitPerMinute { get; set; } = 20;
}

/// <summary>Limite de taxa do "Simular" (CFG-02b CA 26): por tenant e usuário; o padrão é de 30 por minuto.</summary>
public sealed class ConfiguratorSimulateOptions
{
    public const string Section = "Configurator:Simulate";

    public int PermitPerMinute { get; set; } = 30;
}

/// <summary>Limite de taxa da análise da fórmula em edição (CFG-02d CA 2): por tenant e usuário; o padrão é de 120 por minuto (o editor pede com pausa entre as teclas).</summary>
public sealed class ConfiguratorAnalyzeOptions
{
    public const string Section = "Configurator:Analyze";

    public int PermitPerMinute { get; set; } = 120;
}

/// <summary>Limite de taxa da prévia e da importação (CFG-02e CA 10): por tenant e usuário; o padrão é de 10 por minuto.</summary>
public sealed class ConfiguratorImportOptions
{
    public const string Section = "Configurator:Import";

    public int PermitPerMinute { get; set; } = 10;

    /// <summary>Cota por minuto do tenant inteiro, somada à de cada usuário (revisão M-2): vários usuários não multiplicam o custo da conferência.</summary>
    public int PermitPerMinutePerTenant { get; set; } = 60;

    /// <summary>Quanto quem chega espera a vez da conferência do tenant antes de receber 429 <c>import_busy</c> (revisão I-2).</summary>
    public TimeSpan WaitTimeout { get; set; } = TimeSpan.FromSeconds(1);
}

/// <summary>Limite de taxa da exportação (CFG-02e, revisão M-3): por tenant e usuário; o padrão é de 20 por hora.</summary>
public sealed class ConfiguratorExportOptions
{
    public const string Section = "Configurator:Export";

    public int PermitPerHour { get; set; } = 20;
}
