using System.Text.Json.Serialization;
using BemAqui.Configurator.Domain.Engine;
using BemAqui.SharedKernel;

namespace BemAqui.Configurator.Domain.Memorials;

/// <summary>Situação do memorial de cálculo (02-modelo-de-dados §2.2): só <see cref="Suggested"/> muda; os outros três nunca mudam.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ConfigurationStatus>))]
public enum ConfigurationStatus
{
    /// <summary>"Sugestão a validar": calculado pelo motor, ainda sem responsável técnico.</summary>
    Suggested,

    Validated,

    /// <summary>Validado que perdeu a vez para a revisão seguinte do mesmo memorial, validada.</summary>
    Superseded,

    Cancelled,
}

/// <summary>De onde o memorial nasceu: item de orçamento (CFG-03b), projeto (CFG-03d) ou "Salvar memorial" na tela do módulo.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ConfigurationOrigin>))]
public enum ConfigurationOrigin
{
    Quote,
    Project,
    Standalone,
}

/// <summary>Linha que veio das regras do configurador ou incluída à mão (com motivo).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<LineSource>))]
public enum LineSource
{
    Rule,
    Manual,
}

/// <summary>Resposta gravada: a chave da pergunta, o tipo e o valor em texto invariável (número com ponto, opção, <c>true</c>/<c>false</c>).</summary>
public sealed record AnswerDoc(string Key, InputKind Kind, string Value);

/// <summary>
/// Memorial de cálculo (<c>configurator.configurations</c>, CFG-03a): o resultado gravado do motor para uma obra, com as respostas, o produto, a especificação, a
/// lista (em <see cref="ConfigurationLine"/>), as verificações e as pendências. <see cref="RootId"/> é a identidade em todas as revisões (A-4); o número
/// <c>CFG-AAAA-NNNN</c> é um por raiz. O cabeçalho é auditado (antes e depois); os documentos derivados do cálculo (valores, especificação, explicação) ficam
/// fora da auditoria, que guarda o <c>result_hash</c>. Toda gravação de linha sobe a versão do cabeçalho (S-3).
/// </summary>
[DocumentName("O memorial de cálculo")]
public sealed class Configuration : Entity, IAuditable, IConcurrencyVersioned
{
    public const int ReasonMax = 200;
    public const int NotesMax = 500;
    public const int RegisterMax = 40;

    public Guid RootId { get; init; }

    public string Number { get; init; } = string.Empty;

    public int Revision { get; init; }

    /// <summary>
    /// A revisão que vale (uma por raiz). Na revisão 0 é ela mesma; "Revisar memorial" cria a seguinte fora de vigor, e o validado anterior continua valendo
    /// até a nova ser validada, quando ela passa a vigente e o anterior vira <see cref="ConfigurationStatus.Superseded"/>.
    /// </summary>
    public bool IsCurrent { get; set; } = true;

    public Guid ConfiguratorId { get; init; }

    /// <summary>A revisão liberada do configurador usada no cálculo; recalcular troca pela liberada vigente.</summary>
    public Guid ConfiguratorRevisionId { get; private set; }

    public int ConfiguratorRevision { get; private set; }

    /// <summary>O <c>definition_hash</c> da revisão usada: entra no <see cref="ValidatedHash"/>.</summary>
    public string DefinitionHash { get; private set; } = string.Empty;

    public int EngineVersion { get; private set; }

    public ConfigurationStatus Status { get; private set; } = ConfigurationStatus.Suggested;

    public ConfigurationOrigin Origin { get; init; }

    /// <summary>Item do orçamento de origem (sem FK: é de outro módulo). O Configurador confere a origem gravada, nunca o id que o chamador passa (A-8).</summary>
    public Guid? QuoteItemId { get; set; }

    /// <summary>Revisão do orçamento (COM-02): a origem passa para o item da revisão corrente (o item antigo é de um orçamento superado).</summary>
    public void RebindQuoteItem(Guid quoteItemId) => QuoteItemId = quoteItemId;

    public Guid? ProjectId { get; set; }

    public Guid? ProjectItemId { get; set; }

    /// <summary>As respostas usadas no cálculo, ordenadas pela chave.</summary>
    public List<AnswerDoc> Inputs { get; private set; } = [];

    /// <summary>Perguntas da Engenharia que ficaram no valor inicial ("Estimado", S-7).</summary>
    public List<string> EstimatedKeys { get; private set; } = [];

    /// <summary>Todos os cálculos com valor e unidade (JSON). Só sai do servidor para quem tem <c>configurator.view</c> (S-1).</summary>
    [NotAudited]
    public string Values { get; private set; } = "[]";

    /// <summary>A especificação (perguntas e cálculos marcados), em JSON.</summary>
    [NotAudited]
    public string Specification { get; private set; } = "[]";

    /// <summary>O "Por quê?" de cada resultado (JSON). Só sai do servidor para quem tem <c>configurator.view</c> (S-1).</summary>
    [NotAudited]
    public string Explanation { get; private set; } = "{}";

    /// <summary>Pendências que não são de linha nem do produto: cálculo sem valor e verificação que não pôde ser avaliada (JSON).</summary>
    [NotAudited]
    public string Notes { get; private set; } = "[]";

    /// <summary>Quantas das <see cref="Notes"/> impedem validar.</summary>
    public int NotePendingCount { get; private set; }

    public Guid? ProductItemId { get; private set; }

    /// <summary>Pendência do produto vinda do motor ("Fora das regras" / "Valor não cadastrado"); some quando a Engenharia define o produto.</summary>
    public PendingKind ProductPending { get; private set; }

    public string? ProductReason { get; private set; }

    /// <summary>Motivo de "Definir produto" (E-6): preenchido, o produto foi "Definido pela Engenharia".</summary>
    public string? ProductDefinedReason { get; private set; }

    public bool UsesUnvalidated { get; private set; }

    /// <summary>Rótulos das constantes técnicas "A validar" usadas no cálculo (só para quem tem <c>configurator.view</c>).</summary>
    [NotAudited]
    public List<string> UnvalidatedConstants { get; private set; } = [];

    public bool HasPending { get; private set; }

    /// <summary>Alguma verificação de gravidade "Bloqueia" não passou (S-8: não existe "Validar mesmo assim").</summary>
    public bool Blocked { get; private set; }

    public int LineCount { get; private set; }

    public int AdjustmentCount { get; private set; }

    public string ResultHash { get; private set; } = string.Empty;

    /// <summary>Hash do que foi assinado: respostas, linhas finais, ajustes, produto e <see cref="DefinitionHash"/> (S-3).</summary>
    public string? ValidatedHash { get; private set; }

    public DateTimeOffset? ValidationRequestedAt { get; private set; }

    public Guid? ValidationRequestedBy { get; private set; }

    public DateTimeOffset CalculatedAt { get; private set; }

    public Guid? CalculatedBy { get; private set; }

    public DateTimeOffset? ValidatedAt { get; private set; }

    public Guid? ValidatedBy { get; private set; }

    public string? ValidationNotes { get; private set; }

    /// <summary>
    /// Registro profissional copiado do cadastro de quem validou (S-6); dado pessoal do validador, exportado ao titular (M6) e mantido no memorial mesmo depois
    /// da anonimização do usuário (exercício regular de direito: o memorial é documento técnico assinado).
    /// </summary>
    [PersonalData]
    public string? ResponsibleRegister { get; private set; }

    public DateTimeOffset? CancelledAt { get; private set; }

    public Guid? CancelledBy { get; private set; }

    public string? CancelReason { get; private set; }

    /// <summary>A revisão anterior do mesmo memorial (em "Revisar").</summary>
    public Guid? ParentConfigurationId { get; init; }

    public DateTimeOffset CreatedAt { get; init; }

    public Guid? CreatedBy { get; init; }

    public DateTimeOffset UpdatedAt { get; private set; }

    public Guid? UpdatedBy { get; private set; }

    public uint Version { get; set; }

    /// <summary>
    /// CFG-04a CA 13 (S-5): a revisão de memorial já vinculado a projeto mudou resposta de pergunta "muda o que foi vendido" em relação à revisão de onde
    /// nasceu. Só marca: o contrato não muda e o aditivo é da CFG-04b.
    /// </summary>
    public bool CommercialChanged { get; set; }

    public bool IsSuggested => Status == ConfigurationStatus.Suggested;

    /// <summary>Grava o resultado de um cálculo no cabeçalho (salvar, recalcular, revisar). Desfaz "Definir produto"; as linhas são trocadas por quem chama.</summary>
    public void ApplyCalculation(MemorialCalculation calculation, DateTimeOffset at, Guid? by)
    {
        ArgumentNullException.ThrowIfNull(calculation);
        EnsureSuggested();
        ConfiguratorRevisionId = calculation.ConfiguratorRevisionId;
        ConfiguratorRevision = calculation.ConfiguratorRevision;
        DefinitionHash = calculation.DefinitionHash;
        EngineVersion = calculation.EngineVersion;
        Inputs = calculation.Inputs.OrderBy(i => i.Key, StringComparer.Ordinal).ToList();
        EstimatedKeys = calculation.EstimatedKeys.Order(StringComparer.Ordinal).ToList();
        Values = calculation.Values;
        Specification = calculation.Specification;
        Explanation = calculation.Explanation;
        Notes = calculation.Notes;
        NotePendingCount = calculation.NotePendingCount;
        ProductItemId = calculation.ProductItemId;
        ProductPending = calculation.ProductItemId is null && calculation.ProductPending == PendingKind.None ? PendingKind.Consult : calculation.ProductPending;
        ProductReason = Trim(calculation.ProductReason, ReasonMax);
        ProductDefinedReason = null;
        UsesUnvalidated = calculation.UnvalidatedConstants.Count > 0;
        UnvalidatedConstants = [.. calculation.UnvalidatedConstants];
        Blocked = calculation.Blocked;
        ResultHash = calculation.ResultHash;
        CalculatedAt = at;
        CalculatedBy = by;
        // CFG-03c CA 4: o pedido era de um cálculo que mudou; quem valida não espera mais por ele.
        ValidationRequestedAt = null;
        ValidationRequestedBy = null;
        Touch(at, by);
    }

    /// <summary>Recontagem depois de mudar linhas ou produto: pendência, quantidade de linhas e de ajustes.</summary>
    public void Recount(IEnumerable<ConfigurationLine> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        var list = lines.ToList();
        var active = list.Where(l => !l.IsRemoved).ToList();
        LineCount = active.Count;
        AdjustmentCount = list.Count(l => l.IsAdjusted) + (ProductDefinedReason is null ? 0 : 1);
        HasPending = ProductItemId is null || NotePendingCount > 0 || active.Any(l => l.Pending != PendingKind.None);
    }

    /// <summary>Sobe a versão do cabeçalho (o <c>xmin</c> muda porque a linha é regravada), também quando só as linhas mudaram (S-3).</summary>
    public void Touch(DateTimeOffset at, Guid? by)
    {
        UpdatedAt = at;
        UpdatedBy = by;
    }

    /// <summary>"Pedir validação" (E-5): marcação com quem e quando; pedir de novo só atualiza a data. Não muda a situação.</summary>
    public void RequestValidation(DateTimeOffset at, Guid? by)
    {
        EnsureSuggested();
        ValidationRequestedAt = at;
        ValidationRequestedBy = by;
        Touch(at, by);
    }

    /// <summary>"Definir produto" (E-6): só quando o motor não resolveu o produto; o motivo fica no cabeçalho e na auditoria.</summary>
    public void DefineProduct(Guid itemId, string reason, DateTimeOffset at, Guid? by)
    {
        EnsureSuggested();
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        ProductItemId = itemId;
        ProductPending = PendingKind.None;
        ProductDefinedReason = reason;
        Touch(at, by);
    }

    /// <summary>
    /// Validação: quem, quando, a observação, o registro profissional copiado e o hash do que foi assinado. A revisão validada passa a ser a vigente
    /// (o validado anterior da mesma raiz é substituído antes, na mesma transação).
    /// </summary>
    public void Validate(string validatedHash, string? notes, string? register, DateTimeOffset at, Guid? by)
    {
        EnsureSuggested();
        ArgumentException.ThrowIfNullOrWhiteSpace(validatedHash);
        Status = ConfigurationStatus.Validated;
        IsCurrent = true;
        ValidatedHash = validatedHash;
        ValidationNotes = notes;
        ResponsibleRegister = Trim(register, RegisterMax);
        ValidatedAt = at;
        ValidatedBy = by;
        Touch(at, by);
    }

    /// <summary>O validado perde a vez para a revisão seguinte validada (na mesma transação).</summary>
    public void Supersede(DateTimeOffset at, Guid? by)
    {
        if (Status != ConfigurationStatus.Validated)
        {
            throw new InvalidOperationException("Só o memorial validado é substituído.");
        }

        Status = ConfigurationStatus.Superseded;
        IsCurrent = false;
        Touch(at, by);
    }

    public void Cancel(string reason, DateTimeOffset at, Guid? by)
    {
        EnsureSuggested();
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        Status = ConfigurationStatus.Cancelled;
        CancelReason = reason;
        CancelledAt = at;
        CancelledBy = by;
        // CFG-03c CA 4: memorial cancelado não espera validação.
        ValidationRequestedAt = null;
        ValidationRequestedBy = null;
        Touch(at, by);
    }

    /// <summary>
    /// A revisão seguinte ("Revisar memorial"): mesma raiz e número, em sugestão, sem os ajustes; o cálculo é aplicado por quem chama.
    /// <paramref name="revision"/> é a próxima da raiz (a maior existente + 1, contando as canceladas), para uma revisão cancelada não travar a seguinte.
    /// </summary>
    public Configuration Revise(int revision, DateTimeOffset at, Guid? by)
    {
        if (Status != ConfigurationStatus.Validated)
        {
            throw new InvalidOperationException("Só o memorial validado é revisado.");
        }

        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(revision, Revision);
        return new Configuration
        {
            RootId = RootId,
            Number = Number,
            Revision = revision,
            ConfiguratorId = ConfiguratorId,
            Origin = Origin,
            QuoteItemId = QuoteItemId,
            ProjectId = ProjectId,
            ProjectItemId = ProjectItemId,
            ParentConfigurationId = Id,
            IsCurrent = false,
            CreatedAt = at,
            CreatedBy = by,
            CalculatedAt = at,
            CalculatedBy = by,
            UpdatedAt = at,
            UpdatedBy = by,
        };
    }

    private void EnsureSuggested()
    {
        if (!IsSuggested)
        {
            throw new InvalidOperationException("Só o memorial em sugestão muda.");
        }
    }

    internal static string? Trim(string? text, int max)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var trimmed = text.Trim();
        return trimmed.Length > max ? trimmed[..max] : trimmed;
    }
}

/// <summary>
/// Linha da lista de materiais do memorial (<c>configurator.configuration_lines</c>). A quantidade está na unidade de estoque; <see cref="RuleIds"/> são as
/// regras de origem (mais de uma quando somaram no mesmo item, M-3). Ajuste manual guarda o item e a quantidade originais do motor e o motivo; a exclusão
/// é marcada (<see cref="IsRemoved"/>), para o "Calculado 12 → Excluído" e o hash da validação. Não é auditada por entidade: só o ajuste e a validação
/// registram a linha (A-5).
/// </summary>
public sealed class ConfigurationLine : Entity
{
    public Guid ConfigurationId { get; init; }

    public int Sequence { get; set; }

    public string? GroupName { get; init; }

    public Guid? ItemId { get; private set; }

    public decimal? Quantity { get; private set; }

    public Guid? UnitId { get; private set; }

    public decimal ScrapPct { get; init; }

    public LineSource Source { get; init; }

    public List<Guid> RuleIds { get; init; } = [];

    public PendingKind Pending { get; private set; }

    public string? PendingCode { get; init; }

    public string? PendingReason { get; init; }

    /// <summary>Motivo do ajuste manual (até 200). Preenchido, a linha é "Ajuste manual".</summary>
    public string? OverrideReason { get; private set; }

    public Guid? OriginalItemId { get; private set; }

    public decimal? OriginalQuantity { get; private set; }

    /// <summary>A pendência que o ajuste resolveu (para o "Calculado: Fora das regras → Ajustado").</summary>
    public PendingKind OriginalPending { get; private set; }

    public bool IsRemoved { get; private set; }

    public bool IsAdjusted => OverrideReason is not null;

    /// <summary>Linha do motor, como o cálculo a entregou.</summary>
    public static ConfigurationLine FromRule(Guid configurationId, MaterialLine line, string? reason) => new()
    {
        ConfigurationId = configurationId,
        Sequence = line.Sequence,
        GroupName = Configuration.Trim(line.Group, 80),
        ItemId = line.ItemId,
        Quantity = line.Quantity,
        UnitId = line.UnitId,
        ScrapPct = line.ScrapPct,
        Source = LineSource.Rule,
        RuleIds = [.. line.RuleIds],
        Pending = line.Pending,
        PendingCode = Configuration.Trim(line.PendingCode, 60),
        PendingReason = Configuration.Trim(reason, Configuration.ReasonMax),
    };

    /// <summary>"Incluir linha": item, quantidade e motivo; nasce como ajuste manual.</summary>
    public static ConfigurationLine Manual(Guid configurationId, int sequence, string? group, Guid itemId, decimal quantity, Guid unitId, string reason) => new()
    {
        ConfigurationId = configurationId,
        Sequence = sequence,
        GroupName = group,
        ItemId = itemId,
        Quantity = quantity,
        UnitId = unitId,
        Source = LineSource.Manual,
        Pending = PendingKind.None,
        OverrideReason = reason,
    };

    /// <summary>Troca de item e/ou quantidade com motivo. Guarda o original do motor só no primeiro ajuste; resolve a pendência da linha (CA 18).</summary>
    public void Adjust(Guid itemId, decimal quantity, Guid unitId, string reason)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        if (quantity <= 0m)
        {
            throw new ArgumentOutOfRangeException(nameof(quantity), "A quantidade do ajuste é positiva.");
        }

        KeepOriginal();
        ItemId = itemId;
        Quantity = quantity;
        UnitId = unitId;
        Pending = PendingKind.None;
        IsRemoved = false;
        OverrideReason = reason;
    }

    /// <summary>Exclui a linha com motivo (fica marcada; a pendência dela deixa de contar).</summary>
    public void Remove(string reason)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        KeepOriginal();
        IsRemoved = true;
        OverrideReason = reason;
    }

    private void KeepOriginal()
    {
        if (OverrideReason is null && Source == LineSource.Rule)
        {
            OriginalItemId = ItemId;
            OriginalQuantity = Quantity;
            OriginalPending = Pending;
        }
    }
}

/// <summary>Resultado de uma verificação no memorial (<c>configurator.configuration_checks</c>): o id estável da regra, a gravidade, a situação e a mensagem.</summary>
public sealed class ConfigurationCheck : Entity
{
    public Guid ConfigurationId { get; init; }

    public Guid CheckId { get; init; }

    public CheckSeverity Severity { get; init; }

    public CheckState State { get; init; }

    public string Label { get; init; } = string.Empty;

    public string? Message { get; init; }

    public bool Passed => State == CheckState.Passed;
}

/// <summary>
/// O que um cálculo entrega para gravar no memorial: a revisão usada, as respostas e as estimativas, os documentos derivados (já em JSON, montados pela
/// aplicação), o produto, as constantes "A validar" usadas, o bloqueio e o <c>result_hash</c>.
/// </summary>
public sealed record MemorialCalculation(
    Guid ConfiguratorRevisionId,
    int ConfiguratorRevision,
    string DefinitionHash,
    int EngineVersion,
    IReadOnlyList<AnswerDoc> Inputs,
    IReadOnlyList<string> EstimatedKeys,
    string Values,
    string Specification,
    string Explanation,
    string Notes,
    int NotePendingCount,
    Guid? ProductItemId,
    PendingKind ProductPending,
    string? ProductReason,
    IReadOnlyList<string> UnvalidatedConstants,
    bool Blocked,
    string ResultHash);
