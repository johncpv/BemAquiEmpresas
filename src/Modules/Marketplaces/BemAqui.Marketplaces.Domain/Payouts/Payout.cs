using System.Globalization;
using System.Text.RegularExpressions;
using BemAqui.SharedKernel;

namespace BemAqui.Marketplaces.Domain;

/// <summary>De onde veio o repasse: lido pelo sistema com o acesso da conta (<c>Api</c>) ou de arquivo enviado por uma pessoa (<c>File</c>, S-10).</summary>
public enum PayoutSource
{
    Api,
    File,
}

/// <summary>Situação da importação. Nesta história só <c>Imported</c> é gravada: o relatório recusado não grava nada (CA 5); o valor existe para o índice do modelo.</summary>
public enum PayoutImportStatus
{
    Imported,
    Rejected,
}

/// <summary>
/// Como cada liberação casou com o título contra o canal (CA 9). <c>Pending</c> é "sem decisão": o pedido existe, mas o título ainda não (o repasse fica "Repasse ainda
/// não conferido"). <c>WithinTolerance</c> nunca esconde a diferença: ela continua visível, com o texto "dentro da tolerância".
/// </summary>
public enum PayoutMatch
{
    Pending,
    Matched,
    WithinTolerance,
    AmountDiffers,
    NoOrder,
    AlreadySettled,
}

/// <summary>Situação do repasse na tela (CA 15): "Repasse ainda não conferido", "Sem diferença", "Com diferença" e "Confirmado" (MKT-00m2).</summary>
public enum PayoutSituation
{
    ToCheck,
    NoDifference,
    WithDifference,
    Confirmed,
}

/// <summary>Tipos neutros das liberações do canal (texto conferido aqui, sem <c>CHECK</c> fechado, A-10). Nenhum nome de canal.</summary>
public static class PayoutReleaseKinds
{
    public const int KindMax = 24;

    /// <summary>O dinheiro de um pedido (bruto − tarifa = líquido).</summary>
    public const string OrderRelease = "OrderRelease";

    /// <summary>Uma tarifa cobrada à parte (com o tipo em <c>fee_kind</c>).</summary>
    public const string Fee = "Fee";

    public const string Refund = "Refund";
    public const string Chargeback = "Chargeback";

    /// <summary>Saque do canal para o banco: sai do saldo do canal, não é diferença.</summary>
    public const string Withdrawal = "Withdrawal";

    /// <summary>Ajuste do canal: o único com valor que pode ser negativo.</summary>
    public const string Adjustment = "Adjustment";

    public static readonly IReadOnlyList<string> All = [OrderRelease, Fee, Refund, Chargeback, Withdrawal, Adjustment];

    public static bool IsKnown(string? kind) => kind is not null && All.Contains(kind, StringComparer.Ordinal);

    /// <summary>Liberações que apontam um pedido obrigatoriamente.</summary>
    public static bool NeedsOrder(string kind) => kind is OrderRelease or Refund or Chargeback;

    /// <summary>Estorno no repasse: aponta o pedido e abre a pendência "Estorno no repasse" (CA 16).</summary>
    public static bool IsReversal(string kind) => kind is Refund or Chargeback;

    public static string Label(string kind) => kind switch
    {
        OrderRelease => "Liberação do pedido",
        Fee => "Tarifa",
        Refund => "Estorno",
        Chargeback => "Contestação",
        Withdrawal => "Saque",
        Adjustment => "Ajuste",
        _ => "Movimentação",
    };
}

/// <summary>Linha crua do relatório do canal (entrada não confiável). Valores em módulo; só <c>Adjustment</c> pode ter líquido negativo. Sem campo de comprador.</summary>
public sealed record PayoutLineRaw(string? ExternalRef, string? Kind, string? FeeKind, string? OrderId, decimal Gross, decimal Fee, decimal Net, DateOnly ReleasedOn);

/// <summary>
/// O relatório do canal como o conector o traduziu (entrada não confiável): o vendedor dono do relatório, a moeda, o período, as linhas e, quando o relatório traz,
/// o total líquido declarado (conferido com o recalculado pelo ERP). <see cref="SellerId"/> nulo: o arquivo não diz de quem é (MKT-01h CA 11): só vale para arquivo
/// enviado por pessoa, e a base confere a conta pelos pedidos. <see cref="DuplicatesDropped"/>: linhas idênticas repetidas que o conector descartou (CA 17).
/// </summary>
public sealed record PayoutReportRaw(string? SellerId, string? Currency, DateOnly From, DateOnly To, IReadOnlyList<PayoutLineRaw>? Lines, decimal? DeclaredNet = null,
    int DuplicatesDropped = 0);

/// <summary>Linha saneada. <see cref="Net"/> tem o sinal do efeito no saldo do canal (entrada +, saída −).</summary>
public sealed record PayoutLine(string ExternalRef, string Kind, string? FeeKind, string? OrderId, decimal Gross, decimal Fee, decimal Net, DateOnly ReleasedOn);

/// <summary>O relatório saneado, com os totais <b>recalculados pelo ERP</b> (CA 6).</summary>
public sealed record PayoutReport(DateOnly From, DateOnly To, IReadOnlyList<PayoutLine> Lines)
{
    public decimal TotalIn => Lines.Where(l => l.Net > 0).Sum(l => l.Net);

    public decimal TotalOut => -Lines.Where(l => l.Net < 0).Sum(l => l.Net);

    public decimal TotalNet => Lines.Sum(l => l.Net);
}

/// <summary>Por que o relatório foi recusado: código e texto seguro, sem repetir nada do conteúdo (CA 5).</summary>
public sealed record PayoutRejection(string Code, string Message);

/// <summary>Limites de configuração (D-13): linhas por relatório e a janela de datas aceita (dias para trás a partir de hoje).</summary>
public sealed record PayoutLimits(int MaxLines, int WindowDays, DateOnly Today);

/// <summary>
/// Saneamento do relatório do canal (MKT-00m1 CA 5 e 6, S-11): os valores do canal não são confiáveis. Relatório de outro vendedor, moeda diferente de BRL, período
/// fora da janela, linha de tipo desconhecido, referência fora do formato ou repetida, valor fora dos centavos, negativo fora de <c>Adjustment</c>, líquido que não
/// fecha com bruto − tarifa, data fora do período, linhas demais e total declarado diferente do recalculado recusam <b>o relatório inteiro</b> (nada é gravado).
/// A referência começa sempre por letra ou dígito: texto exportado nunca começa por <c>=</c>, <c>+</c>, <c>-</c> ou <c>@</c>.
/// </summary>
public static partial class PayoutInput
{
    public const string Currency = "BRL";
    public const int ExternalRefMax = 80;

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9_.:-]{0,79}$")]
    private static partial Regex RefPattern();

    /// <param name="sellerUnknownAllowed">
    /// Arquivo enviado por pessoa cujo layout não traz o vendedor (MKT-01h CA 11): o vendedor nulo passa daqui e quem chama confere a conta pelos pedidos
    /// (<see cref="PayoutOwnership"/>). Vendedor informado e diferente recusa sempre.
    /// </param>
    public static (PayoutReport? Report, PayoutRejection? Rejection) Sanitize(PayoutReportRaw raw, string sellerId, PayoutLimits limits, bool sellerUnknownAllowed = false)
    {
        ArgumentNullException.ThrowIfNull(raw);
        ArgumentNullException.ThrowIfNull(limits);
        if (!(raw.SellerId is null && sellerUnknownAllowed) && !string.Equals(raw.SellerId, sellerId, StringComparison.Ordinal))
        {
            return Reject("payout_other_seller", "O relatório é de outra conta do canal.");
        }

        if (!string.Equals(raw.Currency, Currency, StringComparison.Ordinal))
        {
            return Reject("payout_currency", "O relatório está em outra moeda. Só repasses em real são aceitos.");
        }

        if (raw.From > raw.To || raw.To > limits.Today || raw.From < limits.Today.AddDays(-limits.WindowDays))
        {
            return Reject("payout_period", $"O período do relatório está fora da janela aceita (últimos {limits.WindowDays} dias).");
        }

        if (raw.Lines is null || raw.Lines.Any(l => l is null))
        {
            return Reject("payout_invalid", "O relatório do canal não pôde ser lido.");
        }

        if (raw.Lines.Count > limits.MaxLines)
        {
            return Reject("payout_too_many_lines", $"O relatório passa de {limits.MaxLines} linhas. Envie um período menor.");
        }

        var lines = new List<PayoutLine>(raw.Lines.Count);
        foreach (var line in raw.Lines)
        {
            if (Line(line, raw.From, raw.To) is not { } clean)
            {
                return Reject("payout_line_invalid", "O relatório tem uma linha fora do formato esperado e foi recusado inteiro.");
            }

            lines.Add(clean);
        }

        if (lines.GroupBy(l => l.ExternalRef, StringComparer.Ordinal).Any(g => g.Count() > 1))
        {
            return Reject("payout_duplicated", "O relatório repete a mesma movimentação.");
        }

        var report = new PayoutReport(raw.From, raw.To, lines);
        if (raw.DeclaredNet is { } declared && declared != report.TotalNet)
        {
            return Reject("payout_totals_differ", "O total do relatório não fecha com a soma das linhas.");
        }

        return (report, null);
    }

    private static PayoutLine? Line(PayoutLineRaw line, DateOnly from, DateOnly to)
    {
        if (line.ExternalRef is null || !RefPattern().IsMatch(line.ExternalRef) || !PayoutReleaseKinds.IsKnown(line.Kind) || line.ReleasedOn < from || line.ReleasedOn > to)
        {
            return null;
        }

        if (!Cents(line.Gross) || !Cents(line.Fee) || !Cents(line.Net) || line.Gross < 0 || line.Fee < 0)
        {
            return null;
        }

        var kind = line.Kind!;
        var order = line.OrderId;
        if (order is not null && !ChannelValues.IsExternalId(order))
        {
            return null;
        }

        if ((PayoutReleaseKinds.NeedsOrder(kind) && order is null) || (kind == PayoutReleaseKinds.Withdrawal && order is not null))
        {
            return null;
        }

        string? feeKind = null;
        decimal signed;
        switch (kind)
        {
            case PayoutReleaseKinds.OrderRelease:
                if (line.Net < 0 || line.Net != line.Gross - line.Fee)
                {
                    return null;
                }

                // A tarifa já descontada na liberação: o tipo que o conector informa (desconhecido ou ausente vira "Outras tarifas").
                feeKind = line.Fee > 0 ? (ChannelFeeKinds.IsKnown(line.FeeKind) ? line.FeeKind : ChannelFeeKinds.Other) : null;
                signed = line.Net;
                break;
            case PayoutReleaseKinds.Fee:
                if (line.Gross != 0 || line.Net <= 0 || line.Fee != line.Net)
                {
                    return null;
                }

                feeKind = ChannelFeeKinds.IsKnown(line.FeeKind) ? line.FeeKind : ChannelFeeKinds.Other;
                signed = -line.Net;
                break;
            case PayoutReleaseKinds.Adjustment:
                if (line.Gross != 0 || line.Fee != 0 || line.Net == 0)
                {
                    return null;
                }

                signed = line.Net;
                break;
            default:
                // Estorno, contestação e saque: só o valor que sai.
                if (line.Gross != 0 || line.Fee != 0 || line.Net <= 0)
                {
                    return null;
                }

                signed = -line.Net;
                break;
        }

        return new PayoutLine(line.ExternalRef, kind, feeKind, order, line.Gross, line.Fee, signed, line.ReleasedOn);
    }

    private static bool Cents(decimal value) => decimal.Round(value, 2) == value && Math.Abs(value) <= ChannelOrderInput.MaxAmount;

    private static (PayoutReport?, PayoutRejection?) Reject(string code, string message) => (null, new PayoutRejection(code, message));
}

/// <summary>
/// O relatório é desta conta? (MKT-01h CA 11, S-10): quando o arquivo não traz o vendedor, a proporção das referências de pedido do relatório que existem na conta
/// precisa chegar ao mínimo da configuração. Sem nenhuma referência de pedido não há como conferir: recusa (o lojista envia o relatório com vendas).
/// </summary>
public static class PayoutOwnership
{
    public const string Code = "payout_other_account";
    public const string Message = "Este relatório não parece ser desta conta.";

    /// <param name="orderRefs">As referências de pedido distintas do relatório.</param>
    /// <param name="found">Quantas delas existem nesta conta.</param>
    /// <param name="minShare">O mínimo, de 0 a 1 (configuração).</param>
    /// <param name="minFound">O mínimo absoluto de pedidos encontrados (configuração; nunca menos de 1).</param>
    public static bool Belongs(int orderRefs, int found, decimal minShare, int minFound = 1) =>
        orderRefs > 0 && found >= Math.Max(1, minFound) && found <= orderRefs && (decimal)found / orderRefs >= Math.Clamp(minShare, 0m, 1m);

    /// <summary>
    /// A parte em valor das movimentações sem pedido que a pessoa vai classificar (ajustes e tarifas avulsas; o saque fica de fora, é a transferência para o banco)
    /// sobre o valor de todas as movimentações, sem o saque, fica dentro do teto (0 a 1). Sem movimentação com valor: dentro.
    /// </summary>
    public static bool FreeLinesWithin(IReadOnlyList<PayoutLine> lines, decimal maxShare)
    {
        ArgumentNullException.ThrowIfNull(lines);
        var counted = lines.Where(l => l.Kind != PayoutReleaseKinds.Withdrawal).ToList();
        var all = counted.Sum(l => Math.Abs(l.Net));
        var free = counted.Where(l => l.OrderId is null).Sum(l => Math.Abs(l.Net));
        return all == 0 || free <= all * Math.Clamp(maxShare, 0m, 1m);
    }
}

/// <summary>O pedido do ERP que a liberação aponta: o espelho, o título contra o canal (nulo = ainda sem título), o líquido esperado e se o título já tem baixa.</summary>
public sealed record PayoutOrderTarget(Guid ChannelOrderId, Guid? ReceivableId, decimal? ExpectedNet, bool Settled);

/// <summary>
/// Casamento pedido a pedido (CA 9). O "repassado" de um pedido é a soma das liberações dele (liberação, tarifas à parte, estornos e ajustes com o pedido). A tolerância
/// por pedido só decide o grupo: a diferença continua com o valor e o sinal.
/// </summary>
public static class PayoutMatcher
{
    public static PayoutMatch Decide(PayoutOrderTarget? target, decimal released, decimal tolerance)
    {
        if (target is null)
        {
            return PayoutMatch.NoOrder;
        }

        if (target.ReceivableId is null || target.ExpectedNet is null)
        {
            return PayoutMatch.Pending;
        }

        if (target.Settled)
        {
            return PayoutMatch.AlreadySettled;
        }

        var difference = released - target.ExpectedNet.Value;
        return difference == 0 ? PayoutMatch.Matched : Math.Abs(difference) <= tolerance ? PayoutMatch.WithinTolerance : PayoutMatch.AmountDiffers;
    }

    /// <summary>
    /// A situação do repasse (CA 15): confirmado; com liberação sem decisão, "Repasse ainda não conferido"; com diferença acima da tolerância ou movimentação sem pedido
    /// (fora o saque), "Com diferença"; senão "Sem diferença".
    /// </summary>
    public static PayoutSituation Situation(bool confirmed, IEnumerable<(string Kind, PayoutMatch Match)> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        if (confirmed)
        {
            return PayoutSituation.Confirmed;
        }

        var list = lines.ToList();
        if (list.Any(l => l.Match == PayoutMatch.Pending))
        {
            return PayoutSituation.ToCheck;
        }

        return list.Any(l => l.Match == PayoutMatch.AmountDiffers || (l.Match == PayoutMatch.NoOrder && l.Kind != PayoutReleaseKinds.Withdrawal))
            ? PayoutSituation.WithDifference
            : PayoutSituation.NoDifference;
    }

    /// <summary>A segunda-feira da semana de <paramref name="day"/> (semana de segunda a domingo, premissa da história).</summary>
    public static DateOnly WeekStart(DateOnly day) => day.AddDays(-(((int)day.DayOfWeek + 6) % 7));

    public static string DifferenceText(decimal difference) =>
        string.Create(CultureInfo.GetCultureInfo("pt-BR"), $"Diferença {(difference > 0 ? "+" : string.Empty)}{difference:C}");
}

/// <summary>
/// Importação de repasse (<c>marketplaces.payout_imports</c>, modelo §2.5): <b>um repasse</b> de uma conta do canal num período (o job lê um dia por vez), com número
/// <c>REP</c>. Única por (conta, período) e por (conta, SHA-256 do arquivo). A origem <c>File</c> leva o selo "arquivo enviado por {pessoa}" (S-10), que nunca é retirado
/// nem trocado: a reimportação pela API do mesmo período mantém o selo. A tolerância por pedido é a da conta no momento da importação (CA 10). Auditada.
/// </summary>
[DocumentName("Repasse do canal")]
public sealed class PayoutImport : Entity, IAuditable, IConcurrencyVersioned
{
    public const string PeriodIndex = "ux_payout_imports_period";
    public const string FileIndex = "ux_payout_imports_file";
    public const string DocType = "REP";

    public Guid AccountId { get; private set; }

    public string Number { get; private set; } = string.Empty;

    public DateOnly PeriodFrom { get; private set; }

    public DateOnly PeriodTo { get; private set; }

    public PayoutSource Source { get; private set; }

    public PayoutImportStatus Status { get; private set; } = PayoutImportStatus.Imported;

    /// <summary>O relatório como veio, quando é arquivo (anexo com dado do comprador, só com <c>marketplaces.view_buyer_data</c>).</summary>
    public Guid? FileAttachmentId { get; private set; }

    public string? FileSha256 { get; private set; }

    /// <summary>Quem enviou o primeiro arquivo (o selo, S-10, que não muda de pessoa). Nulo quando a origem é a API.</summary>
    public Guid? UploadedBy { get; private set; }

    /// <summary>
    /// Todos que já enviaram arquivo para este repasse (o primeiro e quem enviou cada relatório corrigido), em ordem e sem repetir. A MKT-00m2 exige que quem
    /// confirma não esteja neste conjunto (segregação, S-10).
    /// </summary>
    public List<Guid> Uploaders { get; private set; } = [];

    /// <summary>Anexos substituídos (relatório corrigido, ou trocado pela leitura da API) cujo conteúdo ainda precisa sair do storage: sai depois do commit ou na eliminação diária.</summary>
    public List<Guid> StaleAttachmentIds { get; private set; } = [];

    public int Lines { get; private set; }

    public decimal TotalIn { get; private set; }

    public decimal TotalOut { get; private set; }

    public decimal TotalNet { get; private set; }

    /// <summary>A tolerância por pedido da conta no momento da importação (CA 10: a mudança só vale para os repasses importados depois).</summary>
    public decimal TolerancePerOrder { get; private set; }

    /// <summary>Dia em que o anexo é apagado: contado da importação (S-7), não da confirmação.</summary>
    public DateOnly? AttachmentPurgeAfter { get; private set; }

    public DateTimeOffset? AttachmentPurgedAt { get; private set; }

    public DateTimeOffset ImportedAt { get; private set; }

    public Guid? ImportedBy { get; private set; }

    /// <summary>Última vez que o relatório do período foi lido (substituição ou reimportação sem mudança).</summary>
    public DateTimeOffset LastReadAt { get; private set; }

    /// <summary>Movimentações novas que chegaram depois da confirmação (pendência "Movimentação depois da confirmação"): o repasse confirmado não muda.</summary>
    public int LateMovements { get; private set; }

    public DateTimeOffset? LateMovementsAt { get; private set; }

    /// <summary>Confirmação (MKT-00m2): baixa dos títulos e despesas, por pessoa com <c>marketplaces.approve</c> e 2FA. Desfeita, volta a nula.</summary>
    public DateTimeOffset? ConfirmedAt { get; private set; }

    public Guid? ConfirmedBy { get; private set; }

    /// <summary>Confirmado por quem importou o extrato, dentro do parâmetro de autoconfirmação da conciliação (FIN-10b); só repasse lido pelo sistema.</summary>
    public bool SelfConfirmed { get; private set; }

    /// <summary>A linha do extrato da conta "Onde o dinheiro cai" conciliada com o repasse.</summary>
    public Guid? StatementLineId { get; private set; }

    /// <summary>Justificativa da diferença aceita na confirmação (obrigatória com diferença total diferente de zero, CA 10).</summary>
    public string? ConfirmJustification { get; private set; }

    /// <summary>As escolhas de cada diferença e das movimentações sem pedido, em JSON (auditadas com a confirmação, CA 19).</summary>
    public string? ConfirmDecisions { get; private set; }

    /// <summary>Última vez que a confirmação foi desfeita: quem, quando e o motivo (CA 18). Não some numa confirmação nova.</summary>
    public DateTimeOffset? UndoneAt { get; private set; }

    public Guid? UndoneBy { get; private set; }

    public string? UndoReason { get; private set; }

    public uint Version { get; set; }

    /// <summary>Repasse de arquivo enviado por pessoa sempre exige o extrato e a segregação na confirmação, sem autoconfirmação (S-10, MKT-00m2).</summary>
    public bool RequiresStatement => Source == PayoutSource.File;

    public bool IsConfirmed => ConfirmedAt is not null;

    public static PayoutImport Create(Guid accountId, string number, PayoutReport report, PayoutSource source, Guid? uploadedBy, string? sha256, decimal tolerance,
        DateOnly? purgeAfter, Guid? importedBy, DateTimeOffset at)
    {
        ArgumentNullException.ThrowIfNull(report);
        var import = new PayoutImport
        {
            AccountId = accountId, Number = number, PeriodFrom = report.From, PeriodTo = report.To, Source = source, UploadedBy = source == PayoutSource.File ? uploadedBy : null,
            FileSha256 = sha256, TolerancePerOrder = tolerance, AttachmentPurgeAfter = source == PayoutSource.File ? purgeAfter : null, ImportedAt = at, ImportedBy = importedBy,
            LastReadAt = at,
        };
        if (import.UploadedBy is { } by)
        {
            import.Uploaders.Add(by);
        }

        import.SetTotals(report);
        return import;
    }

    /// <summary>
    /// Relatório corrigido do mesmo período (CA 8): as linhas são trocadas pelo chamador e os totais regravados. O selo do arquivo nunca sai nem muda de pessoa: um
    /// repasse que veio de arquivo continua "arquivo enviado por {pessoa}" mesmo relido pela API; um repasse da API relido por arquivo ganha o selo.
    /// </summary>
    public void Replace(PayoutReport report, PayoutSource source, Guid? uploadedBy, string? sha256, DateOnly? purgeAfter, DateTimeOffset at)
    {
        ArgumentNullException.ThrowIfNull(report);
        if (IsConfirmed)
        {
            throw new InvalidOperationException("Repasse confirmado não muda.");
        }

        if (source == PayoutSource.File && Source == PayoutSource.Api)
        {
            Source = PayoutSource.File;
            UploadedBy = uploadedBy;
        }

        if (source == PayoutSource.File && uploadedBy is { } by && !Uploaders.Contains(by))
        {
            Uploaders = [.. Uploaders, by];
        }

        if (source == PayoutSource.File && sha256 is not null)
        {
            FileSha256 = sha256;
            AttachmentPurgeAfter = purgeAfter;
        }
        else if (source == PayoutSource.Api && FileSha256 is not null)
        {
            // As linhas agora são as da leitura pelo sistema: o arquivo anterior não é mais o relatório deste repasse. O selo fica (S-10); o hash sai, para o mesmo
            // arquivo não ser recusado como "já importado" por um conteúdo que não está mais aqui, e o anexo vai para a eliminação.
            FileSha256 = null;
            DetachFile();
        }

        SetTotals(report);
        LastReadAt = at;
    }

    /// <summary>
    /// O anexo do relatório enviado agora. O anterior (se ainda tem conteúdo) vai para a eliminação; o prazo de guarda e a marca de eliminado passam a ser os do novo
    /// arquivo (revisão A1: um relatório corrigido enviado depois da eliminação também é eliminado no prazo).
    /// </summary>
    public void AttachFile(Guid attachmentId)
    {
        if (FileAttachmentId == attachmentId)
        {
            return;
        }

        DetachFile();
        FileAttachmentId = attachmentId;
        AttachmentPurgedAt = null;
    }

    private void DetachFile()
    {
        if (FileAttachmentId is { } previous && AttachmentPurgedAt is null && !StaleAttachmentIds.Contains(previous))
        {
            StaleAttachmentIds = [.. StaleAttachmentIds, previous];
        }

        FileAttachmentId = null;
    }

    /// <summary>Os anexos substituídos cujo conteúdo já saiu do storage.</summary>
    public void StaleAttachmentsRemoved(IReadOnlyCollection<Guid> removed)
    {
        ArgumentNullException.ThrowIfNull(removed);
        if (removed.Count > 0)
        {
            StaleAttachmentIds = [.. StaleAttachmentIds.Where(id => !removed.Contains(id))];
        }
    }

    public void Touch(DateTimeOffset at) => LastReadAt = at;

    public void MarkAttachmentPurged(DateTimeOffset at) => AttachmentPurgedAt ??= at;

    /// <summary>Movimentação nova do mesmo período depois da confirmação (CA 8): o repasse não muda; a pendência é anotada.</summary>
    public void NoteLateMovements(int count, DateTimeOffset at)
    {
        if (count <= 0)
        {
            return;
        }

        LateMovements = count;
        LateMovementsAt = at;
    }

    /// <summary>Marca o repasse como confirmado, depois que o Financeiro baixou os títulos e lançou as despesas na mesma transação (MKT-00m2 CA 12).</summary>
    public void MarkConfirmed(Guid by, DateTimeOffset at, bool selfConfirmed, Guid statementLineId, string? justification, string decisions)
    {
        if (IsConfirmed)
        {
            throw new InvalidOperationException("Repasse já confirmado.");
        }

        ConfirmedAt = at;
        ConfirmedBy = by;
        SelfConfirmed = selfConfirmed;
        StatementLineId = statementLineId;
        ConfirmJustification = string.IsNullOrWhiteSpace(justification) ? null : justification.Trim();
        ConfirmDecisions = decisions;
    }

    /// <summary>"Desfazer a confirmação" (CA 18): o repasse volta a conferido; as tarifas finais e o "Realizado" ficam, porque vêm da importação.</summary>
    public void Unconfirm(Guid by, DateTimeOffset at, string reason)
    {
        if (!IsConfirmed)
        {
            throw new InvalidOperationException("Repasse não confirmado.");
        }

        ConfirmedAt = null;
        ConfirmedBy = null;
        SelfConfirmed = false;
        StatementLineId = null;
        UndoneAt = at;
        UndoneBy = by;
        UndoReason = reason;
    }

    private void SetTotals(PayoutReport report)
    {
        Lines = report.Lines.Count;
        TotalIn = report.TotalIn;
        TotalOut = report.TotalOut;
        TotalNet = report.TotalNet;
    }
}

/// <summary>
/// Liberação do repasse (<c>marketplaces.payout_releases</c>, modelo §2.5): uma movimentação do relatório, com o tipo neutro e o casamento com o pedido e o título.
/// Única por (conta, referência no canal): reimportar não duplica. <b>Sem dado pessoal</b>: o relatório pode ter o comprador, mas nada dele chega aqui.
/// </summary>
public sealed class PayoutRelease : Entity
{
    public const string ExternalIndex = "ux_payout_releases_external";

    public Guid ImportId { get; private set; }

    public Guid AccountId { get; private set; }

    public string ExternalRef { get; private set; } = string.Empty;

    public string Kind { get; private set; } = string.Empty;

    public string? FeeKind { get; private set; }

    public string? ChannelOrderExternalId { get; private set; }

    /// <summary>O pedido do canal no ERP (nulo = sem pedido correspondente).</summary>
    public Guid? ChannelOrderId { get; private set; }

    public Guid? ReceivableId { get; private set; }

    public decimal GrossAmount { get; private set; }

    public decimal FeeAmount { get; private set; }

    /// <summary>Com o sinal do efeito no saldo do canal (entrada +, saída −).</summary>
    public decimal NetAmount { get; private set; }

    public DateOnly ReleasedOn { get; private set; }

    public PayoutMatch Match { get; private set; } = PayoutMatch.NoOrder;

    /// <summary>O líquido do título no momento do casamento (o mesmo em todas as liberações do pedido).</summary>
    public decimal? ExpectedNet { get; private set; }

    /// <summary>Repassado − esperado, por pedido (o mesmo em todas as liberações do pedido).</summary>
    public decimal? Difference { get; private set; }

    public static PayoutRelease Create(Guid importId, Guid accountId, PayoutLine line)
    {
        ArgumentNullException.ThrowIfNull(line);
        return new PayoutRelease
        {
            ImportId = importId, AccountId = accountId, ExternalRef = line.ExternalRef, Kind = line.Kind, FeeKind = line.FeeKind, ChannelOrderExternalId = line.OrderId,
            GrossAmount = line.Gross, FeeAmount = line.Fee, NetAmount = line.Net, ReleasedOn = line.ReleasedOn,
        };
    }

    public void SetMatch(PayoutMatch match, Guid? channelOrderId, Guid? receivableId, decimal? expectedNet, decimal? difference)
    {
        Match = match;
        ChannelOrderId = channelOrderId;
        ReceivableId = receivableId;
        ExpectedNet = expectedNet;
        Difference = difference;
    }
}
