using BemAqui.SharedKernel;

namespace BemAqui.Marketplaces.Domain;

/// <summary>
/// Situação da conta do canal (fluxos §1.1). Na tela: Conectada, "Acesso vencido" (a ação é "Reautorizar"), Pausada (só por pessoa) e Desconectada.
/// Gravada como texto; "Canal não liberado" <b>não</b> é situação: é a marca de quando o módulo do canal está desligado, e a situação gravada não muda.
/// </summary>
public enum ChannelAccountStatus
{
    Connected,
    AccessExpired,
    Paused,
    Disconnected,
}

/// <summary>
/// Conta do canal (<c>marketplaces.channel_accounts</c>, modelo §2.1): a conta de vendedor que a empresa já tem num marketplace. Só as transições dos
/// fluxos §1.1 são possíveis: <c>Connected</c> ↔ <c>Paused</c>, <c>Connected</c> → <c>AccessExpired</c> (a única automática), <c>AccessExpired</c> →
/// <c>Connected</c> e qualquer uma → <c>Disconnected</c>, que é final. A conta <c>Disconnected</c> nunca é apagada (tem pedido e título).
/// As três chaves nascem desligadas; "Importar pedidos" liga pela MKT-00j1 e "Enviar estoque" pela MKT-00g1 (sempre depois de "Importar pedidos" e com local de
/// estoque). "Enviar preço" chega com a MKT-00h.
/// </summary>
[DocumentName("Conta do canal")]
public sealed partial class ChannelAccount : Entity, IAuditable, IConcurrencyVersioned
{
    public const string SellerIndex = "ux_channel_accounts_seller";

    /// <summary>Código do canal, em minúsculas: texto conferido no domínio, sem <c>CHECK</c> fechado (A-10).</summary>
    public string Channel { get; private set; } = string.Empty;

    /// <summary>Id do vendedor no canal.</summary>
    public string SellerId { get; private set; } = string.Empty;

    /// <summary>
    /// Apelido do vendedor no canal. É a identidade da conta de venda da própria empresa, sem ligação com um titular cadastrado no ERP (cliente, funcionário,
    /// usuário): por isso não leva <c>[PersonalData]</c>, que exigiria provedor de titular e expurgo. O dado pessoal de verdade (o comprador) entra com as
    /// histórias de pedido, com o provedor LGPD delas.
    /// </summary>
    public string Nickname { get; private set; } = string.Empty;

    /// <summary>Apelido dado no ERP (nulo: a tela usa o apelido do canal).</summary>
    public string? Label { get; private set; }

    public ChannelAccountStatus Status { get; private set; } = ChannelAccountStatus.Connected;

    public string? StatusReason { get; private set; }

    /// <summary>As três chaves da conta (U-1), todas desligadas ao conectar; cada uma com quando e quem.</summary>
    public bool ImportOrdersEnabled { get; private set; }

    public DateTimeOffset? ImportOrdersEnabledAt { get; private set; }

    public Guid? ImportOrdersEnabledBy { get; private set; }

    public bool PublishStockEnabled { get; private set; }

    public DateTimeOffset? PublishStockEnabledAt { get; private set; }

    public Guid? PublishStockEnabledBy { get; private set; }

    public bool PublishPriceEnabled { get; private set; }

    public DateTimeOffset? PublishPriceEnabledAt { get; private set; }

    public Guid? PublishPriceEnabledBy { get; private set; }

    /// <summary>Loja (do PDV) e local de estoque da conta; só ids, sem chave para outro módulo (ADR 0006).</summary>
    public Guid? StoreId { get; private set; }

    public Guid? StockLocationId { get; private set; }

    /// <summary>Reserva de segurança da conta (MKT-00g1, U-12): <b>só unidades</b>, inteiro maior ou igual a zero (padrão 0); a exceção por produto vence.</summary>
    public decimal SafetyStockUnits { get; private set; }

    /// <summary>Resposta a "Outro sistema atualiza o estoque desta conta?" (CA 15): <see cref="OtherSystemAnswers"/>; nula até ligar "Enviar estoque".</summary>
    public string? OtherSystemUpdatesStock { get; private set; }

    /// <summary>
    /// "Aguardando aprovação" (CA 16, S-4): a prévia de ligar "Enviar estoque" passou do limite de lote e quem confirmou não tem <c>marketplaces.approve</c>. A chave
    /// continua desligada (nada é enviado) até alguém com a ação aprovar.
    /// </summary>
    public DateTimeOffset? StockApprovalRequestedAt { get; private set; }

    public Guid? StockApprovalRequestedBy { get; private set; }

    public bool IsStockApprovalPending => StockApprovalRequestedAt is not null;

    /// <summary>A escolha de quem pediu a aprovação para os que vão a zero (<c>Zero</c> ou <c>Hold</c>), mostrada ao aprovador; só é aplicada quando a chave liga de fato.</summary>
    public string? StockApprovalZeroDecision { get; private set; }

    /// <summary>Impressão do grupo "vão a zero" visto por quem pediu: mudou, o aprovador escolhe de novo.</summary>
    public string? StockApprovalZeroKey { get; private set; }

    public const int ZeroKeyMax = 64;

    /// <summary>Disjuntor (MKT-00g2 CA 15): alta do estoque publicado acima destas unidades fica retida até alguém com <c>marketplaces.approve</c> aprovar.</summary>
    public int StockRiseLimitUnits { get; private set; } = PublishBreaker.DefaultRiseUnits;

    /// <summary>Disjuntor (CA 15): alta acima desta proporção do publicado (2 = mais que o dobro) fica retida.</summary>
    public decimal StockRiseLimitFactor { get; private set; } = PublishBreaker.DefaultRiseFactor;

    /// <summary>Disjuntor (CA 16): uma mesma causa que mudaria mais que este número de anúncios retém o lote inteiro. Também conta a janela de 24 h da MKT-00g1.</summary>
    public int PublishBatchLimit { get; private set; } = PublishBreaker.DefaultBatchLimit;

    /// <summary>MKT-06g (P6-07): teto de anúncios publicados por confirmação ("Publicar 50 agora"). Parâmetro da conta com teto de configuração.</summary>
    public int PublishPerSendMax { get; private set; } = ListingBatchRules.DefaultPerSend;

    /// <summary>MKT-06g (P6-07): teto de anúncios publicados pela conta em 24 horas (soma a janela; vale também para a publicação uma a uma).</summary>
    public int PublishPerDayMax { get; private set; } = ListingBatchRules.DefaultPerDay;

    /// <summary>
    /// MKT-06g: a última confirmação de publicação da conta. Grava a linha da conta (com o <c>xmin</c>) junto com as fichas: duas confirmações ao mesmo tempo não
    /// passam juntas pelo teto do dia (a segunda recebe 409 e confere de novo).
    /// </summary>
    [NotAudited]
    public DateTimeOffset? LastPublishAt { get; private set; }

    public void MarkPublishing(DateTimeOffset at) => LastPublishAt = at;

    /// <summary>MKT-06g CA 9: o dia (de São Paulo) do último resumo de publicações enviado aos Proprietários; um por conta e dia.</summary>
    [NotAudited]
    public DateOnly? PublishDigestOn { get; private set; }

    /// <summary>Marca o resumo do dia como enviado; já enviado no dia, falso (nada a enviar de novo).</summary>
    public bool MarkPublishDigest(DateOnly day)
    {
        if (PublishDigestOn == day)
        {
            return false;
        }

        PublishDigestOn = day;
        return true;
    }

    /// <summary>Ajusta os tetos de publicação (MKT-06g CA 5): de 1 até o teto de configuração; o teto por envio não passa do teto por dia. Fora disso, 422 com o campo.</summary>
    public Result SetPublishCaps(int perSend, int perDay, int perSendCeiling, int perDayCeiling)
    {
        var fields = new Dictionary<string, string[]>();
        if (perSend < 1 || perSend > perSendCeiling)
        {
            fields["publishPerSendMax"] = [$"Use de 1 a {perSendCeiling} anúncios por envio."];
        }

        if (perDay < 1 || perDay > perDayCeiling)
        {
            fields["publishPerDayMax"] = [$"Use de 1 a {perDayCeiling} anúncios por dia."];
        }
        else if (perSend > perDay)
        {
            fields["publishPerSendMax"] = ["O teto por envio não pode passar do teto por dia."];
        }

        if (fields.Count > 0)
        {
            return Error.Validation(Error.Codes.Validation, "Confira os tetos de publicação.", fields);
        }

        PublishPerSendMax = perSend;
        PublishPerDayMax = perDay;
        return Result.Success();
    }

    /// <summary>
    /// Ajusta os limites do disjuntor (CA 19): nunca desligam. Unidades e lote de 1 até o teto; proporção de 1,1 até o teto. Fora disso, 422 com o campo.
    /// </summary>
    public Result SetBreakerLimits(int riseUnits, decimal riseFactor, int batchLimit, int riseUnitsCeiling, decimal riseFactorCeiling, int batchCeiling)
    {
        if (Status == ChannelAccountStatus.Disconnected)
        {
            return Refuse("Conta desconectada não tem limites para editar.");
        }

        var fields = new Dictionary<string, string[]>();
        if (riseUnits < 1 || riseUnits > riseUnitsCeiling)
        {
            fields["stockRiseLimitUnits"] = [$"Use de 1 a {riseUnitsCeiling} unidades. O limite não pode ser desligado."];
        }

        if (riseFactor < 1.1m || riseFactor > riseFactorCeiling || decimal.Round(riseFactor, 2) != riseFactor)
        {
            fields["stockRiseLimitFactor"] = [$"Use de 1,1 a {riseFactorCeiling.ToString(System.Globalization.CultureInfo.GetCultureInfo("pt-BR"))} vezes, com até duas casas. O limite não pode ser desligado."];
        }

        if (batchLimit < 1 || batchLimit > batchCeiling)
        {
            fields["publishBatchLimit"] = [$"Use de 1 a {batchCeiling} anúncios. O limite não pode ser desligado."];
        }

        if (fields.Count > 0)
        {
            return Error.Validation(Error.Codes.Validation, "Confira os limites do envio de estoque.", fields);
        }

        StockRiseLimitUnits = riseUnits;
        StockRiseLimitFactor = riseFactor;
        PublishBatchLimit = batchLimit;
        return Result.Success();
    }

    /// <summary>MKT-00l CA 9: "Dias para o repasse depois da entrega" (sem ele e sem a data do canal, vale a data do pagamento com o selo). Nunca constante do código.</summary>
    public int? PayoutDaysAfterDelivery { get; private set; }

    /// <summary>MKT-00l CA 8: centro de custo do título contra o canal (só o id; o Financeiro confere).</summary>
    public Guid? CostCenterId { get; private set; }

    /// <summary>
    /// MKT-00n CA 11 (U-5): "Imposto estimado sobre a venda (%)", informado pelo dono, aplicado à receita do pedido enquanto não há nota do sistema. Vazio = "Sem imposto:
    /// falta a nota". Auditado com antes e depois (a conta é <c>IAuditable</c>); quem e quando ficam ao lado, para a dica "Percentual informado em {data} por {pessoa}".
    /// </summary>
    public decimal? EstimatedTaxPercent { get; private set; }

    public DateTimeOffset? EstimatedTaxPercentAt { get; private set; }

    public Guid? EstimatedTaxPercentBy { get; private set; }

    /// <summary>Avisos por e-mail dos eventos urgentes (MKT-00d2, U-13): ligados por padrão; a pessoa desliga cada tipo nos parâmetros.</summary>
    public bool EmailSoldWithoutStock { get; private set; } = true;

    public bool EmailShippingDeadline { get; private set; } = true;

    public DateTimeOffset ConnectedAt { get; private set; }

    public Guid? ConnectedBy { get; private set; }

    public DateTimeOffset? PausedAt { get; private set; }

    /// <summary>Quem pausou: pausa de pessoa tem <c>PausedBy</c>.</summary>
    public Guid? PausedBy { get; private set; }

    public DateTimeOffset? DisconnectedAt { get; private set; }

    public Guid? DisconnectedBy { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    /// <summary>Ambiente em que a conta nasceu (S-6): cópia do banco em outro ambiente não usa o token (MKT-00b2 pausa). Nulo nas contas anteriores à MKT-00b1.</summary>
    public string? OriginEnvironment { get; private set; }

    /// <summary>
    /// MKT-01d: parâmetros próprios do conector nesta conta (<c>connector_settings</c>, objeto JSON de texto curto por chave, como a origem do estoque no canal).
    /// A forma de cada valor é conferida pelo conector antes de chegar aqui; a conta é <c>IAuditable</c>, então a troca tem antes e depois.
    /// </summary>
    public string? ConnectorSettings { get; private set; }

    public const int ConnectorSettingsMax = 1000;

    public uint Version { get; set; }

    /// <summary>Perfil de publicação lido do canal (MKT-06a CA 10), coluna <c>publish_profile</c>: jsonb pequeno e conferido; nulo = ainda não lido.</summary>
    public string? PublishProfileJson { get; private set; }

    [NotAudited]
    public DateTimeOffset? PublishProfileReadAt { get; private set; }

    /// <summary>O perfil guardado, lido de novo e conferido; nulo = não lido ou fora da forma.</summary>
    public PublishProfile? ReadPublishProfile() => PublishProfile.Parse(PublishProfileJson);

    /// <summary>Guarda o perfil lido agora. Perfil fora da forma não é gravado.</summary>
    public bool SetPublishProfile(PublishProfile profile, DateTimeOffset at)
    {
        ArgumentNullException.ThrowIfNull(profile);
        if (!profile.IsValid)
        {
            return false;
        }

        // O jsonb volta reformatado do banco: compara o perfil, não o texto, para não regravar (nem auditar) o mesmo perfil a cada leitura.
        if (ReadPublishProfile() != profile)
        {
            PublishProfileJson = profile.ToJson();
        }

        PublishProfileReadAt = at;
        return true;
    }

    /// <summary>
    /// Grava (ou, com valor vazio, tira) um parâmetro do conector (MKT-01d). Chave no formato de id; valor já conferido pelo conector. O resto do objeto fica como está.
    /// </summary>
    public Result SetConnectorSetting(string key, string? value)
    {
        if (string.IsNullOrEmpty(key) || key.Length > 40 || !key.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '_'))
        {
            return Error.Validation(Error.Codes.Validation, "Parâmetro do canal inválido.");
        }

        var data = new System.Text.Json.Nodes.JsonObject();
        if (!string.IsNullOrEmpty(ConnectorSettings) && System.Text.Json.Nodes.JsonNode.Parse(ConnectorSettings) is System.Text.Json.Nodes.JsonObject current)
        {
            data = current;
        }

        if (string.IsNullOrWhiteSpace(value))
        {
            data.Remove(key);
        }
        else
        {
            data[key] = value.Trim();
        }

        var json = data.Count == 0 ? null : data.ToJsonString();
        if (json is { Length: > ConnectorSettingsMax })
        {
            return Error.Validation(Error.Codes.Validation, "Parâmetro do canal inválido.");
        }

        ConnectorSettings = json;
        return Result.Success();
    }

    /// <summary>Nome na lista:"{Canal} — {apelido}" é montado pela tela; aqui o apelido que vale (o do ERP, senão o do canal).</summary>
    public string DisplayName => string.IsNullOrWhiteSpace(Label) ? Nickname : Label;

    /// <summary>Conta nova, já conectada (a autorização da MKT-00b1 chama; aqui os valores do canal são conferidos como entrada não confiável).</summary>
    public static Result<ChannelAccount> Connect(string channel, string sellerId, string nickname, Guid? connectedBy, DateTimeOffset at, string? originEnvironment = null, Guid? id = null)
    {
        if (!ChannelValues.IsChannelCode(channel))
        {
            return Error.Validation(Error.Codes.Validation, "Canal inválido.");
        }

        if (!ChannelValues.IsExternalId(sellerId) || !ChannelValues.IsNickname(nickname))
        {
            return Error.Validation("connector_value_invalid", "O canal devolveu dados da conta fora do esperado. Tente de novo; se continuar, veja a Saúde da integração.");
        }

        // O id pode vir pronto: a autorização reserva o vendedor no índice do catálogo com o id da conta antes de gravá-la no tenant.
        return new ChannelAccount
        {
            Id = id is { } fixedId && fixedId != Guid.Empty ? fixedId : Guid.CreateVersion7(),
            Channel = channel,
            SellerId = sellerId,
            Nickname = nickname,
            ConnectedAt = at,
            ConnectedBy = connectedBy,
            CreatedAt = at,
            OriginEnvironment = originEnvironment is { Length: > 0 and <= OriginEnvironmentMax } ? originEnvironment : null,
        };
    }

    public const int OriginEnvironmentMax = 64;

    /// <summary>
    /// "Liberar vendedor" da plataforma (MKT-00b1 CA 19): a conta vai a <c>Disconnected</c> sem pessoa da empresa (quem liberou está na auditoria do catálogo).
    /// Conta já desconectada não muda.
    /// </summary>
    public bool ReleaseByPlatform(DateTimeOffset at)
    {
        if (Status == ChannelAccountStatus.Disconnected)
        {
            return false;
        }

        Status = ChannelAccountStatus.Disconnected;
        StatusReason = "Liberada pela plataforma do BemAqui.";
        DisconnectedAt = at;
        DisconnectedBy = null;
        EndAutoInvoice(null, at, ChannelAutoInvoiceRules.FellDisconnected);
        return true;
    }

    /// <summary>"Pausar": só de <c>Connected</c>, por pessoa. A pausa guarda quem e quando.</summary>
    public Result Pause(Guid by, DateTimeOffset at)
    {
        if (Status != ChannelAccountStatus.Connected)
        {
            return Refuse("Só uma conta conectada pode ser pausada.");
        }

        Status = ChannelAccountStatus.Paused;
        StatusReason = null;
        PausedAt = at;
        PausedBy = by;
        return Result.Success();
    }

    /// <summary>"Retomar": só de <c>Paused</c>. Conta pausada pela proteção de cópia de ambiente (MKT-00b2) sai por "Reautorizar", não por aqui.</summary>
    public Result Resume()
    {
        if (Status != ChannelAccountStatus.Paused)
        {
            return Refuse("Só uma conta pausada pode ser retomada.");
        }

        if (IsPausedByEnvironment)
        {
            return Error.Conflict("reauthorize_required", "Esta conta foi copiada de outro ambiente. Use \"Reautorizar\" para usá-la aqui.");
        }

        Status = ChannelAccountStatus.Connected;
        StatusReason = null;
        PausedAt = null;
        PausedBy = null;
        return Result.Success();
    }

    /// <summary>A única transição automática: o acesso não renova mais. Nunca por erro do aplicativo, nunca por módulo desligado.</summary>
    public Result MarkAccessExpired(string? reason, DateTimeOffset? at = null)
    {
        if (Status != ChannelAccountStatus.Connected)
        {
            return Refuse("Só uma conta conectada pode ficar com o acesso vencido.");
        }

        var clean = string.IsNullOrWhiteSpace(reason) ? null : reason;
        if (clean is not null && (clean.Length > ChannelValues.StatusReasonMax || !ChannelValues.IsSafeMessage(clean)))
        {
            return Error.Validation(Error.Codes.Validation, "O motivo do acesso vencido está fora da forma esperada.");
        }

        Status = ChannelAccountStatus.AccessExpired;
        StatusReason = clean;
        EndAutoInvoice(null, at, ChannelAutoInvoiceRules.FellAccessExpired); // MKT-00p2 CA 11: o consentimento cai sozinho.
        return Result.Success();
    }

    /// <summary>Motivo da pausa automática de conta copiada de outro ambiente (MKT-00b2 CA 14, S-6): só "Reautorizar" a traz de volta.</summary>
    public const string EnvironmentPauseReason = "Conta copiada de outro ambiente. Reautorize para usar aqui.";

    /// <summary>Motivo do acesso encerrado pela rotina de saída da empresa (MKT-00b2 CA 19, S-12).</summary>
    public const string ExitReason = "O acesso foi encerrado porque a empresa ficou suspensa ou o módulo desligado. Reautorize para voltar a usar.";

    /// <summary>Pausada pela proteção de cópia de ambiente (sistema, sem pessoa), e não por pessoa.</summary>
    public bool IsPausedByEnvironment => Status == ChannelAccountStatus.Paused && PausedBy is null && StatusReason == EnvironmentPauseReason;

    /// <summary>Pode ser reautorizada (CA 16): acesso vencido, conectada ou pausada pela cópia de ambiente.</summary>
    public bool CanReauthorize => Status is ChannelAccountStatus.AccessExpired or ChannelAccountStatus.Connected || IsPausedByEnvironment;

    /// <summary>
    /// Conta nascida em outro ambiente (cópia do banco, S-6): pausa automática, registrada como do sistema, antes de qualquer chamada ao canal. Conta desconectada
    /// ou já pausada por este motivo não muda. Conta sem ambiente de origem (anterior à MKT-00b1) não tem token e não é pausada.
    /// </summary>
    public bool PauseIfFromOtherEnvironment(string currentEnvironment, DateTimeOffset at)
    {
        if (OriginEnvironment is null || string.Equals(OriginEnvironment, currentEnvironment, StringComparison.Ordinal) || Status == ChannelAccountStatus.Disconnected
            || IsPausedByEnvironment)
        {
            return false;
        }

        Status = ChannelAccountStatus.Paused;
        StatusReason = EnvironmentPauseReason;
        PausedAt = at;
        PausedBy = null;
        EndAutoInvoice(null, at, ChannelAutoInvoiceRules.FellOtherEnvironment); // MKT-00p2 (revisão M1): a cópia nunca emite sem clique.
        return true;
    }

    /// <summary>
    /// "Reautorizar" com o mesmo vendedor (CA 16): de <c>AccessExpired</c>, <c>Connected</c> ou pausada pela cópia de ambiente a <c>Connected</c>; o ambiente de
    /// origem passa a ser o atual. Conta pausada por pessoa é retomada por "Retomar", não por aqui.
    /// </summary>
    public Result Reauthorize(string? originEnvironment = null)
    {
        if (!CanReauthorize)
        {
            return Refuse("Só uma conta conectada, com o acesso vencido ou copiada de outro ambiente pode ser reautorizada.");
        }

        // MKT-00p2 (revisão M1): reautorizar sempre encerra a emissão sem clique (a cópia de outro ambiente, principalmente); religar é autorizar de novo, com 2FA.
        EndAutoInvoice(null, null, IsPausedByEnvironment || (originEnvironment is { Length: > 0 } current && OriginEnvironment is not null
            && !string.Equals(OriginEnvironment, current, StringComparison.Ordinal)) ? ChannelAutoInvoiceRules.FellOtherEnvironment : ChannelAutoInvoiceRules.FellReauthorized);

        Status = ChannelAccountStatus.Connected;
        StatusReason = null;
        PausedAt = null;
        PausedBy = null;
        if (originEnvironment is { Length: > 0 and <= OriginEnvironmentMax })
        {
            OriginEnvironment = originEnvironment;
        }

        return Result.Success();
    }

    /// <summary>
    /// Saída da empresa (CA 19): o token foi apagado e o vendedor liberado; a conta, conectada ou pausada, passa a "Acesso vencido" (religado o módulo, aparece
    /// assim). Conta desconectada ou já vencida não muda.
    /// </summary>
    public bool EndAccessOnExit(DateTimeOffset? at = null)
    {
        if (Status is not (ChannelAccountStatus.Connected or ChannelAccountStatus.Paused))
        {
            return false;
        }

        Status = ChannelAccountStatus.AccessExpired;
        StatusReason = ExitReason;
        PausedAt = null;
        PausedBy = null;
        EndAutoInvoice(null, at, ChannelAutoInvoiceRules.FellAccessExpired);
        return true;
    }

    /// <summary>"Desconectar": de qualquer situação; final. Conectar de novo cria conta nova.</summary>
    public Result Disconnect(Guid by, DateTimeOffset at)
    {
        if (Status == ChannelAccountStatus.Disconnected)
        {
            return Refuse("A conta já está desconectada.");
        }

        Status = ChannelAccountStatus.Disconnected;
        StatusReason = null;
        DisconnectedAt = at;
        DisconnectedBy = by;
        // MKT-00g1 (revisão): conta desconectada não fica com "Enviar estoque" nem com o pedido de aprovação; MKT-00h: nem com "Enviar preço".
        TurnOffPublishStock();
        TurnOffPublishPrice();
        EndAutoInvoice(by, at, ChannelAutoInvoiceRules.FellDisconnected); // MKT-00p2 CA 11: o consentimento cai sozinho.
        return Result.Success();
    }

    /// <summary>Parâmetros desta história: apelido no ERP (vazio volta ao apelido do canal), loja e local de estoque. Conta desconectada não muda.</summary>
    public Result SetParameters(string? label, Guid? storeId, Guid? stockLocationId)
    {
        if (Status == ChannelAccountStatus.Disconnected)
        {
            return Refuse("Conta desconectada não tem parâmetros para editar.");
        }

        var clean = string.IsNullOrWhiteSpace(label) ? null : label.Trim();
        if (clean is not null && !ChannelValues.IsLabel(clean))
        {
            return Error.Validation(Error.Codes.Validation, "O apelido deve ter até 80 caracteres e não pode ter quebra de linha.",
                new Dictionary<string, string[]> { ["label"] = ["O apelido deve ter até 80 caracteres e não pode ter quebra de linha."] });
        }

        Label = clean;
        StoreId = storeId;
        StockLocationId = stockLocationId;
        return Result.Success();
    }

    public const int MaxPayoutDays = 120;

    /// <summary>Parâmetros do título contra o canal (MKT-00l): prazo do repasse depois da entrega (0 a 120 dias; vazio = sem prazo) e centro de custo.</summary>
    public Result SetPayoutParameters(int? payoutDaysAfterDelivery, Guid? costCenterId)
    {
        if (Status == ChannelAccountStatus.Disconnected)
        {
            return Refuse("Conta desconectada não tem parâmetros para editar.");
        }

        if (payoutDaysAfterDelivery is < 0 or > MaxPayoutDays)
        {
            const string Message = "Informe de 0 a 120 dias para o repasse depois da entrega, ou deixe vazio.";
            return Error.Validation(Error.Codes.Validation, Message, new Dictionary<string, string[]> { ["payoutDaysAfterDelivery"] = [Message] });
        }

        PayoutDaysAfterDelivery = payoutDaysAfterDelivery;
        CostCenterId = costCenterId;
        return Result.Success();
    }

    /// <summary>MKT-00m1: "Onde o dinheiro cai", a conta financeira em que o canal libera o dinheiro (só o id; o Financeiro confere). Sem ela, não há conferência de repasse.</summary>
    public Guid? ReceivingAccountId { get; private set; }

    /// <summary>MKT-00m1 CA 10 (U-6): "Tolerância por pedido", em R$ (padrão zero). Só decide o grupo do repasse; a diferença continua visível.</summary>
    public decimal PayoutTolerancePerOrder { get; private set; }

    /// <summary>
    /// "Onde o dinheiro cai" e "Tolerância por pedido" (MKT-00m1 CA 3 e 10): a tolerância vai de zero ao teto da plataforma, em centavos. Conta desconectada não muda.
    /// A tolerância nova só vale para os repasses importados depois (a importação guarda a da hora).
    /// </summary>
    public Result SetPayoutSettings(Guid? receivingAccountId, decimal tolerance, decimal ceiling)
    {
        if (Status == ChannelAccountStatus.Disconnected)
        {
            return Refuse("Conta desconectada não tem parâmetros para editar.");
        }

        if (tolerance < 0 || tolerance > ceiling || decimal.Round(tolerance, 2) != tolerance)
        {
            var message = string.Create(System.Globalization.CultureInfo.GetCultureInfo("pt-BR"), $"Informe uma tolerância de R$ 0,00 a {ceiling:C}, em centavos.");
            return Error.Validation(Error.Codes.Validation, message, new Dictionary<string, string[]> { ["tolerancePerOrder"] = [message] });
        }

        ReceivingAccountId = receivingAccountId;
        PayoutTolerancePerOrder = tolerance;
        return Result.Success();
    }

    /// <summary>
    /// "Imposto estimado sobre a venda (%)" (MKT-00n CA 11): de 0 ao teto da plataforma (<paramref name="max"/>), com até 2 casas; vazio apaga (volta a "Sem imposto:
    /// falta a nota"). Conta desconectada não muda. Devolve <c>true</c> quando o valor mudou.
    /// </summary>
    public Result<bool> SetEstimatedTaxPercent(decimal? percent, decimal max, Guid? by, DateTimeOffset at)
    {
        if (Status == ChannelAccountStatus.Disconnected)
        {
            return Error.Conflict("invalid_status_transition", "Conta desconectada não tem parâmetros para editar. Situação atual: " + Status + ".");
        }

        if (percent is { } value && (value < 0m || value > max || decimal.Round(value, 2) != value))
        {
            var message = string.Create(System.Globalization.CultureInfo.GetCultureInfo("pt-BR"), $"Informe um percentual de 0 a {max:0.##}%, com até duas casas, ou deixe vazio.");
            return Error.Validation(Error.Codes.Validation, message, new Dictionary<string, string[]> { ["percent"] = [message] });
        }

        if (EstimatedTaxPercent == percent)
        {
            return false;
        }

        EstimatedTaxPercent = percent;
        EstimatedTaxPercentAt = at;
        EstimatedTaxPercentBy = by;
        return true;
    }

    /// <summary>
    /// "Importar pedidos" (MKT-00j1 CA 2 e 3, U-1): nasce desligada. Ao ligar, guarda o momento: só os pedidos criados no canal a partir dele viram pedido de venda.
    /// Desligar com "Enviar estoque" ligada desliga as duas na mesma gravação (MKT-00g1 CA 10): nunca fica "Enviar estoque" ligada sem "Importar pedidos".
    /// Devolve <c>true</c> quando a chave mudou.
    /// </summary>
    public Result<bool> SetImportOrders(bool enabled, Guid by, DateTimeOffset at)
    {
        if (Status == ChannelAccountStatus.Disconnected)
        {
            return Error.Conflict("invalid_status_transition", "Conta desconectada não importa pedidos. Situação atual: " + Status + ".");
        }

        if (enabled == ImportOrdersEnabled)
        {
            return false;
        }

        if (!enabled)
        {
            TurnOffPublishStock();
        }

        ImportOrdersEnabled = enabled;
        ImportOrdersEnabledAt = enabled ? at : null;
        ImportOrdersEnabledBy = enabled ? by : null;
        return true;
    }

    public const string OrdersImportRequiredCode = "orders_import_required";

    public const string OrdersImportRequiredMessage =
        "Ligue 'Importar pedidos' antes: sem os pedidos, o sistema devolveria ao canal a unidade que já foi vendida lá.";

    /// <summary>
    /// Pode ligar "Enviar estoque"? (MKT-00g1 CA 9): conta não desconectada, "Importar pedidos" ligada e local de estoque escolhido. Nulo = pode. A conta pausada,
    /// com acesso vencido ou com o canal não liberado guarda a decisão, mas não a exerce (CA 11).
    /// </summary>
    public Error? CanTurnOnPublishStock()
    {
        if (Status == ChannelAccountStatus.Disconnected)
        {
            return Error.Conflict("invalid_status_transition", "Conta desconectada não envia estoque. Situação atual: " + Status + ".");
        }

        if (!ImportOrdersEnabled)
        {
            return Error.Conflict(OrdersImportRequiredCode, OrdersImportRequiredMessage);
        }

        return StockLocationId is null
            ? Error.Validation(Error.Codes.Validation, "Escolha o local de estoque da conta antes de ligar \"Enviar estoque\".",
                new Dictionary<string, string[]> { ["stockLocationId"] = ["Escolha um local de estoque ativo."] })
            : null;
    }

    /// <summary>Liga "Enviar estoque" (depois da prévia, CA 12 a 15): guarda quem, quando e a resposta sobre o outro sistema. Sai de "Aguardando aprovação".</summary>
    public Result TurnOnPublishStock(Guid by, DateTimeOffset at, string? otherSystemAnswer)
    {
        if (CanTurnOnPublishStock() is { } refused)
        {
            return refused;
        }

        if (!OtherSystemAnswers.IsKnown(otherSystemAnswer))
        {
            return OtherSystemRequired();
        }

        PublishStockEnabled = true;
        PublishStockEnabledAt = at;
        PublishStockEnabledBy = by;
        OtherSystemUpdatesStock = otherSystemAnswer;
        ClearApproval();
        return Result.Success();
    }

    /// <summary>"Aguardando aprovação" (CA 16): a decisão fica guardada, a chave continua desligada e nada é enviado até alguém com <c>marketplaces.approve</c> aprovar.</summary>
    public Result RequestPublishStockApproval(Guid by, DateTimeOffset at, string? otherSystemAnswer, string? zeroDecision = null, string? zeroKey = null)
    {
        if (CanTurnOnPublishStock() is { } refused)
        {
            return refused;
        }

        if (!OtherSystemAnswers.IsKnown(otherSystemAnswer))
        {
            return OtherSystemRequired();
        }

        // Com a chave já ligada (mudança acima do lote, revisão de segurança), a conta cai em aprovação: nada mais é enviado até alguém aprovar.
        PublishStockEnabled = false;
        PublishStockEnabledAt = null;
        PublishStockEnabledBy = null;
        OtherSystemUpdatesStock = otherSystemAnswer;
        StockApprovalRequestedAt = at;
        StockApprovalRequestedBy = by;
        StockApprovalZeroDecision = zeroDecision;
        StockApprovalZeroKey = zeroKey;
        return Result.Success();
    }

    /// <summary>Desliga "Enviar estoque" e desfaz o "Aguardando aprovação". Devolve <c>true</c> quando algo mudou.</summary>
    public bool TurnOffPublishStock()
    {
        var changed = PublishStockEnabled || IsStockApprovalPending;
        PublishStockEnabled = false;
        PublishStockEnabledAt = null;
        PublishStockEnabledBy = null;
        ClearApproval();
        return changed;
    }

    private void ClearApproval()
    {
        StockApprovalRequestedAt = null;
        StockApprovalRequestedBy = null;
        StockApprovalZeroDecision = null;
        StockApprovalZeroKey = null;
    }

    /// <summary>
    /// Parâmetros do estoque publicado (MKT-00g1 CA 3 e 17): local de estoque e reserva de segurança <b>em unidades</b> (inteiro, 0 ou mais). Com "Enviar estoque"
    /// ligada (ou aguardando aprovação), o local não pode ficar vazio. Conta desconectada não muda.
    /// </summary>
    public Result SetStockParameters(Guid? stockLocationId, decimal safetyStockUnits)
    {
        if (Status == ChannelAccountStatus.Disconnected)
        {
            return Refuse("Conta desconectada não tem parâmetros para editar.");
        }

        if (!PublishedStockMath.IsValidSafety(safetyStockUnits))
        {
            return Error.Validation(Error.Codes.Validation, PublishedStockMath.SafetyMessage,
                new Dictionary<string, string[]> { ["safetyStockUnits"] = [PublishedStockMath.SafetyMessage] });
        }

        if (stockLocationId is null && (PublishStockEnabled || IsStockApprovalPending))
        {
            return Error.Validation(Error.Codes.Validation, "Com \"Enviar estoque\" ligada, a conta precisa de um local de estoque.",
                new Dictionary<string, string[]> { ["stockLocationId"] = ["Escolha um local de estoque ativo."] });
        }

        StockLocationId = stockLocationId;
        SafetyStockUnits = safetyStockUnits;
        return Result.Success();
    }

    /// <summary>
    /// A tabela de preço da conta (MKT-00h CA 4, revisão §7): a <b>única</b> fonte de "a tabela da conta". A tabela não sabe quem a usa; o módulo confere pelo
    /// contrato do Catálogo que ela existe, está ativa e é do canal Marketplace ou a padrão. Só o id (ADR 0006).
    /// </summary>
    public Guid? PriceListId { get; private set; }

    /// <summary>Disjuntor de preço (MKT-00h CA 16): queda acima deste percentual do publicado fica retida. Nunca desliga.</summary>
    public int PriceDropLimitPercent { get; private set; } = PriceBreaker.DefaultDropPercent;

    public const string PriceListRequiredMessage = "Escolha a tabela de preço desta conta.";

    /// <summary>Escolhe a tabela de preço da conta (CA 4). Com "Enviar preço" ligada, a tabela não pode ficar vazia. Devolve <c>true</c> quando mudou.</summary>
    public Result<bool> SetPriceList(Guid? priceListId)
    {
        if (Status == ChannelAccountStatus.Disconnected)
        {
            return Error.Conflict("invalid_status_transition", "Conta desconectada não tem parâmetros para editar. Situação atual: " + Status + ".");
        }

        if (priceListId is null && PublishPriceEnabled)
        {
            return Error.Validation(Error.Codes.Validation, "Com \"Enviar preço\" ligada, a conta precisa de uma tabela de preço.",
                new Dictionary<string, string[]> { ["priceListId"] = [PriceListRequiredMessage] });
        }

        if (PriceListId == priceListId)
        {
            return false;
        }

        PriceListId = priceListId;
        return true;
    }

    /// <summary>Pode ligar "Enviar preço"? (CA 7): conta não desconectada e com tabela escolhida. Não depende de "Enviar estoque". Nulo = pode.</summary>
    public Error? CanTurnOnPublishPrice()
    {
        if (Status == ChannelAccountStatus.Disconnected)
        {
            return Error.Conflict("invalid_status_transition", "Conta desconectada não envia preço. Situação atual: " + Status + ".");
        }

        return PriceListId is null
            ? Error.Validation(Error.Codes.Validation, PriceListRequiredMessage, new Dictionary<string, string[]> { ["priceListId"] = [PriceListRequiredMessage] })
            : null;
    }

    /// <summary>Liga "Enviar preço" (depois da prévia confirmada, CA 7): guarda quem e quando.</summary>
    public Result TurnOnPublishPrice(Guid by, DateTimeOffset at)
    {
        if (CanTurnOnPublishPrice() is { } refused)
        {
            return refused;
        }

        PublishPriceEnabled = true;
        PublishPriceEnabledAt = at;
        PublishPriceEnabledBy = by;
        return Result.Success();
    }

    /// <summary>Desliga "Enviar preço" (pela pessoa, ou sozinha quando a tabela da conta é desativada, CA 5). Devolve <c>true</c> quando mudou.</summary>
    public bool TurnOffPublishPrice()
    {
        var changed = PublishPriceEnabled;
        PublishPriceEnabled = false;
        PublishPriceEnabledAt = null;
        PublishPriceEnabledBy = null;
        return changed;
    }

    /// <summary>Ajusta o limite de queda do disjuntor de preço (CA 19, <c>marketplaces.approve</c>): de 1% ao teto; nunca desliga.</summary>
    public Result SetPriceDropLimit(int percent, int ceiling)
    {
        ceiling = Math.Min(ceiling, PriceBreaker.MaxDropPercent);
        if (Status == ChannelAccountStatus.Disconnected)
        {
            return Refuse("Conta desconectada não tem limites para editar.");
        }

        if (percent < 1 || percent > ceiling)
        {
            var message = $"Use de 1% a {ceiling}%. O limite não pode ser desligado.";
            return Error.Validation(Error.Codes.Validation, "Confira o limite de queda do preço.", new Dictionary<string, string[]> { ["priceDropLimitPercent"] = [message] });
        }

        PriceDropLimitPercent = percent;
        return Result.Success();
    }

    private static Error OtherSystemRequired() => Error.Validation(Error.Codes.Validation, "Responda se outro sistema atualiza o estoque desta conta.",
        new Dictionary<string, string[]> { ["otherSystem"] = ["Responda se outro sistema atualiza o estoque desta conta."] });

    /// <summary>"Avisos por e-mail" (MKT-00d2): liga ou desliga cada tipo de evento urgente. Conta desconectada não muda.</summary>
    public Result SetEmailNotices(bool soldWithoutStock, bool shippingDeadline)
    {
        if (Status == ChannelAccountStatus.Disconnected)
        {
            return Refuse("Conta desconectada não tem avisos para editar.");
        }

        EmailSoldWithoutStock = soldWithoutStock;
        EmailShippingDeadline = shippingDeadline;
        return Result.Success();
    }

    /// <summary>A conta quer o e-mail deste tipo de evento urgente? Tipo fora da lista urgente: não.</summary>
    public bool WantsEmailFor(string kind) => kind switch
    {
        HealthKinds.SoldWithoutStock => EmailSoldWithoutStock,
        HealthKinds.ShippingDeadline => EmailShippingDeadline,
        _ => false,
    };

    private Result Refuse(string message) => Error.Conflict("invalid_status_transition", message + " Situação atual: " + Status + ".");
}
