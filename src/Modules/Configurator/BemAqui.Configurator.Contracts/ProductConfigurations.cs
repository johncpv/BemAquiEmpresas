using System.Text.Json;
using BemAqui.SharedKernel;

namespace BemAqui.Configurator.Contracts;

/// <summary>
/// Memorial de cálculo validado (CFG-03a CA 25), no outbox na mesma transação. Sem consumidor nesta história; o Comercial (CFG-03b) só marca o item quando o
/// hash difere do aplicado. Nada de custo ou preço muda sozinho.
/// </summary>
public sealed record ConfigurationValidated(
    Guid ConfigurationId, Guid RootId, string Number, int Revision, string ValidatedHash, Guid? QuoteItemId, Guid? ProjectId, Guid? ProjectItemId) : IIntegrationEvent;

/// <summary>De onde o memorial nasce, para quem grava pelo contrato.</summary>
public enum ConfigurationSource
{
    Quote,
    Project,
}

/// <summary>Linha do cálculo pelo contrato: item, quantidade na unidade de estoque e a pendência ("Depende da Engenharia" para o vendedor). Nunca custo.</summary>
public sealed record ConfigurationLineSummary(int Sequence, string? Group, Guid? ItemId, string? ItemCode, string? ItemName, decimal? Quantity, string? UnitCode, bool Pending, string? PendingReason);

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
    string? ValidatedHash);

/// <summary>A situação do memorial de um item do orçamento (para a trava do Comercial): a revisão vigente, os hashes e se está validado.</summary>
public sealed record ConfigurationGate(Guid RootId, string Number, int Revision, string Status, bool IsValidated, string ResultHash, string? ValidatedHash, bool ValidationRequested);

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
    /// Recalcula no servidor e grava o memorial numerado em sugestão, com a origem e o item do orçamento (obrigatório). A origem <see cref="ConfigurationSource.Project"/>
    /// é recusada (422 no campo <c>source</c>) até a CFG-03d trazer o id do projeto: nenhum memorial nasce sem a origem que o acha de volta.
    /// </summary>
    Task<Result<ConfigurationSummary>> SaveAsync(
        Guid configuratorId, IReadOnlyDictionary<string, JsonElement> answers, ConfigurationSource source, Guid? quoteItemId, CancellationToken cancellationToken = default);

    /// <summary>
    /// A revisão vigente do memorial (ou a pedida), só se a origem gravada for o <paramref name="quoteItemId"/> (A-8); senão, nulo. A origem é sempre
    /// exigida: memorial salvo no próprio módulo (sem item) não sai pelo contrato. A leitura pelo projeto entra com a CFG-03d.
    /// </summary>
    Task<ConfigurationSummary?> GetAsync(Guid rootId, Guid quoteItemId, int? revision = null, CancellationToken cancellationToken = default);

    /// <summary>Por item do orçamento: a situação do memorial vigente gravado para aquele item (a origem é a gravada no memorial).</summary>
    Task<IReadOnlyDictionary<Guid, ConfigurationGate>> ForQuoteItemsAsync(IReadOnlyCollection<Guid> quoteItemIds, CancellationToken cancellationToken = default);

    /// <summary>
    /// Cancela o memorial em sugestão do item (item removido ou orçamento perdido). Memorial de outro item: 404; validado: 409; mudado por outra pessoa entre
    /// a leitura e a gravação: 409 <c>concurrency_conflict</c>.
    /// </summary>
    Task<Result> CancelAsync(Guid rootId, Guid quoteItemId, string reason, CancellationToken cancellationToken = default);
}
