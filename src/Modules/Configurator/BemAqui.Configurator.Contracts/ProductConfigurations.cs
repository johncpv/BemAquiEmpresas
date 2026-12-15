using System.Text.Json;
using BemAqui.SharedKernel;

namespace BemAqui.Configurator.Contracts;

/// <summary>
/// Memorial de cálculo validado (CFG-03a CA 25), no outbox na mesma transação. Sem consumidor nesta história; o Comercial (CFG-03b) só marca o item quando o
/// hash difere do aplicado. Nada de custo ou preço muda sozinho.
/// </summary>
public sealed record ConfigurationValidated(
    Guid ConfigurationId, Guid RootId, string Number, int Revision, string ValidatedHash, Guid? QuoteItemId, Guid? ProjectId, Guid? ProjectItemId) : IIntegrationEvent;

/// <summary>
/// Revisão do memorial validada (CFG-04b CA 3), no outbox na mesma transação, quando a validação substitui uma revisão anterior da mesma raiz. <c>CommercialChanged</c> é
/// a marca "muda o que foi vendido" da revisão. O Comercial avisa o gerente do projeto e a Engenharia avisa quem tem BOM liberada da revisão anterior; nenhum consumidor
/// muda contrato, aditivo ou BOM.
/// </summary>
public sealed record ConfigurationRevised(
    Guid RootId, Guid ConfigurationId, Guid PreviousId, bool CommercialChanged, Guid? ProjectId, Guid? ProjectItemId, string Number = "", int Revision = 0) : IIntegrationEvent;

/// <summary>De onde o memorial nasce, para quem grava pelo contrato.</summary>
public enum ConfigurationSource
{
    Quote,
    Project,
}

/// <summary>Linha do cálculo pelo contrato: item, quantidade na unidade de estoque e a pendência ("Depende da Engenharia" para o vendedor). Nunca custo.</summary>
public sealed record ConfigurationLineSummary(
    int Sequence, string? Group, Guid? ItemId, string? ItemCode, string? ItemName, decimal? Quantity, string? UnitCode, bool Pending, string? PendingReason, decimal ScrapPct = 0m);

/// <summary>
/// Problema do cálculo para quem orça (CFG-03b): <c>blocked</c> = "Não pode seguir" (o que mudar), <c>alert</c> = alerta que deixa seguir,
/// <c>pending</c> = "Depende da Engenharia" (o motivo). Texto de tela, sem explicação do cálculo.
/// </summary>
public sealed record ConfigurationProblem(string Kind, string Message);

/// <summary>Linha da especificação (rótulo, valor em texto, unidade e se é estimativa).</summary>
public sealed record ConfigurationSpecSummary(string Label, string Value, string? Unit, bool Estimated);

/// <summary>
/// Resultado de um cálculo ou de um memorial gravado, como os outros módulos o leem: produto, especificação, problemas, situação e as linhas. Nunca a
/// explicação, os cálculos intermediários nem as constantes técnicas (S-1), nem custo (o Configurador não o conhece).
/// </summary>
public sealed record ConfigurationSummary(
    Guid? ConfigurationId,
    Guid? RootId,
    string? Number,
    int Revision,
    string Status,
    Guid ConfiguratorId,
    int ConfiguratorRevision,
    Guid? ProductItemId,
    string? ProductCode,
    bool HasPending,
    bool Blocked,
    IReadOnlyList<string> Problems,
    IReadOnlyList<ConfigurationSpecSummary> Specification,
    IReadOnlyList<ConfigurationLineSummary> Lines,
    string ResultHash,
    string? ValidatedHash,
    string? ProductName = null,
    string? ProductReason = null,
    IReadOnlyList<ConfigurationProblem>? Issues = null,
    string? ContentHash = null);

/// <summary>
/// A situação do memorial de um item do orçamento (para a trava do Comercial). Os campos da primeira parte são os da revisão vigente (a validada, ou a
/// revisão 0 enquanto nada foi validado); <c>Latest*</c> é a revisão mais nova que não foi cancelada (a que o "Aplicar ao item" grava, que pode ser uma
/// sugestão seguinte à validada). <c>ContentHash</c> é o hash do conteúdo (respostas, linhas finais e ajustes) calculado agora: igual ao
/// <c>validated_hash</c> quando validado, e é o que o item guarda para saber se o memorial mudou depois de aplicado.
/// </summary>
public sealed record ConfigurationGate(
    Guid RootId,
    string Number,
    int Revision,
    string Status,
    bool IsValidated,
    string ResultHash,
    string? ValidatedHash,
    bool ValidationRequested,
    string? ValidatedByName = null,
    string? ContentHash = null,
    int LatestRevision = 0,
    string LatestStatus = "",
    string? LatestResultHash = null,
    string? LatestContentHash = null,
    bool LatestHasPending = false,
    bool LatestProductPending = false,
    bool LatestValidationRequested = false,
    string? LatestValidatedByName = null,
    Guid? ConfiguratorId = null);

/// <summary>
/// A especificação de uma revisão do memorial para os documentos (CFG-03d): só rótulo, valor, unidade e "estimado" (já sem explicação, constante nem id de regra;
/// pendência de cálculo sai como "A definir pela Engenharia"), a situação, quem validou e o aviso de responsabilidade do configurador (texto do tenant). Nunca
/// custo, fórmula nem lista de materiais.
/// </summary>
public sealed record ConfigurationSpecification(
    Guid RootId,
    string Number,
    int Revision,
    int ConfiguratorRevision,
    string Status,
    string ResultHash,
    string? ValidatedHash,
    IReadOnlyList<ConfigurationSpecSummary> Lines,
    string? ValidatedByName,
    DateTimeOffset? ValidatedAt,
    string? ProfessionalRegister,
    string ResponsibilityNotice);

/// <summary>O memorial aplicado a um item do orçamento: raiz e revisão gravadas no item.</summary>
public sealed record QuoteItemMemorial(Guid QuoteItemId, Guid RootId, int Revision);

/// <summary>Pergunta do configurador como o orçamento a mostra (só o que o formulário precisa; nunca regra, constante ou tabela).</summary>
public sealed record ConfigurationQuestion(
    string Key, string Label, string Kind, string? Unit, bool Required, decimal? Min, decimal? Max, IReadOnlyList<ConfigurationOption> Options, string? DefaultValue,
    string? Group, bool AnsweredByEngineering, string? HelpText);

public sealed record ConfigurationOption(string Value, string Label);

/// <summary>
/// Linha do memorial validado para a BOM da OS (CFG-04a): item, quantidade por unidade do produto na unidade de estoque (já somada por item, M-3), unidade,
/// perda % e, na linha de ajuste manual, o motivo escrito pelo responsável técnico. Nunca custo, regra, fórmula nem motivo do motor (S-1).
/// </summary>
public sealed record ValidatedMemorialLine(int Sequence, Guid ItemId, decimal Quantity, Guid? UnitId, decimal ScrapPct, bool IsAdjusted, string? AdjustmentReason);

/// <summary>
/// O memorial validado vigente de um item do projeto (CFG-04a): a revisão exata, o hash assinado, quem validou e quando, o produto recomendado, a marca
/// "muda o que foi vendido" (CA 13) e as linhas finais (sem as excluídas).
/// </summary>
public sealed record ValidatedMemorial(
    Guid ConfigurationId,
    Guid RootId,
    string Number,
    int Revision,
    string ValidatedHash,
    DateTimeOffset ValidatedAt,
    string? ValidatedByName,
    Guid? ProductItemId,
    bool CommercialChanged,
    IReadOnlyList<ValidatedMemorialLine> Lines,
    IReadOnlyList<ValidatedMemorialCheck>? QualityChecks = null);

/// <summary>
/// Item de conferência da Qualidade tirado da especificação do memorial validado (CFG-04c): o texto "{rótulo}: {valor} {unidade}" (só isso, nunca custo ou preço) e
/// se difere do que foi vendido (memorial revisado depois do contrato: "aditivo pendente").
/// </summary>
public sealed record ValidatedMemorialCheck(string Text, bool DiffersFromContract);

/// <summary>Origem de uma BOM criada do memorial (CFG-04a CA 19): número, revisão, quem validou e quando.</summary>
public sealed record MemorialOrigin(Guid ConfigurationId, string Number, int Revision, string? ValidatedByName, DateTimeOffset? ValidatedAt);

/// <summary>O configurador que pode orçar (ativo e com revisão liberada).</summary>
public sealed record ConfiguratorOption(Guid Id, string Code, string Name);

/// <summary>As perguntas da revisão liberada vigente (as do Comercial e as da Engenharia, marcadas).</summary>
public sealed record ConfiguratorQuestions(Guid Id, string Code, string Name, int Revision, IReadOnlyList<ConfigurationQuestion> Questions);

/// <summary>
/// De quem é o item do orçamento de origem, para o Configurador recusar a mudança de memorial de orçamento que não está em rascunho (CFG-03b CA 22).
/// Implementado pelo Comercial; o Configurador só consome.
/// </summary>
public interface IQuoteItemOrigins
{
    /// <summary>Verdadeiro quando o item é de um orçamento em rascunho (ou não existe mais); falso quando o orçamento foi enviado, aprovado, perdido ou superado.</summary>
    Task<bool> AcceptsChangesAsync(Guid quoteItemId, CancellationToken cancellationToken = default);

    /// <summary>O orçamento do item, para o link de volta do aviso de memorial validado (CFG-03c); nulo quando o item não existe mais.</summary>
    Task<Guid?> QuoteIdAsync(Guid quoteItemId, CancellationToken cancellationToken = default);
}

/// <summary>
/// Porta do Comercial para o Configurador (CFG-03d): o memorial de origem projeto só nasce para um item de projeto que existe e pertence àquele projeto.
/// Implementado pelo Comercial; o Configurador só consome.
/// </summary>
public interface IProjectItemOrigins
{
    /// <summary>Verdadeiro quando o projeto existe, está ativo (nem encerrado nem cancelado) e o item do projeto é dele.</summary>
    Task<bool> ExistsAsync(Guid projectId, Guid projectItemId, CancellationToken cancellationToken = default);
}

/// <summary>
/// Contrato do memorial de cálculo (02-modelo-de-dados §4, CFG-03a). Com o módulo <c>configurator</c> não liberado no tenant, os de leitura respondem vazio
/// ou nulo e os de escrita recusam com <c>module_not_released</c> (A-8). Quem chama confere as próprias permissões (ex.: <c>quotes.edit</c>); toda escrita
/// que recebe <c>quoteItemId</c> confere a origem gravada no memorial, nunca o id de memorial que o chamador passa. Compartilha a transação de quem chama.
/// </summary>
public interface IProductConfigurations
{
    /// <summary>Calcula sem gravar, com a revisão liberada vigente. Respostas inválidas: 422 por chave; sem revisão liberada: 409 <c>configurator_not_released</c>.</summary>
    Task<Result<ConfigurationSummary>> CalculateAsync(Guid configuratorId, IReadOnlyDictionary<string, JsonElement> answers, CancellationToken cancellationToken = default);

    /// <summary>
    /// Recalcula no servidor e grava o memorial numerado em sugestão, com a origem. <see cref="ConfigurationSource.Quote"/> exige o item do orçamento;
    /// <see cref="ConfigurationSource.Project"/> exige o projeto e o item do projeto (CFG-03d), conferidos pela porta <see cref="IProjectItemOrigins"/> (o item tem
    /// de ser daquele projeto): senão, 422 no campo. Nenhum memorial nasce sem a origem que o acha de volta.
    /// </summary>
    Task<Result<ConfigurationSummary>> SaveAsync(
        Guid configuratorId, IReadOnlyDictionary<string, JsonElement> answers, ConfigurationSource source, Guid? quoteItemId, Guid? projectId = null, Guid? projectItemId = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// A revisão vigente do memorial (ou a pedida), só se a origem gravada for o <paramref name="quoteItemId"/> (A-8); senão, nulo. A origem é sempre
    /// exigida: memorial salvo no próprio módulo (sem item) não sai pelo contrato. A leitura pelo item do projeto é <see cref="GetForProjectItemAsync"/>.
    /// </summary>
    Task<ConfigurationSummary?> GetAsync(Guid rootId, Guid quoteItemId, int? revision = null, CancellationToken cancellationToken = default);

    /// <summary>Por item do orçamento: a situação do memorial vigente gravado para aquele item (a origem é a gravada no memorial).</summary>
    Task<IReadOnlyDictionary<Guid, ConfigurationGate>> ForQuoteItemsAsync(IReadOnlyCollection<Guid> quoteItemIds, CancellationToken cancellationToken = default);

    /// <summary>
    /// Em lote (tela do orçamento, M-5): o memorial aplicado de cada item (raiz e revisão gravadas no item), só se a origem gravada for aquele item. Os que
    /// não batem ficam de fora; módulo não liberado: vazio.
    /// </summary>
    Task<IReadOnlyDictionary<Guid, ConfigurationSummary>> AppliedForQuoteItemsAsync(IReadOnlyCollection<QuoteItemMemorial> wanted, CancellationToken cancellationToken = default);

    /// <summary>
    /// Cancela o memorial em sugestão do item (item removido ou orçamento perdido). Memorial de outro item: 404; validado: 409; mudado por outra pessoa entre
    /// a leitura e a gravação: 409 <c>concurrency_conflict</c>.
    /// </summary>
    Task<Result> CancelAsync(Guid rootId, Guid quoteItemId, string reason, CancellationToken cancellationToken = default);

    /// <summary>
    /// "Aplicar ao item" (CFG-03b CA 12): recalcula no servidor e grava. Sem memorial no item (<paramref name="rootId"/> nulo), nasce um; com o memorial em
    /// sugestão da raiz, o mesmo é recalculado (com ajustes manuais, só com <paramref name="discardAdjustments"/>: 409 <c>adjustments_will_be_discarded</c>);
    /// com o validado vigente, nasce a revisão seguinte da mesma raiz. A raiz tem de ser a gravada para aquele item (senão 404).
    /// </summary>
    Task<Result<ConfigurationSummary>> ApplyToQuoteItemAsync(
        Guid configuratorId, IReadOnlyDictionary<string, JsonElement> answers, Guid quoteItemId, Guid? rootId, bool discardAdjustments, CancellationToken cancellationToken = default);

    /// <summary>Os configuradores ativos com revisão liberada (vazio com o módulo não liberado).</summary>
    Task<IReadOnlyList<ConfiguratorOption>> ConfiguratorsAsync(CancellationToken cancellationToken = default);

    /// <summary>As perguntas da revisão liberada vigente. Módulo não liberado: <c>module_not_released</c>; sem revisão liberada: 409 <c>configurator_not_released</c>.</summary>
    Task<Result<ConfiguratorQuestions>> QuestionsAsync(Guid configuratorId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Cópia do orçamento (COM-01b): clona o memorial do item de origem como novo (número e raiz novos, mesmas respostas, em sugestão), com o item novo como
    /// origem. Devolve o memorial novo. Item de origem sem memorial: 404.
    /// </summary>
    Task<Result<ConfigurationSummary>> CloneAsync(Guid rootId, Guid fromQuoteItemId, Guid toQuoteItemId, CancellationToken cancellationToken = default);

    /// <summary>Revisão do orçamento (COM-02): a origem de todas as revisões da raiz passa do item antigo para o item da revisão corrente.</summary>
    Task<Result> RebindQuoteItemAsync(Guid rootId, Guid fromQuoteItemId, Guid toQuoteItemId, CancellationToken cancellationToken = default);

    /// <summary>"Pedir validação" do item: marcação do memorial em sugestão (sem notificação). Memorial de outro item: 404.</summary>
    Task<Result> RequestValidationAsync(Guid rootId, Guid quoteItemId, CancellationToken cancellationToken = default);

    /// <summary>A revisão vigente (ou a pedida) do memorial de origem projeto, só se a origem gravada for aquele item do projeto (CFG-03d); senão, nulo.</summary>
    Task<ConfigurationSummary?> GetForProjectItemAsync(Guid rootId, Guid projectItemId, int? revision = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// Em lote (PDF do orçamento e snapshot do contrato, CFG-03d): a especificação da revisão aplicada de cada item, só se a origem gravada for aquele item.
    /// Os que não batem ficam de fora; módulo não liberado: vazio (quem chama usa a cópia que guardou no item).
    /// </summary>
    Task<IReadOnlyDictionary<Guid, ConfigurationSpecification>> SpecificationsAsync(IReadOnlyCollection<QuoteItemMemorial> wanted, CancellationToken cancellationToken = default);

    /// <summary>A especificação de uma revisão do memorial do item do orçamento (a origem gravada tem de ser o item); nulo quando não bate ou o módulo não está liberado.</summary>
    Task<ConfigurationSpecification?> SpecificationAsync(Guid rootId, Guid quoteItemId, int revision, CancellationToken cancellationToken = default);

    /// <summary>
    /// Aprovação do orçamento (CFG-03d CA 14 e 15): grava o projeto e o item do projeto no memorial. Compartilha a transação do chamador e não grava: o Comercial
    /// acabou de criar o projeto e confere os ids. O memorial da raiz tem de ter <paramref name="quoteItemId"/> como origem gravada (senão 422, e a aprovação
    /// desfaz); já vinculado ao mesmo par é idempotente; a outro projeto, 409. Módulo não liberado: <c>module_not_released</c>.
    /// </summary>
    Task<Result> AttachProjectAsync(Guid rootId, Guid quoteItemId, Guid projectId, Guid projectItemId, CancellationToken cancellationToken = default);

    /// <summary>
    /// CFG-04a (A-4, A-12): o memorial validado vigente ligado ao item do projeto, achado pelo <c>project_item_id</c> gravado no memorial (nunca por id que
    /// o chamador escolha). Só leitura, para a Engenharia criar a BOM da OS; o id do item vem da própria OS. Sem memorial validado vigente ou com o módulo
    /// não liberado: nulo ("sem memorial"). Quem chama confere as próprias permissões.
    /// </summary>
    Task<ValidatedMemorial?> ValidatedForProjectItemAsync(Guid projectItemId, CancellationToken cancellationToken = default);

    /// <summary>Em lote (detalhe e PDF da BOM, CFG-04a CA 19): número, revisão, quem validou e quando de cada revisão pedida. Módulo não liberado: vazio.</summary>
    Task<IReadOnlyDictionary<Guid, MemorialOrigin>> OriginsAsync(IReadOnlyCollection<Guid> configurationIds, CancellationToken cancellationToken = default);
}
