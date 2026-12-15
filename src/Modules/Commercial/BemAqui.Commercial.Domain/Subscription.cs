using System.Text.Json.Serialization;
using BemAqui.SharedKernel;

namespace BemAqui.Commercial.Domain;

/// <summary>Quando a mensalidade começa (REC-01a CA 3): na aprovação, numa data ou num evento do projeto do contrato.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<SubscriptionStartMode>))]
public enum SubscriptionStartMode
{
    Approval,
    Date,
    Event,
}

/// <summary>1º mês (decisão do PO de 27/11/2026): cheio (padrão) ou proporcional aos dias, por contrato.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<FirstMonthMode>))]
public enum FirstMonthMode
{
    Full,
    Prorated,
}

/// <summary>Índice de reajuste do contrato (decisão do PO de 27/11/2026): IPCA, IGP-M, % fixo ou sem reajuste (aplicado na REC-01d).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<AdjustmentIndex>))]
public enum AdjustmentIndex
{
    Ipca,
    IgpM,
    Fixed,
    None,
}

/// <summary>Situação da assinatura (04-fluxos, máquina da assinatura). A REC-01a cria Scheduled/Active; as demais transições são das REC-01b a 01e.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<SubscriptionStatus>))]
public enum SubscriptionStatus
{
    Scheduled,
    Active,
    Suspended,
    Cancelled,
    Ended,
}

/// <summary>Origem da assinatura: aprovação do orçamento ou migração (REC-01c).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<SubscriptionSource>))]
public enum SubscriptionSource
{
    Quote,
    Migration,
}

/// <summary>
/// Condições da assinatura (REC-01a CA 2 e 3), as mesmas no orçamento e congeladas no contrato. Valores padrão = o próximo passo propositivo: vencimento no
/// dia do parâmetro do tenant (10), início na aprovação, 12 meses de fidelidade, sem carência, 1º mês cheio, IPCA, multa sugerida de 30% (a confirmar com
/// o jurídico) e 30 dias de aviso prévio.
/// </summary>
public sealed record SubscriptionTerms(
    decimal MonthlyAmount, int DueDay, SubscriptionStartMode StartMode, DateOnly? StartDate, TriggerEvent? TriggerEvent, string? TriggerStageCode, int FidelityMonths,
    int FreeMonths, FirstMonthMode FirstMonthMode, AdjustmentIndex AdjustmentIndex, decimal? AdjustmentFixedPct, decimal? EarlyCancelFeePct, int NoticeDays)
{
    public const int DefaultDueDay = 10;
    public const int DefaultFidelityMonths = 12;
    public const decimal SuggestedEarlyCancelFeePct = 30m;
    public const int DefaultNoticeDays = 30;
    public const int MaxFidelityMonths = 60;
    public const int MaxNoticeDays = 365;
    public const decimal MaxMonthlyAmount = 9_999_999_999m;

    /// <summary>Eventos aceitos no início por evento: os mesmos gatilhos de marco da EXE-05a que existem depois da assinatura.</summary>
    public static readonly IReadOnlyList<TriggerEvent> StartEvents = [SharedKernel.TriggerEvent.Delivered, SharedKernel.TriggerEvent.TechnicalAcceptance, SharedKernel.TriggerEvent.StageCompleted];

    public static SubscriptionTerms Defaults(decimal monthlyAmount, int dueDay) => new(
        monthlyAmount, dueDay is >= 1 and <= 28 ? dueDay : DefaultDueDay, SubscriptionStartMode.Approval, null, null, null, DefaultFidelityMonths, 0, FirstMonthMode.Full,
        AdjustmentIndex.Ipca, null, SuggestedEarlyCancelFeePct, DefaultNoticeDays);

    /// <summary>
    /// Validação única (CA 3), no salvar e na aprovação. <paramref name="hasProject"/>: o orçamento tem itens não recorrentes (vai nascer projeto);
    /// <paramref name="kind"/> e <paramref name="executionStages"/>: as mesmas regras do marco "ao concluir a etapa" (EXE-05a). <paramref name="today"/> nulo
    /// não confere a data no passado (aprovação: data que já passou ativa na hora, CA 8).
    /// </summary>
    public SubscriptionViolation? Validate(DateOnly? today, bool hasProject, ExecutionKind kind, IReadOnlyCollection<string> executionStages)
    {
        ArgumentNullException.ThrowIfNull(executionStages);
        if (MonthlyAmount <= 0 || MonthlyAmount > MaxMonthlyAmount)
        {
            return new("monthlyAmount", "Informe a mensalidade, maior que zero.");
        }

        if (DueDay is < 1 or > 28)
        {
            return new("dueDay", "O dia de vencimento vai de 1 a 28 (29, 30 e 31 não existem em todo mês).");
        }

        if (StartMode == SubscriptionStartMode.Date)
        {
            if (StartDate is not { } start)
            {
                return new("startDate", "Informe a data de início.");
            }

            if (today is { } t && start < t)
            {
                return new("startDate", "A data de início não pode ser no passado.");
            }
        }

        if (StartMode == SubscriptionStartMode.Event && EventError(hasProject, kind, executionStages) is { } eventError)
        {
            return eventError;
        }

        if (FidelityMonths is < 0 or > MaxFidelityMonths)
        {
            return new("fidelityMonths", $"A fidelidade vai de 0 a {MaxFidelityMonths} meses.");
        }

        if (FreeMonths < 0 || FreeMonths > FidelityMonths)
        {
            return new("freeMonths", "Os meses de carência vão de 0 até a fidelidade.");
        }

        if (AdjustmentIndex == AdjustmentIndex.Fixed && AdjustmentFixedPct is not (> 0 and <= 100))
        {
            return new("adjustmentFixedPct", "Informe o % fixo de reajuste, de 0,01% a 100%.");
        }

        if (FidelityMonths > 0 && EarlyCancelFeePct is null)
        {
            return new("earlyCancelFeePct", "Com fidelidade, informe a multa de rescisão (%).");
        }

        if (EarlyCancelFeePct is < 0 or > 100)
        {
            return new("earlyCancelFeePct", "A multa de rescisão vai de 0% a 100%.");
        }

        return NoticeDays is < 0 or > MaxNoticeDays ? new("noticeDays", $"O aviso prévio vai de 0 a {MaxNoticeDays} dias.") : null;
    }

    /// <summary>Condições normalizadas: campos que não valem no modo escolhido ficam nulos (data só no início por data, evento só no início por evento).</summary>
    public SubscriptionTerms Normalized() => this with
    {
        MonthlyAmount = Math.Round(MonthlyAmount, 2, MidpointRounding.AwayFromZero),
        StartDate = StartMode == SubscriptionStartMode.Date ? StartDate : null,
        TriggerEvent = StartMode == SubscriptionStartMode.Event ? TriggerEvent : null,
        TriggerStageCode = StartMode == SubscriptionStartMode.Event && TriggerEvent == SharedKernel.TriggerEvent.StageCompleted ? TriggerStageCode?.Trim().ToUpperInvariant() : null,
        AdjustmentFixedPct = AdjustmentIndex == AdjustmentIndex.Fixed ? AdjustmentFixedPct : null,
    };

    private SubscriptionViolation? EventError(bool hasProject, ExecutionKind kind, IReadOnlyCollection<string> executionStages)
    {
        if (TriggerEvent is not { } trigger || !StartEvents.Contains(trigger))
        {
            return new("triggerEvent", "Escolha o evento: entrega, aceite ou conclusão de etapa.");
        }

        if (!hasProject)
        {
            return new("startMode", "Início por evento só quando o orçamento tem projeto (itens além do plano). Escolha na aprovação ou numa data.");
        }

        if (trigger != SharedKernel.TriggerEvent.StageCompleted)
        {
            return null;
        }

        if (kind != ExecutionKind.Service)
        {
            return new("triggerEvent", "\"Ao concluir a etapa\" só vale no projeto de serviço.");
        }

        return string.IsNullOrWhiteSpace(TriggerStageCode) || !executionStages.Contains(TriggerStageCode.Trim().ToUpperInvariant(), StringComparer.Ordinal)
            ? new("triggerStageCode", "Escolha uma etapa de execução do modelo de etapas.")
            : null;
    }
}

/// <summary>Campo e mensagem em PT-BR da condição inválida.</summary>
public sealed record SubscriptionViolation(string Field, string Message);

/// <summary>
/// Condições da assinatura no orçamento (<c>commercial.quote_subscriptions</c>, REC-01a): uma por item do orçamento ligado a um item recorrente; a mensalidade
/// é o preço da linha. Some junto com a linha; congela no contrato na aprovação.
/// </summary>
public sealed class QuoteSubscription : Entity, IAuditable
{
    public Guid QuoteId { get; init; }

    public Guid QuoteItemId { get; init; }

    public decimal MonthlyAmount { get; set; }

    public int DueDay { get; set; }

    public SubscriptionStartMode StartMode { get; set; }

    public DateOnly? StartDate { get; set; }

    public TriggerEvent? TriggerEvent { get; set; }

    public string? TriggerStageCode { get; set; }

    public int FidelityMonths { get; set; }

    public int FreeMonths { get; set; }

    public FirstMonthMode FirstMonthMode { get; set; }

    public AdjustmentIndex AdjustmentIndex { get; set; }

    public decimal? AdjustmentFixedPct { get; set; }

    public decimal? EarlyCancelFeePct { get; set; }

    public int NoticeDays { get; set; }

    public SubscriptionTerms Terms => new(MonthlyAmount, DueDay, StartMode, StartDate, TriggerEvent, TriggerStageCode, FidelityMonths, FreeMonths, FirstMonthMode, AdjustmentIndex,
        AdjustmentFixedPct, EarlyCancelFeePct, NoticeDays);

    public void Apply(SubscriptionTerms terms)
    {
        ArgumentNullException.ThrowIfNull(terms);
        MonthlyAmount = terms.MonthlyAmount;
        DueDay = terms.DueDay;
        StartMode = terms.StartMode;
        StartDate = terms.StartDate;
        TriggerEvent = terms.TriggerEvent;
        TriggerStageCode = terms.TriggerStageCode;
        FidelityMonths = terms.FidelityMonths;
        FreeMonths = terms.FreeMonths;
        FirstMonthMode = terms.FirstMonthMode;
        AdjustmentIndex = terms.AdjustmentIndex;
        AdjustmentFixedPct = terms.AdjustmentFixedPct;
        EarlyCancelFeePct = terms.EarlyCancelFeePct;
        NoticeDays = terms.NoticeDays;
    }
}

/// <summary>
/// Assinatura do contrato (<c>commercial.contract_subscriptions</c>, REC-01a): as condições congeladas na aprovação (muda só por aditivo, REC-01d/e), o plano
/// (item recorrente) e a situação. Commercial é o dono; o Finance cobra pelo contrato público (REC-01b).
/// </summary>
[DocumentName("A assinatura")]
public sealed class ContractSubscription : Entity, IAuditable, IConcurrencyVersioned
{
    public Guid ContractId { get; init; }

    public Guid PartyId { get; init; }

    /// <summary>Plano vigente (REC-01e: muda pela troca de plano aprovada; o histórico fica em <c>subscription_changes</c>).</summary>
    public Guid? ItemId { get; private set; }

    public Guid? QuoteItemId { get; init; }

    /// <summary>
    /// Código da assinatura no aplicativo parceiro (INT-07b), por contrato; nulo na assinatura do orçamento. REC-01g: uma assinatura por código, com os itens em
    /// <c>subscription_items</c>; é a assinatura cobrada pelo uso.
    /// </summary>
    public string? ExternalId { get; init; }

    /// <summary>Legado da INT-07b (uma linha por item): preço unitário e quantidade. A REC-01g guarda os itens em <c>subscription_items</c>; nulo nas novas.</summary>
    public decimal? ExternalUnitPrice { get; init; }

    public int? ExternalQuantity { get; init; }

    /// <summary>
    /// REC-01g: a linha antiga da INT-07b (um item por linha) que a migration juntou na assinatura do mesmo código; fica <c>Ended</c>, fora da cobrança, do
    /// painel e da API. Nula em todas as outras.
    /// </summary>
    public Guid? MergedIntoId { get; init; }

    /// <summary>REC-01g: cobrada pelo uso (a assinatura do aplicativo parceiro).</summary>
    public bool ByUsage => ExternalId is not null;

    /// <summary>
    /// Revisão da REC-01g (A1): a assinatura do aplicativo só é cobrada pela rotina do ERP com opt-in explícito: o aplicativo informa <c>billingByErp</c> no
    /// <c>PUT /contracts</c> ou o financeiro liga na aba Assinatura (<c>subscriptions.edit</c>, auditado). Falsa por padrão, inclusive nas já gravadas, para o
    /// aplicativo que já emite título pelo <c>PUT /receivables</c> não cobrar em dobro. Sem efeito na assinatura do orçamento e na migrada.
    /// </summary>
    public bool BillingByErp { get; private set; }

    /// <summary>Liga ou desliga a cobrança pelo ERP da assinatura do aplicativo (A1); falso se não mudou ou se não é assinatura do aplicativo.</summary>
    public bool SetBillingByErp(bool enabled)
    {
        if (!ByUsage || BillingByErp == enabled)
        {
            return false;
        }

        BillingByErp = enabled;
        return true;
    }

    public string PlanName { get; private set; } = string.Empty;

    public decimal MonthlyAmount { get; init; }

    public int DueDay { get; init; }

    public SubscriptionStartMode StartMode { get; init; }

    public DateOnly? StartDate { get; init; }

    public TriggerEvent? TriggerEvent { get; init; }

    public string? TriggerStageCode { get; init; }

    public int FidelityMonths { get; private set; }

    public int FreeMonths { get; init; }

    public FirstMonthMode FirstMonthMode { get; init; }

    public AdjustmentIndex AdjustmentIndex { get; init; }

    public decimal? AdjustmentFixedPct { get; init; }

    public decimal? EarlyCancelFeePct { get; init; }

    public int NoticeDays { get; init; }

    public SubscriptionStatus Status { get; private set; } = SubscriptionStatus.Scheduled;

    public DateOnly? StartedOn { get; private set; }

    /// <summary>Base do reajuste anual (REC-01d): a data de início.</summary>
    public DateOnly? AdjustmentBaseDate { get; private set; }

    /// <summary>Cláusula "sem deflação" do reajuste (REC-01d CA 2; decisão do PO de 29/11/2026: ligada por padrão): índice negativo vira 0%.</summary>
    public bool AdjustmentNoDeflation { get; init; } = true;

    public SubscriptionSource Source { get; init; } = SubscriptionSource.Quote;

    /// <summary>
    /// Piso da cobrança (REC-01c CA 4, <c>billing_start_competence</c>): na migração, a primeira competência sem título lançado à mão; o job nunca cobra antes
    /// dele. Nulo nas assinaturas do orçamento (cobram desde o início).
    /// </summary>
    public DateOnly? BillingStartCompetence { get; private set; }

    public DateTimeOffset CreatedAt { get; init; }

    public uint Version { get; set; }

    /// <summary>
    /// REC-01e: fim da assinatura. No cancelamento, o último dia da última competência cobrada (pedido + aviso prévio); com prazo final (sem renovação
    /// automática), o fim do prazo. Nenhuma competência depois dele gera título.
    /// </summary>
    public DateOnly? EndsOn { get; private set; }

    /// <summary>REC-01e CA 10: renovação automática (padrão). Desligada pelo aditivo com prazo final: ao passar do <c>EndsOn</c>, vai a <c>Ended</c>.</summary>
    public bool AutoRenew { get; private set; } = true;

    public DateTimeOffset? SuspendedAt { get; private set; }

    public string? SuspendReason { get; private set; }

    public DateOnly? CancelRequestedOn { get; private set; }

    public string? CancelReason { get; private set; }

    public DateTimeOffset? CancelledAt { get; private set; }

    public Guid? CancelledBy { get; private set; }

    /// <summary>Multa cobrada no cancelamento (0 = sem multa ou dispensada).</summary>
    public decimal? FeeAmount { get; private set; }

    /// <summary>Quem dispensou ou reduziu a multa (<c>subscriptions.approve</c>); nulo quando cobrada inteira.</summary>
    public Guid? FeeWaivedBy { get; private set; }

    /// <summary>REC-01e CA 4: sugerir a suspensão quando um título da assinatura passa de <c>SuspendAfterDays</c> dias em atraso (padrão desligado).</summary>
    public bool SuspendOnOverdue { get; private set; }

    public int SuspendAfterDays { get; private set; } = SubscriptionLifecycleRules.DefaultOverdueDays;

    /// <summary>Início da fidelidade quando a troca de plano a reinicia (REC-01e CA 2); nulo = desde o início da assinatura.</summary>
    public DateOnly? FidelityFrom { get; private set; }

    /// <summary>Início da contagem da fidelidade (a troca pode reiniciar).</summary>
    public DateOnly? FidelityStart => FidelityFrom ?? StartedOn;

    /// <summary>Última competência que a cobrança pode gerar (dia 1): a do fim (cancelada ou com prazo); nulo = sem fim.</summary>
    public DateOnly? BillUntil => EndsOn is { } end && (Status == SubscriptionStatus.Cancelled || !AutoRenew) ? SubscriptionLifecycleRules.MonthOf(end) : null;

    /// <summary>
    /// Acabou de fato (conclusão do contrato, REC-01e CA 11): encerrada, ou cancelada cujo fim já passou (a cancelada no aviso prévio ainda cobra até o fim).
    /// </summary>
    public bool IsOver(DateOnly today) => Status == SubscriptionStatus.Ended || (Status == SubscriptionStatus.Cancelled && (EndsOn is null || EndsOn < today));

    /// <summary><c>Active → Suspended</c> (CA 3): o job para de gerar títulos; os já gerados seguem.</summary>
    public bool Suspend(string reason, DateTimeOffset now)
    {
        if (Status != SubscriptionStatus.Active)
        {
            return false;
        }

        Status = SubscriptionStatus.Suspended;
        SuspendedAt = now;
        SuspendReason = reason;
        return true;
    }

    /// <summary><c>Suspended → Active</c> (CA 3): sem retroativo, o piso da cobrança sobe para <paramref name="floor"/> (a competência seguinte ao dia da retomada).</summary>
    public bool Resume(DateOnly floor)
    {
        if (Status != SubscriptionStatus.Suspended)
        {
            return false;
        }

        Status = SubscriptionStatus.Active;
        SuspendedAt = null;
        SuspendReason = null;
        RaiseFloor(floor);
        return true;
    }

    /// <summary>
    /// Cancelamento (CA 5 a 7): vai a <c>Cancelled</c> com o fim no último dia da última competência cobrada. Da suspensa, nada mais é cobrado (o piso passa
    /// do fim). Agendada (sem início): cancela sem cobrança.
    /// </summary>
    public bool Cancel(DateOnly requestedOn, DateOnly endsOn, string reason, decimal fee, Guid? feeWaivedBy, Guid? by, DateTimeOffset now)
    {
        if (Status is not (SubscriptionStatus.Active or SubscriptionStatus.Suspended or SubscriptionStatus.Scheduled))
        {
            return false;
        }

        if (Status == SubscriptionStatus.Suspended)
        {
            RaiseFloor(SubscriptionLifecycleRules.MonthOf(endsOn).AddMonths(1));
        }

        Status = SubscriptionStatus.Cancelled;
        EndsOn = endsOn;
        CancelRequestedOn = requestedOn;
        CancelReason = reason;
        CancelledAt = now;
        CancelledBy = by;
        FeeAmount = fee;
        FeeWaivedBy = feeWaivedBy;
        return true;
    }

    /// <summary>
    /// Desfazer o cancelamento (CA 9): volta à situação anterior com o fim (prazo) e o piso da cobrança de antes (revisão M2: o cancelamento da suspensa
    /// subiu o piso); o histórico fica em <c>subscription_changes</c>.
    /// </summary>
    public bool UndoCancel(SubscriptionStatus restore, DateOnly? previousEndsOn, DateOnly? previousFloor)
    {
        if (Status != SubscriptionStatus.Cancelled || CancelledAt is null
            || restore is not (SubscriptionStatus.Active or SubscriptionStatus.Suspended or SubscriptionStatus.Scheduled))
        {
            return false;
        }

        Status = restore;
        EndsOn = previousEndsOn;
        BillingStartCompetence = previousFloor;
        CancelRequestedOn = null;
        CancelReason = null;
        CancelledAt = null;
        CancelledBy = null;
        FeeAmount = null;
        FeeWaivedBy = null;
        return true;
    }

    /// <summary>
    /// Encerramento ao fim do prazo (CA 10): a ativa ou a suspensa (revisão B6) com prazo final (sem renovação automática) cujo fim já passou.
    /// </summary>
    public bool End(DateOnly today)
    {
        if (Status is not (SubscriptionStatus.Active or SubscriptionStatus.Suspended) || AutoRenew || EndsOn is not { } end || end >= today)
        {
            return false;
        }

        Status = SubscriptionStatus.Ended;
        return true;
    }

    /// <summary>
    /// Troca de plano aprovada (CA 1 e 2): plano, fidelidade e prazo novos; a data-base do reajuste passa a ser a vigência (o índice nunca incide sobre o
    /// preço recém-negociado). O valor novo vale pelo degrau de preço a partir de <paramref name="effective"/>.
    /// </summary>
    public void ChangePlan(Guid? itemId, string planName, int fidelityMonths, bool restartFidelity, bool autoRenew, DateOnly? endsOn, DateOnly effective)
    {
        ItemId = itemId;
        PlanName = planName;
        FidelityMonths = fidelityMonths;
        if (restartFidelity)
        {
            FidelityFrom = effective;
        }

        AutoRenew = autoRenew;
        EndsOn = autoRenew ? null : endsOn;
        AdjustmentBaseDate = effective;
    }

    /// <summary>Regra "Suspender por inadimplência" (CA 4): só sugere; dias de 5 a 90.</summary>
    public void ConfigureOverdue(bool enabled, int days)
    {
        SuspendOnOverdue = enabled;
        SuspendAfterDays = days;
    }

    /// <summary>REC-01g: piso da cobrança da assinatura do aplicativo criada com início no passado (sem retroativo).</summary>
    public void RaiseBillingFloor(DateOnly floor) => RaiseFloor(floor);

    private void RaiseFloor(DateOnly floor)
    {
        var month = SubscriptionLifecycleRules.MonthOf(floor);
        if (BillingStartCompetence is null || BillingStartCompetence < month)
        {
            BillingStartCompetence = month;
        }
    }

    public static ContractSubscription From(Guid contractId, Guid partyId, Guid? itemId, Guid? quoteItemId, string planName, SubscriptionTerms terms, DateTimeOffset now,
        string? externalId = null, decimal? externalUnitPrice = null, int? externalQuantity = null)
    {
        ArgumentNullException.ThrowIfNull(terms);
        return new ContractSubscription
        {
            ContractId = contractId, PartyId = partyId, ItemId = itemId, QuoteItemId = quoteItemId, PlanName = planName, MonthlyAmount = terms.MonthlyAmount, DueDay = terms.DueDay,
            StartMode = terms.StartMode, StartDate = terms.StartDate, TriggerEvent = terms.TriggerEvent, TriggerStageCode = terms.TriggerStageCode, FidelityMonths = terms.FidelityMonths,
            FreeMonths = terms.FreeMonths, FirstMonthMode = terms.FirstMonthMode, AdjustmentIndex = terms.AdjustmentIndex, AdjustmentFixedPct = terms.AdjustmentFixedPct,
            EarlyCancelFeePct = terms.EarlyCancelFeePct, NoticeDays = terms.NoticeDays, CreatedAt = now, ExternalId = externalId, ExternalUnitPrice = externalUnitPrice, ExternalQuantity = externalQuantity,
        };
    }

    public SubscriptionTerms Terms => new(MonthlyAmount, DueDay, StartMode, StartDate, TriggerEvent, TriggerStageCode, FidelityMonths, FreeMonths, FirstMonthMode, AdjustmentIndex,
        AdjustmentFixedPct, EarlyCancelFeePct, NoticeDays);

    /// <summary>
    /// Assinatura criada pelo assistente "Transformar em assinatura" (REC-01c): <c>source = Migration</c>, início por data (o início combinado com o
    /// cliente), sem carência e 1º mês cheio (os meses já lançados à mão são respeitados pelo piso). Início até hoje: já nasce <c>Active</c>; futuro: fica
    /// agendada e o job de início por data ativa.
    /// </summary>
    public static ContractSubscription Migrated(Guid contractId, Guid partyId, Guid? itemId, string planName, SubscriptionTerms terms, DateOnly billingStart, DateOnly today,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(terms);
        var subscription = new ContractSubscription
        {
            ContractId = contractId, PartyId = partyId, ItemId = itemId, PlanName = planName, MonthlyAmount = terms.MonthlyAmount, DueDay = terms.DueDay,
            StartMode = SubscriptionStartMode.Date, StartDate = terms.StartDate, FidelityMonths = terms.FidelityMonths, FreeMonths = 0, FirstMonthMode = FirstMonthMode.Full,
            AdjustmentIndex = terms.AdjustmentIndex, AdjustmentFixedPct = terms.AdjustmentFixedPct, EarlyCancelFeePct = terms.EarlyCancelFeePct, NoticeDays = terms.NoticeDays,
            Source = SubscriptionSource.Migration, BillingStartCompetence = billingStart, CreatedAt = now,
        };
        if (terms.StartDate is { } start && start <= today)
        {
            subscription.Activate(start);
        }

        return subscription;
    }

    /// <summary>
    /// Desfazer a migração (REC-01c): a assinatura migrada que ainda não cobrou nada vira <c>Cancelled</c> (o Finance confere que nenhuma cobrança saiu); os
    /// títulos lançados à mão não mudam.
    /// </summary>
    public bool UndoMigration()
    {
        if (Source != SubscriptionSource.Migration || IsFinished)
        {
            return false;
        }

        Status = SubscriptionStatus.Cancelled;
        return true;
    }

    /// <summary>Encerrada ou cancelada: conta como "acabou" na conclusão do contrato (CA 10).</summary>
    public bool IsFinished => Status is SubscriptionStatus.Ended or SubscriptionStatus.Cancelled;

    /// <summary>
    /// <c>Scheduled → Active</c> (CA 8), uma vez só: na data de início que chegou ou passou, ou no evento do projeto. Repetida ou fora de ordem, não muda
    /// <c>started_on</c> e devolve false.
    /// </summary>
    public bool Activate(DateOnly on)
    {
        if (Status != SubscriptionStatus.Scheduled)
        {
            return false;
        }

        Status = SubscriptionStatus.Active;
        StartedOn = on;
        AdjustmentBaseDate = on;
        return true;
    }

    /// <summary>Contrato externo encerrado pelo aplicativo (INT-07b CA 4): a assinatura que ainda não acabou vai a <c>Ended</c>, sem multa nem título.</summary>
    public bool EndWithContract()
    {
        if (IsFinished)
        {
            return false;
        }

        Status = SubscriptionStatus.Ended;
        return true;
    }

    /// <summary>Contrato cancelado (COM-04b) leva a assinatura que ainda não acabou (sem multa nem título: cobrança é da REC-01b, cancelamento com multa da REC-01e).</summary>
    public bool CancelWithContract()
    {
        if (IsFinished)
        {
            return false;
        }

        Status = SubscriptionStatus.Cancelled;
        return true;
    }

    /// <summary>A assinatura começa por este evento do projeto? Mesma regra do marco: o gatilho e, na etapa, a letra.</summary>
    public bool StartsOn(TriggerEvent trigger, string? stageCode) =>
        StartMode == SubscriptionStartMode.Event && TriggerEvent == trigger
        && (trigger != SharedKernel.TriggerEvent.StageCompleted || string.Equals(TriggerStageCode, stageCode, StringComparison.Ordinal));
}

/// <summary>Conclusão do contrato com assinatura (REC-01a CA 10): sem projeto aberto e com todas as assinaturas encerradas ou canceladas.</summary>
public static class SubscriptionCompletion
{
    public static bool AllFinished(IEnumerable<SubscriptionStatus> statuses)
    {
        ArgumentNullException.ThrowIfNull(statuses);
        return statuses.All(s => s is SubscriptionStatus.Ended or SubscriptionStatus.Cancelled);
    }

    /// <summary>Contrato sem projeto: conclui quando tem assinatura e todas acabaram; com projeto, a regra do projeto continua e as assinaturas também precisam ter acabado.</summary>
    public static bool CanComplete(bool hasOpenProject, IReadOnlyCollection<SubscriptionStatus> statuses)
    {
        ArgumentNullException.ThrowIfNull(statuses);
        return !hasOpenProject && AllFinished(statuses);
    }
}
