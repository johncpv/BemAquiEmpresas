using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using BemAqui.SharedKernel;

namespace BemAqui.Finance.Domain;

/// <summary>Situação do lote (plano 5.2), calculada pela conciliação das transações das linhas vigentes: nada, parte ou tudo conciliado.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<SettlementBatchStatus>))]
public enum SettlementBatchStatus
{
    Received,
    PartiallyReconciled,
    Reconciled,

    /// <summary>INT-14b CA 6: conta de gateway sem extrato, conferida por quem aprova, com motivo.</summary>
    CheckedWithoutStatement,
}

/// <summary>
/// Lote de liquidação diário de um aplicativo parceiro (<c>finance.settlement_batches</c>, INT-14a, ADR 0058): um por aplicativo, conta financeira e data. Cada linha
/// vira um lançamento resumido na conta (pendente de conciliação). O reenvio com o mesmo <c>externalId</c> <b>substitui</b> o lote: <see cref="Revision"/> sobe, as
/// linhas anteriores ficam guardadas (<see cref="SettlementBatchLine.SupersededAt"/>) e só as que mudaram são estornadas e refeitas. Guarda só códigos do aplicativo e
/// valores, nenhum dado pessoal; o aplicativo é o <c>connected_apps.id</c> (sem chave estrangeira: nenhum módulo acessa tabela de outro).
/// </summary>
[DocumentName("O lote de liquidação")]
public sealed class SettlementBatch : Entity, IAuditable, IConcurrencyVersioned
{
    public const int MaxExternalIdLength = 80;

    /// <summary>Aplicativo dono (<c>connected_apps.id</c>): o isolamento entre aplicativos; sobrevive a reconectar.</summary>
    public Guid AppId { get; init; }

    /// <summary><c>client_id</c> do aplicativo: a chave do mapa de contas (INT-13).</summary>
    public string ClientId { get; init; } = string.Empty;

    /// <summary>Nome do aplicativo quando o lote chegou (tela; não é dado pessoal).</summary>
    public string AppName { get; set; } = string.Empty;

    /// <summary>Conexão que enviou a última versão (trilha).</summary>
    public Guid ConnectionId { get; set; }

    public string ExternalId { get; init; } = string.Empty;

    public string AccountKey { get; init; } = string.Empty;

    public Guid BankAccountId { get; init; }

    /// <summary>Data do lote: a de disponibilidade do dinheiro na conta (CA 2c).</summary>
    public DateOnly Date { get; init; }

    public decimal TotalIn { get; set; }

    public decimal TotalOut { get; set; }

    public decimal Net { get; set; }

    public int LineCount { get; set; }

    /// <summary>Versão do lote: 1 no primeiro envio, +1 a cada substituição.</summary>
    public int Revision { get; set; } = 1;

    /// <summary>SHA-256 do corpo normalizado: reenvio idêntico não refaz nada.</summary>
    public string BodyHash { get; set; } = string.Empty;

    public DateTimeOffset ReceivedAt { get; init; }

    /// <summary>Última substituição ("Lote substituído em dd/mm", CA 5); null no lote que nunca foi substituído.</summary>
    public DateTimeOffset? ReplacedAt { get; set; }

    /// <summary>INT-14b CA 6: "Conferido sem extrato" (conta de gateway sem extrato): quando, quem e o motivo; nulo quando não conferido ou desfeito.</summary>
    public DateTimeOffset? CheckedWithoutStatementAt { get; private set; }

    public Guid? CheckedWithoutStatementBy { get; private set; }

    public string? CheckedWithoutStatementReason { get; private set; }

    public uint Version { get; set; }

    public bool IsCheckedWithoutStatement => CheckedWithoutStatementAt is not null;

    public void CheckWithoutStatement(Guid? by, DateTimeOffset at, string reason)
    {
        CheckedWithoutStatementAt = at;
        CheckedWithoutStatementBy = by;
        CheckedWithoutStatementReason = reason;
    }

    /// <summary>Desfaz a conferência sem extrato (a auditoria guarda o antes: quem conferiu e o motivo).</summary>
    public void UncheckWithoutStatement()
    {
        CheckedWithoutStatementAt = null;
        CheckedWithoutStatementBy = null;
        CheckedWithoutStatementReason = null;
    }
}

/// <summary>
/// Linha do lote (<c>finance.settlement_batch_lines</c>): o tipo, o valor somado e quantos movimentos ele resume, a conta do mapa e o lançamento que gerou (lançamento
/// sem OP ou, na <c>transferencia</c>, a transferência entre contas). A linha de uma versão substituída fica guardada com <see cref="SupersededAt"/>.
/// </summary>
[DocumentName("A linha do lote de liquidação")]
public sealed class SettlementBatchLine : Entity, IAuditable
{
    public Guid BatchId { get; init; }

    /// <summary>Versão do lote a que a linha pertence.</summary>
    public int Revision { get; init; }

    public int Sequence { get; init; }

    public string Type { get; init; } = string.Empty;

    /// <summary>Valor como o aplicativo mandou (positivo; só <c>ajuste</c> aceita negativo).</summary>
    public decimal Amount { get; init; }

    /// <summary>Efeito na conta do lote: + entra, − sai.</summary>
    public decimal Effect { get; init; }

    public int Count { get; init; }

    public string? ContractExternalId { get; init; }

    /// <summary>Contrato do ERP (Commercial), sem chave estrangeira.</summary>
    public Guid? ContractId { get; init; }

    public string? Category { get; init; }

    public string? Memo { get; init; }

    public string? CounterAccountKey { get; init; }

    public Guid? CounterBankAccountId { get; init; }

    /// <summary>Títulos citados pela linha <c>recebimento</c> (códigos do aplicativo).</summary>
    public List<string> ReceivableExternalIds { get; init; } = [];

    /// <summary>Conta do plano (mapa de contas, caminho Liquidação); null na <c>transferencia</c>.</summary>
    public Guid? AccountId { get; init; }

    public Guid? CostCenterId { get; init; }

    public Guid? BankEntryId { get; init; }

    public Guid? TransferId { get; init; }

    /// <summary>Impressão digital do conteúdo da linha: no reenvio, a linha igual reaproveita o lançamento (e a conciliação).</summary>
    public string Fingerprint { get; init; } = string.Empty;

    public DateTimeOffset CreatedAt { get; init; }

    public DateTimeOffset? SupersededAt { get; set; }
}

/// <summary>Regras puras do lote de liquidação (INT-14a): tipos, sinal e impressão digital. Testadas por unidade.</summary>
public static class SettlementBatchRules
{
    public const string Receipt = "recebimento";
    public const string CustomerAdvance = "adiantamento_cliente";
    public const string ThirdPartyPayout = "repasse_terceiros";
    public const string GatewayFee = "taxa_gateway";
    public const string Transfer = "transferencia";
    public const string Adjustment = "ajuste";

    public static readonly IReadOnlyList<string> Types = [Receipt, CustomerAdvance, ThirdPartyPayout, GatewayFee, Transfer, Adjustment];

    public static readonly IReadOnlyDictionary<string, string> Labels = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [Receipt] = "Recebimento", [CustomerAdvance] = "Adiantamento de cliente", [ThirdPartyPayout] = "Repasse a terceiros", [GatewayFee] = "Taxa do gateway",
        [Transfer] = "Transferência", [Adjustment] = "Ajuste",
    };

    /// <summary>Tipos que entram na conta (os demais saem; <c>ajuste</c> segue o sinal do valor).</summary>
    public static bool IsInflow(string type) => type is Receipt or CustomerAdvance;

    /// <summary>Efeito na conta do lote: entrada +, saída −; <c>ajuste</c> com o próprio sinal (CA 2e).</summary>
    public static decimal Effect(string type, decimal amount) => type == Adjustment ? amount : IsInflow(type) ? amount : -amount;

    /// <summary>Totais (CA 2): entradas, saídas (positivo), líquido e linhas.</summary>
    public static (decimal In, decimal Out, decimal Net, int Lines) Totals(IReadOnlyCollection<(string Type, decimal Amount)> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        var effects = lines.Select(l => Effect(l.Type, l.Amount)).ToList();
        var inflow = effects.Where(e => e > 0).Sum();
        var outflow = -effects.Where(e => e < 0).Sum();
        return (inflow, outflow, inflow - outflow, lines.Count);
    }

    /// <summary>Conteúdo da linha (tudo o que o aplicativo mandou nela): linha igual no reenvio tem a mesma impressão digital.</summary>
    public static string Fingerprint(string type, decimal amount, int count, string? contract, string? category, string? memo, string? counterAccountKey, IEnumerable<string>? receivables)
    {
        var text = string.Join('\u001f', type, amount.ToString("F2", CultureInfo.InvariantCulture), count.ToString(CultureInfo.InvariantCulture), contract ?? string.Empty,
            category ?? string.Empty, memo ?? string.Empty, counterAccountKey ?? string.Empty, string.Join(',', (receivables ?? []).Order(StringComparer.Ordinal)));
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    }

    /// <summary>Situação do lote pela conciliação das transações (plano 5.2).</summary>
    public static SettlementBatchStatus StatusOf(int transactions, int reconciled) => StatusOf(transactions, reconciled, 0, false);

    /// <summary>
    /// Situação do lote (INT-14b CA 3, 4 e 6): tudo conciliado; parte conciliada ou algum grupo parcial ("Parcialmente conciliado"); conferido sem extrato (conta
    /// de gateway); ou recebido.
    /// </summary>
    public static SettlementBatchStatus StatusOf(int transactions, int reconciled, int partial, bool checkedWithoutStatement)
    {
        if (transactions > 0 && reconciled >= transactions)
        {
            return SettlementBatchStatus.Reconciled;
        }

        if (reconciled > 0 || partial > 0)
        {
            return SettlementBatchStatus.PartiallyReconciled;
        }

        return checkedWithoutStatement ? SettlementBatchStatus.CheckedWithoutStatement : SettlementBatchStatus.Received;
    }
}
