using System.Text.Json.Serialization;
using BemAqui.Finance.Contracts;
using BemAqui.Finance.Domain;

namespace BemAqui.Finance.Application.Reconciliation;

/// <summary>
/// Linha do banco na conciliação: contraparte inteira só com <c>finance.edit</c>; <see cref="Blocked"/> com o motivo quando quem olha
/// importou o OFX dela (segregação, CA 5).
/// </summary>
public sealed record ReconLine(
    Guid Id, DateOnly Date, decimal Amount, string Description, StatementLineKind Kind, string? CounterpartyName, string? CounterpartyDocument, StatementSource Source,
    bool BankVerified, StatementLineStatus Status, string? ImportedByName, bool Blocked, string? BlockedReason, uint Version);

/// <summary>Transação do sistema na conciliação, com o documento de origem e o link ("Ver origem").</summary>
public sealed record ReconTransaction(
    Guid Id, DateOnly Date, decimal Amount, string Description, TransactionType Type, string? Origin, string? Link, bool PendingReview, bool Reconciled, uint Version);

/// <summary>Uma linha por par (§4.4): o banco à esquerda, o sistema à direita, motivo e confiança no meio.</summary>
/// <remarks>FIN-10b: <see cref="SelfConfirm"/> diz que a linha é minha (importei o OFX) e o par pode ser confirmado por mim, com o selo.</remarks>
public sealed record ReconPair(ReconLine Line, ReconTransaction Transaction, ReconciliationConfidence Confidence, string Reason, bool SelfConfirm = false);

/// <summary>O que fazer com a linha sem par.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<LineActionKind>))]
public enum LineActionKind
{
    /// <summary>"Lançar como {tipo} sem OP" (CA 2).</summary>
    BankEntry,

    /// <summary>"Baixar o título {número} de {cliente}" (CA 3).</summary>
    Settle,

    /// <summary>Saída que não é tarifa, IOF nem juros: só "Vincular a uma OP paga" ou "Abrir OP para regularizar" (CA 8).</summary>
    PaymentOrder,
}

/// <summary>
/// Sugestão para a linha sem par: lançar sem OP (tipo e conta do plano preenchidos pela regra ou pela conta mais usada), baixar o título
/// (número, cliente, saldo e versão para o diálogo da FIN-01) ou o caminho da OP.
/// </summary>
public sealed record LineAction(
    LineActionKind Kind, string Text, BankEntryKind? EntryKind, Guid? AccountId, string? AccountName, Guid? RuleId, Guid? ReceivableId, string? ReceivableNumber, string? CustomerName,
    decimal? ReceivableBalance, uint? ReceivableVersion);

/// <summary>Linha em "Sem par no banco": a sugestão de ação (ou nenhuma) e se o mesmo tipo se repete ("Criar regra a partir desta linha").</summary>
public sealed record ReconUnpairedLine(ReconLine Line, LineAction? Action, bool CanBankEntry, bool SuggestRule, Guid? LaunchAccountId = null);

/// <summary>Transação em "No sistema, não no banco": há quantos dias espera a linha do banco; mais de 5 dias, alerta (CA 12).</summary>
public sealed record ReconUnpairedTransaction(ReconTransaction Transaction, int DaysWithoutBank, bool Stale);

/// <summary>Conciliação feita (para ver e desfazer): as linhas, as transações e quem fez.</summary>
public sealed record ReconDone(
    Guid Id, ReconciliationKind Kind, ReconciliationConfidence? Confidence, string? Reason, IReadOnlyList<ReconLine> Lines, IReadOnlyList<ReconTransaction> Transactions,
    string? CreatedByName, DateTimeOffset CreatedAt, bool InClosedPeriod, uint Version, bool SelfConfirmed = false);

/// <summary>Barra de totais: pendentes, conciliadas, ignoradas e o saldo do banco contra o do sistema no último dia com saldo do banco.</summary>
public sealed record ReconTotals(int Pending, int Reconciled, int Ignored, DateOnly? BalanceDate, decimal? BankBalance, decimal? SystemBalance, decimal? Difference);

/// <summary>
/// Tela "Conciliação" da conta e do período: pares sugeridos, "Sem par no banco", "No sistema, não no banco", as conciliadas, os totais,
/// até quando a conta está conciliada (e fechada) e o teto do lançamento sem OP a partir de linha de OFX. INT-14b: <see cref="Groups"/>, os grupos sugeridos
/// para os lançamentos resumidos dos lotes de liquidação.
/// </summary>
public sealed record ReconciliationView(
    Guid AccountId, string AccountName, DateOnly From, DateOnly To, bool HasStatement, IReadOnlyList<ReconPair> Pairs, IReadOnlyList<ReconUnpairedLine> BankOnly,
    IReadOnlyList<ReconUnpairedTransaction> SystemOnly, IReadOnlyList<ReconDone> Done, ReconTotals Totals, DateOnly? ReconciledUntil, DateOnly? ClosedUntil,
    decimal OfxBankEntryCap, bool CounterpartyMasked, IReadOnlyList<ReconGroup> Groups, SelfApprovalMode SelfConfirmMode = SelfApprovalMode.Never, decimal SelfConfirmCap = 0,
    int BackdateDays = 0);

public sealed record VersionedRef(Guid Id, uint Version);

/// <summary>
/// Conciliar (CA 4): uma linha com uma ou mais transações, ou várias linhas com uma transação. <see cref="Accepted"/> diz que a pessoa
/// aceitou a sugestão: o servidor confere que o par ainda é o sugerido e grava a sugestão; senão fica "Escolhida à mão".
/// </summary>
public sealed record ReconcileInput(IReadOnlyList<VersionedRef> Lines, IReadOnlyList<VersionedRef> Transactions, bool Accepted = false);

public sealed record ReconcilePairInput(Guid LineId, uint LineVersion, Guid TransactionId, uint TransactionVersion);

/// <summary>"Aceitar todas as de confiança alta" (CA 4): os pares que a tela mostrou.</summary>
public sealed record AcceptHighInput(DateOnly From, DateOnly To, IReadOnlyList<ReconcilePairInput> Pairs);

public sealed record RefusedPair(Guid LineId, string Reason);

public sealed record AcceptHighResult(int Reconciled, IReadOnlyList<RefusedPair> Refused);

public sealed record UndoReconciliationInput(string Reason, uint Version, bool ReverseLaunch = false);

/// <summary>
/// "Lançar sem OP" a partir da linha (CA 6): o mesmo da FIN-04 com data e valor vindos da linha e travados; o motivo da data serve também
/// para o período fechado.
/// </summary>
public sealed record LineBankEntryInput(BankEntryKind Kind, Guid? AccountId, Guid? CostCenterId, string? Reason, string? BackdateReason, uint LineVersion);

/// <summary>
/// "Resgate de aplicação" a partir da linha de entrada (BNK-05b): o principal volta como transferência da conta de aplicação
/// (<see cref="FromAccountId"/>, ou uma nova com <see cref="NewAccountName"/>) e o rendimento, se maior que zero, entra como Rendimento sem OP
/// na conta do plano <see cref="YieldAccountId"/> (nula: a mais usada). Principal + rendimento precisa ser o valor da linha. Na conta nova,
/// <see cref="OpeningBalance"/> é quanto estava aplicado antes do resgate (nulo: o principal), gravado como saldo inicial na data da linha.
/// </summary>
public sealed record LineRedemptionInput(
    Guid? FromAccountId, string? NewAccountName, decimal Principal, decimal Yield, Guid? YieldAccountId, string? Reason, string? BackdateReason, uint LineVersion,
    decimal? OpeningBalance = null);

/// <summary>
/// "Aplicação" a partir da linha de saída (BNK-05c): o valor da linha sai como transferência para a conta de aplicação (<see cref="ToAccountId"/>, ou uma
/// nova com <see cref="NewAccountName"/>). <see cref="Amount"/> precisa ser o valor da linha. Na conta nova, <see cref="OpeningBalance"/> é quanto já
/// estava aplicado antes (nulo: zero), gravado como saldo inicial na data da linha.
/// </summary>
public sealed record LineApplicationInput(Guid? ToAccountId, string? NewAccountName, decimal Amount, string? BackdateReason, uint LineVersion, decimal? OpeningBalance = null, bool ConfirmDuplicate = false);

/// <summary>"Baixar o título" a partir da linha (CA 7): o diálogo da FIN-01 com a data e a conta da linha; o total precisa ser o valor da linha.</summary>
public sealed record LineSettlementInput(
    Guid ReceivableId, decimal Principal, decimal Interest, decimal Fine, decimal Discount, string? BackdateReason, uint ReceivableVersion, uint LineVersion, bool CancelBillingSlip = false);

/// <summary>Resultado de conciliar: a conciliação e as linhas que ela fechou.</summary>
public sealed record ReconcileResult(Guid ReconciliationId, ReconciliationKind Kind, int Lines, int Transactions, decimal Amount, bool ReviewRequired = false);

/// <summary>"Fechar conciliação até dd/mm" (CA 11).</summary>
public sealed record CloseReconciliationInput(DateOnly Until);

public sealed record ReconciliationClosingView(Guid Id, DateOnly Until, int Lines, decimal BankBalance, decimal SystemBalance, string? ClosedByName, DateTimeOffset ClosedAt);

/// <summary>Prévia do fechamento para o <c>ConfirmDialog</c> (impacto em lista): linhas, totais e a diferença zero.</summary>
public sealed record ClosingPreview(
    DateOnly Until, DateOnly? From, bool Allowed, string? Refusal, int Lines, int Reconciled, int Ignored, decimal Credits, decimal Debits, decimal? BankBalance, decimal SystemBalance,
    decimal? Difference);

/// <summary>Uma entrada do histórico da linha ou da transação (CA 15).</summary>
public sealed record ReconHistoryEntry(
    Guid ReconciliationId, ReconciliationKind Kind, ReconciliationConfidence? Confidence, string? Reason, string? ClosedPeriodReason, string? CreatedByName, DateTimeOffset CreatedAt,
    string? UndoneByName, DateTimeOffset? UndoneAt, string? UndoReason, IReadOnlyList<ReconLine> Lines, IReadOnlyList<ReconTransaction> Transactions, bool SelfConfirmed = false);

/// <summary>Histórico: quem importou a linha (quando é de linha) e as conciliações, a mais recente primeiro.</summary>
public sealed record ReconHistory(string? ImportedByName, DateTimeOffset? ImportedAt, StatementSource? Source, IReadOnlyList<ReconHistoryEntry> Entries);

public sealed record BankStatementRuleInput(string? Keyword, StatementLineKind? LineKind, BankEntryKind EntryKind, Guid? AccountId, bool IsActive = true, uint Version = 0);

public sealed record BankStatementRuleView(Guid Id, string? Keyword, StatementLineKind? LineKind, BankEntryKind EntryKind, Guid? AccountId, string? AccountName, bool IsActive, uint Version);

/// <summary>
/// Grupo sugerido para um lançamento resumido do lote de liquidação (INT-14b CA 1, 3 e 5): o lançamento (e quantos movimentos resume), o lote, o que já foi ligado por
/// grupo parcial, as linhas candidatas do extrato (mesmo dia e sentido) com as que o sistema marcou, a soma, a quantidade e a diferença. <see cref="Blocked"/> com o
/// motivo quando uma linha marcada é de um OFX que quem olha importou (segregação da BNK-03b; o grupo nunca é autoconfirmado, FIN-10b só vale para o par 1×1).
/// </summary>
public sealed record ReconGroup(
    ReconTransaction Transaction, int Count, Guid BatchId, string BatchExternalId, string AppName, string TypeLabel, decimal Amount, decimal AlreadyLinked, decimal Remaining,
    IReadOnlyList<ReconLine> Candidates, IReadOnlyList<Guid> Selected, decimal SelectedSum, int SelectedCount, decimal Difference, bool Exact, bool Blocked, string? BlockedReason);

/// <summary>
/// Confirmar o grupo (INT-14b CA 2, 3 e 5): o lançamento resumido e as linhas que ficaram (a pessoa pode tirar as que não são da operação). Soma igual: concilia
/// tudo. Soma menor: só com <see cref="Partial"/> ("Confirmar parcial"); o lançamento continua aberto e o lote fica "Parcialmente conciliado". Soma maior: recusada.
/// </summary>
public sealed record ReconcileGroupInput(Guid TransactionId, uint TransactionVersion, IReadOnlyList<VersionedRef> Lines, bool Partial = false);

/// <summary>Resultado do grupo: a conciliação, quantas linhas, a soma delas, quanto ainda falta e se o lançamento ficou conciliado.</summary>
public sealed record ReconcileGroupResult(Guid ReconciliationId, int Lines, decimal Amount, decimal Remaining, bool Complete);

/// <summary>
/// "Lançar despesa" ou "Lançar receita" a partir da linha sem par (BNK-05a): a categoria (conta do plano) é obrigatória; o fornecedor ou cliente é opcional (escolhido
/// em <see cref="PartyId"/>, ou criado só com <see cref="PartyName"/>; sem nenhum dos dois, o nome da contraparte do extrato). <see cref="RememberRule"/> guarda a regra
/// "palavra → categoria" (<see cref="RuleKeyword"/>, ou o nome do fornecedor ou da contraparte). Valor e data são os da linha.
/// </summary>
public sealed record LineLaunchInput(
    Guid? PartyId, string? PartyName, Guid AccountId, Guid? CostCenterId, string? Note, bool RememberRule, string? RuleKeyword, string? BackdateReason, uint LineVersion, bool ConfirmDuplicate = false);

/// <summary>Lançamento a partir do extrato que espera o "Revisado" do aprovador (BNK-05a).</summary>
public sealed record LaunchReviewItem(Guid ReconciliationId, Guid BankAccountId, string BankAccountName, string Description, decimal Amount, string? LaunchedByName, DateTimeOffset LaunchedAt);
