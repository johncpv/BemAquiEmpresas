using System.Text.Json.Serialization;
using BemAqui.SharedKernel;

namespace BemAqui.Commercial.Contracts;

/// <summary>
/// Projeto visto pelos outros módulos (COM-04a CA 21): Finance (COM-04b), Production (COM-06, PRD-01). <c>PromisedDate</c> é a
/// data prometida ao cliente (PRD-01 CA 22: atraso da OS de fabricação); <c>SignedAt</c> é a assinatura do contrato (PLN-01a CA 2: ordem
/// da fila antes da PLN-02, depois da data prometida).
/// </summary>
public sealed record ProjectSummary(
    Guid Id, string Number, string Name, Guid PartyId, Guid ContractId, string Status, Guid? SiteAddressId, Guid? ManagerUserId = null, DateOnly? PromisedDate = null,
    DateOnly? SignedAt = null, string ExecutionKind = "Fabrication", ProjectCurrentStage? CurrentStage = null)
{
    /// <summary>Projeto de serviço (EXE-01a): sem fabricação nem instalação; fica fora da fila de produção.</summary>
    public bool IsService => ExecutionKind == "Service";
}

/// <summary>
/// Etapa atual do modelo no projeto de serviço (EXE-03a CA 8 e 9): letra, nome, posição e total. Separada da etapa do projeto (P · I · E · A · C,
/// que é o estado) e sem o responsável, para servir também à API v1 e ao PDF.
/// </summary>
public sealed record ProjectCurrentStage(string Code, string Name, int Sequence, int Total);

public interface IProjects
{
    Task<ProjectSummary?> FindAsync(Guid id, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<ProjectSummary>> FindManyAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken = default);

    /// <summary>Projetos abertos para os seletores (título a pagar e a receber), com busca por número ou nome.</summary>
    Task<IReadOnlyList<ProjectSummary>> SearchAsync(string? term, int limit = 20, CancellationToken cancellationToken = default);

    /// <summary>
    /// Projetos do cliente, do mais novo ao mais antigo, até 50 (INT-03 CA 19: a API monta o próprio DTO mínimo, sem custo, orçado, margem nem valor).
    /// </summary>
    Task<IReadOnlyList<ProjectSummary>> ListByPartyAsync(Guid partyId, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<ProjectSummary>>([]);

    /// <summary>Itens do projeto (COM-06: a OS de instalação cobre itens; PRD-01: tipo, implantação e roteiro decidem a OS de fabricação).</summary>
    Task<IReadOnlyList<ProjectItemInfo>> ItemsAsync(Guid projectId, CancellationToken cancellationToken = default);

    /// <summary>Itens do projeto por id (PRD-01 CA 5 e 15); os que não existem ficam fora.</summary>
    Task<IReadOnlyList<ProjectItemInfo>> FindItemsAsync(IReadOnlyCollection<Guid> projectItemIds, CancellationToken cancellationToken = default);

    /// <summary>
    /// Itens que podem gerar OS de fabricação (PRD-01 CA 5 e 6): equipamento ou componente fabricado, de projeto planejado ou em
    /// produção, com contrato ativo que não é de implantação. Quem chama tira os que já têm OS.
    /// </summary>
    Task<IReadOnlyList<ProjectItemInfo>> FabricationCandidatesAsync(Guid? projectId, int limit, CancellationToken cancellationToken = default);

    /// <summary>Orçado de uma natureza (COM-06: valor padrão da OS e "Orçado" na OP). O chamador confere <c>projects.view_cost</c>.</summary>
    Task<decimal?> BudgetedAsync(Guid projectId, CostType costType, CancellationToken cancellationToken = default);

    /// <summary>
    /// Fabricação do projeto para a conclusão da OS (PRD-06a1 CA 2, 10 e 11): situação, se foi fabricado pelas OS, as parcelas com gatilho
    /// "fabricação concluída" (lidas por <c>IReceivables.ForContractAsync</c>) e o motivo que impede o estorno da conclusão (parcela já
    /// recebida, projeto além de <c>Fabricated</c>), conferido de forma síncrona antes de gravar. Null se o projeto não existe. O chamador
    /// confere <c>finance.view</c> antes de mostrar valor e vencimento.
    /// </summary>
    Task<ProjectFabricationInfo?> FabricationAsync(Guid projectId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Projetos cuja data prevista o plano recalcula (PLN-01b CA 5 e 6): <c>Planned</c> e <c>InProgress</c>, com contrato não cancelado. A partir de
    /// <c>Fabricated</c> a previsão fica como estava e o risco passa a ser só da instalação.
    /// </summary>
    Task<IReadOnlyList<ProjectSummary>> PlanningCandidatesAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<ProjectSummary>>([]);

    /// <summary>Orçado de uma natureza para vários projetos de uma vez (PLN-01b CA 5, caso b: custo de instalação no orçamento); sem custo na tela.</summary>
    async Task<IReadOnlyDictionary<Guid, decimal>> BudgetedManyAsync(IReadOnlyCollection<Guid> projectIds, CostType costType, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(projectIds);
        var result = new Dictionary<Guid, decimal>();
        foreach (var id in projectIds)
        {
            if (await BudgetedAsync(id, costType, cancellationToken) is { } amount)
            {
                result[id] = amount;
            }
        }

        return result;
    }

    /// <summary>
    /// Previsão de entrega, folga e risco dos projetos pedidos (PLN-01b CA 11: o painel do dono na DSH-01b), lidos de
    /// <c>commercial.project_forecasts</c> e avaliados pela função única de risco.
    /// </summary>
    Task<IReadOnlyList<ProjectForecastSummary>> ForecastsAsync(IReadOnlyCollection<Guid> projectIds, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<ProjectForecastSummary>>([]);

    /// <summary>
    /// Carteira do painel do dono (DSH-01b CA 1 e 3), sem custo: os projetos em andamento (<c>Planned</c>, <c>InProgress</c>, <c>Fabricated</c>,
    /// <c>Installing</c>), os de contrato <c>Active</c> e os entregues desde <paramref name="deliveredSince"/>, com a receita contratada (contrato +
    /// aditivos aprovados), a previsão e o risco pela função única (PLN-01b). Sem os cancelados.
    /// </summary>
    Task<IReadOnlyList<ProjectPortfolioItem>> PortfolioAsync(DateOnly deliveredSince, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<ProjectPortfolioItem>>([]);

    /// <summary>
    /// Projetos nas situações pedidas (nomes de <c>ProjectStatus</c>; vazio = todas) e do cliente, para o resultado gerencial por projeto
    /// (DSH-01b CA 6), sem custo e sem nome do cliente (o chamador resolve só os da página).
    /// </summary>
    Task<IReadOnlyList<ProjectSummary>> ListAsync(IReadOnlyCollection<string> statuses, Guid? partyId, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<ProjectSummary>>([]);

    /// <summary>
    /// Projetos de serviço entregues sem aceite vigente (EXE-01b CA 16, pauta DSH-04), com o valor das parcelas ligadas ao aceite (contrato + aditivos
    /// aprovados; null sem parcela) e os dias corridos desde a entrega até <paramref name="today"/>. Vazio no tenant sem o recurso
    /// <c>projects.service_execution</c>. Sem dado de quem aceitou.
    /// </summary>
    Task<IReadOnlyList<ProjectAwaitingAcceptance>> AwaitingAcceptanceAsync(DateOnly today, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<ProjectAwaitingAcceptance>>([]);

    /// <summary>
    /// Etapas para a Minha pauta (EXE-03c CA 7), dos projetos de serviço abertos: prontas para começar, aguardando aprovação e atrasadas (fim previsto
    /// antes de <paramref name="today"/>, não concluídas). Vazio no tenant sem o recurso <c>projects.service_execution</c>.
    /// </summary>
    Task<IReadOnlyList<ProjectStageAgenda>> StageAgendaAsync(DateOnly today, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<ProjectStageAgenda>>([]);
}

/// <summary>Situação da etapa na pauta (EXE-03c CA 7).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<StageAgendaKind>))]
public enum StageAgendaKind
{
    Ready,
    AwaitingApproval,
    Late,
}

/// <summary>Etapa na Minha pauta (EXE-03c CA 7): projeto, letra, nome, responsável e o fim previsto. Atrasada vence pronta (não sai duas vezes).</summary>
public sealed record ProjectStageAgenda(
    Guid ProjectId, string ProjectNumber, string ProjectName, Guid StageId, string Code, string Name, StageAgendaKind Kind, Guid? ResponsibleUserId, DateOnly? PlannedEnd);

/// <summary>Projeto de serviço aguardando o aceite do cliente (EXE-01b CA 16): responsável, entrega e o valor que o aceite libera (null sem parcela).</summary>
public sealed record ProjectAwaitingAcceptance(Guid Id, string Number, string Name, Guid? ManagerUserId, DateOnly DeliveredOn, int DaysSinceDelivery, decimal? AcceptanceAmount);

/// <summary>
/// Projeto na carteira do painel do dono (DSH-01b): situação (nome de <c>ProjectStatus</c>), situação do contrato (nome de <c>ContractStatus</c>),
/// assinatura, receita contratada (contrato + aditivos aprovados, preço e não custo), entrega e a previsão pela função única de risco.
/// </summary>
public sealed record ProjectPortfolioItem(
    Guid Id, string Number, string Name, Guid PartyId, string Status, string ContractStatus, DateOnly SignedAt, decimal ContractedAmount, DateOnly? DeliveredOn,
    ProjectForecastSummary Forecast, string ExecutionKind = "Fabrication");

/// <summary>
/// Previsão do projeto vista pelos outros módulos (PLN-01b CA 11): prometido, entrega prevista, fim da fabricação, motivo (código) da
/// previsão vazia, folga em dias corridos (prometido − previsto), risco e atraso pela função única, e quando foi calculada.
/// </summary>
public sealed record ProjectForecastSummary(
    Guid ProjectId, DateOnly? PromisedDate, DateOnly? ForecastDate, DateOnly? FabricationEnd, string? Reason, int? SlackDays, DeliveryRisk Risk, int? DelayDays,
    DateTimeOffset? ComputedAt);

/// <summary>Parcela "fabricação concluída" do contrato (PRD-06a1 CA 2 e 11): o marco, o valor, o prazo e o título, se já existe.</summary>
public sealed record FabricationMilestoneInfo(
    Guid MilestoneId, string Description, decimal Amount, int DaysAfterEvent, Guid? ReceivableId, string? ReceivableNumber, bool Released, bool Received);

/// <summary>
/// Fabricação do projeto (PRD-06a1): <c>Status</c> é o nome de <c>ProjectStatus</c>; <c>ReversalBlocker</c> é a mensagem do 409 do estorno
/// da conclusão (CA 11) ou null quando o estorno pode seguir.
/// </summary>
public sealed record ProjectFabricationInfo(
    Guid ProjectId, string Number, string Status, DateOnly? FabricatedOn, bool FabricatedByOrders, IReadOnlyList<FabricationMilestoneInfo> Milestones, string? ReversalBlocker);

/// <summary>Tipo do item do projeto, copiado do item do orçamento (PRD-01, D14): só o equipamento gera OS de fabricação sozinho.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ProjectItemKind>))]
public enum ProjectItemKind
{
    Equipment,
    Product,
    Service,
}

/// <summary>
/// Item do projeto (COM-06; PRD-01 CA 22): produto (<c>ItemId</c>), tipo, se o contrato é de implantação e o roteiro do item
/// (herdado do item do orçamento). FIS-03a: o preço unitário do item do orçamento aprovado (o valor da NF-e vem do contrato). CFG-03d: <c>ConfigurationRootId</c> é a raiz do memorial vendido (nula = item comum), para a BOM da CFG-04a.
/// </summary>
public sealed record ProjectItemInfo(
    Guid Id, Guid ProjectId, int Sequence, string Description, decimal Quantity, Guid? ItemId, ProjectItemKind Kind, bool IsOnboarding, Guid? RoutingTemplateId,
    decimal UnitPrice = 0m, Guid? ConfigurationRootId = null);

/// <summary>Marco do contrato no evento (sem dado pessoal). <c>StageCode</c>: letra da etapa no gatilho <c>StageCompleted</c> (EXE-05a; nulo nos outros e nas mensagens antigas).</summary>
public sealed record ContractMilestoneInfo(Guid MilestoneId, int Sequence, string Description, decimal Amount, MilestoneTrigger Trigger, TriggerEvent? TriggerEvent, DateOnly? DueDate, int? DaysAfterEvent, decimal Percent = 0,
    bool ReceivedBeforeOnboarding = false, string? StageCode = null);

/// <summary>Orçamento aprovado (COM-04a CA 5).</summary>
public sealed record QuoteApproved(Guid QuoteId, Guid ContractId) : IIntegrationEvent;

/// <summary>Contrato assinado (COM-04a CA 5): o Finance gera as parcelas a receber (COM-04b) com a conta de receita.</summary>
public sealed record ContractSigned(
    Guid ContractId, Guid ProjectId, Guid PartyId, DateOnly SignedAt, decimal TotalValue, Guid RevenueAccountId, IReadOnlyList<ContractMilestoneInfo> Milestones,
    bool IsOnboarding = false) : IIntegrationEvent;

/// <summary>
/// Item do projeto criado (COM-04a CA 7; PRD-01 CA 1 a 3, ADR 0023 §7): a Produção gera a OS de fabricação do equipamento. Os
/// campos novos têm valor padrão para as mensagens antigas do outbox: sem <c>Kind</c>, a OS não nasce sozinha. <c>ConfigurationRootId</c> (CFG-04a, A-4) é a raiz
/// do memorial de cálculo do item; a Produção ainda não usa o campo.
/// </summary>
public sealed record ProjectItemCreated(
    Guid ProjectId, Guid ProjectItemId, Guid QuoteItemId, Guid? ItemId, decimal Quantity, ProjectItemKind? Kind = null, bool? IsOnboarding = null, Guid? RoutingTemplateId = null,
    Guid? ConfigurationRootId = null)
    : IIntegrationEvent;

[JsonConverter(typeof(JsonStringEnumConverter<ContractState>))]
public enum ContractState
{
    Active,
    Completed,
    Cancelled,
}

/// <summary>Marco do projeto atingido (COM-04b CA 6 a 11): o Finance libera as parcelas com esse gatilho.</summary>
public interface IProjectMilestoneReached : IIntegrationEvent
{
    Guid ProjectId { get; }

    Guid ContractId { get; }

    DateOnly OccurredOn { get; }

    TriggerEvent Event { get; }

    /// <summary>Letra da etapa (EXE-05a CA 5): só no <see cref="ProjectStageCompleted"/>; nula nos eventos antigos.</summary>
    string? StageCode => null;

    /// <summary>Versão do fato (aceite do cliente, EXE-01a CA 18; conclusão da etapa, EXE-03b): 0 nos gatilhos "o primeiro vale".</summary>
    int Version => 0;
}

/// <summary>Fabricação concluída (COM-04b CA 9: registro manual; PRD-06: automático).</summary>
public sealed record ProjectFabricated(Guid ProjectId, Guid ContractId, DateOnly OccurredOn) : IProjectMilestoneReached
{
    [JsonIgnore]
    public TriggerEvent Event => TriggerEvent.FabricationDone;
}

/// <summary>Entrega (COM-04b CA 10: venda sem instalação; COM-06: aceite técnico da OS).</summary>
public sealed record ProjectDelivered(Guid ProjectId, Guid ContractId, DateOnly OccurredOn) : IProjectMilestoneReached
{
    [JsonIgnore]
    public TriggerEvent Event => TriggerEvent.Delivered;
}

/// <summary>
/// Aceite técnico (COM-04b CA 10; COM-06) ou aceite do cliente do projeto de serviço (EXE-01a CA 13). <c>Version</c> é a versão do aceite (EXE-01a
/// CA 18): o Finance descarta o evento velho; 0 no aceite técnico da OS de instalação e nas mensagens antigas.
/// </summary>
public sealed record TechnicalAcceptance(Guid ProjectId, Guid ContractId, DateOnly OccurredOn, int Version = 0) : IProjectMilestoneReached
{
    [JsonIgnore]
    public TriggerEvent Event => TriggerEvent.TechnicalAcceptance;
}

/// <summary>Início da execução do projeto de serviço (EXE-01a CA 10). Sem consumidor de parcela: só registra o fato.</summary>
public sealed record ProjectStarted(Guid ProjectId, Guid ContractId, DateOnly OccurredOn) : IIntegrationEvent;

/// <summary>
/// Etapa do modelo concluída no projeto de serviço (EXE-03b CA 3, 6 e 7): <c>StageCode</c> é a letra da etapa e <c>Version</c> a
/// <c>completion_version</c> dela (sobe a cada conclusão), para o consumidor descartar o evento velho. Sem nome nem texto. EXE-05a: é um marco do projeto
/// (<see cref="TriggerEvent.StageCompleted"/>) e o Finance libera as parcelas da mesma letra.
/// </summary>
public sealed record ProjectStageCompleted(Guid ProjectId, Guid ContractId, string StageCode, int Version, DateOnly OccurredOn) : IProjectMilestoneReached
{
    [JsonIgnore]
    public TriggerEvent Event => TriggerEvent.StageCompleted;
}

/// <summary>Etapa do modelo reaberta (publicado na EXE-03c), com a mesma versão da conclusão desfeita. Sem nome nem texto.</summary>
public sealed record ProjectStageReopened(Guid ProjectId, Guid ContractId, string StageCode, int Version, DateOnly OccurredOn) : IIntegrationEvent;

/// <summary>
/// Entrega desfeita ao reabrir a etapa de Entrega (EXE-03c CA 5): o projeto volta a <c>InProgress</c>. Só sai quando o contrato não tem parcela de
/// entrega, aceite nem fabricação concluída; o Finance tira o gatilho <c>Delivered</c> do registro (não há título para mexer). <c>Version</c> é a
/// <c>completion_version</c> da etapa de Entrega reaberta e <c>OccurredOn</c> a data da entrega desfeita. Sem o motivo (texto livre).
/// </summary>
public sealed record ProjectDeliveryReverted(Guid ProjectId, Guid ContractId, int Version, DateOnly OccurredOn) : IIntegrationEvent;

/// <summary>
/// Aceite do cliente desfeito (EXE-01a CA 15 e 18), com a mesma versão do aceite: o Finance volta a <c>Planned</c> o título de aceite ainda sem
/// baixa e sem boleto, sob lock; o Commercial reabre o contrato concluído na corrida (CA 21). Sem o motivo (texto livre, ADR 0019 §19).
/// </summary>
public sealed record TechnicalAcceptanceReverted(Guid ProjectId, Guid ContractId, DateOnly OccurredOn, int Version) : IIntegrationEvent;

/// <summary>Contrato cancelado (COM-04b CA 12), sem texto livre (ADR 0019 §19).</summary>
public sealed record ContractCancelled(Guid ContractId, Guid ProjectId) : IIntegrationEvent;

/// <summary>Redução de título pedida pelo aditivo (COM-07 CA 4, 7).</summary>
public sealed record AmendmentReduction(Guid ReceivableId, decimal NewAmount);

/// <summary>
/// Aditivo aprovado (COM-07 CA 6, 7): o Finance cria os títulos dos marcos do acréscimo (como o <see cref="ContractSigned"/>)
/// ou reduz os títulos indicados, revalidando cada um.
/// </summary>
public sealed record ContractAmended(
    Guid ContractId, Guid ProjectId, Guid AmendmentId, int AmendmentNumber, Guid PartyId, Guid RevenueAccountId, DateOnly ApprovedOn, decimal ValueDelta,
    IReadOnlyList<ContractMilestoneInfo> NewMilestones, IReadOnlyList<AmendmentReduction> Reductions) : IIntegrationEvent;
