using BemAqui.SharedKernel;

namespace BemAqui.Configurator.Contracts;

/// <summary>
/// Revisão do configurador liberada (CFG-01b CA 28), no outbox na mesma transação; <c>DefinitionHash</c> é o hash fixado na liberação. Sem consumidor
/// por ora: é o rastro para o relatório "obras por revisão" das próximas histórias.
/// </summary>
public sealed record ConfiguratorRevisionReleased(Guid ConfiguratorId, Guid RevisionId, int Revision, string DefinitionHash) : IIntegrationEvent;
