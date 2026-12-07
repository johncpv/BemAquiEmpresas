using BemAqui.SharedKernel;

namespace BemAqui.Finance.Domain;

/// <summary>
/// Ligação do título a receber com o aplicativo parceiro que o enviou (<c>finance.partner_receivables</c>, INT-08a, plano 4.3): um por aplicativo + <c>externalId</c>.
/// O título em si é o <see cref="Receivable"/> de origem <c>PartnerApp</c> (<c>origin_id</c> = este id); aqui ficam os códigos do aplicativo, a competência, a
/// forma de cobrança, a impressão digital do corpo (reenvio igual não muda nada) e a situação da cobrança. Guarda só códigos e valores, nenhum dado pessoal; o
/// aplicativo é o <c>connected_apps.id</c> (sem chave estrangeira: nenhum módulo acessa tabela de outro).
/// </summary>
[DocumentName("O título do aplicativo")]
public sealed class PartnerReceivable : Entity, IAuditable, IConcurrencyVersioned
{
    public const int MaxExternalIdLength = 80;

    /// <summary>Cobrança pelo ERP: boleto com Pix e régua (FIN-09).</summary>
    public const string CollectionErp = "erp";

    /// <summary>Só o título: quem cobra é o aplicativo (sem boleto e fora da régua).</summary>
    public const string CollectionNone = "none";

    public Guid AppId { get; init; }

    /// <summary><c>client_id</c> do aplicativo: a chave do mapa de contas (INT-13).</summary>
    public string ClientId { get; init; } = string.Empty;

    public string AppName { get; set; } = string.Empty;

    /// <summary>Conexão que enviou a última versão (trilha).</summary>
    public Guid ConnectionId { get; set; }

    public string ExternalId { get; init; } = string.Empty;

    public Guid ReceivableId { get; init; }

    public string PartyExternalId { get; init; } = string.Empty;

    public string? ContractExternalId { get; init; }

    public Guid? ContractId { get; init; }

    /// <summary>Categoria efetiva (a do título ou, sem ela, a padrão do contrato): a chave do mapa.</summary>
    public string? Category { get; init; }

    /// <summary>Competência (dia 1 do mês): o mês em que a receita entra no DRE e o que a trava do fechamento confere.</summary>
    public DateOnly Competence { get; init; }

    /// <summary><see cref="CollectionErp"/> ou <see cref="CollectionNone"/>.</summary>
    public string Collection { get; init; } = CollectionErp;

    /// <summary>Versão do corpo: sobe a cada alteração aceita; a composição vigente é a desta versão.</summary>
    public int Revision { get; set; } = 1;

    public string BodyHash { get; set; } = string.Empty;

    /// <summary>
    /// Por que a cobrança ainda não saiu (CA 2): <c>bank_integration_missing</c> (sem conta do Inter conectada e testada) ou <c>payer_incomplete</c> (cadastro do
    /// cliente sem documento ou endereço de cobrança) ou <c>billing_refused</c> (o pedido do boleto foi recusado, ou o cancelamento do boleto antigo foi recusado
    /// ou ele expirou durante a reemissão). Nulo quando o boleto foi pedido ou quando a cobrança é do aplicativo.
    /// </summary>
    public string? CollectionPending { get; set; }

    /// <summary>Valor ou vencimento mudou com boleto aberto (CA 3): o boleto antigo foi mandado cancelar e o novo sai quando o banco confirmar o cancelamento.</summary>
    public bool ReissuePending { get; set; }

    /// <summary>Forma do recebimento informada pelo aplicativo no título já liquidado (INT-08b, <c>settlement.method</c>): só trilha; nula sem recebimento ou sem forma.</summary>
    public string? SettlementMethod { get; set; }

    /// <summary>Última redução de valor feita pelo aplicativo (revisão de segurança, M2): conta no aviso por hora e no alerta diário da saúde da integração.</summary>
    public DateTimeOffset? ReducedAt { get; set; }

    public DateTimeOffset CreatedAt { get; init; }

    public DateTimeOffset UpdatedAt { get; set; }

    public uint Version { get; set; }
}

/// <summary>
/// Parte do título por natureza (<c>finance.partner_receivable_parts</c>, INT-08a CA 1b): <c>receita_propria</c> ou <c>repasse_terceiros</c>, com a conta e o centro do
/// mapa (caminho Título). Uma linha por natureza e por versão do título; as de versões anteriores ficam guardadas (nada é apagado). Só a <c>receita_propria</c> entra no
/// DRE e é a base da nota (premissa fiscal, FIS-07); a de terceiros vai para conta Fora da DRE.
/// </summary>
public sealed class PartnerReceivablePart : Entity, IAuditable
{
    public const string OwnRevenue = "receita_propria";
    public const string PassThrough = "repasse_terceiros";

    public Guid PartnerReceivableId { get; init; }

    public int Revision { get; init; }

    public string Nature { get; init; } = OwnRevenue;

    public decimal Amount { get; init; }

    public Guid AccountId { get; init; }

    public Guid? CostCenterId { get; init; }
}

/// <summary>
/// Marca do aviso <c>receivable.overdue</c> já publicado (<c>finance.partner_receivable_overdue_notices</c>, INT-10 CA 2): única por título, vencimento e ciclo. O
/// ciclo é o número de baixas estornadas do título; assim a baixa estornada e o novo vencimento permitem outro aviso, e a rotina diária rodando duas vezes (ou em
/// paralelo) não repete o aviso (a segunda gravação esbarra na chave única).
/// </summary>
public sealed class PartnerReceivableOverdueNotice : Entity
{
    public Guid PartnerReceivableId { get; init; }

    public Guid ReceivableId { get; init; }

    public DateOnly DueDate { get; init; }

    public int Cycle { get; init; }

    public DateTimeOffset CreatedAt { get; init; }
}
